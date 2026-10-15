namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Synchronous atomic write helper for the in-process archivers when no <c>ISafeFileOperations</c> is available (standalone
/// use of an archiver): temp file next to the target (<c>FileMode.CreateNew</c>), flush to disk, verify, then replace. The
/// original is never deleted first and a failed write removes the temp file (KI-REQ-02, B-23, B-30).
/// </summary>
internal static class AtomicFile
{
    /// <summary>Temp path in the same directory as <paramref name="target"/> (hidden-style name, unique).</summary>
    public static string TempPathFor(string target)
    {
        var directory = System.IO.Path.GetDirectoryName(target)!;
        return System.IO.Path.Combine(directory, "." + System.IO.Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
    }

    /// <summary>Writes (or replaces) <paramref name="target"/> atomically. <paramref name="verify"/> runs on the temp file.</summary>
    public static void Write(string target, Action<Stream> write, Func<string, bool>? verify, bool preserveLastWriteTime)
    {
        var temp = TempPathFor(target);
        var existed = File.Exists(target);
        var originalWriteTime = existed ? File.GetLastWriteTimeUtc(target) : default;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            if (verify is not null && !verify(temp))
            {
                throw new IOException($"Verification of the temporary file for '{target}' failed; the target was not modified");
            }

            if (existed)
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
            else
            {
                File.Move(temp, target, overwrite: true);
            }

            if (preserveLastWriteTime && existed)
            {
                File.SetLastWriteTimeUtc(target, originalWriteTime);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best effort cleanup of the temp file
            }
        }
    }
}
