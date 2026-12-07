using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Settings;

/// <summary>
/// Default JSON file <see cref="ISettingsStore"/> (module tagging-services; spec 07 §7.5/§7.6, KI-REQ-13, CLI-15, CLI-16, CLI-20).
/// Loading is tolerant (missing/corrupt file, unknown keys, wrong types, unknown enum values, out-of-range numbers never throw);
/// saving validates first and replaces the file atomically (temp file + flush + replace, previous version kept as .bak).
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly string[] LegacyTagIds = ["cbl", "cr", "comet"];

    private readonly ILogger<JsonSettingsStore> _logger;
    private readonly IMetadataTemplateFormatter? _formatter;
    private readonly IFileAccessPolicy? _policy;
    private readonly IServiceProvider? _services;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile AppSettings _current = new();
    private volatile IReadOnlyList<string> _warnings = [];

    /// <summary>Creates the store; <see cref="Current"/> = defaults until <see cref="LoadAsync"/> ran. Must not throw.</summary>
    public JsonSettingsStore(
        IAppPaths paths,
        ISecretProtector secrets,
        ILogger<JsonSettingsStore> logger,
        IMetadataTemplateFormatter? formatter = null,
        IFileAccessPolicy? policy = null,
        IServiceProvider? services = null)
    {
        Paths = paths;
        Secrets = secrets;
        _logger = logger;
        _formatter = formatter;
        _policy = policy;
        _services = services; // the source registry is resolved lazily: sources depend on the settings store (no constructor cycle)
        SettingsRules.Normalize(_current);
    }

    /// <summary>Paths (settings file).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Secret protector.</summary>
    public ISecretProtector Secrets { get; }

    /// <inheritdoc />
    public AppSettings Current => _current;

    /// <inheritdoc />
    public IReadOnlyList<string> LoadWarnings => _warnings;

    /// <inheritdoc />
    public event EventHandler<AppSettings>? Changed;

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        AppSettings loaded;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var warnings = new List<string>();
            loaded = LoadCore(warnings);
            _current = loaded;
            _warnings = warnings;
            foreach (var warning in warnings)
            {
                _logger.LogWarning("Settings: {Warning}", warning);
            }
        }
        finally
        {
            _gate.Release();
        }

        RaiseChanged(loaded);
    }

    /// <inheritdoc />
    public SettingsValidationResult Validate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            ValidateCore(settings, errors);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors[""] = $"The settings could not be validated: {ex.Message}";
        }

        return new SettingsValidationResult(errors);
    }

    /// <inheritdoc />
    public async Task<SettingsValidationResult> SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var candidate = settings.Clone(); // the caller's object is never kept or mutated
        SettingsRules.NormalizeLibrary(candidate); // folder paths are tidied before they are validated (entries without a share vanish)
        var validation = Validate(candidate);
        if (!validation.IsValid)
        {
            return validation;
        }

        SettingsRules.Normalize(candidate);
        var file = Paths.SettingsFile;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var onDisk = candidate.Clone();
            onDisk.Sources.ComicVine.ApiKey = Secrets.Protect(candidate.Sources.ComicVine.ApiKey);
            var json = JsonSerializer.Serialize(onDisk, AppSettings.SerializerOptions);
            await WriteAtomicAsync(file, json, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // CLI-15: a failed save is reported, never "saved".
            _logger.LogError(ex, "Saving settings to {File} failed", file);
            return new SettingsValidationResult(new Dictionary<string, string> { [""] = $"The settings could not be saved to '{file}': {ex.Message}" });
        }
        finally
        {
            _gate.Release();
        }

        _current = candidate;
        RaiseChanged(candidate);
        return validation;
    }

    private static async Task WriteAtomicAsync(string file, string json, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{Path.GetFileName(file)}.tmp-{Guid.NewGuid():N}");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(new System.Text.UTF8Encoding(false).GetBytes(json), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(file))
            {
                File.Replace(temp, file, file + ".bak"); // CLI-16: keep the previous version
            }
            else
            {
                File.Move(temp, file);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    private void RaiseChanged(AppSettings snapshot)
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<AppSettings>>())
        {
            try
            {
                handler(this, snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A settings change handler failed");
            }
        }
    }

    private AppSettings LoadCore(List<string> warnings)
    {
        var file = Paths.SettingsFile;
        byte[] bytes;
        try
        {
            if (!File.Exists(file))
            {
                // New installation: write Comic Info XML (ComicInfo 2.1), read it with the ComicBookLover overlay; existing settings keep their formats (plan 09 section 9.3).
                var fresh = Defaults();
                fresh.Ui.ReadTags = ["cix", "cbl"];
                fresh.Ui.WriteTags = ["cix"];
                return fresh;
            }

            bytes = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"The settings file '{file}' could not be read ({ex.Message}); defaults are used.");
            return Defaults();
        }

        JsonObject? root = null;
        string? problem = null;
        try
        {
            var node = JsonNode.Parse(
                bytes,
                new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            root = node as JsonObject;
            problem = root is null ? "the content is not a JSON object" : null;
        }
        catch (JsonException ex)
        {
            problem = ex.Message;
        }

        if (root is null)
        {
            var kept = KeepCorruptFile(file);
            warnings.Add($"The settings file '{file}' is not valid ({problem}); defaults are used{(kept is null ? "" : $", the file was kept as '{kept}'")}.");
            return Defaults();
        }

        var settings = new AppSettings();
        PopulateGroup(settings, root, "", warnings);
        MigrateTags(settings, root);

        var key = settings.Sources.ComicVine.ApiKey;
        if (!string.IsNullOrEmpty(key))
        {
            string? plain = null;
            try
            {
                plain = Secrets.Unprotect(key);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Unprotecting the API key failed");
            }

            if (plain is null)
            {
                warnings.Add("The stored Comic Vine API key could not be decrypted and was dropped; please enter it again.");
            }

            settings.Sources.ComicVine.ApiKey = plain;
        }

        SettingsRules.Normalize(settings, warnings.Add);
        var invalidLibraryEntries = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var (path, message) in Validate(settings).Errors)
        {
            if (path.Length == 0)
            {
                continue;
            }

            if (path.StartsWith("Library.", StringComparison.Ordinal) && path.Contains('[', StringComparison.Ordinal))
            {
                // removed after the loop, by reference, so that the indexes of later errors stay valid
                var index = ParseIndex(path, path.IndexOf('[', StringComparison.Ordinal) + 1);
                var entry = path.StartsWith("Library.DownloadFolders[", StringComparison.Ordinal)
                    ? (index is { } d && d < settings.Library.DownloadFolders.Count ? settings.Library.DownloadFolders[d] : null)
                    : index is { } t && t < settings.Library.Targets.Count ? settings.Library.Targets[t] : (object?)null;
                if (entry is not null)
                {
                    invalidLibraryEntries.Add(entry);
                }

                warnings.Add($"Setting '{path}' is invalid ({message}); the entry was removed.");
            }
            else if (path.Contains('[', StringComparison.Ordinal))
            {
                RemoveIndexed(settings, path);
                warnings.Add($"Setting '{path}' is invalid ({message}); the entry was removed.");
            }
            else if (SettingsRules.ResetToDefault(settings, path))
            {
                warnings.Add($"Setting '{path}' is invalid ({message}); the default is used.");
            }
        }

        if (invalidLibraryEntries.Count > 0)
        {
            settings.Library.DownloadFolders.RemoveAll(invalidLibraryEntries.Contains);
            settings.Library.Targets.RemoveAll(invalidLibraryEntries.Contains);
        }

        return settings;
    }

    private static int? ParseIndex(string path, int start)
    {
        var end = path.IndexOf(']', start);
        return end > start && int.TryParse(path.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null;
    }

    private static AppSettings Defaults()
    {
        var settings = new AppSettings();
        SettingsRules.Normalize(settings);
        return settings;
    }

    private string? KeepCorruptFile(string file)
    {
        var target = $"{file}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
        try
        {
            File.Move(file, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not keep the corrupt settings file {File}", file);
            return null;
        }
    }

    private static void RemoveIndexed(AppSettings settings, string path)
    {
        // Only "FileRename.NamedTemplates[i].Field" is indexed.
        const string prefix = "FileRename.NamedTemplates[";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return;
        }

        var end = path.IndexOf(']', prefix.Length);
        if (end > 0 && int.TryParse(path.AsSpan(prefix.Length, end - prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index < settings.FileRename.NamedTemplates.Count)
        {
            settings.FileRename.NamedTemplates.RemoveAt(index);
        }
    }

    // ---- tolerant reader ------------------------------------------------------------------------------------------

    private static bool IsGroup(Type type) =>
        type.IsClass && !type.IsGenericType && type != typeof(string)
        && type.GetConstructor(Type.EmptyTypes) is not null
        && type.Namespace is "ComicBaeqqer.Tagging.Settings" or "ComicBaeqqer.Online.Settings";

    private void PopulateGroup(object target, JsonObject node, string path, List<string> warnings)
    {
        var properties = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite).ToList();
        var nullability = new NullabilityInfoContext();
        foreach (var (name, value) in node)
        {
            var fullName = path.Length == 0 ? name : $"{path}.{name}";
            var property = properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (property is null)
            {
                warnings.Add($"Unknown setting '{fullName}' ignored.");
                continue;
            }

            var displayName = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
            if (IsGroup(property.PropertyType))
            {
                if (value is JsonObject child && property.GetValue(target) is { } group)
                {
                    PopulateGroup(group, child, displayName, warnings);
                }
                else
                {
                    warnings.Add($"Setting '{displayName}' must be an object; the defaults are used.");
                }

                continue;
            }

            if (value is null)
            {
                if (nullability.Create(property).WriteState == NullabilityState.Nullable)
                {
                    property.SetValue(target, null);
                }
                else
                {
                    warnings.Add($"Setting '{displayName}' must not be null; the default is used.");
                }

                continue;
            }

            try
            {
                var converted = Convert(value, property, displayName);
                property.SetValue(target, converted);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or OverflowException)
            {
                warnings.Add($"Setting '{displayName}' has an invalid value ({ex.Message}); the default is used.");
            }
        }
    }

    private static object? Convert(JsonNode value, PropertyInfo property, string displayName)
    {
        var type = property.PropertyType;
        if (displayName is "Ui.ReadTags" or "Ui.WriteTags" && value is JsonValue legacy)
        {
            return MigrateLegacyTag(legacy);
        }

        var result = JsonSerializer.Deserialize(value, type, AppSettings.SerializerOptions);
        if (result is null)
        {
            throw new JsonException("value must not be null");
        }

        // Numeric enum values pass the string converter; only defined members are valid.
        var elementType = type.IsGenericType ? type.GetGenericArguments()[0] : type;
        if (elementType.IsEnum)
        {
            foreach (var item in result is System.Collections.IEnumerable list and not string ? list.Cast<object>() : [result])
            {
                if (!Enum.IsDefined(elementType, item))
                {
                    throw new JsonException($"'{item}' is not a valid {elementType.Name}");
                }
            }
        }

        return result;
    }

    private static List<string> MigrateLegacyTag(JsonValue value)
    {
        // Pre-1.6 format (spec 07 §7.5.3 migrate_settings): int 0/1/2 -> cbi/cr/comet, str -> [str], anything else -> ["cr"].
        if (value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
        {
            return [text.Trim()];
        }

        if (value.TryGetValue<int>(out var number) && number >= 0 && number < LegacyTagIds.Length)
        {
            return [LegacyTagIds[number]];
        }

        return ["cr"];
    }

    private static void MigrateTags(AppSettings settings, JsonObject root)
    {
        // Legacy id "cbi" (ComicBookInfo) is now "cbl" (plan 09 9.3); duplicates created by the mapping are dropped.
        settings.Ui.ReadTags = [.. settings.Ui.ReadTags.Select(ComicBookInfoFormat.NormalizeId).Distinct(StringComparer.Ordinal)];
        settings.Ui.WriteTags = [.. settings.Ui.WriteTags.Select(ComicBookInfoFormat.NormalizeId).Distinct(StringComparer.Ordinal)];

        // Ui.ReadTags/WriteTags that are present but empty after loading fall back to the default format.
        if (settings.Ui.ReadTags.Count == 0 && root.ContainsKey("ui"))
        {
            settings.Ui.ReadTags = ["cr"];
        }

        if (settings.Ui.WriteTags.Count == 0 && root.ContainsKey("ui"))
        {
            settings.Ui.WriteTags = ["cr"];
        }
    }

    // ---- validation -----------------------------------------------------------------------------------------------

    private void ValidateCore(AppSettings settings, Dictionary<string, string> errors)
    {
        foreach (var (path, (min, max)) in SettingsRules.Ranges)
        {
            if (SettingsRules.TryResolve(settings, path, out var owner, out var property) && property.GetValue(owner) is { } boxed)
            {
                var value = System.Convert.ToInt64(boxed, CultureInfo.InvariantCulture);
                if (value < min || value > max)
                {
                    errors[path] = $"Value {value} is out of range ({min}..{max}).";
                }
            }
        }

        var rename = settings.FileRename;
        ValidateTemplate("FileRename.Template", rename.Template, errors);
        for (var i = 0; i < rename.NamedTemplates.Count; i++)
        {
            var named = rename.NamedTemplates[i];
            if (string.IsNullOrWhiteSpace(named.Name))
            {
                errors[$"FileRename.NamedTemplates[{i}].Name"] = "The template name must not be empty.";
            }
            else if (rename.NamedTemplates.Take(i).Any(o => string.Equals(o.Name?.Trim(), named.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                errors[$"FileRename.NamedTemplates[{i}].Name"] = $"The template name '{named.Name}' is used twice.";
            }

            ValidateTemplate($"FileRename.NamedTemplates[{i}].Template", named.Template, errors);
        }

        ValidateRenameDirectory(rename.Dir, errors);
        ValidateLibrary(settings.Library, errors);
        if (!string.IsNullOrWhiteSpace(settings.FolderSort?.FolderTemplate))
        {
            ValidateTemplate("FolderSort.FolderTemplate", settings.FolderSort.FolderTemplate, errors); // plan 14 14.4: empty = the series folder template
        }

        var source = settings.Sources.Source?.Trim();
        if (string.IsNullOrEmpty(source))
        {
            errors["Sources.Source"] = "A metadata source must be selected.";
        }
        else if (_services?.GetService(typeof(IMetadataSourceRegistry)) is IMetadataSourceRegistry sources && sources.Find(source) is null)
        {
            errors["Sources.Source"] = $"The metadata source '{source}' is not registered.";
        }

        if (!string.IsNullOrWhiteSpace(settings.General.UpdateRepository) && !SettingsRules.IsValidRepository(settings.General.UpdateRepository.Trim()))
        {
            // blank = the default repository (normalised on save and load)
            errors["General.UpdateRepository"] = "The update repository must have the form 'owner/name'.";
        }

        ValidateUrl("QuickTag.Url", settings.QuickTag.Url, allowEmpty: true, errors);
        ValidateUrl("Sources.ComicVine.ApiUrl", settings.Sources.ComicVine.ApiUrl, allowEmpty: true, errors);
    }

    private void ValidateTemplate(string key, string? template, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            errors[key] = "The template must not be empty.";
            return;
        }

        if (_formatter?.Validate(template) is { Count: > 0 } problems)
        {
            errors[key] = string.Join("; ", problems);
        }
    }

    /// <summary>Plan 09 9.1: folders must lie in configured shares, target folders in writable ones; one target per category.</summary>
    private void ValidateLibrary(LibrarySettings? library, Dictionary<string, string> errors)
    {
        if (library is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(library.SeriesFolderTemplate))
        {
            ValidateTemplate("Library.SeriesFolderTemplate", library.SeriesFolderTemplate, errors);
        }

        var downloads = library.DownloadFolders ?? [];
        for (var i = 0; i < downloads.Count; i++)
        {
            var folder = downloads[i];
            var key = $"Library.DownloadFolders[{i}]";
            if (folder is null)
            {
                continue;
            }

            if (ValidateLibraryFolder(folder.Root, folder.Path, requireWritable: false) is { } problem)
            {
                errors[key] = problem;
                continue;
            }

            if (downloads.Take(i).Any(o => o is not null && FileLocation.Comparer.Equals(o.ToLocation(), folder.ToLocation())))
            {
                errors[key] = "The folder is used twice.";
            }
        }

        var targets = library.Targets ?? [];
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var key = $"Library.Targets[{i}]";
            if (target is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(target.Category))
            {
                errors[key] = "The category must not be empty.";
                continue;
            }

            if (ValidateLibraryFolder(target.Root, target.Path, requireWritable: true) is { } problem)
            {
                errors[key] = problem;
                continue;
            }

            var category = LibraryCategories.Normalize(target.Category);
            if (targets.Take(i).Any(o => o is not null && LibraryCategories.Normalize(o.Category) == category))
            {
                errors[key] = $"The category '{category}' has more than one target folder.";
                continue;
            }

            if (downloads.Any(d => d is not null && FileLocation.Comparer.Equals(d.ToLocation(), target.ToLocation())))
            {
                errors[key] = "A folder must not be both a download folder and a target folder.";
            }
        }
    }

    private string? ValidateLibraryFolder(string? root, string? path, bool requireWritable)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return "A folder must be selected.";
        }

        if ((path ?? "").Split('/', '\\').Contains(".."))
        {
            return "The folder path must not contain '..'.";
        }

        if (_policy is null)
        {
            return null;
        }

        var share = _policy.Roots.FirstOrDefault(r => string.Equals(r.Name, root.Trim(), StringComparison.OrdinalIgnoreCase));
        if (share is null)
        {
            return $"The share '{root.Trim()}' is not configured.";
        }

        return requireWritable && share.ReadOnly ? $"The share '{share.Name}' is read-only." : null;
    }

    private void ValidateRenameDirectory(string? directory, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return; // "" = archive folder (R-3)
        }

        var segments = directory.Split('/', '\\');
        if (segments.Contains(".."))
        {
            errors["FileRename.Dir"] = "The target folder must not contain '..'.";
            return;
        }

        if (Path.IsPathRooted(directory) && _policy is not null)
        {
            var check = _policy.CheckWritableDirectory(directory); // plan 12: the root of a share is allowed
            if (!check.Allowed)
            {
                errors["FileRename.Dir"] = $"The target folder is not allowed: {check.DenialReason}.";
            }
        }
    }

    private static void ValidateUrl(string key, string? value, bool allowEmpty, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (!allowEmpty)
            {
                errors[key] = "The URL must not be empty.";
            }

            return;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            errors[key] = "The value must be an absolute http(s) URL.";
        }
    }
}
