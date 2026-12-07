using System.Reflection;
using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Tagging.Settings;

/// <summary>
/// Pure rules of the settings model (spec 07 §7.5/§7.6, KI-REQ-13): value ranges, normalisation (publisher filter,
/// protofolius, only_move, list clean-up) and property-path access used to reset invalid values to their defaults.
/// Internal helper of <see cref="JsonSettingsStore"/> (module tagging-services).
/// </summary>
internal static class SettingsRules
{
    /// <summary>Allowed ranges (inclusive) per property path.</summary>
    public static readonly IReadOnlyDictionary<string, (long Min, long Max)> Ranges = new Dictionary<string, (long, long)>(StringComparer.Ordinal)
    {
        ["IssueIdentifier.SeriesMatchIdentifyThreshold"] = (0, 100),
        ["IssueIdentifier.SeriesMatchSearchThreshold"] = (0, 100),
        ["IssueIdentifier.BorderCropPercent"] = (0, 100),
        ["IssueIdentifier.YearTolerance"] = (0, 100),
        ["FileRename.IssueNumberPadding"] = (0, 10),
        ["QuickTag.Max"] = (0, 64),
        ["QuickTag.TimeoutSeconds"] = (1, 3600),
        ["Explorer.RecursiveMaxDepth"] = (1, 100),
        ["Explorer.RecursiveMaxResults"] = (1, 10_000_000),
        ["Explorer.IndexParallelism"] = (1, 64),
        ["Explorer.ThumbnailCacheMaxMb"] = (0, 1_000_000),
        ["General.BackupsToKeep"] = (1, 50),
        ["General.ReleasesToKeep"] = (1, 20),
        ["ImageCleanup.MinimumPages"] = (1, 999),
        ["ImageCleanup.MinArchives"] = (2, 999),
        ["BulkEdit.UndoRetentionDays"] = (0, 36_500),
        ["BulkEdit.UndoMaxSizeMb"] = (0, 1_000_000),
        ["Sources.ComicVine.MaxRateLimitWaitSeconds"] = (0, 86_400),
        ["Sources.Cache.SearchResultsTtlHours"] = (0, 1_000_000),
        ["Sources.Cache.SeriesTtlHours"] = (0, 1_000_000),
        ["Sources.Cache.IssueListTtlHours"] = (0, 1_000_000),
        ["Sources.Cache.RecentIssueTtlDays"] = (0, 36_500),
        ["Sources.Cache.IssueTtlDays"] = (0, 36_500),
        ["Sources.Cache.NegativeTtlHours"] = (0, 1_000_000),
        ["Sources.Images.MaxSizeMb"] = (0, 1_000_000),
        ["Sources.Images.MaxAgeDays"] = (0, 36_500),
        ["Sources.Images.MaxImageSizeMb"] = (1, 10_000),
        ["Sources.Images.TimeoutSeconds"] = (1, 3600),
    };

    private static readonly System.Text.RegularExpressions.Regex RepositoryPattern =
        new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    /// <summary>True for a GitHub repository in the form <c>owner/name</c> (letters, digits, '-', '_' and '.', as GitHub allows).</summary>
    public static bool IsValidRepository(string? value) =>
        value is not null && RepositoryPattern.IsMatch(value) && value[(value.IndexOf('/', StringComparison.Ordinal) + 1)..] is not ("." or "..");

    /// <summary>
    /// Publisher filter normalisation (spec 07 §7.5.3 parse_filter, CLI-22, vector gui-dialogs-publisher-filter.json): entries are
    /// trimmed, empty ones dropped, entries ending in "-" are removal markers (only the ONE trailing dash is removed, so "-X-" removes "-X"),
    /// other entries are added once (case-sensitive, order kept); removals are applied last.
    /// </summary>
    public static List<string> ParseFilter(IEnumerable<string?> entries)
    {
        var result = new List<string>();
        var removals = new List<string>();
        foreach (var raw in entries)
        {
            var entry = raw?.Trim();
            if (string.IsNullOrEmpty(entry))
            {
                continue;
            }

            if (entry.EndsWith('-'))
            {
                removals.Add(entry[..^1].Trim());
            }
            else if (!result.Contains(entry, StringComparer.Ordinal))
            {
                result.Add(entry);
            }
        }

        result.RemoveAll(e => removals.Contains(e, StringComparer.Ordinal));
        return result;
    }

