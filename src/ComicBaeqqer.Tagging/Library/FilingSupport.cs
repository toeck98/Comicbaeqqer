using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

/// <summary>
/// File operations shared by the library filing (plans 9, 11, 12) and the sorting into folders (plan 14): the safe transfer (same
/// volume: policy-checked move; otherwise copy, verify size and SHA-256, claim the name, remove the source), logging and removing of
/// folders a job created, removing folders left empty and moving logged files back on undo. Never overwrites an existing file.
/// </summary>
internal sealed class FilingSupport(
    IFileAccessPolicy policy,
    ISafeFileOperations fileOperations,
    IPathLockProvider locks,
    IFileEventBus events,
    IFilingIo io,
    IChangeLog? changeLog)
{
    private const string HashAlgorithm = "sha256";

    /// <summary>The file system seam (volume check, copy, links, listing).</summary>
    public IFilingIo Io => io;

    /// <summary>Comparer of full paths on this platform (case-insensitive on Windows and macOS).</summary>
    public static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Comparison of full paths on this platform.</summary>
    public static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>True if <paramref name="path"/> is <paramref name="folder"/> or lies below it (full paths).</summary>
    public static bool IsSameOrBelow(string folder, string path)
    {
        var f = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var p = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(f, p, PathComparison)
            || p.StartsWith(f + Path.DirectorySeparatorChar, PathComparison)
            || p.StartsWith(f + Path.AltDirectorySeparatorChar, PathComparison);
    }

    // ------------------------------------------------------------------------------------------------------ transfer

    /// <summary>Moves or copy-verify-removes. Returns the final path and whether the copy route was used.</summary>
    /// <param name="source">Source file (or folder archive).</param>
    /// <param name="desired">Target path; missing folders are created.</param>
    /// <param name="keepBoth">True: an existing target gets a free name " (n)"; false: an existing target fails with a "conflict" IOException.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<(string FinalPath, bool Copied)> TransferAsync(string source, string desired, bool keepBoth, CancellationToken cancellationToken)
    {
        var isDirectory = Directory.Exists(source);
        var sameVolume = io.IsSameVolume(source, desired);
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
    public async Task<string> CopyVerifiedAsync(string sourceFull, string desired, bool keepBoth, CancellationToken cancellationToken)
    {
        var target = policy.EnsureAllowed(desired, FileAccessKind.Create);
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temp = policy.EnsureAllowed(Path.Combine(directory, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp"), FileAccessKind.Create);
        try
        {
            await io.CopyFileAsync(sourceFull, temp, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Deletes a file, best effort.</summary>
    public static void TryDelete(string? path)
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

    // ----------------------------------------------------------------------------------------------- created folders

    /// <summary>True for the change log entry of a folder a job created, logged with <paramref name="marker"/>.</summary>
    public static bool IsCreatedFolderEntry(ChangeLogEntry entry, string marker)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Action == ChangeAction.Other && string.Equals(entry.Message, marker, StringComparison.Ordinal);
    }

    /// <summary>
    /// Logs every missing folder from <paramref name="directory"/> upwards (shallowest first) as an "other" entry of the job with
    /// <paramref name="marker"/> as message, before the job creates it. Stops at the first existing folder, at a configured
    /// download/target folder and at the root of a share, so that those are never logged (and never removed by the undo).
    /// </summary>
    public async Task RecordNewFoldersAsync(string directory, LibraryFolderMap map, Guid jobId, string marker, CancellationToken cancellationToken)
    {
        if (changeLog is null)
        {
            return;
        }

        var missing = new List<string>();
        var current = Path.GetFullPath(directory);
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current) && !File.Exists(current))
        {
            var location = policy.ToLocation(current);
            if (location is null || location.RelativePath.Length == 0 || map.Classify(location).Kind != LibraryFolderKind.None)
            {
                break;
            }

            missing.Add(current);
            current = Path.GetDirectoryName(current);
        }

        for (var i = missing.Count - 1; i >= 0; i--)
        {
            var folder = missing[i];
            var handle = await changeLog.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Other, PathBefore = folder, JobId = jobId, Message = marker }, cancellationToken).ConfigureAwait(false);
            await changeLog.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = folder, Message = marker }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// After the files of a job went back: removes the folders logged with <paramref name="marker"/> that are empty now, deepest
    /// first. A folder that still has content stays and its entry stays open; a folder that is gone already counts as removed.
    /// </summary>
    public async Task<List<string>> RemoveCreatedFoldersAsync(IEnumerable<ChangeLogEntry> entries, string marker, CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        if (changeLog is null)
        {
            return removed;
        }

        var folders = entries
            .Where(e => IsCreatedFolderEntry(e, marker))
            .Select(e => (Entry: e, Path: changeLog.ToFullPath(e.After ?? e.Before)))
            .Where(f => f.Path is not null)
            .OrderByDescending(f => f.Path!.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar))
            .ThenByDescending(f => f.Entry.Id)
            .ToList();
        var done = new List<long>();
        foreach (var (entry, path) in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(path))
            {
                done.Add(entry.Id);
                continue;
            }

            if (await TryDeleteEmptyDirectoryAsync(path!, cancellationToken).ConfigureAwait(false))
            {
                done.Add(entry.Id);
                removed.Add(path!);
                events.Publish(new FileEvent(FileEventKind.Deleted, path!));
            }
        }

        if (done.Count > 0)
        {
            await changeLog.MarkRevertedAsync(done, CancellationToken.None).ConfigureAwait(false);
        }

        return removed;
    }

    // ------------------------------------------------------------------------------------------------- empty folders

    /// <summary>
    /// Removes <paramref name="startDirectory"/> and then its parents as long as they are empty and <paramref name="mayRemove"/> allows
    /// them (the caller's boundary: e.g. the download area, never a configured folder or a base folder). The root of a share is never
    /// removed (the policy denies deleting it).
    /// </summary>
    public async Task<List<string>> RemoveEmptyFoldersUpwardsAsync(string startDirectory, Func<string, bool> mayRemove, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mayRemove);
        var removed = new List<string>();
        var directory = startDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!mayRemove(directory))
            {
                break;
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

    /// <summary>Deletes a folder if it exists and is empty; false otherwise or on any error.</summary>
    public async Task<bool> TryDeleteEmptyDirectoryAsync(string directory, CancellationToken cancellationToken)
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

    // ---------------------------------------------------------------------------------------------------------- undo

    /// <summary>
    /// Moves the file of a logged move back to its old place (never overwrites) and marks the entry reverted on success. The move back
    /// is logged as <see cref="ChangeAction.Restore"/>. Throws <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public async Task<FileResult> MoveBackAsync(ChangeLogEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (changeLog is null)
        {
            return OfflineBatchRunner.Skipped(entry.Before.Path, "The change log is not available", "no-change-log");
        }

        var from = entry.After is null ? null : changeLog.ToFullPath(entry.After);
        var to = changeLog.ToFullPath(entry.Before);
        var label = from ?? entry.After?.Path ?? "?";
        if (from is null || to is null)
        {
            return OfflineBatchRunner.Skipped(label, $"'{label}' cannot be moved back: the share is unknown", "unknown-share");
        }

        if (!File.Exists(from) && !Directory.Exists(from))
        {
            return OfflineBatchRunner.Skipped(from, $"'{from}' cannot be moved back: it no longer exists", "missing");
        }

        if (File.Exists(to) || Directory.Exists(to))
        {
            return OfflineBatchRunner.Skipped(from, $"'{from}' was not moved back: '{to}' is occupied", "conflict");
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

            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return FileResult.Fail(from, OperationStatus.WriteFailed, $"Cannot move '{from}' back to '{to}': {ex.Message}");
        }
    }
}
