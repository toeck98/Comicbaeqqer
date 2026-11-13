namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Default <see cref="ISafeFileOperations"/> (module core-filesystem).</summary>
public sealed class SafeFileOperations : ISafeFileOperations
{
    private const int MaxUniqueAttempts = 10_000;

    /// <summary>Creates the service.</summary>
    public SafeFileOperations(IFileAccessPolicy policy)
    {
        Policy = policy;
    }

    /// <summary>The policy used for every check.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public Task<MoveResult> MoveAsync(string sourcePath, string targetPath, ConflictPolicy conflict, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => Move(sourcePath, targetPath, conflict), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<string> CreateFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, ConflictPolicy conflict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        cancellationToken.ThrowIfCancellationRequested();
        var target = Policy.EnsureAllowed(targetPath, FileAccessKind.Create);
        if (conflict == ConflictPolicy.Overwrite && Directory.Exists(target))
        {
            throw new IOException($"Target '{target}' is a directory");
        }

        var temp = await WriteTempAsync(target, write, verify, cancellationToken).ConfigureAwait(false);
        try
        {
            return ClaimMove(temp, target, conflict, isDirectory: false);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <inheritdoc />
    public async Task ReplaceFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, bool preserveLastWriteTime, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        cancellationToken.ThrowIfCancellationRequested();
        var target = Policy.EnsureAllowed(targetPath, FileAccessKind.Write);
        if (!File.Exists(target))
        {
            throw new FileNotFoundException($"File to replace not found: '{target}'", target);
        }

        var originalWriteTime = File.GetLastWriteTimeUtc(target);
        var temp = await WriteTempAsync(target, write, verify, cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows())
            {
                File.Replace(temp, target, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temp, target, overwrite: true);
            }

            if (preserveLastWriteTime)
            {
                File.SetLastWriteTimeUtc(target, originalWriteTime);
            }
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <inheritdoc />
    public string GetUniquePath(string desiredPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(desiredPath);
        var candidate = desiredPath;
        for (var counter = 1; PathText.IsTaken(candidate); counter++)
        {
            if (counter > MaxUniqueAttempts)
            {
                throw new IOException($"No free file name found for '{desiredPath}'");
            }

            candidate = PathText.WithCounter(desiredPath, counter);
        }

        return candidate;
    }

    /// <inheritdoc />
    public Task DeleteAsync(string path, bool recursiveDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var full = Policy.EnsureAllowed(path, FileAccessKind.Delete);
        return Task.Run(
            () =>
            {
                if (Directory.Exists(full))
                {
                    // A symlink/junction directory is removed as a link; its target is never touched.
                    Directory.Delete(full, recursiveDirectory);
                }
                else if (File.Exists(full) || new FileInfo(full).LinkTarget is not null)
                {
                    File.Delete(full);
                }
            },
            cancellationToken);
    }

    private MoveResult Move(string sourcePath, string targetPath, ConflictPolicy conflict)
    {
        var source = Policy.EnsureAllowed(sourcePath, FileAccessKind.Delete);
        var target = Policy.EnsureAllowed(targetPath, FileAccessKind.Create);
        var isDirectory = Directory.Exists(source);
        if (!isDirectory && !File.Exists(source))
        {
            throw new FileNotFoundException($"Source not found: '{source}'", source);
        }

        if (string.Equals(source, target, StringComparison.Ordinal))
        {
            return new MoveResult(target, Unchanged: true, CaseOnly: false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        var caseInsensitiveFileSystem = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        if (caseInsensitiveFileSystem && string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            // SRC-07: case-only rename = two steps via a temporary name (the target "exists" because it is the source itself).
            var temp = PathText.TempPathFor(source);
            Policy.EnsureAllowed(temp, FileAccessKind.Create);
            MoveEntry(source, temp, overwrite: false, isDirectory);
            try
            {
                MoveEntry(temp, target, overwrite: false, isDirectory);
            }
            catch
            {
                MoveEntry(temp, source, overwrite: false, isDirectory);
                throw;
            }

            return new MoveResult(target, Unchanged: false, CaseOnly: true);
        }

        var finalPath = ClaimMove(source, target, conflict, isDirectory);
        return new MoveResult(finalPath, Unchanged: false, CaseOnly: false);
    }

    /// <summary>
    /// Moves <paramref name="source"/> to <paramref name="desired"/> claiming the name atomically (B-13/U-18): the move itself
    /// fails if the target exists, and with <see cref="ConflictPolicy.CreateUnique"/> the next " (n)" is tried.
    /// </summary>
    private string ClaimMove(string source, string desired, ConflictPolicy conflict, bool isDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(desired)!);
        switch (conflict)
        {
            case ConflictPolicy.Overwrite:
                MoveEntry(source, desired, overwrite: true, isDirectory);
                return desired;

            case ConflictPolicy.CreateUnique:
                for (var counter = 0; counter <= MaxUniqueAttempts; counter++)
                {
                    var candidate = counter == 0 ? desired : Policy.EnsureAllowed(PathText.WithCounter(desired, counter), FileAccessKind.Create);
                    if (PathText.IsTaken(candidate))
                    {
                        continue;
                    }

                    try
                    {
                        MoveEntry(source, candidate, overwrite: false, isDirectory);
                        return candidate;
                    }
                    catch (IOException) when (PathText.IsTaken(candidate))
                    {
                        // Somebody else claimed the name between the check and the move: try the next one.
                    }
                }

                throw new IOException($"No free file name found for '{desired}'");

            default:
                try
                {
                    MoveEntry(source, desired, overwrite: false, isDirectory);
                }
                catch (IOException) when (PathText.IsTaken(desired))
                {
                    throw new IOException($"Target already exists (conflict): '{desired}'");
                }

                return desired;
        }
    }

    private static void MoveEntry(string source, string target, bool overwrite, bool isDirectory)
    {
        var crossVolume = !string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), PathText.Comparison);
        if (isDirectory)
        {
            if (overwrite)
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                }
                else if (File.Exists(target))
                {
                    File.Delete(target);
                }
            }

