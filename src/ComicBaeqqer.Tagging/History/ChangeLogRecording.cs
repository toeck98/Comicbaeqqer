using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Tagging.History;

/// <summary>
/// Helpers that wrap a write so it is recorded in the <see cref="IChangeLog"/>: the entry is created BEFORE the write (with the original
/// tag files byte-exact and the field values before), then completed, discarded (nothing attempted) or marked not executed. All helpers
/// accept a null log (then the write simply runs), so services work without a change log (tests, tools).
/// </summary>
public static class ChangeLogRecording
{
    /// <summary>
    /// Records a tag write (save, remove, copy, auto-tag, ...) of <paramref name="path"/>: <paramref name="write"/> performs the actual
    /// write. If the entry cannot be stored the write is NOT performed and a failed result is returned.
    /// </summary>
    public static async Task<FileResult> RecordTagWriteAsync(
        this IChangeLog? log,
        IComicArchiveFactory archives,
        string path,
        ChangeAction action,
        IReadOnlyList<string> formats,
        Func<Task<FileResult>> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (log is null)
        {
            return await write().ConfigureAwait(false);
        }

        ChangeLogHandle handle;
        string? primary;
        try
        {
            var before = await SnapshotAsync(archives, path, formats, cancellationToken).ConfigureAwait(false);
            primary = before.FormatId;
            handle = await log.BeginAsync(new ChangeLogRequest
            {
                Action = action,
                PathBefore = path,
                FormatId = before.FormatId,
                Formats = [.. formats.Distinct(StringComparer.Ordinal)],
                FieldsBefore = before.Fields,
                Blobs = before.Blobs,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot record the change of '{path}' in the change log, nothing was written: {ex.Message}");
        }

        FileResult result;
        try
        {
            result = await write().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await TryAsync(() => log.FailAsync(handle, ex.Message, CancellationToken.None)).ConfigureAwait(false);
            throw;
        }

        await FinishAsync(log, handle, result, path, async finalPath =>
        {
            var after = await SnapshotFieldsAsync(archives, finalPath, primary ?? formats.FirstOrDefault(), CancellationToken.None).ConfigureAwait(false);
            return after;
        }).ConfigureAwait(false);
        return result;
    }

    /// <summary>Records a rename/move/extension fix: <paramref name="move"/> performs it and returns the result with <see cref="FileResult.NewPath"/>.</summary>
    public static async Task<FileResult> RecordMoveAsync(this IChangeLog? log, string path, ChangeAction action, Func<Task<FileResult>> move, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(move);
        if (log is null)
        {
            return await move().ConfigureAwait(false);
        }

        ChangeLogHandle handle;
        try
        {
            handle = await log.BeginAsync(new ChangeLogRequest { Action = action, PathBefore = path }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot record the change of '{path}' in the change log, nothing was done: {ex.Message}");
        }

        FileResult result;
        try
        {
            result = await move().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await TryAsync(() => log.FailAsync(handle, ex.Message, CancellationToken.None)).ConfigureAwait(false);
            throw;
        }

        await FinishAsync(log, handle, result, path, null).ConfigureAwait(false);
        return result;
    }

    /// <summary>The field values of a metadata instance as display text (bulk-editable fields plus ids), used for the per-field before/after lists.</summary>
    public static IReadOnlyDictionary<string, string?> SnapshotFields(GenericMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var descriptor in MetadataFieldInfo.BulkEditable)
        {
            try
            {
                map[descriptor.Field.ToString()] = BulkEditEvaluator.DisplayText(metadata, descriptor.Field);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // a field the evaluator cannot display is not tracked
            }
        }

        map[nameof(MetadataField.IssueId)] = metadata.IssueId;
        map[nameof(MetadataField.SeriesId)] = metadata.SeriesId;
        return map;
    }

    private sealed record Snapshot(string? FormatId, IReadOnlyDictionary<string, string?>? Fields, IReadOnlyList<ChangeBlobInput> Blobs);

    private static async Task<Snapshot> SnapshotAsync(IComicArchiveFactory archives, string path, IReadOnlyList<string> formats, CancellationToken cancellationToken)
    {
        var blobs = new List<ChangeBlobInput>();
        string? primary = null;
        IReadOnlyDictionary<string, string?>? fields = null;
        var ids = formats.Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return new Snapshot(null, null, blobs);
        }

        using var archive = archives.Open(path);
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!archive.HasTags(id))
            {
                if (string.Equals(id, "cbl", StringComparison.Ordinal) && archive.GetComment() is { Length: > 0 } foreign)
                {
                    // A foreign archive comment that a ComicBookInfo write may replace after the user confirmed: keep it byte-exact so the
                    // change log can give it back (plan 15 H1, item 20). A write that is refused discards the entry together with the blob.
                    blobs.Add(new ChangeBlobInput(ChangeBlobKind.OriginalTags, ArchiveComment.FormatId, ForeignCommentName, System.Text.Encoding.UTF8.GetBytes(foreign)));
                }

                continue;
            }

            var raw = await archive.ReadRawTagBytesAsync(id, cancellationToken).ConfigureAwait(false);
            if (raw is not null)
            {
                blobs.Add(new ChangeBlobInput(ChangeBlobKind.OriginalTags, id, RawName(id), raw));
            }

            if (primary is null)
            {
                primary = id;
                var read = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
                if (read.Success)
                {
                    fields = SnapshotFields(read.Metadata);
                }
            }
        }

