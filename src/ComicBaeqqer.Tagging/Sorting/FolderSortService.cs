using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Sorting;

/// <summary>
/// Default <see cref="IFolderSortService"/> (docs/plans/14-nach-tags-einsortieren.md, package S1). The folder comes from the folder
/// template via <see cref="IFileRenamer.DetermineName"/> (<c>MoveOnly</c>: folder parts plus the original name, cleaned like a
/// rename; "also rename": the file name from the rename template without its folder parts). Moves use the safe transfer of the library filing
/// (<see cref="FilingSupport"/>), are logged as <see cref="ChangeAction.SortIntoFolder"/> under one job id and published as
/// <see cref="FileEventKind.Moved"/>; created folders are logged with <see cref="FolderMarker"/> so that the undo removes them again.
/// </summary>
public sealed class FolderSortService : IFolderSortService
{
    /// <summary>Message of the change log entry of a folder the sorting created (the undo removes it again once it is empty).</summary>
    public const string FolderMarker = "[sort-folder]";

    private readonly ITaggingService _tagging;
    private readonly IFileRenamer _renamer;
    private readonly IFileAccessPolicy _policy;
    private readonly IFileEventBus _events;
    private readonly IPathLockProvider _locks;
    private readonly IChangeLog? _changeLog;
    private readonly FilingSupport _support;

    /// <summary>Creates the service.</summary>
    public FolderSortService(
        ITaggingService tagging,
        IFileRenamer renamer,
        IFileAccessPolicy policy,
        ISafeFileOperations fileOperations,
        IPathLockProvider locks,
        IFileEventBus events,
        IFilingIo? io = null,
        IChangeLog? changeLog = null)
    {
        _tagging = tagging;
        _renamer = renamer;
        _policy = policy;
        _events = events;
        _locks = locks;
        _changeLog = changeLog;
        _support = new FilingSupport(policy, fileOperations, locks, events, io ?? new FilingIo(), changeLog);
    }

    /// <summary>True for the change log entry of a folder the sorting created.</summary>
    public static bool IsCreatedFolderEntry(ChangeLogEntry entry) => FilingSupport.IsCreatedFolderEntry(entry, FolderMarker);

    // ---------------------------------------------------------------------------------------------------------- preview

    /// <inheritdoc />
    public Task<FolderSortPlan> PreviewAsync(FolderSortRequest request, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "foldersort preview",
            _ => PreviewCoreAsync(request, cancellationToken),
            (scope, plan) =>
            {
                scope.Tag("rows.total", plan.Rows.Count);
                scope.Tag("rows.moving", plan.MovingCount);
                scope.Complete(plan.TemplateError is null ? OperationScope.Ok : OperationScope.Failed, "template-error");
            });

    /// <inheritdoc />
    public Task<FolderSortRunResult> ExecuteAsync(FolderSortPlan plan, Guid jobId, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "foldersort execute",
            scope =>
            {
                scope.Tag("job.id", jobId.ToString());
                scope.Tag("files.requested", plan?.MovingCount ?? 0);
                return ExecuteCoreAsync(plan!, jobId, progress, cancellationToken);
            },
            (scope, result) =>
            {
                scope.Tag("files.moved", result.Moved);
                scope.Tag("files.removed_folders", result.RemovedFolders.Count);
                BatchTelemetry.Describe(scope, result.Batch);
            });

    /// <inheritdoc />
    public Task<BatchResult> UndoAsync(Guid jobId, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "foldersort undo",
            scope =>
            {
                scope.Tag("job.id", jobId.ToString());
                return UndoCoreAsync(jobId, cancellationToken);
            },
            BatchTelemetry.Describe);