            if (crossVolume)
            {
                CopyDirectoryVerifyDelete(source, target);
            }
            else
            {
                Directory.Move(source, target);
            }

            return;
        }

        // POSIX: File.Move(overwrite: false) only checks via stat() in user space and then rename()s, which silently
        // replaces a file created in between (TOCTOU). Reserve the target atomically (O_CREAT | O_EXCL) first.
        var reserved = false;
        if (!overwrite && !OperatingSystem.IsWindows())
        {
            using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            reserved = true;
        }

        try
        {
            if (crossVolume)
            {
                CopyFileVerifyDelete(source, target, overwrite || reserved);
            }
            else
            {
                File.Move(source, target, overwrite || reserved);
            }
        }
        catch when (reserved)
        {
            try
            {
                File.Delete(target);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    /// <summary>Cross-volume file move: copy next to the target, verify the size, move into place, then delete the source.</summary>
    private static void CopyFileVerifyDelete(string source, string target, bool overwrite)
    {
        var temp = PathText.TempPathFor(target);
        try
        {
            File.Copy(source, temp, overwrite: false);
            if (new FileInfo(temp).Length != new FileInfo(source).Length)
            {
                throw new IOException($"Copy of '{source}' to '{target}' failed verification (size mismatch)");
            }

            File.Move(temp, target, overwrite);
        }
        finally
        {
            TryDelete(temp);
        }

        File.Delete(source);
    }

    /// <summary>Cross-volume folder move: copy the tree to a temp folder, compare file count and total size, rename, delete the source.</summary>
    private static void CopyDirectoryVerifyDelete(string source, string target)
    {
        var temp = PathText.TempPathFor(target);
        try
        {
            Directory.CreateDirectory(temp);
            long bytes = 0;
            var files = 0;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var destination = Path.Combine(temp, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
                bytes += new FileInfo(destination).Length;
                files++;
            }

            var copiedFiles = Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Count();
            if (copiedFiles != files || bytes != Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length))
            {
                throw new IOException($"Copy of folder '{source}' to '{target}' failed verification");
            }

            Directory.Move(temp, target);
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                try
                {
                    Directory.Delete(temp, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // best effort cleanup
                }
            }
        }

        Directory.Delete(source, recursive: true);
    }

    /// <summary>Writes, flushes and verifies a temp file next to <paramref name="target"/>; deletes it on any failure.</summary>
    private async Task<string> WriteTempAsync(string target, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = Policy.EnsureAllowed(PathText.TempPathFor(target), FileAccessKind.Create);
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await write(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (verify is not null && !await verify(temp, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"Verification of the temporary file for '{target}' failed; the target was not modified");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return temp;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort cleanup of temp files
        }
    }
}