        // No tags before: everything that is written counts as added.
        primary ??= ids[0];
        fields ??= new Dictionary<string, string?>();
        return new Snapshot(primary, fields, blobs);
    }

    private static async Task<IReadOnlyDictionary<string, string?>?> SnapshotFieldsAsync(IComicArchiveFactory archives, string path, string? formatId, CancellationToken cancellationToken)
    {
        if (formatId is null)
        {
            return null;
        }

        using var archive = archives.Open(path);
        if (!archive.HasTags(formatId))
        {
            return new Dictionary<string, string?>();
        }

        var read = await archive.ReadTagsAsync(formatId, cancellationToken).ConfigureAwait(false);
        return read.Success ? SnapshotFields(read.Metadata) : null;
    }

    internal static async Task FinishAsync(IChangeLog log, ChangeLogHandle handle, FileResult result, string path, Func<string, Task<IReadOnlyDictionary<string, string?>?>>? after)
    {
        try
        {
            if (result.Status == OperationStatus.Success && result.Detail is not ("unchanged" or "dry-run"))
            {
                var finalPath = result.NewPath ?? path;
                IReadOnlyDictionary<string, string?>? fieldsAfter = null;
                if (after is not null)
                {
                    try
                    {
                        fieldsAfter = await after(finalPath).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        System.Diagnostics.Trace.TraceWarning($"Cannot read the tags of '{finalPath}' for the change log: {ex.Message}");
                    }
                }

                await log.CompleteAsync(handle, new ChangeLogCompletion
                {
                    PathAfter = finalPath,
                    FieldsAfter = fieldsAfter,
                    VersionAfter = SafeVersion(finalPath),
                    Message = result.Message,
                }, CancellationToken.None).ConfigureAwait(false);
            }
            else if (result.Status is OperationStatus.Skipped or OperationStatus.Cancelled || result.Status == OperationStatus.Success)
            {
                await log.DiscardAsync(handle, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await log.FailAsync(handle, result.Message ?? result.Status.ToString(), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cannot finish the change log entry {handle.Id}: {ex.Message}");
        }
    }

    internal static FileVersion? SafeVersion(string path)
    {
        try
        {
            return FileVersion.Of(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task TryAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Change log update failed: {ex.Message}");
        }
    }

    /// <summary>File name of a stored foreign archive comment.</summary>
    internal const string ForeignCommentName = "ArchiveComment.txt";

    internal static string RawName(string formatId) => formatId switch
    {
        "cr" => "ComicInfo.xml",
        "cbl" or "cbi" => "ComicBookInfo.json",
        _ => formatId + ".bin",
    };
}