    /// <summary>Normalises a settings object in place (idempotent). Out-of-range numbers are clamped; <paramref name="warn"/> receives a message per change that matters.</summary>
    public static void Normalize(AppSettings settings, Action<string>? warn = null)
    {
        foreach (var (path, (min, max)) in Ranges)
        {
            if (!TryResolve(settings, path, out var owner, out var property) || property.GetValue(owner) is not { } boxed)
            {
                continue;
            }

            var value = Convert.ToInt64(boxed, System.Globalization.CultureInfo.InvariantCulture);
            var clamped = Math.Clamp(value, min, max);
            if (clamped != value)
            {
                warn?.Invoke($"Setting '{path}' = {value} is out of range {min}..{max}; using {clamped}.");
                property.SetValue(owner, Convert.ChangeType(clamped, property.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        // tolerant loading: groups missing from an old settings.json keep their defaults, an explicit null gets them too
        settings.General ??= new GeneralSettings();
        settings.General.UpdateRepository = string.IsNullOrWhiteSpace(settings.General.UpdateRepository)
            ? GeneralSettings.DefaultUpdateRepository
            : settings.General.UpdateRepository.Trim();
        settings.ImageCleanup ??= new ImageCleanupSettings();
        settings.CoverCompare ??= new CoverCompareSettings();
        settings.Keyboard ??= new KeyboardSettings();
        settings.Keyboard.Bindings = new Dictionary<string, string>(
            (settings.Keyboard.Bindings ?? []).Where(b => !string.IsNullOrWhiteSpace(b.Key) && b.Value is not null), StringComparer.OrdinalIgnoreCase);
        settings.CoverCompare.Choices = [.. (settings.CoverCompare.Choices ?? []).Where(c => c is not null && !string.IsNullOrEmpty(c.Key) && c.Index >= 0).TakeLast(CoverCompareSettings.MaxChoices)];

        var filename = settings.FilenameParsing;
        if (filename.ProtofoliusIssueNumberScheme)
        {
            filename.AllowIssueStartWithLetter = true; // GD-41
        }

        var rename = settings.FileRename;
        if (rename.OnlyMove)
        {
            rename.Move = true; // GD-41
        }

        rename.Template ??= "";
        rename.Dir = (rename.Dir ?? "").Trim();
        rename.Culture ??= "";
        rename.NamedTemplates = [.. rename.NamedTemplates.Where(t => t is not null)];
        foreach (var named in rename.NamedTemplates)
        {
            named.Name = (named.Name ?? "").Trim();
            named.Template ??= "";
        }

        var autoTag = settings.AutoTag;
        autoTag.PublisherFilter = ParseFilter(autoTag.PublisherFilter ?? []);

        var archives = settings.Archives;
        archives.ImageExtensions = NormalizeExtensions(archives.ImageExtensions);
        archives.ComicExtensions = NormalizeExtensions(archives.ComicExtensions);
        if (archives.ImageExtensions.Count == 0)
        {
            archives.ImageExtensions = [.. new ArchiveSettings().ImageExtensions]; // an empty list would make every archive page-less
        }

        if (archives.ComicExtensions.Count == 0)
        {
            archives.ComicExtensions = [.. new ArchiveSettings().ComicExtensions];
        }

        archives.PreferredHash = (archives.PreferredHash ?? "").Trim().ToLowerInvariant();

        settings.Ui.ReadTags = CleanIds(settings.Ui.ReadTags);
        settings.Ui.WriteTags = CleanIds(settings.Ui.WriteTags);
        settings.Ui.LastOpenedFolder ??= "";
        settings.Ui.DontNotifyAboutThisVersion ??= "";

        NormalizeLibrary(settings);
        NormalizeFolderSort(settings);

        settings.Sources.Source = (settings.Sources.Source ?? "").Trim();
        var key = settings.Sources.ComicVine.ApiKey?.Trim();
        settings.Sources.ComicVine.ApiKey = string.IsNullOrEmpty(key) ? null : key;
        settings.QuickTag.Url = (settings.QuickTag.Url ?? "").Trim();
        settings.QuickTag.Hash = [.. (settings.QuickTag.Hash ?? []).Distinct()];
        settings.Sources.Images.AllowedHosts = CleanIds(settings.Sources.Images.AllowedHosts);
    }

    /// <summary>
    /// Library folder clean-up (plan 09 9.1): null lists/entries dropped, share names trimmed, relative paths with '/' and without
    /// leading/trailing separators, entries without a share dropped, duplicate download folders removed, category ids lower-case.
    /// Duplicate target categories are kept (reported by validation).
    /// </summary>
    public static void NormalizeLibrary(AppSettings settings)
    {
        settings.Library ??= new LibrarySettings();
        var library = settings.Library;
        var downloads = new List<LibraryFolderSetting>();
        foreach (var folder in library.DownloadFolders ?? [])
        {
            if (folder is null)
            {
                continue;
            }

            folder.Root = (folder.Root ?? "").Trim();
            folder.Path = CleanRelativePath(folder.Path);
            folder.Category = DownloadCategories.Normalize(folder.Category); // plan 11: missing/unknown = general (also migrates old files)
            folder.RememberedGeneralChoice = ComicBaeqqer.Tagging.Library.GeneralLibraryChoices.Normalize(folder.RememberedGeneralChoice);
            if (folder.Root.Length > 0 && !downloads.Any(d => FileLocation.Comparer.Equals(d.ToLocation(), folder.ToLocation())))
            {
                downloads.Add(folder);
            }
        }

        library.DownloadFolders = downloads;
        var targets = new List<LibraryTargetSetting>();
        foreach (var target in library.Targets ?? [])
        {
            if (target is null)
            {
                continue;
            }

            target.Root = (target.Root ?? "").Trim();
            target.Path = CleanRelativePath(target.Path);
            target.Category = LibraryCategories.Normalize(target.Category);
            if (target.Root.Length > 0 && target.Category.Length > 0)
            {
                targets.Add(target);
            }
        }

        library.Targets = targets;
        library.SuffixTpb = ComicBaeqqer.Tagging.Library.FormatSuffix.CleanText(library.SuffixTpb, ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultTpb);
        library.SuffixOneShot = ComicBaeqqer.Tagging.Library.FormatSuffix.CleanText(library.SuffixOneShot, ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultOneShot);
        library.SuffixAnnual = ComicBaeqqer.Tagging.Library.FormatSuffix.CleanText(library.SuffixAnnual, ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultAnnual);
        library.SuffixDigital = ComicBaeqqer.Tagging.Library.FormatSuffix.CleanText(library.SuffixDigital, ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultDigital);
        library.HintDismissed = (library.HintDismissed ?? "").Trim();
        library.FilingTemplate = (library.FilingTemplate ?? "").Trim();
        library.DefaultModeForFiles = FilingModeIds.Normalize(library.DefaultModeForFiles, FilingModeIds.Files);
        library.DefaultModeForFolder = FilingModeIds.Normalize(library.DefaultModeForFolder, FilingModeIds.Folder);
        library.FolderTransfer = FolderTransferIds.Normalize(library.FolderTransfer);
        library.SeriesFolderTemplate = string.IsNullOrWhiteSpace(library.SeriesFolderTemplate) ? "{series}" : library.SeriesFolderTemplate.Trim();
        library.ExcludePatterns = [.. (library.ExcludePatterns ?? []).Select(p => (p ?? "").Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        library.RequiredFields = library.RequiredFields is null ? [FilingFields.Series, FilingFields.Issue] : FilingFields.Clean(library.RequiredFields);
    }

    /// <summary>Sorting into folders (plan 14 14.4): template trimmed, required fields cleaned (null = the default, the series).</summary>
    public static void NormalizeFolderSort(AppSettings settings)
    {
        settings.FolderSort ??= new FolderSortSettings();
        var sort = settings.FolderSort;
        sort.FolderTemplate = (sort.FolderTemplate ?? "").Trim();
        sort.RequiredFields = sort.RequiredFields is null ? [FilingFields.Series] : FilingFields.Clean(sort.RequiredFields);
    }

    private static string CleanRelativePath(string? path) =>
        string.Join('/', (path ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Resolves a property path ("Group.Sub.Property") to its owner object and property.</summary>
    public static bool TryResolve(object root, string path, out object owner, out PropertyInfo property)
    {
        owner = root;
        property = null!;
        var parts = path.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            var found = owner.GetType().GetProperty(parts[i], BindingFlags.Public | BindingFlags.Instance);
            if (found is null || !found.CanRead)
            {
                return false;
            }

            if (i == parts.Length - 1)
            {
                property = found;
                return found.CanWrite;
            }

            if (found.GetValue(owner) is not { } next)
            {
                return false;
            }

            owner = next;
        }

        return false;
    }

    /// <summary>Copies the default value of <paramref name="path"/> from a fresh <see cref="AppSettings"/> into <paramref name="settings"/>.</summary>
    public static bool ResetToDefault(AppSettings settings, string path)
    {
        if (!TryResolve(settings, path, out var owner, out var property) || !TryResolve(new AppSettings(), path, out var defaultOwner, out var defaultProperty))
        {
            return false;
        }

        property.SetValue(owner, defaultProperty.GetValue(defaultOwner));
        return true;
    }

    private static List<string> NormalizeExtensions(IEnumerable<string>? values)
    {
        var result = new List<string>();
        foreach (var raw in values ?? [])
        {
            var value = raw?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(value) || value == ".")
            {
                continue;
            }

            if (!value.StartsWith('.'))
            {
                value = "." + value;
            }

            if (!result.Contains(value, StringComparer.Ordinal))
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static List<string> CleanIds(IEnumerable<string>? values)
    {
        var result = new List<string>();
        foreach (var raw in values ?? [])
        {
            var value = raw?.Trim();
            if (!string.IsNullOrEmpty(value) && !result.Contains(value, StringComparer.Ordinal))
            {
                result.Add(value);
            }
        }

        return result;
    }
}
