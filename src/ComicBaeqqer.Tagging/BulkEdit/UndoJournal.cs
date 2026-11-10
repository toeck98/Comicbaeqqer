using System.Collections.Concurrent;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;

namespace ComicBaeqqer.Tagging.BulkEdit;

/// <summary>
/// Default <see cref="IUndoJournal"/>: a VIEW on the <see cref="IChangeLog"/> (plan 07 7.1 "ersetzt die Rückgängig-Funktion der
/// Massenbearbeitung"). The bulk edit's writes are recorded by the tagging service with the job id (byte-exact original tag files, file
/// version after the write); undoing a job restores these originals, asks if a file changed since, follows files moved or renamed since
/// (path history of the change log) and records the restore itself as a change (<see cref="ChangeAction.Restore"/>). Retention and size
/// limits are those of the change log (<c>AppSettings.History</c>); <see cref="CleanupAsync"/> therefore has nothing of its own to do.
/// </summary>
public sealed class UndoJournal : IUndoJournal
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ConcurrentDictionary<Guid, bool> _canUndo = new();

    /// <summary>Creates the journal (no I/O).</summary>
    public UndoJournal(IChangeLog changeLog, IComicArchiveFactory archives)
    {
        ChangeLog = changeLog;
        Archives = archives;
        changeLog.Changed += _canUndo.Clear;
    }

    /// <summary>The change log the journal is a view on.</summary>
    public IChangeLog ChangeLog { get; }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <inheritdoc />
    public async Task RecordAsync(Guid jobId, UndoEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        var blobs = entry.OriginalEntryBytes is { } bytes
            ? new[] { new ChangeBlobInput(ChangeBlobKind.OriginalTags, entry.FormatId, ChangeLogRecording.RawName(entry.FormatId), bytes) }
            : [];
        var handle = await ChangeLog.BeginAsync(new ChangeLogRequest
        {
            Action = ChangeAction.BulkEdit,
            PathBefore = entry.Path,
            FormatId = entry.FormatId,
            Formats = [entry.FormatId],
            JobId = jobId,
            Blobs = blobs,
        }, cancellationToken).ConfigureAwait(false);
        if (entry.VersionAfterEdit is { } version)
        {
            await ChangeLog.CompleteAsync(handle, new ChangeLogCompletion { VersionAfter = version }, cancellationToken).ConfigureAwait(false);
        }

        _canUndo[jobId] = true;
    }

    /// <inheritdoc />
    public Task SetVersionAfterEditAsync(Guid jobId, string path, FileVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(version);
        return ChangeLog.SetVersionAfterAsync(jobId, path, version, cancellationToken);
    }

    /// <inheritdoc />
    public bool CanUndo(Guid jobId)
    {
        if (_canUndo.TryGetValue(jobId, out var cached))
        {
            return cached;
        }

        try
        {
            var entries = ChangeLog.QueryAsync(new ChangeLogQuery { JobId = jobId, Reverted = false, Limit = 50 }, CancellationToken.None).GetAwaiter().GetResult();
            var result = entries.Any(e => e.RevertedUtc is null && e.Action != ChangeAction.Restore);
            _canUndo[jobId] = result;
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private sealed record Item(ChangeLogEntry Entry, string CurrentPath);

    private sealed record RestorePlan(string Path, List<Item> Items, FileVersion Version, bool Changed);

    /// <inheritdoc />
    public Task<UndoResult> UndoAsync(Guid jobId, Func<IReadOnlyList<string>, Task<bool>> confirmChanged, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
        => ComicBaeqqer.Core.Diagnostics.OperationScope.TraceAsync(
            "undo bulkedit",
            scope =>
            {
                scope.Tag("job.id", jobId.ToString());
                return UndoCoreAsync(jobId, confirmChanged, progress, cancellationToken);
            },
            (scope, result) =>
            {
                var failed = result.Results.Count(r => r.Status.IsFailure());
                scope.Tag("files.processed", result.Results.Count);
                scope.Tag("files.failed", failed);
                scope.Complete(
                    result.Results.Count > 0 && failed == result.Results.Count ? ComicBaeqqer.Core.Diagnostics.OperationScope.Failed
                    : result.Results.Any(r => r.Status == OperationStatus.Cancelled) ? ComicBaeqqer.Core.Diagnostics.OperationScope.Cancelled
                    : ComicBaeqqer.Core.Diagnostics.OperationScope.Ok,
                    "files-failed");
            });

    private async Task<UndoResult> UndoCoreAsync(Guid jobId, Func<IReadOnlyList<string>, Task<bool>> confirmChanged, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmChanged);
        var entries = (await ChangeLog.QueryAsync(new ChangeLogQuery { JobId = jobId, OldestFirst = true, Limit = 100000 }, cancellationToken).ConfigureAwait(false))
            .Where(e => e.RevertedUtc is null && e.Action != ChangeAction.Restore)
            .ToList();
        if (entries.Count == 0)
        {
            return new UndoResult([new FileResult(jobId.ToString(), OperationStatus.Skipped, $"No undo journal exists for job {jobId}.") { Detail = "no-journal" }]);
        }

        // Group by the CURRENT path (the file may have been moved or renamed since the edit).
        var groups = new List<(string Path, List<Item> Items)>();
        foreach (var entry in entries)
        {
            var stored = entry.After ?? entry.Before;
            var current = await ChangeLog.ResolveCurrentPathAsync(stored, entry.TimestampUtc, cancellationToken).ConfigureAwait(false) ?? ChangeLog.ToFullPath(stored) ?? stored.Path;
            var index = groups.FindIndex(g => PathComparer.Equals(g.Path, current));
            if (index < 0)
            {
                groups.Add((current, [new Item(entry, current)]));
            }
            else
            {
                groups[index].Items.Add(new Item(entry, current));
            }
        }

        // Phase 1: classify every file (missing / not edited / changed since / clean).
        var results = new Dictionary<string, FileResult>(StringComparer.Ordinal);
        var plans = new List<RestorePlan>();
        var changed = new List<string>();
        foreach (var (path, items) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentVersion = FileVersion.Of(path);
            if (currentVersion is null)
            {
                results[path] = FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot undo '{path}': the file no longer exists.");
                continue;
            }

            var recorded = items.Select(i => i.Entry.VersionAfter).FirstOrDefault(v => v is not null);
            bool isChanged;
            if (recorded is not null)
            {
                isChanged = !currentVersion.Equals(recorded);
            }
            else
            {
                // The edit never completed (write failed, crash) or the file was not rewritten: only ask if the tags really differ.
                var differs = await DiffersFromOriginalAsync(path, items, cancellationToken).ConfigureAwait(false);
                if (differs is null)
                {
                    results[path] = FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot undo '{path}': the file could not be read.");
                    continue;
                }

                if (!differs.Value)
                {
                    results[path] = new FileResult(path, OperationStatus.Skipped, $"'{path}' was not changed by the edit; nothing to restore.") { Detail = "not-edited" };
                    continue;
                }

                isChanged = true;
            }

            if (isChanged)
            {
                changed.Add(path);
            }

            plans.Add(new RestorePlan(path, items, currentVersion, isChanged));
        }

        var confirmed = true;
        if (changed.Count > 0)
        {
            confirmed = await confirmChanged(changed).ConfigureAwait(false);
        }

        // Phase 2: restore.
        var total = groups.Count;
        var done = results.Count;
        foreach (var path in results.Keys)
        {
            Report(progress, done, total, path, results[path]);
        }

        var cancelled = false;
        using var scope = ChangeLogContext.Push(new ChangeLogScope { ActionOverride = ChangeAction.Restore });
        foreach (var plan in plans)
        {
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results[plan.Path] = new FileResult(plan.Path, OperationStatus.Cancelled, $"Undo of '{plan.Path}' was cancelled.");
                continue;
            }

            FileResult result;
            if (plan.Changed && !confirmed)
            {
                result = new FileResult(plan.Path, OperationStatus.Skipped, $"'{plan.Path}' was changed since the edit and was not restored.") { Detail = "changed-since" };
            }
            else
            {
                result = await RestoreAsync(plan, cancellationToken).ConfigureAwait(false);
                if (result.Status == OperationStatus.Success)
                {
                    await ChangeLog.MarkRevertedAsync([.. plan.Items.Select(i => i.Entry.Id)], CancellationToken.None).ConfigureAwait(false);
                }
            }

            results[plan.Path] = result;
            done++;
            Report(progress, done, total, plan.Path, result);
        }

        var ordered = groups.Select(g => results[g.Path]).ToList();
        if (!cancelled)
        {
            // Files that needed no restore are settled as well: the job is closed when nothing is left to do.
            var settled = groups.Where(g => results[g.Path].Detail == "not-edited").SelectMany(g => g.Items.Select(i => i.Entry.Id)).ToList();
            if (ordered.All(r => r.Status == OperationStatus.Success || r.Detail == "not-edited"))
            {
                await ChangeLog.MarkRevertedAsync(settled, CancellationToken.None).ConfigureAwait(false);
            }
        }

        _canUndo.Clear();
        return new UndoResult(ordered);
    }

    /// <summary>
    /// Nothing to do: the journal is a view on the change log, whose retention (size limits, optional age limit) is applied by
    /// <see cref="IChangeLog.CleanupAsync(CancellationToken)"/> (maintenance service and after jobs).
    /// </summary>
    public Task<int> CleanupAsync(CancellationToken cancellationToken) => Task.FromResult(0);

    // ------------------------------------------------------------------ restore

    private async Task<FileResult> RestoreAsync(RestorePlan plan, CancellationToken cancellationToken)
    {
        var path = plan.Path;
        try
        {
            var formats = plan.Items.SelectMany(i => i.Entry.Formats).Distinct(StringComparer.Ordinal).ToList();
            // The restore is itself a logged change (and can be undone again).
            return await ChangeLog.RecordTagWriteAsync(Archives, path, ChangeAction.Restore, formats, async () =>
            {
                using var archive = Archives.Open(path);
                var first = true;
                // Newest entry first: the oldest original wins if a file was edited several times in the job.
                foreach (var item in plan.Items.OrderByDescending(i => i.Entry.Id))
                {
                    var blobs = await ChangeLog.GetBlobsAsync(item.Entry.Id, cancellationToken).ConfigureAwait(false);
                    foreach (var format in item.Entry.Formats)
                    {
                        byte[]? original = null;
                        var blob = blobs.FirstOrDefault(b => b.Kind == ChangeBlobKind.OriginalTags && b.FormatId == format);
                        if (blob is not null)
                        {
                            original = await ChangeLog.ReadBlobAsync(blob.Id, cancellationToken).ConfigureAwait(false);
                            if (original is null)
                            {
                                return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot undo '{path}': the stored original '{blob.Name}' is missing from the change log.");
                            }
                        }

                        var options = new WriteTagsOptions { ApplyArchiveInfo = false, ExpectedVersion = first ? plan.Version : FileVersion.Of(path) };
                        first = false;
                        var written = await archive.WriteRawTagsAsync(format, original, options, cancellationToken).ConfigureAwait(false);
                        if (written.Status != OperationStatus.Success)
                        {
                            return FileResult.Fail(path, written.Status == OperationStatus.Skipped ? OperationStatus.WriteFailed : written.Status, written.Message ?? $"Cannot undo '{path}': writing the original tags failed.");
                        }
                    }
                }

                return FileResult.Ok(path, $"Restored the original tags of '{path}'.");
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new FileResult(path, OperationStatus.Cancelled, $"Undo of '{path}' was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or FileAccessDeniedException or ComicBaeqqerException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot undo '{path}': {ex.Message}");
        }
    }

    private async Task<bool?> DiffersFromOriginalAsync(string path, List<Item> items, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = Archives.Open(path);
            foreach (var item in items)
            {
                var blobs = await ChangeLog.GetBlobsAsync(item.Entry.Id, cancellationToken).ConfigureAwait(false);
                foreach (var format in item.Entry.Formats)
                {
                    var current = await archive.ReadRawTagBytesAsync(format, cancellationToken).ConfigureAwait(false);
                    var blob = blobs.FirstOrDefault(b => b.Kind == ChangeBlobKind.OriginalTags && b.FormatId == format);
                    var original = blob is null ? null : await ChangeLog.ReadBlobAsync(blob.Id, cancellationToken).ConfigureAwait(false);
                    var same = current is null || original is null ? current is null && original is null : current.AsSpan().SequenceEqual(original);
                    if (!same)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or FileAccessDeniedException or ComicBaeqqerException)
        {
            return null;
        }
    }

    private static void Report(IProgress<BatchProgress>? progress, int done, int total, string path, FileResult result)
    {
        ComicBaeqqer.Core.Diagnostics.ComicTelemetry.FilesProcessed.Add(1, new KeyValuePair<string, object?>("action", "undo"), new KeyValuePair<string, object?>("status", result.Status.ToString()));
        progress?.Report(new BatchProgress { Index = done, Total = total, CurrentPath = path, Completed = result });
    }
}
