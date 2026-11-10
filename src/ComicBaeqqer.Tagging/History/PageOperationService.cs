using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.History;

/// <summary>
/// Page operations on a comic archive (plan 07 section 7.2): remove, add, replace, move. Every operation is one atomic verified
/// rewrite of the archive (see <see cref="IComicArchive.RemovePagesAsync"/>), is written to the change log before it runs
/// (marked as not executed if it fails) and puts removed or replaced images into the trash.
/// </summary>
public interface IPageOperationService
{
    /// <summary>Removes the pages with the given archive indices; the images go to the trash.</summary>
    Task<FileResult> RemovePagesAsync(string path, IReadOnlyList<int> indices, CancellationToken cancellationToken);

    /// <summary>Adds an image so that it becomes page <paramref name="position"/> of the result.</summary>
    Task<FileResult> AddPageAsync(string path, byte[] data, string fileName, int position, CancellationToken cancellationToken);

    /// <summary>Replaces page <paramref name="index"/>; the old image goes to the trash.</summary>
    Task<FileResult> ReplacePageAsync(string path, int index, byte[] data, string? fileName, CancellationToken cancellationToken);

    /// <summary>Moves page <paramref name="from"/> so that it becomes page <paramref name="to"/>.</summary>
    Task<FileResult> MovePageAsync(string path, int from, int to, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IPageOperationService"/>.</summary>
public sealed class PageOperationService(IComicArchiveFactory archives, IChangeLog log, ISettingsStore settings) : IPageOperationService
{
    /// <inheritdoc />
    public Task<FileResult> RemovePagesAsync(string path, IReadOnlyList<int> indices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indices);
        return RunAsync(
            path,
            ChangeAction.RemoveImages,
            [.. indices.Distinct().Order()],
            (archive, options) => archive.RemovePagesAsync(indices, options, cancellationToken),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<FileResult> AddPageAsync(string path, byte[] data, string fileName, int position, CancellationToken cancellationToken) =>
        RunAsync(path, ChangeAction.AddImage, [], (archive, options) => archive.AddPageAsync(data, fileName, position, options, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<FileResult> ReplacePageAsync(string path, int index, byte[] data, string? fileName, CancellationToken cancellationToken) =>
        RunAsync(path, ChangeAction.ReplaceImage, [index], (archive, options) => archive.ReplacePageAsync(index, data, fileName, options, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<FileResult> MovePageAsync(string path, int from, int to, CancellationToken cancellationToken) =>
        RunAsync(path, ChangeAction.MoveImage, [], (archive, options) => archive.MovePageAsync(from, to, options, cancellationToken), cancellationToken);

    private async Task<FileResult> RunAsync(
        string path,
        ChangeAction action,
        IReadOnlyList<int> trashIndices,
        Func<IComicArchive, PageOperationOptions, Task<FileResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var options = new PageOperationOptions { MinimumPages = Math.Max(1, settings.Current.History.MinPagesAfterPageEdit) };
        IComicArchive archive;
        try
        {
            archive = archives.Open(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot open '{path}': {ex.Message}");
        }

        using (archive)
        {
            var caps = archive.GetCapabilities();
            if (!caps.CanRead || caps.NeedsConversionToWrite || !caps.CanWriteTags)
            {
                // The archive reports the precise failure (read-only, needs conversion, unreadable); nothing to log.
                return await operation(archive, options).ConfigureAwait(false);
            }

            var pageNames = archive.GetPageNames();
            var blobs = new List<ChangeBlobInput>();
            try
            {
                foreach (var id in archive.GetPresentFormats())
                {
                    if (await archive.ReadRawTagBytesAsync(id, cancellationToken).ConfigureAwait(false) is { } raw)
                    {
                        blobs.Add(new ChangeBlobInput(ChangeBlobKind.OriginalTags, id, ChangeLogRecording.RawName(id), raw));
                    }
                }
            }
            catch (Exception ex) when (ex is ComicBaeqqerException or IOException)
            {
                return FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot read the tags of '{path}' for the change log, nothing was changed: {ex.Message}");
            }

            ChangeLogHandle handle;
            try
            {
                handle = await log.BeginAsync(new ChangeLogRequest
                {
                    Action = action,
                    PathBefore = path,
                    FieldsBefore = new Dictionary<string, string?> { ["PageCount"] = pageNames.Count.ToString(CultureInfo.InvariantCulture) },
                    Blobs = blobs,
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

            try
            {
                foreach (var index in trashIndices.Where(i => i >= 0 && i < pageNames.Count))
                {
                    var page = await archive.ReadPageAsync(index, cancellationToken).ConfigureAwait(false);
                    if (!page.Success)
                    {
                        await TryFailAsync(handle, $"Cannot read page {index} for the trash: {page.Error}").ConfigureAwait(false);
                        return FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot read page {index} of '{path}' for the trash, nothing was changed: {page.Error}");
                    }

                    // the FormatId of a trash image holds its old page index, so the restore can put it back at that position
                    var name = pageNames[index].Replace('\\', '/');
                    if (await log.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashImage, index.ToString(CultureInfo.InvariantCulture), name[(name.LastIndexOf('/') + 1)..], page.Data), cancellationToken).ConfigureAwait(false) is null)
                    {
                        break; // trash disabled: continue without keeping the images
                    }
                }
            }
            catch (OperationCanceledException)
            {
                await TryFailAsync(handle, "cancelled").ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                await TryFailAsync(handle, ex.Message).ConfigureAwait(false);
                return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot store the images of '{path}' in the trash, nothing was changed: {ex.Message}");
            }

            FileResult result;
            try
            {
                result = await operation(archive, options).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await TryFailAsync(handle, ex.Message).ConfigureAwait(false);
                throw;
            }

            await FinishAsync(handle, result, path).ConfigureAwait(false);
            return result;
        }
    }

    private async Task FinishAsync(ChangeLogHandle handle, FileResult result, string path)
    {
        try
        {
            if (result.Status == OperationStatus.Success && result.Detail is not ("unchanged" or "dry-run"))
            {
                using var after = archives.Open(path);
                await log.CompleteAsync(handle, new ChangeLogCompletion
                {
                    PathAfter = path,
                    FieldsAfter = new Dictionary<string, string?> { ["PageCount"] = after.PageCount.ToString(CultureInfo.InvariantCulture) },
                    VersionAfter = ChangeLogRecording.SafeVersion(path),
                    Message = result.Message,
                }, CancellationToken.None).ConfigureAwait(false);
            }
            else if (result.Status is OperationStatus.Skipped or OperationStatus.Cancelled or OperationStatus.Success)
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

    private async Task TryFailAsync(ChangeLogHandle handle, string message)
    {
        try
        {
            await log.FailAsync(handle, message, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Change log update failed: {ex.Message}");
        }
    }
}
