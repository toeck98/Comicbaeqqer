using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.History;

/// <summary>
/// Decorator of <see cref="IArchiveConverter"/> that logs every conversion (plan 07 7.1): the entry is created before the conversion, and
/// an original that is to be deleted after the conversion is moved to the trash of the change log instead (restorable, subject to the
/// trash limit), so the converter itself never deletes it. Registered by <see cref="ChangeLogServiceCollectionExtensions.AddComicBaeqqerChangeLog"/>.
/// </summary>
public sealed class ChangeLoggingArchiveConverter(IArchiveConverter inner, IChangeLog log, ISettingsStore settings, IFileAccessPolicy policy, IFileEventBus events) : IArchiveConverter
{
    /// <inheritdoc />
    public string GetTargetPath(string sourcePath, ArchiveConversionOptions options) => inner.GetTargetPath(sourcePath, options);

    /// <inheritdoc />
    public async Task<FileResult> ConvertAsync(string sourcePath, ArchiveConversionOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(sourcePath) || (!File.Exists(sourcePath) && !Directory.Exists(sourcePath)))
        {
            return await inner.ConvertAsync(sourcePath, options, cancellationToken).ConfigureAwait(false);
        }

        var useTrash = options.DeleteOriginal && settings.Current.History.KeepTrash && !(ChangeLogContext.Current?.SkipTrash ?? false);
        ChangeLogHandle handle;
        try
        {
            handle = await log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Convert, PathBefore = sourcePath }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return FileResult.Fail(sourcePath, OperationStatus.WriteFailed, $"Cannot record the conversion of '{sourcePath}' in the change log, nothing was converted: {ex.Message}");
        }

        FileResult result;
        try
        {
            result = await inner.ConvertAsync(sourcePath, useTrash ? options with { DeleteOriginal = false } : options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await TryAsync(() => log.FailAsync(handle, ex.Message, CancellationToken.None)).ConfigureAwait(false);
            throw;
        }

        if (result.Status == OperationStatus.Success && !string.IsNullOrEmpty(result.NewPath))
        {
            if (useTrash && result.Detail != "extension-fixed" && !SamePath(sourcePath, result.NewPath))
            {
                result = await MoveOriginalToTrashAsync(handle, sourcePath, result, cancellationToken).ConfigureAwait(false);
            }

            await TryAsync(() => log.CompleteAsync(handle, new ChangeLogCompletion
            {
                PathAfter = result.NewPath,
                VersionAfter = ChangeLogRecording.SafeVersion(result.NewPath!),
                Message = result.Message,
            }, CancellationToken.None)).ConfigureAwait(false);
        }
        else if (result.Status is OperationStatus.Skipped or OperationStatus.Success)
        {
            await TryAsync(() => log.DiscardAsync(handle, CancellationToken.None)).ConfigureAwait(false);
        }
        else
        {
            await TryAsync(() => log.FailAsync(handle, result.Message ?? result.Status.ToString(), CancellationToken.None)).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<FileResult> MoveOriginalToTrashAsync(ChangeLogHandle handle, string source, FileResult result, CancellationToken cancellationToken)
    {
        var warnings = result.Warnings.ToList();
        try
        {
            var check = policy.Check(source, FileAccessKind.Delete);
            if (!check.Allowed)
            {
                warnings.Add($"The original '{source}' could not be deleted: {check.DenialReason}");
                events.Publish(new FileEvent(FileEventKind.Created, result.NewPath!));
            }
            else
            {
                var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var blob = await log.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashFile, null, name, SourcePath: source, MoveSource: true), cancellationToken).ConfigureAwait(false);
                if (blob is null)
                {
                    warnings.Add($"The original '{source}' was kept because the trash is disabled.");
                    events.Publish(new FileEvent(FileEventKind.Created, result.NewPath!));
                }
                else
                {
                    events.Publish(new FileEvent(FileEventKind.Moved, source, result.NewPath));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            warnings.Add($"The original '{source}' could not be deleted: {ex.Message}");
            events.Publish(new FileEvent(FileEventKind.Created, result.NewPath!));
        }

        return result with { Warnings = warnings };
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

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
}
