using ComicBaeqqer.Core.Archives;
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

/// <summary>
/// Default <see cref="ILibraryFilingService"/> (plan 09 9.1, package D2). Target = target folder of the category + filing template
/// (the rename template language, containment and length rules of <see cref="IFileRenamer"/>). Same volume: policy-checked move.
/// Other volume / network: copy next to the target, verify size and SHA-256, claim the name, then remove the source; on any error
/// the temporary copy is removed and the source stays untouched. Every move is recorded in the change log under one job id so it
/// can be undone, and published as <see cref="FileEventKind.Moved"/> so projects and the index follow the file.
/// </summary>
public sealed partial class LibraryFilingService(
    ITaggingService tagging,
    IFileRenamer renamer,
    IFileAccessPolicy policy,
    ISafeFileOperations fileOperations,
    IPathLockProvider locks,
    IFileEventBus events,
    IComicFileScanner scanner,
    IFilingIo? io = null,
    IChangeLog? changeLog = null) : ILibraryFilingService
{
    private const int MaxFullPathWindows = 32_000;
    private const int MaxFullPathPosix = 4_000;
    private const string HashAlgorithm = "sha256";

    private static readonly string[] CompanionStems = ["cover", "folder", "poster", "banner", "fanart", "thumb", "series", "metadata"];
    private static readonly string[] CompanionImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    private static readonly string[] ComicExtensions = [".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar"];

    private readonly IFilingIo _io = io ?? new FilingIo();

    // ---------------------------------------------------------------------------------------------------- preview

    /// <inheritdoc />
    public async Task<FilingPreview> PreviewAsync(IReadOnlyList<string> paths, FilingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(request);
        var settings = request.Context.Settings;
        var library = settings.Library ?? new LibrarySettings();
        var map = new LibraryFolderMap(library);
        var template = ChooseTemplate(request.Template, library, settings);
        var required = request.RequiredFields is null ? library.RequiredFields : FilingFields.Clean(request.RequiredFields);
        var state = new PreviewState();
        var options = request.Options ?? new LibraryFilingOptions();
        var folderPlans = new List<FolderPlan>();
        var singlePaths = paths;
        if (options.Mode == FilingMode.WholeFolder)
        {
            var split = SplitWholeFolders(paths, options);
            singlePaths = split.SinglePaths;
            foreach (var folder in split.Folders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                folderPlans.Add(await PlanFolderAsync(folder, split.Selection, request, map, template, required, state, cancellationToken).ConfigureAwait(false));
            }
        }

        var rows = new List<FilingRow>(singlePaths.Count);
        var claimed = new HashSet<string>(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string? templateError = null;
        foreach (var path in singlePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (row, rowTemplateError) = await PreviewOneAsync(path, request, map, template, required, state, cancellationToken).ConfigureAwait(false);
            templateError ??= rowTemplateError;
            if (row.CanRun && row.Conflict == FilingConflict.None && !claimed.Add(row.Target!))
            {
                // Two sources with the same destination: the later one is a conflict (offers " (n)").
                row = row with { Conflict = FilingConflict.Different };
            }
            else if (row.CanRun && row.Conflict != FilingConflict.None)
            {
                claimed.Add(row.Target!);
            }

            rows.Add(row);
        }

        return new FilingPreview(rows, template, templateError) { FolderPlans = folderPlans, SimilarFolders = state.Suggestions(options) };
    }

    /// <summary>
    /// Decides the library of one file (plan 11 11.1), in this order: the user's choice for the file, the category of its effective
    /// download folder (comic/manga: the FOLDER decides, not the Manga field), the choice for general files (comic, manga or by the
    /// Manga field; files without a value count as comic), otherwise undecided.
    /// </summary>
    /// <param name="userChoice">Library the user picked for this file (null/empty = none).</param>
    /// <param name="folderCategory">Category of the effective download folder (<c>comic</c>/<c>manga</c>); null, <c>general</c> or anything else = general / outside.</param>
    /// <param name="generalChoice">Choice for general files, see <see cref="GeneralLibraryChoices"/>.</param>
    /// <param name="mangaField">The Manga field of the file's metadata.</param>
    public static LibraryResolution ResolveLibrary(string? userChoice, string? folderCategory, string? generalChoice, string? mangaField)
    {
        var user = LibraryCategories.Normalize(userChoice);
        if (user.Length > 0)
        {
            return new LibraryResolution(user, LibrarySource.User);
        }

        var folder = DownloadCategories.Normalize(folderCategory);
        if (folder != DownloadCategories.General)
        {
            return new LibraryResolution(folder, LibrarySource.Folder);
        }

        return GeneralLibraryChoices.Normalize(generalChoice) switch
        {
            GeneralLibraryChoices.Comic => new LibraryResolution(LibraryCategories.Comic, LibrarySource.General),
            GeneralLibraryChoices.Manga => new LibraryResolution(LibraryCategories.Manga, LibrarySource.General),
            GeneralLibraryChoices.ByField => new LibraryResolution(LibraryCategories.FromMangaField(mangaField), LibrarySource.Field),
            _ => new LibraryResolution(null, LibrarySource.Undecided),
        };
    }

    // Message when the Manga field says the opposite of the (comic/manga) folder; null if they agree or the field says nothing.
    private static string? FolderContradiction(string folderCategory, string? mangaField)
    {
        if (!MetadataEnums.TryParseManga(mangaField, out var parsed))
        {
            return null;
        }

        return folderCategory switch
        {
            LibraryCategories.Comic when parsed is MangaType.Yes or MangaType.YesAndRightToLeft => "The metadata say manga, the folder is a comic folder.",
            LibraryCategories.Manga when parsed is MangaType.No => "The metadata say comic, the folder is a manga folder.",
            _ => null,
        };
    }

    private static string ChooseTemplate(string? requested, LibrarySettings library, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested.Trim();
        }

        return !string.IsNullOrWhiteSpace(library.FilingTemplate) ? library.FilingTemplate.Trim() : settings.FileRename.Template;
    }

    private async Task<(FilingRow Row, string? TemplateError)> PreviewOneAsync(
        string path,
        FilingRequest request,
        LibraryFolderMap map,
        string template,
        IReadOnlyList<string> required,
        PreviewState state,
        CancellationToken cancellationToken)
    {
        FilingRow Failed(string error, string series = "", string category = LibraryCategories.Comic, IReadOnlyList<FilingWarning>? warnings = null, bool ready = false, IReadOnlyList<string>? missing = null) =>
            new() { Source = path, Series = series, Category = category, Error = error, Ready = ready, MissingFields = missing ?? [], Warnings = warnings ?? [], Selected = false };

        if (OfflineBatchRunner.IsMissing(path))
        {
            return (Failed("File not found"), null);
        }

        LocalMetadataResult read;
        try
        {
            read = await tagging.ReadLocalMetadataAsync(path, request.Context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (Failed($"Cannot read '{path}': {ex.Message}"), null);
        }

        var problem = OfflineBatchRunner.ReadProblem(path, read);
        if (problem is not null)
        {
            return (Failed(problem.Message ?? $"Cannot read '{path}'"), null);
        }

        var metadata = read.Metadata;
        var missing = MissingFields(metadata, required);
        var ready = missing.Count == 0;
        var series = metadata.Series?.Trim() ?? "";
        var folder = LibraryFilingScope.FolderOf(path, map, policy);
        var folderCategory = folder is not null && DownloadCategories.Normalize(folder.Category) != DownloadCategories.General ? DownloadCategories.Normalize(folder.Category) : null;
        var userChoice = request.CategoryOverrides is not null && request.CategoryOverrides.TryGetValue(path, out var over) && over.Length > 0 ? over : null;
        var resolution = ResolveLibrary(userChoice, folderCategory, request.GeneralChoice, metadata.Manga);
        var category = resolution.Category ?? "";
        var warnings = new List<FilingWarning>();
        if (resolution.Source == LibrarySource.Folder)
        {
            var contradiction = FolderContradiction(folderCategory!, metadata.Manga);
            if (contradiction is not null)
            {
                warnings.Add(new FilingWarning(FilingWarnings.FieldContradictsFolder, contradiction));
            }
        }

        if (resolution.Undecided)
        {
            warnings.Add(new FilingWarning(FilingWarnings.LibraryUndecided, "The library of this file is not decided yet; choose one to file it."));
        }

        if (HasInvalidCharacters(metadata))
        {
            warnings.Add(new FilingWarning(FilingWarnings.InvalidCharacters, "Some values contain characters that are not allowed in file names; they are replaced."));
        }

        FilingRow Row(string? error, string? target = null, FilingConflict conflict = FilingConflict.None, bool inPlace = false) => new()
        {
            Source = path,
            Series = series,
            Category = category,
            Undecided = resolution.Undecided,
            CategorySource = resolution.Source,
            FolderCategory = folderCategory,
            Target = target,
            Ready = ready,
            MissingFields = missing,
            Conflict = conflict,
            Warnings = warnings,
            Error = error,
            AlreadyInPlace = inPlace,
            Selected = ready && error is null && !inPlace && target is not null,
        };

        if (resolution.Undecided)
        {
            return (Row(null), null);
        }

        var targetFolder = map.TargetFor(category);
        if (targetFolder is null)
        {
            warnings.Add(new FilingWarning(FilingWarnings.NoTargetFolder, $"No target folder is configured for the category '{category}'."));
            return (Row($"No target folder is configured for the category '{category}'"), null);
        }

        var root = policy.Roots.FirstOrDefault(r => string.Equals(r.Name, targetFolder.RootName, StringComparison.OrdinalIgnoreCase));
        if (root is { ReadOnly: true })
        {
            warnings.Add(new FilingWarning(FilingWarnings.ReadOnlyTarget, $"The target folder '{targetFolder}' lies in a read-only share."));
            return (Row($"The target folder '{targetFolder}' lies in a read-only share"), null);
        }

        var resolved = policy.ResolveWritableDirectory(targetFolder); // plan 12: the root of a share is a valid target folder
        if (!resolved.Allowed || resolved.FullPath is null)
        {
            return (Row($"The target folder '{targetFolder}' is not accessible: {resolved.DenialReason}"), null);
        }

        var isDirectory = Directory.Exists(path);
        var extension = isDirectory ? "" : Path.GetExtension(path);
        var options = request.Context.Settings.FileRename.ToRenamerOptions(template) with { Move = true, MoveOnly = false };
        RenameNameResult name;
        try
        {
            name = renamer.DetermineName(metadata, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), extension, options);
        }
        catch (TemplateException ex)
        {
            return (Row($"The filing template is invalid: {ex.Message}"), ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (Row($"Cannot build the target name: {ex.Message}"), null);
        }

        var seriesFolderParts = 0;
        var seriesOptions = request.Options ?? new LibraryFilingOptions();
        if (seriesOptions.CreateSeriesFolder && !name.RelativePath.Contains('/'))
        {
            // Plan 11 11.3: no folder part in the filing template -> the file goes into the series folder of the target folder.
            try
            {
                var series2 = SeriesFolderPath(metadata, seriesOptions.SeriesFolderTemplate, request.Context);
                if (series2.Length > 0)
                {
                    name = name with { RelativePath = series2 + "/" + name.RelativePath };
                    seriesFolderParts = series2.Split('/').Length;
                }
            }
            catch (TemplateException ex)
            {
                return (Row($"The series folder template is invalid: {ex.Message}"), ex.Message);
            }
        }

        if (seriesFolderParts > 0)
        {
            var merged = MergeIntoExistingFolders(resolved.FullPath, name.RelativePath, seriesFolderParts, seriesOptions, state, countFiles: 1);
            name = name with { RelativePath = merged.Relative };
            if (merged.Similar is not null)
            {
                warnings.Add(new FilingWarning(FilingWarnings.SimilarFolder, $"A similar folder exists: '{Path.GetFileName(merged.Similar[0])}'."));
            }
        }

        if (name.RelativePath.Split('/').Any(IsNearComponentLimit))
        {
            warnings.Add(new FilingWarning(FilingWarnings.NameTooLong, "A name was too long and has been shortened."));
        }

        var target = renamer.ResolveTarget(path, name, resolved.FullPath, move: true);
        if (target.TargetPath is not null && target.Error is null && ExceedsPathBudget(target.TargetPath))
        {
            target = target with { TargetPath = null, Error = "The resulting path is too long" };
        }

        if (target.Error is not null || target.TargetPath is null)
        {
            var error = target.Error ?? "The target cannot be determined";
            if (error.Contains("too long", StringComparison.OrdinalIgnoreCase) && !warnings.Any(w => w.Code == FilingWarnings.NameTooLong))
            {
                warnings.Add(new FilingWarning(FilingWarnings.NameTooLong, "The target name is too long."));
            }

            return (Row(error), null);
        }

        if (target.Unchanged)
        {
            warnings.Add(new FilingWarning(FilingWarnings.AlreadyInPlace, "The file already is at its target."));
            return (Row(null, target.TargetPath, inPlace: true), null);
        }

        var conflict = FilingConflict.None;
        if (target.Conflict && !target.CaseOnly)
        {
            conflict = await ClassifyConflictAsync(path, target.TargetPath, cancellationToken).ConfigureAwait(false);
        }

        return (Row(null, target.TargetPath, conflict), null);
    }

    private async Task<FilingConflict> ClassifyConflictAsync(string source, string target, CancellationToken cancellationToken)
    {
        if (!File.Exists(source) || !File.Exists(target))
        {
            return FilingConflict.Different;
        }

        try
        {
            return await SameContentAsync(source, target, cancellationToken).ConfigureAwait(false) ? FilingConflict.Duplicate : FilingConflict.Different;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FilingConflict.Different;
        }
    }

    private static async Task<bool> SameContentAsync(string a, string b, CancellationToken cancellationToken)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
        {
            return false;
        }

        var first = await FileHashing.ComputeAsync(a, HashAlgorithm, cancellationToken).ConfigureAwait(false);
        var second = await FileHashing.ComputeAsync(b, HashAlgorithm, cancellationToken).ConfigureAwait(false);
        return first is not null && first == second;
    }

    /// <summary>Required fields that are empty (ids of <see cref="FilingFields"/>).</summary>
    internal static List<string> MissingFields(GenericMetadata metadata, IEnumerable<string> required)
    {
        var missing = new List<string>();
        foreach (var field in required)
        {
            var empty = field switch
            {
                FilingFields.Series => string.IsNullOrWhiteSpace(metadata.Series),
                FilingFields.Issue => string.IsNullOrWhiteSpace(metadata.Issue),
                FilingFields.ComicVine => string.IsNullOrWhiteSpace(metadata.IssueId) && string.IsNullOrWhiteSpace(metadata.SeriesId),
                FilingFields.Year => metadata.Year is null or 0,
                FilingFields.Publisher => string.IsNullOrWhiteSpace(metadata.Publisher),
                _ => false,
            };
            if (empty && !missing.Contains(field))
            {
                missing.Add(field);
            }
        }

        return missing;
    }

    private static readonly char[] InvalidNameChars = [.. Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*")];

    private static bool HasInvalidCharacters(GenericMetadata metadata) =>
        new[] { metadata.Series, metadata.Title, metadata.Publisher }.Any(v => v is not null && v.IndexOfAny(InvalidNameChars) >= 0);

    /// <summary>True when a name component fills (almost) the whole 255 budget, i.e. the renamer had to cut it.</summary>
    private static bool IsNearComponentLimit(string component) =>
        (OperatingSystem.IsWindows() ? component.Length : System.Text.Encoding.UTF8.GetByteCount(component)) >= 240;

    private static bool ExceedsPathBudget(string fullPath) =>
        OperatingSystem.IsWindows()
            ? fullPath.Length > MaxFullPathWindows
            : System.Text.Encoding.UTF8.GetByteCount(fullPath) > MaxFullPathPosix;

    // ------------------------------------------------------------------------------------------------------- run

    /// <inheritdoc />
    public async Task<FilingRunResult> RunAsync(FilingPreview approved, FilingRunOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(options);
        var jobId = options.JobId ?? Guid.NewGuid();
        var library = options.Context.Settings.Library ?? new LibrarySettings();
        var map = new LibraryFolderMap(library);
        var removeEmpty = options.RemoveEmptyFolders ?? library.RemoveEmptyFolders;
        var takeCompanions = options.TakeCompanionFiles ?? library.TakeCompanionFiles;
        var rows = new Dictionary<string, FilingRow>(StringComparer.Ordinal);
        foreach (var row in approved.Rows)
        {
            rows.TryAdd(row.Source, row);
        }

        var moved = new List<(string SourceDirectory, string TargetDirectory)>();
        var paths = approved.Rows.Select(r => r.Source).ToList();
        var folderPlans = approved.SelectedFolders.ToList();
        var folderEntries = new Dictionary<string, (FolderPlan Plan, FolderEntry Entry)>(StringComparer.Ordinal);
        foreach (var plan in folderPlans)
        {
            foreach (var entry in plan.SelectedEntries)
            {
                if (folderEntries.TryAdd(entry.Source, (plan, entry)))
                {
                    paths.Add(entry.Source);
                }
            }
        }

        var totalBytes = folderEntries.Values.Sum(v => v.Entry.Size);
        long doneBytes = 0;
        var doneEntries = 0;
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        var batch = await OfflineBatchRunner.RunAsync(BatchKind.MoveToLibrary, paths, progress, cancellationToken, "Filing", async path =>
        {
            if (folderEntries.TryGetValue(path, out var folderEntry))
            {
                var entryResult = await RunFolderEntryAsync(folderEntry.Plan, folderEntry.Entry, options, jobId, cancellationToken).ConfigureAwait(false);
                doneEntries++;
                if (entryResult.Status == OperationStatus.Success)
                {
                    doneBytes += folderEntry.Entry.Size;
                }

                progress?.Report(new BatchProgress
                {
                    CurrentPath = path,
                    LogLine = $"{doneEntries} of {folderEntries.Count} files, {FormatBytes(doneBytes)} of {FormatBytes(totalBytes)}",
                });
                return entryResult;
            }

            if (!rows.TryGetValue(path, out var row))
            {
                return OfflineBatchRunner.Skipped(path, $"'{path}' is not part of the approved preview", "not-in-preview");
            }

            var result = await FileOneAsync(row, options, jobId, cancellationToken).ConfigureAwait(false);
            if (result.Status == OperationStatus.Success && result.NewPath is not null && result.Detail is not ("duplicate-trashed" or "dry-run"))
            {
                moved.Add((Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetDirectoryName(result.NewPath)!));
            }

            return result;
        }).ConfigureAwait(false);

        var companions = new List<string>();
        var sourceDirectories = moved.Select(m => m.SourceDirectory).Distinct(PathComparer).ToList();
        if (takeCompanions && !options.Context.DryRun)
        {
            foreach (var pair in moved.DistinctBy(m => m.SourceDirectory + "\0" + m.TargetDirectory, PathComparer))
            {
                companions.AddRange(await TakeCompanionsAsync(pair.SourceDirectory, pair.TargetDirectory, jobId, cancellationToken).ConfigureAwait(false));
            }
        }

        var removed = new List<string>();
        if (removeEmpty && !options.Context.DryRun)
        {
            foreach (var directory in sourceDirectories)
            {
                removed.AddRange(await RemoveEmptyFoldersAsync(directory, map, cancellationToken).ConfigureAwait(false));
            }
        }

        IReadOnlyList<FolderRunSummary> summaries = [];
        if (folderPlans.Count > 0)
        {
            var byPath = new Dictionary<string, FileResult>(StringComparer.Ordinal);
            foreach (var file in batch.Files)
            {
                byPath.TryAdd(file.Path, file);
            }

            var finished = await FinishFoldersAsync(folderPlans, byPath, removeEmpty, options.Context.DryRun, map, jobId, cancellationToken).ConfigureAwait(false);
            removed.AddRange(finished.Removed);
            summaries = finished.Summaries;
        }

        return new FilingRunResult(batch, jobId, removed, companions) { Folders = summaries };
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private async Task<FileResult> FileOneAsync(FilingRow row, FilingRunOptions options, Guid jobId, CancellationToken cancellationToken)
    {
        var path = row.Source;
        if (!row.Selected)
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' was not selected", "not-selected");
        }

        // A row that is not ready but was selected by the user is filed on purpose (not ready rows only start deselected).
        if (row.AlreadyInPlace)
        {
            return FileResult.Ok(path, $"'{path}' already is in the library") with { Detail = "unchanged", NewPath = row.Target };
        }

        if (row.Error is not null || row.Target is null)
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' cannot be filed: {row.Error ?? "no target"}", "target-error");
        }

        if (options.Context.DryRun)
        {
            return OfflineBatchRunner.Skipped(path, $"Dry run: '{path}' would be filed to '{row.Target}'", "dry-run") with { NewPath = row.Target };
        }

        await using var sourceLock = await locks.AcquireAsync(Path.GetFullPath(path), cancellationToken).ConfigureAwait(false);
        if (OfflineBatchRunner.IsMissing(path))
        {
            return OfflineBatchRunner.Missing(path);
        }

        try
        {
            return await FileLockedAsync(row, new LibraryFolderMap(options.Context.Settings.Library), jobId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot file '{path}' to '{row.Target}': {ex.Message}");
        }
    }

    private async Task<FileResult> FileLockedAsync(FilingRow row, LibraryFolderMap map, Guid jobId, CancellationToken cancellationToken)
    {
        var path = row.Source;
        var desired = row.Target!;
        var exists = File.Exists(desired) || Directory.Exists(desired);
        var resolution = row.Resolution;
        string? detail = null;
        if (exists)
        {
            // Re-check at execution time: the preview may be stale (or two rows claimed the same name).
            var conflict = await ClassifyConflictAsync(path, desired, cancellationToken).ConfigureAwait(false);
            if (conflict == FilingConflict.Duplicate && resolution == FilingResolution.TrashSource)
            {
                return await TrashSourceAsDuplicateAsync(path, desired, jobId, cancellationToken).ConfigureAwait(false);
            }

            switch (resolution)
            {
                case FilingResolution.KeepBoth:
                    detail = "conflict-renamed";
                    break;

                case FilingResolution.Replace when conflict == FilingConflict.Different:
                    await using (await locks.AcquireAsync(Path.GetFullPath(desired), cancellationToken).ConfigureAwait(false))
                    {
                        var trashed = await TrashAsync(desired, $"Replaced by '{path}' when filing into the library", jobId, cancellationToken).ConfigureAwait(false);
                        if (trashed is not null)
                        {
                            return OfflineBatchRunner.Skipped(path, $"'{path}' was not filed: the existing '{desired}' could not be moved to the trash ({trashed})", "trash-failed");
                        }
                    }

                    detail = "replaced";
                    break;

                default:
                    return conflict == FilingConflict.Duplicate
                        ? OfflineBatchRunner.Skipped(path, $"'{path}' was not filed: '{desired}' is the same file (duplicate)", "duplicate")
                        : OfflineBatchRunner.Skipped(path, $"'{path}' was not filed: '{desired}' already exists", "conflict");
            }
        }

        var keepBoth = resolution == FilingResolution.KeepBoth;
        await RecordNewFoldersAsync(Path.GetDirectoryName(Path.GetFullPath(desired))!, map, jobId, cancellationToken).ConfigureAwait(false);
        return await changeLog.RecordMoveAsync(path, ChangeAction.MoveToLibrary, async () =>
        {
            try
            {
                var (final, copied) = await TransferAsync(path, desired, keepBoth, cancellationToken).ConfigureAwait(false);
                events.Publish(new FileEvent(FileEventKind.Moved, path, final));
                var finalDetail = !string.Equals(final, desired, StringComparison.Ordinal) ? "conflict-renamed" : detail;
                var how = copied ? "copied, verified and removed" : "moved";
                return FileResult.Ok(path, $"Filed '{path}' to '{final}' ({how})") with { NewPath = final, Detail = finalDetail ?? (copied ? "copied" : null) };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
            {
                var conflict = ex is IOException && ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase);
                return conflict
                    ? OfflineBatchRunner.Skipped(path, $"'{path}' was not filed: '{desired}' already exists", "conflict")
                    : FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot file '{path}' to '{desired}', the source was left untouched: {ex.Message}");
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves or copy-verify-removes. Returns the final path and whether the copy route was used.</summary>
    private async Task<(string FinalPath, bool Copied)> TransferAsync(string source, string desired, bool keepBoth, CancellationToken cancellationToken)
    {
        var isDirectory = Directory.Exists(source);
        var sameVolume = _io.IsSameVolume(source, desired);
        if (sameVolume || isDirectory)
        {
            try
            {
                var moved = await fileOperations.MoveAsync(source, desired, keepBoth ? ConflictPolicy.CreateUnique : ConflictPolicy.Fail, cancellationToken).ConfigureAwait(false);
                return (moved.FinalPath, !sameVolume);
            }
            catch (IOException ex) when (!isDirectory && File.Exists(source) && !ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase) && !File.Exists(desired))
            {
                // Same "volume" by name, but the operating system refused (e.g. another mount): take the verified copy route.
            }
        }

        var final = await CopyVerifyRemoveAsync(source, desired, keepBoth, cancellationToken).ConfigureAwait(false);
        return (final, true);
    }

    private async Task<string> CopyVerifyRemoveAsync(string source, string desired, bool keepBoth, CancellationToken cancellationToken)
    {
        var sourceFull = policy.EnsureAllowed(source, FileAccessKind.Delete);
        var claimed = await CopyVerifiedAsync(sourceFull, desired, keepBoth, cancellationToken).ConfigureAwait(false);
        try
        {
            await fileOperations.DeleteAsync(sourceFull, recursiveDirectory: false, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The source could not be removed: take the copy back so that exactly one file exists.
            TryDelete(claimed);
            throw;
        }

        return claimed;
    }

    /// <summary>Copies next to the target under a temporary name, verifies size and SHA-256, then claims the name. The source is not touched.</summary>
    private async Task<string> CopyVerifiedAsync(string sourceFull, string desired, bool keepBoth, CancellationToken cancellationToken)
    {
        var target = policy.EnsureAllowed(desired, FileAccessKind.Create);
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temp = policy.EnsureAllowed(Path.Combine(directory, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp"), FileAccessKind.Create);
        try
        {
            await _io.CopyFileAsync(sourceFull, temp, cancellationToken).ConfigureAwait(false);
            await VerifyCopyAsync(sourceFull, temp, cancellationToken).ConfigureAwait(false);
            return Claim(temp, target, keepBoth);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static async Task VerifyCopyAsync(string source, string copy, CancellationToken cancellationToken)
    {
        if (new FileInfo(source).Length != new FileInfo(copy).Length)
        {
            throw new IOException($"The copy of '{source}' failed verification (size mismatch)");
        }

        var expected = await FileHashing.ComputeAsync(source, HashAlgorithm, cancellationToken).ConfigureAwait(false);
        var actual = await FileHashing.ComputeAsync(copy, HashAlgorithm, cancellationToken).ConfigureAwait(false);
        if (expected is null || expected != actual)
        {
            throw new IOException($"The copy of '{source}' failed verification (checksum mismatch)");
        }
    }

    private string Claim(string temp, string target, bool keepBoth)
    {
        var candidate = target;
        for (var attempt = 0; attempt < 10_000; attempt++)
        {
            try
            {
                File.Move(temp, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
            {
                if (!keepBoth)
                {
                    throw new IOException($"Target already exists (conflict): '{candidate}'");
                }

                candidate = policy.EnsureAllowed(fileOperations.GetUniquePath(target), FileAccessKind.Create);
            }
        }

        throw new IOException($"No free file name found for '{target}'");
    }

    private static void TryDelete(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    // ------------------------------------------------------------------------------------------------- trash

    /// <summary>Moves a file into the change log trash. Returns null on success, otherwise the reason.</summary>
    private async Task<string?> TrashAsync(string path, string message, Guid jobId, CancellationToken cancellationToken)
    {
        if (changeLog is null)
        {
            return "the change log (trash) is not available";
        }

        ChangeLogHandle? handle = null;
        try
        {
            handle = await changeLog.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Other, PathBefore = path, JobId = jobId, Message = message }, cancellationToken).ConfigureAwait(false);
            var blob = await changeLog.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashFile, null, Path.GetFileName(path), SourcePath: path, MoveSource: true), cancellationToken).ConfigureAwait(false);
            if (blob is null)
            {
                await changeLog.DiscardAsync(handle, CancellationToken.None).ConfigureAwait(false);
                return "the trash is disabled";
            }

            await changeLog.CompleteAsync(handle, new ChangeLogCompletion { Message = message }, CancellationToken.None).ConfigureAwait(false);
            events.Publish(new FileEvent(FileEventKind.Deleted, path));
            return null;
        }
        catch (OperationCanceledException)
        {
            if (handle is not null)
            {
                await changeLog.FailAsync(handle, "cancelled", CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            if (handle is not null)
            {
                await changeLog.FailAsync(handle, ex.Message, CancellationToken.None).ConfigureAwait(false);
            }

            return ex.Message;
        }
    }

    private async Task<FileResult> TrashSourceAsDuplicateAsync(string source, string existing, Guid jobId, CancellationToken cancellationToken)
    {
        var problem = await TrashAsync(source, $"Duplicate of '{existing}' (already in the library) moved to the trash", jobId, cancellationToken).ConfigureAwait(false);
        return problem is null
            ? FileResult.Ok(source, $"'{source}' is a duplicate of '{existing}' and was moved to the trash") with { Detail = "duplicate-trashed", NewPath = existing }
            : OfflineBatchRunner.Skipped(source, $"'{source}' is a duplicate of '{existing}' but could not be moved to the trash: {problem}", "trash-failed");
    }

    // ------------------------------------------------------------------------------- companions / empty folders

    private static bool IsCompanion(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.Length == 0 || fileName.StartsWith('.'))
        {
            return false;
        }

        if (extension.Equals(".nfo", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            return CompanionStems.Contains(stem, StringComparer.OrdinalIgnoreCase);
        }

        return CompanionImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) && CompanionStems.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<List<string>> TakeCompanionsAsync(string sourceDirectory, string targetDirectory, Guid jobId, CancellationToken cancellationToken)
    {
        var taken = new List<string>();
        if (!Directory.Exists(sourceDirectory) || PathComparer.Equals(Path.GetFullPath(sourceDirectory), Path.GetFullPath(targetDirectory)))
        {
            return taken;
        }

        var comicsLeft = Directory.EnumerateFileSystemEntries(sourceDirectory)
            .Any(e => ComicExtensions.Contains(Path.GetExtension(e), StringComparer.OrdinalIgnoreCase) || Directory.Exists(e) && ComicExtensions.Contains(Path.GetExtension(e), StringComparer.OrdinalIgnoreCase));
        foreach (var file in Directory.EnumerateFiles(sourceDirectory).Where(f => IsCompanion(Path.GetFileName(f))).Order(PathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(targetDirectory, Path.GetFileName(file));
            if (File.Exists(target) || Directory.Exists(target))
            {
                continue; // companions never overwrite
            }

            try
            {
                if (comicsLeft)
                {
                    // Other comics still need the file in the download folder: copy it.
                    policy.EnsureAllowed(target, FileAccessKind.Create);
                    await _io.CopyFileAsync(file, target, cancellationToken).ConfigureAwait(false);
                    taken.Add(target);
                    continue;
                }

                var result = await changeLog.RecordMoveAsync(file, ChangeAction.MoveToLibrary, async () =>
                {
                    var (final, _) = await TransferAsync(file, target, keepBoth: false, cancellationToken).ConfigureAwait(false);
                    return FileResult.Ok(file, $"Companion file '{file}' moved to '{final}'") with { NewPath = final };
                }, cancellationToken).ConfigureAwait(false);
                if (result.Status == OperationStatus.Success && result.NewPath is not null)
                {
                    taken.Add(result.NewPath);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
            {
                System.Diagnostics.Trace.TraceWarning($"Companion file '{file}' was not taken along: {ex.Message}");
            }
        }

        return taken;
    }

    private async Task<List<string>> RemoveEmptyFoldersAsync(string startDirectory, LibraryFolderMap map, CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        var directory = startDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var location = policy.ToLocation(directory);
            if (location is null || !map.IsInDownloadArea(location) || map.Classify(location).Kind != LibraryFolderKind.None)
            {
                break; // never leave the download area and never remove a configured folder
            }

            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
            {
                break;
            }

            try
            {
                await fileOperations.DeleteAsync(directory, recursiveDirectory: false, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
            {
                break;
            }

            removed.Add(directory);
            directory = Path.GetDirectoryName(directory);
        }

        return removed;
    }

    // ------------------------------------------------------------------------------------------------------ undo

    /// <inheritdoc />
    public async Task<BatchResult> UndoAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var results = new List<FileResult>();
        if (changeLog is null)
        {
            return new BatchResult { Kind = BatchKind.MoveToLibrary, Files = [], Outcome = BatchOutcome.Failed, StartedUtc = started, FinishedUtc = started, Message = "The change log is not available." };
        }

        var entries = await changeLog.QueryAsync(new ChangeLogQuery
        {
            JobId = jobId,
            Actions = [ChangeAction.MoveToLibrary, ChangeAction.Other],
            States = [ChangeState.Done],
            Reverted = false,
            Limit = 100_000,
        }, cancellationToken).ConfigureAwait(false);
        var cancelled = false;
        foreach (var entry in entries.Where(e => e.Action == ChangeAction.MoveToLibrary || e.Message?.StartsWith(CopyMarker, StringComparison.Ordinal) == true).OrderByDescending(e => e.Id))
        {
            if (entry.Action == ChangeAction.Other)
            {
                // a copy that was made into the library (plan 11 11.3): take it out into the trash
                if (cancelled || cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    results.Add(FileResult.Fail(entry.Before.Path, OperationStatus.Cancelled, "Cancelled before the copy was removed"));
                    continue;
                }

                try
                {
                    var undone = await UndoCopyAsync(entry, jobId, cancellationToken).ConfigureAwait(false);
                    if (undone is { } value)
                    {
                        if (value.Result.Status == OperationStatus.Success)
                        {
                            await changeLog.MarkRevertedAsync([entry.Id], CancellationToken.None).ConfigureAwait(false);
                        }

                        results.Add(value.Result);
                    }
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    results.Add(FileResult.Fail(entry.Before.Path, OperationStatus.Cancelled, "Cancelled while the copy was removed"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
                {
                    results.Add(FileResult.Fail(entry.Before.Path, OperationStatus.WriteFailed, $"Cannot remove the copy '{entry.Before.Path}': {ex.Message}"));
                }

                continue;
            }

            var from = entry.After is null ? null : changeLog.ToFullPath(entry.After);
            var to = changeLog.ToFullPath(entry.Before);
            var label = from ?? entry.After?.Path ?? "?";
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results.Add(FileResult.Fail(label, OperationStatus.Cancelled, $"Cancelled before '{label}' was moved back"));
                continue;
            }

            if (from is null || to is null)
            {
                results.Add(OfflineBatchRunner.Skipped(label, $"'{label}' cannot be moved back: the share is unknown", "unknown-share"));
                continue;
            }

            if (!File.Exists(from) && !Directory.Exists(from))
            {
                results.Add(OfflineBatchRunner.Skipped(from, $"'{from}' cannot be moved back: it no longer exists", "missing"));
                continue;
            }

            if (File.Exists(to) || Directory.Exists(to))
            {
                results.Add(OfflineBatchRunner.Skipped(from, $"'{from}' was not moved back: '{to}' is occupied", "conflict"));
                continue;
            }

            try
            {
                await using var sourceLock = await locks.AcquireAsync(Path.GetFullPath(from), cancellationToken).ConfigureAwait(false);
                var result = await changeLog.RecordMoveAsync(from, ChangeAction.Restore, async () =>
                {
                    var moved = await fileOperations.MoveAsync(from, to, ConflictPolicy.Fail, cancellationToken).ConfigureAwait(false);
                    events.Publish(new FileEvent(FileEventKind.Moved, from, moved.FinalPath));
                    return FileResult.Ok(from, $"Moved '{from}' back to '{moved.FinalPath}'") with { NewPath = moved.FinalPath };
                }, cancellationToken).ConfigureAwait(false);
                if (result.Status == OperationStatus.Success)
                {
                    await changeLog.MarkRevertedAsync([entry.Id], CancellationToken.None).ConfigureAwait(false);
                }

                results.Add(result);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                results.Add(FileResult.Fail(from, OperationStatus.Cancelled, $"Cancelled while '{from}' was moved back"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
            {
                results.Add(FileResult.Fail(from, OperationStatus.WriteFailed, $"Cannot move '{from}' back to '{to}': {ex.Message}"));
            }
        }

        if (!cancelled)
        {
            // plan 12 12.3: folders the job created in the library go again once they are empty
            await RemoveCreatedFoldersAsync(entries, cancellationToken).ConfigureAwait(false);
        }

        var outcome = cancelled ? BatchOutcome.Cancelled : results.All(r => r.Status is OperationStatus.Success or OperationStatus.Skipped) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors;
        return new BatchResult { Kind = BatchKind.MoveToLibrary, Files = results, Outcome = outcome, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow };
    }

    // ------------------------------------------------------------------------------------------- after auto-tag

    /// <inheritdoc />
    public async Task<FilingAfterTagResult> FileAfterTaggingAsync(BatchResult tagged, TaggingContext context, Guid? jobId, CancellationToken cancellationToken, string generalChoice = GeneralLibraryChoices.ByField)
    {
        ArgumentNullException.ThrowIfNull(tagged);
        ArgumentNullException.ThrowIfNull(context);
        var candidates = tagged.Files.Where(f => f.Status == OperationStatus.Success && f.Detail is not "dry-run").Select(f => f.NewPath ?? f.Path).ToList();
        if (candidates.Count == 0 || cancellationToken.IsCancellationRequested)
        {
            return new FilingAfterTagResult(tagged, 0, 0, null);
        }

        var preview = await PreviewAsync(candidates, new FilingRequest { Context = context, GeneralChoice = generalChoice, Options = LibraryFilingOptions.FromSettings(context.Settings.Library ?? new LibrarySettings(), folderEntry: false) with { Mode = FilingMode.Files } }, cancellationToken).ConfigureAwait(false);
        // Only ready files without any conflict are filed; the rest stays where it is (the user sees why in the result).
        var approved = preview with { Rows = [.. preview.Rows.Select(r => r with { Selected = r.Selected && r.CanRun && r.Conflict == FilingConflict.None && r.Ready })] };
        var filedByCurrent = new Dictionary<string, FileResult>(StringComparer.Ordinal);
        Guid? filingJob = null;
        if (approved.Selected.Any())
        {
            var run = await RunAsync(approved, new FilingRunOptions { Context = context, JobId = jobId }, null, cancellationToken).ConfigureAwait(false);
            filingJob = run.JobId;
            foreach (var file in run.Batch.Files)
            {
                filedByCurrent.TryAdd(file.Path, file);
            }
        }

        var rowsByPath = approved.Rows.ToDictionary(r => r.Source, StringComparer.Ordinal);
        var files = new List<FileResult>(tagged.Files.Count);
        int filed = 0, notFiled = 0;
        foreach (var file in tagged.Files)
        {
            if (file.Status != OperationStatus.Success || file.Detail is "dry-run")
            {
                files.Add(file);
                continue;
            }

            var current = file.NewPath ?? file.Path;
            if (filedByCurrent.TryGetValue(current, out var step) && step.Status == OperationStatus.Success && step.NewPath is not null && step.Detail is not "unchanged")
            {
                filed++;
                files.Add(file with { NewPath = step.NewPath, Message = (file.Message is null ? "" : file.Message + " ") + $"Filed to '{step.NewPath}'." });
                continue;
            }

            notFiled++;
            var reason = rowsByPath.TryGetValue(current, out var row) && !row.Selected ? WhyNotFiled(row) : step?.Message ?? "not part of the filing preview";
            files.Add(file with { Warnings = [.. file.Warnings, $"Not filed into the library: {reason}"] });
        }

        return new FilingAfterTagResult(tagged with { Files = files }, filed, notFiled, filingJob);
    }

    private static string WhyNotFiled(FilingRow row)
    {
        if (row.Undecided)
        {
            return "no library was chosen for files of general folders";
        }

        if (!row.Ready)
        {
            return "required fields are missing (" + string.Join(", ", row.MissingFields) + ")";
        }

        if (row.Error is not null)
        {
            return row.Error;
        }

        if (row.AlreadyInPlace)
        {
            return "the file already is at its target";
        }

        return row.Conflict switch
        {
            FilingConflict.Duplicate => "the target exists and is the same file (duplicate)",
            FilingConflict.Different => "the target already exists",
            _ => "not selected",
        };
    }

    // ------------------------------------------------------------------------------------------------- folders

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> CollectComicFilesAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var files = new List<string>();
        await foreach (var item in scanner.ScanAsync([folder], new ScanOptions { Recursive = true }, cancellationToken).ConfigureAwait(false))
        {
            if (item.Error is null)
            {
                files.Add(item.Path);
            }
        }

        files.Sort(NaturalPathComparer.Instance);
        return files;
    }
}

/// <summary>File system seam of the filing service (volume check and the copy of the cross-volume route); replaced in tests.</summary>
public interface IFilingIo
{
    /// <summary>True if moving <paramref name="source"/> to <paramref name="destination"/> stays on one volume (rename instead of copy).</summary>
    bool IsSameVolume(string source, string destination);

    /// <summary>Copies a file to a NEW path (fails if it exists).</summary>
    Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken);

    /// <summary>True for a symbolic link, junction or other reparse point (never followed when a whole folder is taken along).</summary>
    bool IsLink(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Full paths of the entries (files and folders) directly inside a folder. May throw <see cref="UnauthorizedAccessException"/> or <see cref="IOException"/>.</summary>
    IReadOnlyList<string> ListEntries(string directory) => Directory.GetFileSystemEntries(directory);
}

/// <summary>Default <see cref="IFilingIo"/>.</summary>
public sealed class FilingIo : IFilingIo
{
    /// <inheritdoc />
    public bool IsSameVolume(string source, string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true; // POSIX: the move is tried first and falls back to the verified copy when the OS refuses
        }

        return string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(destination)), StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024, FileOptions.Asynchronous);
        await input.CopyToAsync(output, 256 * 1024, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }
}
