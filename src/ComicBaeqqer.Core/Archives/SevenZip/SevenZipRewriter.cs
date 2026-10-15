using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Archives.SevenZip;

/// <summary>
/// Write side of <see cref="SevenZipArchiver"/> (docs/plans/01-7zip-integration.md "Befehle"): temp copy in the SAME folder,
/// <c>7z d</c> for removed/replaced entries, <c>7z a</c> for new content, <c>7z t</c> + listing comparison + optional caller
/// verification, then an atomic replace. The original is never touched before the verified temp file exists (KI-REQ-02, B-23);
/// every failure or cancellation removes the temp file and the staging directory.
/// </summary>
internal static class SevenZipRewriter
{
    public static void Apply(SevenZipArchiver owner, ArchiveChangeSet changes, CancellationToken cancellationToken)
    {
        var path = owner.Path;
        var type = owner.Format == ArchiveFormat.Tar ? "tar" : "7z";

        var requested = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawName, content) in changes.Entries)
        {
            var name = rawName.Replace('\\', '/').TrimEnd('/');
            if (name.Length == 0 || !SevenZipRunner.IsSafeEntryName(name) || name.StartsWith('@'))
            {
                throw new ArchiveWriteException(path, $"invalid entry name '{rawName}'");
            }

            requested[name] = content;
        }

        SevenZipListing before;
        try
        {
            before = owner.Runner.ListAsync(path, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (SevenZipException ex)
        {
            throw Translate(path, ex, cancellationToken);
        }

        if (before.IsEncrypted)
        {
            throw new ArchiveWriteException(path, "password protected archive (not supported)");
        }

        var existing = before.Entries.Where(e => !e.IsDirectory).Select(e => e.Path.Replace('\\', '/')).ToList();
        var toDelete = existing.Where(requested.ContainsKey).ToList();
        var toAdd = requested.Where(kv => kv.Value is not null).ToList();
        if (toDelete.Count == 0 && toAdd.Count == 0)
        {
            return;
        }

        var expected = existing.Except(toDelete).Concat(toAdd.Select(kv => kv.Key)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var temp = AtomicFile.TempPathFor(path);
        var staging = temp + ".dir";
        var originalWriteTime = File.GetLastWriteTimeUtc(path);
        try
        {
            File.Copy(path, temp, overwrite: false);
            cancellationToken.ThrowIfCancellationRequested();

            if (toDelete.Count > 0)
            {
                List<string> arguments = ["d", "-t" + type, "-spd", temp, "--", .. toDelete.Distinct(StringComparer.Ordinal)];
                Run(owner, arguments, null, path, cancellationToken);
            }

            if (toAdd.Count > 0)
            {
                Directory.CreateDirectory(staging);
                foreach (var (name, content) in toAdd)
                {
                    var file = System.IO.Path.Combine(staging, name.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(file, content!);
                }

                List<string> arguments = ["a", "-t" + type, "-spd"];
                if (type == "7z")
                {
                    arguments.Add("-mqs=off");
                }

                arguments.Add(temp);
                arguments.Add("--");
                arguments.AddRange(toAdd.Select(kv => kv.Key));
                Run(owner, arguments, staging, path, cancellationToken);
            }

            Verify(owner, temp, expected, toAdd, changes, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            Replace(temp, path);
            if (changes.PreserveLastWriteTime)
            {
                File.SetLastWriteTimeUtc(path, originalWriteTime);
            }
        }
        catch (IOException ex)
        {
            throw new ArchiveWriteException(path, ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ArchiveWriteException(path, ex.Message, ex);
        }
        finally
        {
            TryDeleteFile(temp);
            TryDeleteDirectory(staging);
        }
    }

    private static void Run(SevenZipArchiver owner, IReadOnlyList<string> arguments, string? workingDirectory, string path, CancellationToken cancellationToken)
    {
        try
        {
            owner.Runner.RunAsync(arguments, workingDirectory, path, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (SevenZipException ex)
        {
            throw Translate(path, ex, cancellationToken);
        }
    }

    private static Exception Translate(string path, SevenZipException ex, CancellationToken cancellationToken)
    {
        if (ex.Kind == SevenZipErrorKind.Cancelled && cancellationToken.IsCancellationRequested)
        {
            return new OperationCanceledException(cancellationToken);
        }

        return new ArchiveWriteException(path, ex.Message, ex);
    }

    private static void Verify(SevenZipArchiver owner, string temp, List<string> expected, List<KeyValuePair<string, byte[]?>> added, ArchiveChangeSet changes, CancellationToken cancellationToken)
    {
        var path = owner.Path;
        Run(owner, ["t", temp], null, path, cancellationToken);

        using var check = new SevenZipArchiver(temp, owner.Format, owner.Runner, owner.ExtractCache);
        IReadOnlyList<string> actual;
        try
        {
            actual = check.GetEntryNames();
        }
        catch (ArchiveReadException ex)
        {
            throw new ArchiveWriteException(path, $"verification failed: {ex.Reason}", ex);
        }

        var sorted = actual.Select(n => n.Replace('\\', '/')).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (!sorted.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new ArchiveWriteException(path, $"verification failed: the rewritten archive lists {sorted.Count} entries, expected {expected.Count}; the original was not modified");
        }

        foreach (var (name, content) in added)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] read;
            try
            {
                read = check.ReadEntry(name, cancellationToken);
            }
            catch (ArchiveReadException ex)
            {
                throw new ArchiveWriteException(path, $"verification failed: {ex.Reason}", ex);
            }

            if (!read.AsSpan().SequenceEqual(content))
            {
                throw new ArchiveWriteException(path, $"verification failed: entry '{name}' differs from the written content; the original was not modified");
            }
        }

        if (changes.Verify is not null)
        {
            bool ok;
            try
            {
                ok = changes.Verify(check);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ArchiveWriteException(path, $"verification failed: {ex.Message}", ex);
            }

            if (!ok)
            {
                throw new ArchiveWriteException(path, "verification failed: the rewritten archive was rejected; the original was not modified");
            }
        }
    }

    private static void Replace(string temp, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Replace(temp, target, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temp, target, overwrite: true);
        }
    }

    private static void TryDeleteFile(string path)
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
            // best effort
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