    /// <inheritdoc />
    public Task<FolderSortAfterTagResult> SortAfterTaggingAsync(BatchResult afterLibrary, TaggingContext context, Guid? jobId, CancellationToken cancellationToken, IReadOnlyCollection<string>? filedIntoLibrary = null)
        => OperationScope.TraceAsync(
            "foldersort after autotag",
            _ => SortAfterTaggingCoreAsync(afterLibrary, context, jobId, cancellationToken, filedIntoLibrary),
            (scope, result) =>
            {
                scope.Tag("files.sorted", result.Sorted);
                scope.Tag("files.already_sorted", result.AlreadySorted);
                scope.Tag("files.not_sorted", result.NotSorted);
                if (result.JobId is { } id)
                {
                    scope.Tag("job.id", id.ToString());
                }
            });

    private async Task<FolderSortPlan> PreviewCoreAsync(FolderSortRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Paths);
        var settings = request.Context.Settings;
        var sort = settings.FolderSort ?? new FolderSortSettings();
        var map = new LibraryFolderMap(settings.Library);
        var folderTemplate = string.IsNullOrWhiteSpace(request.FolderTemplate) ? sort.EffectiveTemplate(settings.Library) : request.FolderTemplate.Trim();
        var renameTemplate = string.IsNullOrWhiteSpace(request.RenameTemplate) ? settings.FileRename.Template : request.RenameTemplate.Trim();
        var required = request.RequiredFields is null ? FilingFields.Clean(sort.RequiredFields) : FilingFields.Clean(request.RequiredFields);
        var matcher = new FolderNameMatcher();
        var rows = new List<FolderSortRow>(request.Paths.Count);
        var claimed = new HashSet<string>(FilingSupport.PathComparer);
        TemplateErrorInfo? templateError = null;
        foreach (var path in request.Paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (row, error) = await PreviewOneAsync(path, request, map, folderTemplate, renameTemplate, required, matcher, cancellationToken).ConfigureAwait(false);
            templateError ??= error;
            if (row.Target is not null && row.Status is (FolderSortStatus.WillMove or FolderSortStatus.SimilarFolder) && !claimed.Add(row.Target))
            {
                // Two files with the same target: the later one is a conflict (skip or number).
                row = Conflict(row, request);
            }
            else if (row.Target is not null && row.Status == FolderSortStatus.TargetExists)
            {
                claimed.Add(row.Target);
            }

            rows.Add(row);
        }

