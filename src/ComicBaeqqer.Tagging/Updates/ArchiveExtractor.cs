using System.Formats.Tar;
using System.IO.Compression;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Unpacks a release archive (<c>.zip</c> or <c>.tar.gz</c>) into an EMPTY folder and refuses everything that could write outside of it (plan 16
/// 16.2 step 4): entries with <c>..</c>, absolute or drive paths, links of any kind (a symlink could redirect later entries), device files and
/// duplicate entries. The whole operation is rejected at the first unsafe entry; the caller deletes the target folder. Limits the unpacked size.
/// </summary>
internal static class ArchiveExtractor
{
    /// <summary>Default limit of the unpacked size (a published release is about 100 MB).</summary>
    public const long DefaultMaxBytes = 4L * 1024 * 1024 * 1024;

    private const int MaxEntries = 200_000;
    private const int BufferSize = 81_920;

    /// <summary>Unpacks <paramref name="archivePath"/> (by its extension) into <paramref name="targetDirectory"/>.</summary>
    /// <exception cref="ReleaseStoreException">The archive is unsafe, damaged, too large or of an unknown kind.</exception>
    public static void Extract(string archivePath, string targetDirectory, long maxBytes, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(root);
        try
        {
            if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ExtractZip(archivePath, root, maxBytes, cancellationToken);
            }
            else if (archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || archivePath.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
            {
                ExtractTarGz(archivePath, root, maxBytes, cancellationToken);
            }
            else
            {
                throw new ReleaseStoreException("Das Archiv hat ein unbekanntes Format (erwartet: .zip oder .tar.gz).");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new ReleaseStoreException("Das Archiv ist beschädigt, unvollständig oder konnte nicht entpackt werden.", ex);
        }
    }

    /// <summary>
    /// Normalises an archive entry name to a relative path with forward slashes, or returns false for names that are not allowed: empty path
    /// segments and <c>.</c> are dropped, a <c>..</c> segment, a leading slash or backslash, a drive letter and a NUL character are refused.
    /// <paramref name="relative"/> is empty for the root folder entry itself (<c>./</c>).
    /// </summary>
    public static bool TryNormalize(string? entryName, out string relative)
    {
        relative = "";
        if (string.IsNullOrEmpty(entryName) || entryName.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        var name = entryName.Replace('\\', '/');
        if (name.StartsWith('/') || (name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':'))
        {
            return false;
        }

        var parts = new List<string>();
        foreach (var segment in name.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (segment == ".." || segment.Contains(':', StringComparison.Ordinal))
            {
                return false;
            }

            parts.Add(segment);
        }

        relative = string.Join('/', parts);
        return true;
    }

    /// <summary>True when <paramref name="path"/> lies strictly inside <paramref name="root"/> (both full paths).</summary>
    public static bool IsInside(string root, string path)
    {
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.StartsWith(prefix, comparison);
    }

    private static void ExtractZip(string archivePath, string root, long maxBytes, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaxEntries)
        {
            throw new ReleaseStoreException("Das Archiv enthält unplausibel viele Einträge und wurde abgelehnt.");
        }

        var declared = 0L;
        foreach (var entry in archive.Entries)
        {
            declared = checked(declared + entry.Length);
        }

        if (declared > maxBytes)
        {
            throw TooLarge();
        }

        var written = 0L;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if (IsUnixSymlink(entry.ExternalAttributes))
            {
                throw LinkRejected();
            }

            var destination = Destination(root, entry.FullName, isDirectory);
            if (destination is null)
            {
                continue; // the root folder entry
            }

            if (isDirectory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            using var source = entry.Open();
            written = WriteFile(source, destination, written, maxBytes, mode: null);
        }
    }

    private static void ExtractTarGz(string archivePath, string root, long maxBytes, CancellationToken cancellationToken)
    {
        using var file = File.OpenRead(archivePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        var written = 0L;
        var count = 0;
        var declared = 0L;
        while (reader.GetNextEntry(copyData: false) is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > MaxEntries)
            {
                throw new ReleaseStoreException("Das Archiv enthält unplausibel viele Einträge und wurde abgelehnt.");
            }

            switch (entry.EntryType)
            {
                case TarEntryType.SymbolicLink or TarEntryType.HardLink:
                    throw LinkRejected();
                case TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes:
                    continue;
                case TarEntryType.Directory:
                {
                    var directory = Destination(root, entry.Name, isDirectory: true);
                    if (directory is not null)
                    {
                        Directory.CreateDirectory(directory);
                        SetMode(directory, entry.Mode, directory: true);
                    }

                    break;
                }

                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                {
                    declared = checked(declared + entry.Length);
                    if (declared > maxBytes)
                    {
                        throw TooLarge();
                    }

                    var destination = Destination(root, entry.Name, isDirectory: false) ?? throw Unsafe();
                    if (entry.DataStream is null)
                    {
                        written = WriteFile(Stream.Null, destination, written, maxBytes, entry.Mode);
                    }
                    else
                    {
                        written = WriteFile(entry.DataStream, destination, written, maxBytes, entry.Mode);
                    }

                    break;
                }

                default:
                    throw new ReleaseStoreException("Das Archiv enthält Einträge, die nicht erlaubt sind (Gerätedateien o. Ä.), und wurde abgelehnt.");
            }
        }
    }

    // the full destination path of an entry; null for the root folder entry. Throws for every name that would leave the target folder.
    private static string? Destination(string root, string entryName, bool isDirectory)
    {
        if (!TryNormalize(entryName, out var relative))
        {
            throw Unsafe();
        }

        if (relative.Length == 0)
        {
            return isDirectory ? null : throw Unsafe();
        }

        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        return IsInside(root, full) ? full : throw Unsafe();
    }

    private static long WriteFile(Stream source, string destination, long written, long maxBytes, UnixFileMode? mode)
    {
        var parent = Path.GetDirectoryName(destination);
        if (parent is not null)
        {
            Directory.CreateDirectory(parent);
        }

        // a second entry with the same name, or a file where a folder was created: the archive is not what it claims to be
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            throw new ReleaseStoreException("Das Archiv enthält doppelte Einträge und wurde abgelehnt.");
        }

        using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize))
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                written += read;
                if (written > maxBytes)
                {
                    throw TooLarge();
                }

                target.Write(buffer, 0, read);
            }
        }

        if (mode is { } unix)
        {
            SetMode(destination, unix, directory: false);
        }

        return written;
    }

    private static void SetMode(string path, UnixFileMode mode, bool directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // only the nine permission bits (no setuid/setgid/sticky); the owner can always read and write (and enter folders) so that the folder can be deleted again
        var permissions = (mode & (UnixFileMode)0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite | (directory ? UnixFileMode.UserExecute : 0);
        File.SetUnixFileMode(path, permissions);
    }

    // zip made on Unix: the upper 16 bits of the external attributes hold st_mode; S_IFLNK = 0xA000
    private static bool IsUnixSymlink(int externalAttributes) => ((externalAttributes >> 16) & 0xF000) == 0xA000;

    private static ReleaseStoreException Unsafe() =>
        new("Das Archiv enthält Einträge mit unzulässigen Pfaden (.., absolute Pfade) und wurde abgelehnt.");

    private static ReleaseStoreException LinkRejected() =>
        new("Das Archiv enthält Verknüpfungen (Symlinks), die nicht erlaubt sind, und wurde abgelehnt.");

    private static ReleaseStoreException TooLarge() =>
        new("Das Archiv ist entpackt unplausibel groß und wurde abgelehnt.");
}
