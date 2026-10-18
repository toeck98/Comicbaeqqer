using System.Globalization;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

// Plan 11 11.3 (package K3): series folders, similar folder suggestions and whole folders taken along.
public sealed partial class LibraryFilingService
{
    /// <summary>Marker of the change log message of a copy that was made into the library (the undo takes the copy out into the trash).</summary>
    public const string CopyMarker = "[library-copy] ";

    private const int MaxFolderDepth = 64;
    private const int MaxFolderEntries = 250_000;

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".avif", ".jxl"];
    private static readonly string[] TextExtensions = [".txt", ".nfo", ".json", ".xml", ".md", ".url", ".cbl", ".csv", ".log", ".html", ".htm", ".yml", ".yaml", ".ini"];
    private static readonly string[] DeviceNames = ["CON", "PRN", "AUX", "NUL", "CLOCK$", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
    private static readonly string[] Articles = ["the", "a", "an", "der", "die", "das", "ein", "eine", "le", "la", "les", "el", "los", "las", "il", "lo", "l"];
    private static readonly Regex YearGroup = new(@"[\(\[\{]\s*(?:19|20)\d{2}(?:\s*[-–]\s*(?:(?:19|20)\d{2})?)?\s*[\)\]\}]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BareYear = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ------------------------------------------------------------------------------------------ shared preview state

    private sealed class PreviewState
    {
        private readonly Dictionary<string, string[]> _directories = new(PathComparer);
        private readonly Dictionary<string, SimilarAcc> _similar = new(PathComparer);

        public string[] DirectoriesIn(string folder)
        {
            if (_directories.TryGetValue(folder, out var cached))
            {
                return cached;
            }

            string[] names;
            try
            {
                names = Directory.Exists(folder) ? [.. Directory.EnumerateDirectories(folder).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal)] : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                names = [];
            }

            _directories[folder] = names;
            return names;
        }

        public void AddSimilar(string proposed, IReadOnlyList<string> existing, int files)
        {
            if (_similar.TryGetValue(proposed, out var acc))
            {
                acc.Files += files;
            }
            else
            {
                _similar[proposed] = new SimilarAcc(existing, files);
            }
        }

        public IReadOnlyList<SimilarFolderSuggestion> Suggestions(LibraryFilingOptions options) =>
        [
            .. _similar.Select(kv => new SimilarFolderSuggestion(
                kv.Key,
                kv.Value.Existing,
                options.SimilarChoices is not null && options.SimilarChoices.TryGetValue(kv.Key, out var chosen) && kv.Value.Existing.Contains(chosen, PathComparer) ? chosen : null,
                kv.Value.Files)),
        ];

        private sealed class SimilarAcc(IReadOnlyList<string> existing, int files)
        {
            public IReadOnlyList<string> Existing { get; } = existing;

            public int Files { get; set; } = files;
        }
    }

    // ------------------------------------------------------------------------------------- series folder (mode files)

    /// <summary>The relative series folder path ('/' separated, "" = none) from the series folder template.</summary>
    private string SeriesFolderPath(GenericMetadata metadata, string template, TaggingContext context)
    {
        var options = context.Settings.FileRename.ToRenamerOptions(string.IsNullOrWhiteSpace(template) ? "{series}" : template.Trim()) with { Move = true, MoveOnly = false };
        var name = renamer.DetermineName(metadata, "", "", options);
        return string.Join('/', name.RelativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// Maps the folder components of <paramref name="relative"/> onto existing folders of the target (case-insensitive merge) and looks for
    /// similar folders next to the series folder (the last of the first <paramref name="seriesParts"/> components). A similar folder is only
    /// suggested; it is used when the user's choice for the proposed folder says so.
    /// </summary>
    private (string Relative, IReadOnlyList<string>? Similar) MergeIntoExistingFolders(string rootFull, string relative, int seriesParts, LibraryFilingOptions options, PreviewState state, int countFiles)
    {
        var parts = relative.Split('/').ToList();
        var folders = parts.Count - 1;
        var current = rootFull;
        IReadOnlyList<string>? similar = null;
        var exists = true;
        for (var i = 0; i < folders; i++)
        {
            var component = parts[i];
            if (exists)
            {
                var match = FindFolder(state, current, component);
                if (match is not null)
                {
                    parts[i] = match;
                    current = Path.Combine(current, match);
                    continue;
                }

                exists = false;
            }

            if (i == seriesParts - 1)
            {
                var proposed = Path.Combine(current, component);
                var candidates = FindSimilar(state, current, component);
                if (candidates.Count > 0)
                {
                    var existing = candidates.Select(c => Path.Combine(current, c)).ToList();
                    state.AddSimilar(proposed, existing, countFiles);
                    if (options.SimilarChoices is not null && options.SimilarChoices.TryGetValue(proposed, out var chosen) && existing.Contains(chosen, PathComparer))
                    {
                        parts[i] = Path.GetFileName(chosen);
                        current = chosen;
                        exists = true;
                        continue;
                    }

                    similar = existing;
                }
            }

            current = Path.Combine(current, component);
        }

        return (string.Join('/', parts), similar);
    }

    private static string? FindFolder(PreviewState state, string parent, string name)
    {
        var names = state.DirectoriesIn(parent);
        var exact = names.FirstOrDefault(n => string.Equals(n, name, StringComparison.Ordinal));
        return exact ?? names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> FindSimilar(PreviewState state, string parent, string name)
    {
        var key = SimilarKey(name);
        if (key.Length == 0)
        {
            return [];
        }

        return [.. state.DirectoriesIn(parent).Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase) && SimilarKey(n) == key)];
    }

    /// <summary>
    /// Comparison key of folder names for the similar-folder suggestion: year groups and bare years removed, special characters and case
    /// ignored (<see cref="UnicodeText.NormalizeForSearch"/>), articles removed ("The Walking Dead (2010)" ~ "Walking Dead").
    /// </summary>
    internal static string SimilarKey(string name)
    {
        var text = YearGroup.Replace(name ?? "", " ");
        text = BareYear.Replace(text, " ");
        var words = UnicodeText.NormalizeForSearch(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Articles.Contains(w, StringComparer.Ordinal));
        return string.Join(' ', words);
    }

    // ----------------------------------------------------------------------------------------------- folder planning

    private sealed record Split(IReadOnlyList<string> SinglePaths, IReadOnlyList<string> Folders, ISet<string> Selection);

    // Which source folders are taken along whole, and which of the given paths are filed on their own.
    private static Split SplitWholeFolders(IReadOnlyList<string> paths, LibraryFilingOptions options)
    {
        var onlySelected = new HashSet<string>((options.OnlySelectedFolders ?? []).Select(NormalizeDirectory), PathComparer);
        var candidates = new List<string>();
        if (options.SourceFolders is { Count: > 0 } given)
        {
            candidates.AddRange(given.Select(NormalizeDirectory));
        }

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                candidates.Add(NormalizeDirectory(path));
            }
            else if (options.SourceFolders is not { Count: > 0 })
            {
                candidates.Add(NormalizeDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ""));
            }
        }

        var ordered = candidates.Where(c => c.Length > 0 && !onlySelected.Contains(c)).Distinct(PathComparer).OrderBy(c => c.Length).ToList();
        var folders = new List<string>();
        foreach (var candidate in ordered)
        {
            if (!folders.Any(f => IsSameOrBelow(f, candidate)))
            {
                folders.Add(candidate); // a folder inside another one is part of it
            }
        }

        var singles = paths.Where(p => !Directory.Exists(p) && !folders.Any(f => IsSameOrBelow(f, Path.GetFullPath(p)))).ToList();
        var selection = new HashSet<string>(paths.Where(p => !Directory.Exists(p)).Select(Path.GetFullPath), PathComparer);
        return new Split(singles, folders, selection);
    }

    private static string NormalizeDirectory(string path) =>
        string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsSameOrBelow(string folder, string path)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var f = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(f, path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), comparison)
            || path.StartsWith(f + Path.DirectorySeparatorChar, comparison)
            || path.StartsWith(f + Path.AltDirectorySeparatorChar, comparison);
    }

    private static FolderEntryKind KindOf(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (ComicExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return FolderEntryKind.Comic;
        }

        if (ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return FolderEntryKind.Image;
        }

        return TextExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) ? FolderEntryKind.Text : FolderEntryKind.Other;
    }

    /// <summary>True when <paramref name="name"/> (or the relative path when the pattern contains a '/') matches one of the patterns (<c>*</c>, <c>?</c>, case-insensitive).</summary>
    internal static bool MatchesAny(IReadOnlyList<string> patterns, string name, string relative)
    {
        foreach (var raw in patterns)
        {
            var pattern = (raw ?? "").Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            var subject = pattern.Contains('/') ? relative : name;
            var regex = "^" + Regex.Escape(pattern.Replace('\\', '/')).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$";
            if (Regex.IsMatch(subject, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDeviceName(string component)
    {
        var stem = component.Split('.')[0].TrimEnd(' ');
        return DeviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Walk
    {
        public List<FolderEntry> Entries { get; } = [];

        public List<string> SubFolders { get; } = [];

        public List<FolderSkipped> Skipped { get; } = [];

        public bool TooMany { get; set; }
    }

    private void WalkFolder(string folder, string relativePrefix, int depth, IReadOnlyList<string> excludes, Walk walk, string? rootFull, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> entries;
        try
        {
            entries = _io.ListEntries(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            walk.Skipped.Add(new FolderSkipped(relativePrefix, FolderSkipCodes.Unreadable, $"The folder cannot be read: {ex.Message}"));
            return;
        }

        foreach (var raw in entries.Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (walk.Entries.Count + walk.SubFolders.Count > MaxFolderEntries)
            {
                walk.TooMany = true;
                return;
            }

            var full = Path.GetFullPath(raw);
            var name = Path.GetFileName(full);
            var relative = relativePrefix.Length == 0 ? name : relativePrefix + "/" + name;
            if (rootFull is not null && !IsSameOrBelow(rootFull, full))
            {
                walk.Skipped.Add(new FolderSkipped(relative, FolderSkipCodes.Link, "The entry lies outside the folder and is not followed."));
                continue;
            }

            var isDirectory = Directory.Exists(full);
            if (_io.IsLink(full))
            {
                walk.Skipped.Add(new FolderSkipped(relative, FolderSkipCodes.Link, "A link is never followed (it may lead out of the shares)."));
                if (!isDirectory)
                {
                    walk.Entries.Add(new FolderEntry { Source = full, Relative = relative, Kind = KindOf(name), SkipCode = FolderSkipCodes.Link, Error = "A link is never followed." });
                }

                continue;
            }

            if (isDirectory)
            {
                if (MatchesAny(excludes, name, relative))
                {
                    walk.Skipped.Add(new FolderSkipped(relative, FolderSkipCodes.Excluded, "The folder matches an exclude pattern."));
                    continue;
                }

                if (depth >= MaxFolderDepth)
                {
                    walk.Skipped.Add(new FolderSkipped(relative, FolderSkipCodes.BadTarget, "The folder is nested too deeply."));
                    continue;
                }

                var before = walk.Skipped.Count;
                walk.SubFolders.Add(relative);
                WalkFolder(full, relative, depth + 1, excludes, walk, rootFull, cancellationToken);
                if (walk.Skipped.Skip(before).Any(s => s.Relative == relative && s.Code == FolderSkipCodes.Unreadable))
                {
                    walk.SubFolders.Remove(relative);
                }

                continue;
            }

            long size;
            try
            {
                size = new FileInfo(full).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                walk.Entries.Add(new FolderEntry { Source = full, Relative = relative, Kind = KindOf(name), SkipCode = FolderSkipCodes.Unreadable, Error = $"The file cannot be read: {ex.Message}" });
                continue;
            }

            var kind = KindOf(name);
            walk.Entries.Add(MatchesAny(excludes, name, relative)
                ? new FolderEntry { Source = full, Relative = relative, Kind = kind, Size = size, SkipCode = FolderSkipCodes.Excluded, Error = "The file matches an exclude pattern." }
                : new FolderEntry { Source = full, Relative = relative, Kind = kind, Size = size, Selected = true });
        }
    }

    private async Task<FolderPlan> PlanFolderAsync(
        string folder,
        ISet<string> userSelection,
        FilingRequest request,
        LibraryFolderMap map,
        string template,
        IReadOnlyList<string> required,
        PreviewState state,
        CancellationToken cancellationToken)
    {
        var options = request.Options;
        var transfer = options.FolderTransfer;
        FolderPlan Fail(string error, IReadOnlyList<FilingWarning>? warnings = null) =>
            new() { Source = folder, Selected = false, Transfer = transfer, Error = error, Warnings = warnings ?? [] };

        if (!Directory.Exists(folder))
        {
            return Fail("The folder does not exist (moved or deleted outside the application)");
        }

        var location = policy.ToLocation(folder);
        var sourceCheck = policy.Check(folder, FileAccessKind.List);
        if (location is null || !sourceCheck.Allowed)
        {
            return Fail($"The folder is not inside the configured shares: {sourceCheck.DenialReason ?? "outside"}");
        }

        if (map.Classify(location).Kind != LibraryFolderKind.None || location.RelativePath.Length == 0)
        {
            return Fail("A download folder, a target folder or a share root cannot be taken along as a whole; choose a folder inside it");
        }

        if (map.IsInTargetArea(location))
        {
            return Fail("The folder already lies in the library");
        }

        if (_io.IsLink(folder))
        {
            return Fail("The folder is a link and is not followed");
        }

        var excludes = options.ExcludePatterns ?? [];
        var walk = new Walk();
        WalkFolder(folder, "", 0, excludes, walk, folder, cancellationToken);
        if (walk.TooMany)
        {
            return Fail($"The folder holds more than {MaxFolderEntries} entries");
        }

        if (walk.Skipped.Any(s => s.Relative.Length == 0 && s.Code == FolderSkipCodes.Unreadable))
        {
            return Fail(walk.Skipped.First(s => s.Relative.Length == 0).Message);
        }

        // ---- comics: readiness and the library
        var entries = new List<FolderEntry>(walk.Entries.Count);
        var metadataOfComics = new List<GenericMetadata>();
        var mangaVotes = 0;
        var comicVotes = 0;
        string? representativeSeries = null;
        GenericMetadata? representative = null;
        foreach (var entry in walk.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Kind != FolderEntryKind.Comic || entry.SkipCode is not null)
            {
                entries.Add(entry);
                continue;
            }

            try
            {
                var read = await tagging.ReadLocalMetadataAsync(entry.Source, request.Context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
                if (OfflineBatchRunner.ReadProblem(entry.Source, read) is not null)
                {
                    entries.Add(entry with { Ready = false, Selected = false });
                    continue;
                }

                var metadata = read.Metadata;
                var missing = MissingFields(metadata, required);
                var ready = missing.Count == 0;
                metadataOfComics.Add(metadata);
                if (LibraryCategories.FromMangaField(metadata.Manga) == LibraryCategories.Manga)
                {
                    mangaVotes++;
                }
                else
                {
                    comicVotes++;
                }

                if (representative is null || (ready && representativeSeries is null))
                {
                    representative = metadata;
                    representativeSeries = ready ? metadata.Series : null;
                }

                entries.Add(entry with { Ready = ready, MissingFields = missing, Selected = ready });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                entries.Add(entry with { Ready = false, Selected = false });
            }
        }

        var warnings = new List<FilingWarning>();
        var downloadFolder = LibraryFilingScope.FolderOf(folder, map, policy);
        var folderCategory = downloadFolder is not null && DownloadCategories.Normalize(downloadFolder.Category) != DownloadCategories.General ? DownloadCategories.Normalize(downloadFolder.Category) : null;
        var userChoice = request.CategoryOverrides is not null && request.CategoryOverrides.TryGetValue(folder, out var over) && over.Length > 0 ? over : null;
        var mangaField = mangaVotes > comicVotes ? "Yes" : "No";
        var resolution = ResolveLibrary(userChoice, folderCategory, request.GeneralChoice, metadataOfComics.Count == 0 ? null : mangaField);
        if (resolution.Source == LibrarySource.Folder && metadataOfComics.Count > 0 && FolderContradiction(folderCategory!, mangaField) is { } contradiction)
        {
            warnings.Add(new FilingWarning(FilingWarnings.FieldContradictsFolder, contradiction));
        }

        var extraFiles = entries.Count(e => !userSelection.Contains(e.Source));
        var extraBytes = entries.Where(e => !userSelection.Contains(e.Source)).Sum(e => e.Size);
        var series = representative?.Series?.Trim() ?? "";
        FolderPlan Base() => new()
        {
            Source = folder,
            Category = resolution.Category ?? "",
            Undecided = resolution.Undecided,
            CategorySource = resolution.Source,
            Series = series,
            Transfer = transfer,
            Entries = entries,
            SubFolders = walk.SubFolders,
            SkippedFolders = walk.Skipped,
            Warnings = warnings,
            ExtraFiles = extraFiles,
            ExtraBytes = extraBytes,
        };

        if (resolution.Undecided)
        {
            warnings.Add(new FilingWarning(FilingWarnings.LibraryUndecided, "The library of this folder is not decided yet; choose one to file it."));
            return Base() with { Selected = false };
        }

        var category = resolution.Category!;
        var targetFolder = map.TargetFor(category);
        if (targetFolder is null)
        {
            warnings.Add(new FilingWarning(FilingWarnings.NoTargetFolder, $"No target folder is configured for the category '{category}'."));
            return Base() with { Selected = false, Error = $"No target folder is configured for the category '{category}'" };
        }

        var root = policy.Roots.FirstOrDefault(r => string.Equals(r.Name, targetFolder.RootName, StringComparison.OrdinalIgnoreCase));
        if (root is { ReadOnly: true })
        {
            warnings.Add(new FilingWarning(FilingWarnings.ReadOnlyTarget, $"The target folder '{targetFolder}' lies in a read-only share."));
            return Base() with { Selected = false, Error = $"The target folder '{targetFolder}' lies in a read-only share" };
        }

        var resolved = policy.ResolveWritableDirectory(targetFolder); // plan 12: the root of a share is a valid target folder
        if (!resolved.Allowed || resolved.FullPath is null)
        {
            return Base() with { Selected = false, Error = $"The target folder '{targetFolder}' is not accessible: {resolved.DenialReason}" };
        }

        // ---- the name of the folder in the library
        var folderName = Path.GetFileName(folder);
        var relativeTarget = folderName;
        var seriesParts = 1;
        if (options.RenameFolderByTemplate)
        {
            if (representative is null)
            {
                warnings.Add(new FilingWarning(FilingWarnings.InvalidCharacters, "The folder holds no readable comic, so the folder name is kept."));
            }
            else
            {
                try
                {
                    var byTemplate = SeriesFolderPath(representative, options.SeriesFolderTemplate, request.Context);
                    if (byTemplate.Length > 0)
                    {
                        relativeTarget = byTemplate;
                        seriesParts = byTemplate.Split('/').Length;
                    }
                }
                catch (TemplateException ex)
                {
                    return Base() with { Selected = false, Error = $"The series folder template is invalid: {ex.Message}" };
                }
            }
        }

        // the folder itself is the last component: merge into existing folders and look for similar ones
        var merged = MergeIntoExistingFolders(resolved.FullPath, relativeTarget + "/_", seriesParts, options, state, countFiles: entries.Count(e => e.Kind == FolderEntryKind.Comic));
        relativeTarget = merged.Relative[..^2];
        if (merged.Similar is not null)
        {
            warnings.Add(new FilingWarning(FilingWarnings.SimilarFolder, $"A similar folder exists: '{Path.GetFileName(merged.Similar[0])}'."));
        }

        string targetFull;
        try
        {
            targetFull = policy.ResolveBelow(resolved.FullPath, relativeTarget, FileAccessKind.Create);
        }
        catch (ComicBaeqqerException ex)
        {
            return Base() with { Selected = false, Error = $"The folder name cannot be used in the library: {ex.Message}" };
        }

        if (relativeTarget.Split('/').Any(c => IsDeviceName(c) || c.Length > 240))
        {
            return Base() with { Selected = false, Error = "The folder name cannot be used in the library (device name or too long)" };
        }

        if (IsSameOrBelow(folder, targetFull) || IsSameOrBelow(targetFull, folder))
        {
            return Base() with { Selected = false, Error = "The target folder and the source folder overlap" };
        }

        var exists = Directory.Exists(targetFull);
        if (exists && _io.IsLink(targetFull))
        {
            return Base() with { Selected = false, Error = "The target folder is a link and is not followed" };
        }

        // ---- target of every entry, conflicts
        var planned = new List<FolderEntry>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            planned.Add(await PlanEntryAsync(entry, targetFull, exists, cancellationToken).ConfigureAwait(false));
        }

        var plan = Base() with { Target = targetFull, TargetExists = exists, Entries = planned };
        if (plan.ComicCount == 0 && planned.Count(e => e.CanRun) == 0 && plan.SubFolders.Count == 0)
        {
            return plan with { Selected = false, Error = "The folder holds nothing that can be taken along" };
        }

        return plan with { Selected = plan.Entries.Any(e => e.Selected && e.CanRun) || plan.Entries.Count == 0 };
    }

    private async Task<FolderEntry> PlanEntryAsync(FolderEntry entry, string targetFolderFull, bool targetExists, CancellationToken cancellationToken)
    {
        if (entry.SkipCode is not null)
        {
            return entry with { Selected = false };
        }

        var components = entry.Relative.Split('/');
        string target;
        try
        {
            target = policy.ResolveBelow(targetFolderFull, entry.Relative, FileAccessKind.Create);
        }
        catch (ComicBaeqqerException ex)
        {
            return entry with { Selected = false, SkipCode = FolderSkipCodes.BadTarget, Error = $"The name cannot be used at the target: {ex.Message}" };
        }

        if (components.Any(IsDeviceName))
        {
            return entry with { Selected = false, SkipCode = FolderSkipCodes.BadTarget, Error = "The name is a device name and cannot be used at the target" };
        }

        if (components.Any(c => c.Length > 255 || (!OperatingSystem.IsWindows() && System.Text.Encoding.UTF8.GetByteCount(c) > 255)) || ExceedsPathBudget(target))
        {
            return entry with { Selected = false, SkipCode = FolderSkipCodes.BadTarget, Error = "The resulting path is too long" };
        }

        var conflict = FilingConflict.None;
        if (targetExists && (File.Exists(target) || Directory.Exists(target)))
        {
            conflict = await ClassifyConflictAsync(entry.Source, target, cancellationToken).ConfigureAwait(false);
        }

        return entry with { Target = target, Conflict = conflict };
    }

    // ----------------------------------------------------------------------------------------------- folder execution

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    private async Task<FileResult> RunFolderEntryAsync(FolderPlan plan, FolderEntry entry, FilingRunOptions options, Guid jobId, CancellationToken cancellationToken)
    {
        if (plan.Transfer == FolderTransfer.Move)
        {
            var row = new FilingRow
            {
                Source = entry.Source,
                Category = plan.Category,
                Target = entry.Target,
                Conflict = entry.Conflict,
                Resolution = entry.Resolution,
                Selected = true,
            };
            return await FileOneAsync(row, options, jobId, cancellationToken).ConfigureAwait(false);
        }

        return await CopyOneAsync(entry, options, jobId, cancellationToken).ConfigureAwait(false);
    }

    // Copy with verification; the source stays. Recorded in the change log so that the undo can take the copy out into the trash.
    private async Task<FileResult> CopyOneAsync(FolderEntry entry, FilingRunOptions options, Guid jobId, CancellationToken cancellationToken)
    {
        var source = entry.Source;
        var desired = entry.Target!;
        if (options.Context.DryRun)
        {
            return OfflineBatchRunner.Skipped(source, $"Dry run: '{source}' would be copied to '{desired}'", "dry-run") with { NewPath = desired };
        }

        await using var sourceLock = await locks.AcquireAsync(Path.GetFullPath(source), cancellationToken).ConfigureAwait(false);
        if (OfflineBatchRunner.IsMissing(source))
        {
            return OfflineBatchRunner.Missing(source);
        }

        var keepBoth = false;
        try
        {
            if (File.Exists(desired) || Directory.Exists(desired))
            {
                var conflict = await ClassifyConflictAsync(source, desired, cancellationToken).ConfigureAwait(false);
                if (conflict == FilingConflict.Duplicate)
                {
                    return OfflineBatchRunner.Skipped(source, $"'{source}' was not copied: '{desired}' is the same file (duplicate)", "duplicate");
                }

                switch (entry.Resolution)
                {
                    case FilingResolution.KeepBoth:
                        keepBoth = true;
                        break;

                    case FilingResolution.Replace when File.Exists(desired):
                        await using (await locks.AcquireAsync(Path.GetFullPath(desired), cancellationToken).ConfigureAwait(false))
                        {
                            var trashed = await TrashAsync(desired, $"Replaced by a copy of '{source}' when filing into the library", jobId, cancellationToken).ConfigureAwait(false);
                            if (trashed is not null)
                            {
                                return OfflineBatchRunner.Skipped(source, $"'{source}' was not copied: the existing '{desired}' could not be moved to the trash ({trashed})", "trash-failed");
                            }
                        }

                        break;

                    default:
                        return OfflineBatchRunner.Skipped(source, $"'{source}' was not copied: '{desired}' already exists", "conflict");
                }
            }

            await RecordNewFoldersAsync(Path.GetDirectoryName(Path.GetFullPath(desired))!, new LibraryFolderMap(options.Context.Settings.Library), jobId, cancellationToken).ConfigureAwait(false);
            ChangeLogHandle? handle = null;
            if (changeLog is not null)
            {
                handle = await changeLog.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Other, PathBefore = desired, JobId = jobId, Message = CopyMarker + source }, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var final = await CopyVerifiedAsync(policy.EnsureAllowed(source, FileAccessKind.Read), desired, keepBoth, cancellationToken).ConfigureAwait(false);
                if (handle is not null)
                {
                    await changeLog!.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = final, Message = CopyMarker + source }, CancellationToken.None).ConfigureAwait(false);
                }

                events.Publish(new FileEvent(FileEventKind.Created, final));
                return FileResult.Ok(source, $"Copied '{source}' to '{final}' (verified)") with { NewPath = final, Detail = keepBoth && final != desired ? "conflict-renamed" : "copied" };
            }
            catch (Exception ex)
            {
                if (handle is not null)
                {
                    await changeLog!.FailAsync(handle, ex.Message, CancellationToken.None).ConfigureAwait(false);
                }

                throw;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            var conflict = ex is IOException && ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase);
            return conflict
                ? OfflineBatchRunner.Skipped(source, $"'{source}' was not copied: '{desired}' already exists", "conflict")
                : FileResult.Fail(source, OperationStatus.WriteFailed, $"Cannot copy '{source}' to '{desired}', no incomplete copy was left: {ex.Message}");
        }
    }

    // After the batch: sub folders without any file are recreated, summaries per folder, the emptied source folders are removed.
    private async Task<(List<FolderRunSummary> Summaries, List<string> Removed)> FinishFoldersAsync(
        IReadOnlyList<FolderPlan> plans,
        IReadOnlyDictionary<string, FileResult> results,
        bool removeEmpty,
        bool dryRun,
        LibraryFolderMap map,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var summaries = new List<FolderRunSummary>();
        var removed = new List<string>();
        foreach (var plan in plans)
        {
            var done = 0;
            var skipped = 0;
            var failed = 0;
            long bytes = 0;
            foreach (var entry in plan.SelectedEntries)
            {
                if (!results.TryGetValue(entry.Source, out var result))
                {
                    continue;
                }

                if (result.Status == OperationStatus.Success && result.Detail is not ("duplicate-trashed" or "dry-run" or "unchanged"))
                {
                    done++;
                    bytes += entry.Size;
                }
                else if (result.Status == OperationStatus.Success)
                {
                    skipped++;
                }
                else if (result.Status.IsFailure())
                {
                    failed++;
                }
                else
                {
                    skipped++;
                }
            }

            if (!dryRun)
            {
                foreach (var sub in plan.SubFolders)
                {
                    var hasEntries = plan.Entries.Any(e => e.Relative.StartsWith(sub + "/", StringComparison.Ordinal));
                    if (!hasEntries)
                    {
                        var directory = Path.Combine(plan.Target!, sub.Replace('/', Path.DirectorySeparatorChar));
                        await RecordNewFoldersAsync(directory, map, jobId, cancellationToken).ConfigureAwait(false);
                        TryCreateDirectory(directory);
                    }
                }
            }

            var sourceRemoved = false;
            var leftBehind = plan.Transfer == FolderTransfer.Copy ? plan.Entries.Count : 0;
            if (plan.Transfer == FolderTransfer.Move)
            {
                leftBehind = Directory.Exists(plan.Source) ? CountFiles(plan.Source) : 0;
                if (removeEmpty && !dryRun)
                {
                    var tree = await RemoveEmptyTreeAsync(plan, map, cancellationToken).ConfigureAwait(false);
                    removed.AddRange(tree);
                    sourceRemoved = !Directory.Exists(plan.Source);
                }
            }

            summaries.Add(new FolderRunSummary(plan.Source, plan.Target!, plan.Transfer, done, skipped, failed, leftBehind, sourceRemoved, bytes));
        }

        return (summaries, removed);
    }

    private static int CountFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    private void TryCreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(policy.EnsureAllowed(path, FileAccessKind.Create));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cannot create the folder '{path}': {ex.Message}");
        }
    }

    // Removes the sub folders (deepest first) and the source folder when they are empty, then empty parents inside the download area.
    private async Task<List<string>> RemoveEmptyTreeAsync(FolderPlan plan, LibraryFolderMap map, CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        foreach (var sub in plan.SubFolders.OrderByDescending(s => s.Count(c => c == '/')).ThenByDescending(s => s, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.Combine(plan.Source, sub.Replace('/', Path.DirectorySeparatorChar));
            if (await TryDeleteEmptyDirectoryAsync(directory, cancellationToken).ConfigureAwait(false))
            {
                removed.Add(directory);
            }
        }

        var location = policy.ToLocation(plan.Source);
        if (location is not null && map.Classify(location).Kind == LibraryFolderKind.None
            && await TryDeleteEmptyDirectoryAsync(plan.Source, cancellationToken).ConfigureAwait(false))
        {
            removed.Add(plan.Source);
            var parent = Path.GetDirectoryName(plan.Source);
            if (!string.IsNullOrEmpty(parent))
            {
                removed.AddRange(await RemoveEmptyFoldersAsync(parent, map, cancellationToken).ConfigureAwait(false));
            }
        }

        return removed;
    }

    private async Task<bool> TryDeleteEmptyDirectoryAsync(string directory, CancellationToken cancellationToken)
    {
        try
        {
            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
            {
                return false;
            }

            await fileOperations.DeleteAsync(directory, recursiveDirectory: false, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------------------------------------- undo of copies

    // Takes the copies of a job out into the trash (never a hard delete). Returns one result per copy.
    private async Task<(FileResult Result, long EntryId)?> UndoCopyAsync(ChangeLogEntry entry, Guid jobId, CancellationToken cancellationToken)
    {
        var copy = entry.After is not null ? changeLog!.ToFullPath(entry.After) : changeLog!.ToFullPath(entry.Before);
        if (copy is null)
        {
            return (OfflineBatchRunner.Skipped(entry.Before.Path, "The copy cannot be removed: the share is unknown", "unknown-share"), entry.Id);
        }

        if (!File.Exists(copy))
        {
            return (OfflineBatchRunner.Skipped(copy, $"The copy '{copy}' no longer exists", "missing"), entry.Id);
        }

        await using var fileLock = await locks.AcquireAsync(Path.GetFullPath(copy), cancellationToken).ConfigureAwait(false);
        var problem = await TrashAsync(copy, "Copy into the library taken out again (undo)", jobId, cancellationToken).ConfigureAwait(false);
        return problem is null
            ? (FileResult.Ok(copy, $"The copy '{copy}' was moved to the trash") with { Detail = "copy-removed" }, entry.Id)
            : (OfflineBatchRunner.Skipped(copy, $"The copy '{copy}' could not be moved to the trash: {problem}", "trash-failed"), entry.Id);
    }
}