        return new FolderSortPlan
        {
            Rows = rows,
            Context = request.Context,
            FolderTemplate = folderTemplate,
            TemplateError = templateError?.Message,
            TemplateErrorDetail = templateError,
            AlsoRename = request.AlsoRename,
            RemoveEmptyFolders = request.RemoveEmptyFolders ?? sort.RemoveEmptyFolders,
        };
    }

    private static FolderSortRow Conflict(FolderSortRow row, FolderSortRequest request)
    {
        var choice = request.ConflictChoices is not null && request.ConflictChoices.TryGetValue(row.Source, out var chosen) ? chosen : FolderSortConflictChoice.Skip;
        var conflict = row with { Status = FolderSortStatus.TargetExists, ConflictChoice = choice };
        return conflict with { Selected = conflict.CanRun };
    }

    private async Task<(FolderSortRow Row, TemplateErrorInfo? TemplateError)> PreviewOneAsync(
        string path,
        FolderSortRequest request,
        LibraryFolderMap map,
        string folderTemplate,
        string renameTemplate,
        IReadOnlyList<string> required,
        FolderNameMatcher matcher,
        CancellationToken cancellationToken)
    {
        FolderSortRow Failed(FolderSortErrorKind kind, string error, string? baseFolder = null) =>
            new() { Source = path, Status = FolderSortStatus.Error, ErrorKind = kind, Error = error, BaseFolder = baseFolder };

        if (OfflineBatchRunner.IsMissing(path))
        {
            return (Failed(FolderSortErrorKind.NotFound, "File not found"), null);
        }

        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        GenericMetadata metadata;
        try
        {
            var read = await _tagging.ReadLocalMetadataAsync(path, request.Context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
            if (OfflineBatchRunner.ReadProblem(path, read) is { } problem)
            {
                return (Failed(FolderSortErrorKind.ReadFailed, problem.Message ?? $"Cannot read '{path}'"), null);
            }

            metadata = read.Metadata;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (Failed(FolderSortErrorKind.ReadFailed, $"Cannot read '{path}': {ex.Message}"), null);
        }

        var (baseFolder, baseError) = ResolveBase(full, request, map);
        if (baseFolder is null)
        {
            return (Failed(FolderSortErrorKind.BaseNotWritable, baseError ?? "The base folder cannot be determined"), null);
        }

        var sourceCheck = _policy.Check(full, FileAccessKind.Delete);
        if (!sourceCheck.Allowed)
        {
            return (Failed(FolderSortErrorKind.SourceNotWritable, $"The file cannot be moved: {sourceCheck.DenialReason}", baseFolder), null);
        }

        var missing = LibraryFilingService.MissingFields(metadata, required);
        if (missing.Count > 0)
        {
            return (new FolderSortRow { Source = path, Status = FolderSortStatus.MissingData, BaseFolder = baseFolder, MissingFields = missing }, null);
        }

        // ---- folder parts (and the file name) from the template, cleaned like a rename
        var fileName = Path.GetFileName(full);
        var extension = Directory.Exists(full) ? "" : Path.GetExtension(full);
        var options = request.Context.Settings.FileRename.ToRenamerOptions(folderTemplate) with { Move = true, MoveOnly = true };
        RenameNameResult name;
        string newName;
        try
        {
            name = _renamer.DetermineName(metadata, fileName, extension, options);
            newName = name.RelativePath.Split('/')[^1];
            if (request.AlsoRename)
            {
                // "Dabei auch umbenennen": only the file name of the rename template (its folder parts would nest a second time).
                var renameOptions = request.Context.Settings.FileRename.ToRenamerOptions(renameTemplate) with { Move = false, MoveOnly = false };
                newName = _renamer.DetermineName(metadata, fileName, extension, renameOptions).RelativePath;
            }
        }
        catch (TemplateException ex)
        {
            return (Failed(FolderSortErrorKind.TemplateInvalid, $"The template is invalid: {ex.Message}", baseFolder), TemplateErrorInfo.From(ex));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (Failed(FolderSortErrorKind.TemplateInvalid, $"Cannot build the folder name: {ex.Message}", baseFolder), null);
        }

        var parts = name.RelativePath.Split('/');
        var folders = parts[..^1].Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (folders.Count == 0)
        {
            return (new FolderSortRow { Source = path, Status = FolderSortStatus.MissingData, BaseFolder = baseFolder, EmptyFolderName = true }, null);
        }

        var sourceFolder = Path.GetDirectoryName(full)!;
        string relative;
        var newFolders = new List<string>();
        IReadOnlyList<string> similar = [];
        string? usedSimilar = null;
        if (string.Equals(sourceFolder, baseFolder, FilingSupport.PathComparison) && EndsWithFolders(sourceFolder, folders))
        {
            // The base is the file's own folder and that folder already is the sorted one (e.g. "Batman/batman_01.cbz" with "{series}"):
            // never "Batman/Batman/...".
            relative = newName;
            baseFolder = sourceFolder;
        }
        else
        {
            var merged = MergeIntoExisting(baseFolder, folders, matcher, request, path, newFolders);
            relative = string.Join('/', merged.Folders.Append(newName));
            similar = merged.Similar;
            usedSimilar = merged.UsedSimilar;
        }

        var target = _renamer.ResolveTarget(full, new RenameNameResult(relative, name.Warnings), baseFolder, move: true);
        if (target.Error is not null || target.TargetPath is null)
        {
            return (Failed(FolderSortErrorKind.InvalidTarget, target.Error ?? "The target cannot be determined", baseFolder), null);
        }

        var row = new FolderSortRow
        {
            Source = path,
            BaseFolder = baseFolder,
            Target = target.TargetPath,
            NewFolders = newFolders,
            SimilarFolders = similar,
            UsedSimilarFolder = usedSimilar,
        };
        if (target.Unchanged || (string.Equals(target.TargetPath, full, FilingSupport.PathComparison) && !target.CaseOnly))
        {
            return (row with { Status = FolderSortStatus.AlreadySorted, Target = full, NewFolders = [] }, null);
        }

        if (target.Conflict && !target.CaseOnly)
        {
            return (Conflict(row, request), null);
        }

        var status = similar.Count > 0 ? FolderSortStatus.SimilarFolder : FolderSortStatus.WillMove;
        return (row with { Status = status, Selected = true }, null);
    }

    // The base folder by the request (plan 14 14.1); the root of a share is valid ("write into this folder" check of plan 12).
    private (string? Folder, string? Error) ResolveBase(string full, FolderSortRequest request, LibraryFolderMap map)
    {
        string candidate;
        switch (request.BaseFolder)
        {
            case FolderSortBase.Custom:
                if (string.IsNullOrWhiteSpace(request.CustomBaseFolder))
                {
                    return (null, "No base folder was chosen");
                }

                candidate = request.CustomBaseFolder.Trim();
                break;

            case FolderSortBase.OwnFolder:
                candidate = Path.GetDirectoryName(full)!;
                break;

            default:
                var location = _policy.ToLocation(full);
                var role = map.DownloadFolderOf(location)?.Folder ?? map.TargetFolderOf(location);
                if (role is not null)
                {
                    var resolved = _policy.ResolveWritableDirectory(role);
                    return resolved.Allowed && resolved.FullPath is not null && Directory.Exists(resolved.FullPath)
                        ? (Trim(resolved.FullPath), null)
                        : (null, $"The base folder '{role}' is not writable: {resolved.DenialReason ?? "it does not exist"}");
                }

                candidate = Path.GetDirectoryName(full)!;
                break;
        }

        var check = _policy.CheckWritableDirectory(candidate);
        if (!check.Allowed || check.FullPath is null)
        {
            return (null, $"The base folder '{candidate}' is not writable: {check.DenialReason}");
        }

        return Directory.Exists(check.FullPath) ? (Trim(check.FullPath), null) : (null, $"The base folder '{candidate}' does not exist");
    }

    private static string Trim(string folder)
    {
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 || trimmed.EndsWith(':') ? folder : trimmed; // keep "C:\" and "/"
    }

    // True if the last folders of the path are the given ones (names compared normalised, case ignored).
    private static bool EndsWithFolders(string folder, IReadOnlyList<string> folders)
    {
        var current = folder;
        for (var i = folders.Count - 1; i >= 0; i--)
        {
            var name = Path.GetFileName(current);
            if (string.IsNullOrEmpty(name) || !FolderNameMatcher.SameName(name, folders[i]))
            {
                return false;
            }

            current = Path.GetDirectoryName(current);
            if (current is null)
            {
                return i == 0;
            }
        }

        return true;
    }

    // Maps the folder parts onto existing folders below the base (same normalised name = that folder, in its spelling); at the first
    // folder that does not exist, similar folders are collected as suggestions (or the chosen one is used).
    private static (List<string> Folders, IReadOnlyList<string> Similar, string? UsedSimilar) MergeIntoExisting(
        string baseFolder,
        IReadOnlyList<string> folders,
        FolderNameMatcher matcher,
        FolderSortRequest request,
        string source,
        List<string> newFolders)
    {
        var result = new List<string>(folders.Count);
        var current = baseFolder;
        var exists = true;
        IReadOnlyList<string> similar = [];
        string? used = null;
        foreach (var component in folders)
        {
            if (exists)
            {
                var match = matcher.FindExisting(current, component);
                if (match is not null)
                {
                    result.Add(match);
                    current = Path.Combine(current, match);
                    continue;
                }

                exists = false;
                if (request.SuggestSimilarFolders)
                {
                    var parent = current;
                    var candidates = matcher.FindSimilar(parent, component).Select(c => Path.Combine(parent, c)).ToList();
                    if (candidates.Count > 0)
                    {
                        if (request.SimilarChoices is not null && request.SimilarChoices.TryGetValue(source, out var chosen)
                            && candidates.FirstOrDefault(c => string.Equals(c, chosen?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), FilingSupport.PathComparison)) is { } pick)
                        {
                            used = pick;
                            result.Add(Path.GetFileName(pick));
                            current = pick;
                            exists = true;
                            continue;
                        }

                        similar = candidates;
                    }
                }
            }

            result.Add(component);
            current = Path.Combine(current, component);
            newFolders.Add(current);
        }

        return (result, similar, used);
    }

    // -------------------------------------------------------------------------------------------------------- execute

    private async Task<FolderSortRunResult> ExecuteCoreAsync(FolderSortPlan plan, Guid jobId, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var map = new LibraryFolderMap(plan.Context.Settings.Library);
        var rows = new Dictionary<string, FolderSortRow>(StringComparer.Ordinal);
        foreach (var row in plan.Rows)
        {
            rows.TryAdd(row.Source, row);
        }

        var moved = new List<string>();
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        var batch = await OfflineBatchRunner.RunAsync(BatchKind.SortIntoFolder, [.. rows.Keys], progress, cancellationToken, "Sorting", async path =>
        {
            var result = await SortOneAsync(rows[path], plan.Context.DryRun, map, jobId, cancellationToken).ConfigureAwait(false);
            if (result.Status == OperationStatus.Success && result.Detail is not ("unchanged" or "dry-run"))
            {
                moved.Add(Path.GetDirectoryName(Path.GetFullPath(path))!);
            }

            return result;
        }).ConfigureAwait(false);

        var removed = new List<string>();
        if (plan.RemoveEmptyFolders && !plan.Context.DryRun)
        {
            var keep = plan.Rows.Select(r => r.BaseFolder).Concat(plan.Rows.Select(r => r.TargetFolder)).OfType<string>().Distinct(FilingSupport.PathComparer).ToList();
            foreach (var directory in moved.Distinct(FilingSupport.PathComparer))
            {
                // Not cancellable: after a cancel the folders the moved files left still go (a cancel never throws out of the job, GD-27).
                removed.AddRange(await _support.RemoveEmptyFoldersUpwardsAsync(directory, d => MayRemove(d, map, keep), CancellationToken.None).ConfigureAwait(false));
            }
        }

        foreach (var directory in removed)
        {
            _events.Publish(new FileEvent(FileEventKind.Deleted, directory));
        }

        return new FolderSortRunResult(batch, jobId, removed);
    }

    // Never a share root, a configured download/target folder, a base folder or a target folder of the run (or a folder above one).
    private bool MayRemove(string directory, LibraryFolderMap map, IReadOnlyList<string> keep)
    {
        var location = _policy.ToLocation(directory);
        if (location is null || location.RelativePath.Length == 0 || map.Classify(location).Kind != LibraryFolderKind.None)
        {
            return false;
        }

        return !keep.Any(k => FilingSupport.IsSameOrBelow(directory, k));
    }

    private async Task<FileResult> SortOneAsync(FolderSortRow row, bool dryRun, LibraryFolderMap map, Guid jobId, CancellationToken cancellationToken)
    {
        var path = row.Source;
        switch (row.Status)
        {
            case FolderSortStatus.AlreadySorted:
                return FileResult.Ok(path, $"'{path}' already is in its folder") with { Detail = "unchanged", NewPath = path };
            case FolderSortStatus.MissingData:
                return OfflineBatchRunner.Skipped(path, $"'{path}' was not sorted: data are missing", "missing-data");
            case FolderSortStatus.Error:
                return OfflineBatchRunner.Skipped(path, $"'{path}' cannot be sorted: {row.Error}", "target-error");
        }

        if (row.Status == FolderSortStatus.TargetExists && !row.CanRun)
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' was not sorted: '{row.Target}' already exists", "conflict");
        }

        if (!row.Selected || !row.CanRun)
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' was not selected", "not-selected");
        }

        var desired = row.Target!;
        if (dryRun)
        {
            return OfflineBatchRunner.Skipped(path, $"Dry run: '{path}' would be sorted to '{desired}'", "dry-run") with { NewPath = desired };
        }

        await using var sourceLock = await _locks.AcquireAsync(Path.GetFullPath(path), cancellationToken).ConfigureAwait(false);
        if (OfflineBatchRunner.IsMissing(path))
        {
            return OfflineBatchRunner.Missing(path);
        }

        var keepBoth = row.ConflictChoice == FolderSortConflictChoice.Number;
        var caseOnly = string.Equals(Path.GetFullPath(path), desired, StringComparison.OrdinalIgnoreCase);
        if (!keepBoth && !caseOnly && (File.Exists(desired) || Directory.Exists(desired)))
        {
            // Re-check at execution time: the preview may be stale. Never overwrite.
            return OfflineBatchRunner.Skipped(path, $"'{path}' was not sorted: '{desired}' already exists", "conflict");
        }

        try
        {
            await _support.RecordNewFoldersAsync(Path.GetDirectoryName(desired)!, map, jobId, FolderMarker, cancellationToken).ConfigureAwait(false);
            return await _changeLog.RecordMoveAsync(path, ChangeAction.SortIntoFolder, async () =>
            {
                try
                {
                    var (final, copied) = await _support.TransferAsync(path, desired, keepBoth, cancellationToken).ConfigureAwait(false);
                    _events.Publish(new FileEvent(FileEventKind.Moved, path, final));
                    var how = copied ? "copied, verified and removed" : "moved";
                    return FileResult.Ok(path, $"Sorted '{path}' into '{final}' ({how})") with
                    {
                        NewPath = final,
                        Detail = !string.Equals(final, desired, StringComparison.Ordinal) ? "conflict-renamed" : null,
                    };
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
                {
                    return ex is IOException && ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase)
                        ? OfflineBatchRunner.Skipped(path, $"'{path}' was not sorted: '{desired}' already exists", "conflict")
                        : FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot sort '{path}' into '{desired}', the file was left untouched: {ex.Message}");
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot sort '{path}' into '{desired}': {ex.Message}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------ undo

    private async Task<BatchResult> UndoCoreAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        if (_changeLog is null)
        {
            return new BatchResult { Kind = BatchKind.SortIntoFolder, Files = [], Outcome = BatchOutcome.Failed, StartedUtc = started, FinishedUtc = started, Message = "The change log is not available." };
        }

        var entries = await QueryAsync(jobId, cancellationToken).ConfigureAwait(false);
        var results = new List<FileResult>();
        var cancelled = false;
        foreach (var entry in entries.Where(e => e.Action == ChangeAction.SortIntoFolder).OrderByDescending(e => e.Id))
        {
            var label = (entry.After is null ? null : _changeLog.ToFullPath(entry.After)) ?? entry.After?.Path ?? "?";
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results.Add(FileResult.Fail(label, OperationStatus.Cancelled, $"Cancelled before '{label}' was moved back"));
                continue;
            }

            try
            {
                results.Add(await _support.MoveBackAsync(entry, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                results.Add(FileResult.Fail(label, OperationStatus.Cancelled, $"Cancelled while '{label}' was moved back"));
            }
        }

        if (!cancelled)
        {
            await _support.RemoveCreatedFoldersAsync(entries, FolderMarker, cancellationToken).ConfigureAwait(false);
        }

        var outcome = cancelled ? BatchOutcome.Cancelled : results.All(r => r.Status is OperationStatus.Success or OperationStatus.Skipped) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors;
        return new BatchResult { Kind = BatchKind.SortIntoFolder, Files = results, Outcome = outcome, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow };
    }

    /// <inheritdoc />
    public async Task<bool> HasSortMovesAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (_changeLog is null)
        {
            return false;
        }

        var entries = await QueryAsync(jobId, cancellationToken).ConfigureAwait(false);
        return entries.Any(e => e.Action == ChangeAction.SortIntoFolder);
    }

    private Task<IReadOnlyList<ChangeLogEntry>> QueryAsync(Guid jobId, CancellationToken cancellationToken) =>
        _changeLog!.QueryAsync(new ChangeLogQuery
        {
            JobId = jobId,
            Actions = [ChangeAction.SortIntoFolder, ChangeAction.Other],
            States = [ChangeState.Done],
            Reverted = false,
            Limit = 100_000,
        }, cancellationToken);

    // --------------------------------------------------------------------------------------------------- after auto-tag

    private async Task<FolderSortAfterTagResult> SortAfterTaggingCoreAsync(BatchResult afterLibrary, TaggingContext context, Guid? jobId, CancellationToken cancellationToken, IReadOnlyCollection<string>? filedIntoLibrary = null)
    {
        ArgumentNullException.ThrowIfNull(afterLibrary);
        ArgumentNullException.ThrowIfNull(context);
        var filed = new HashSet<string>((filedIntoLibrary ?? []).Select(Path.GetFullPath), FilingSupport.PathComparer);
        bool IsCandidate(FileResult f) => f.Status == OperationStatus.Success && f.Detail is not "dry-run" && !filed.Contains(Path.GetFullPath(f.NewPath ?? f.Path));
        var candidates = afterLibrary.Files.Where(IsCandidate).Select(f => f.NewPath ?? f.Path).Distinct(StringComparer.Ordinal).ToList();
        if (candidates.Count == 0 || cancellationToken.IsCancellationRequested)
        {
            return new FolderSortAfterTagResult(afterLibrary, 0, 0, 0, [], null);
        }

        // No questions in the automatic mode: rule base folder, only folders with the same name, conflicts skipped.
        var plan = await PreviewAsync(new FolderSortRequest { Paths = candidates, Context = context, BaseFolder = FolderSortBase.Auto, SuggestSimilarFolders = false }, cancellationToken).ConfigureAwait(false);
        plan = plan with { Rows = [.. plan.Rows.Select(r => r with { Selected = r.Selected && r.Status == FolderSortStatus.WillMove })] };
        var steps = new Dictionary<string, FileResult>(StringComparer.Ordinal);
        Guid? sortJob = null;
        if (plan.Selected.Any())
        {
            var run = await ExecuteAsync(plan, jobId ?? Guid.NewGuid(), null, cancellationToken).ConfigureAwait(false);
            sortJob = run.JobId;
            foreach (var file in run.Batch.Files)
            {
                steps.TryAdd(file.Path, file);
            }
        }

        var rows = new Dictionary<string, FolderSortRow>(StringComparer.Ordinal);
        foreach (var row in plan.Rows)
        {
            rows.TryAdd(row.Source, row);
        }

        var files = new List<FileResult>(afterLibrary.Files.Count);
        var skipped = new List<FolderSortSkippedFile>();
        int sorted = 0, already = 0;
        foreach (var file in afterLibrary.Files)
        {
            if (!IsCandidate(file))
            {
                files.Add(file);
                continue;
            }

            var current = file.NewPath ?? file.Path;
            rows.TryGetValue(current, out var row);
            if (steps.TryGetValue(current, out var step) && step.Status == OperationStatus.Success && step.NewPath is not null && step.Detail is not ("unchanged" or "dry-run"))
            {
                sorted++;
                files.Add(file with { NewPath = step.NewPath, Message = (file.Message is null ? "" : file.Message + " ") + $"Sorted into '{Path.GetDirectoryName(step.NewPath)}'." });
                continue;
            }

            if (row?.Status == FolderSortStatus.AlreadySorted)
            {
                already++;
                files.Add(file);
                continue;
            }

            var reason = row is not null && row.Status != FolderSortStatus.WillMove ? FolderSortText.Reason(row) : FolderSortText.StepReason(step);
            skipped.Add(new FolderSortSkippedFile(current, reason));
            var english = row?.Error ?? step?.Message ?? row?.Status.ToString() ?? "not part of the sorting preview";
            files.Add(file with { Warnings = [.. file.Warnings, $"Not sorted into a folder: {english}"] });
        }

        return new FolderSortAfterTagResult(afterLibrary with { Files = files }, sorted, already, skipped.Count, skipped, sortJob);
    }
}
