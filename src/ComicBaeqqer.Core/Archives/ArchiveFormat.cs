namespace ComicBaeqqer.Core.Archives;

/// <summary>Container format detected by CONTENT (KI-REQ-10, #701, #820; docs/spec/03-archives.md §7.4).</summary>
public enum ArchiveFormat
{
    /// <summary>Not a supported archive (or unreadable, see <see cref="ArchiveDetectionResult.Error"/>).</summary>
    Unknown,

    /// <summary>ZIP / CBZ – read + write (atomic rewrite).</summary>
    Zip,

    /// <summary>RAR 1.5-5 / CBR – read via the 7-Zip console tool; never writable (7-Zip cannot create RAR) -> conversion (plan 01).</summary>
    Rar,

    /// <summary>7z / CB7 – read + write via the 7-Zip console tool (plan 01).</summary>
    SevenZip,

    /// <summary>TAR / CBT – read + write via the 7-Zip console tool (plan 01; new, not in the original).</summary>
    Tar,

    /// <summary>A directory of images – read + write (ComicInfo.xml file in the folder).</summary>
    Folder,
}

/// <summary>Result of <see cref="IArchiveDetector.Detect"/>.</summary>
/// <param name="Format">Detected format (by extension when it matches the content, else by content).</param>
/// <param name="ExtensionMismatch">True if the file extension does not match the content (e.g. ".cbr" containing ZIP) – shown as marker, fixable (#820).</param>
/// <param name="ExpectedExtension">Natural extension of the detected format (".cbz", ".cbr", ".cb7", ".cbt", "" for folders).</param>
/// <param name="Error">Set when the file could not be read at all (permission, vanished, I/O error) – distinct from "unknown format" (#701).</param>
/// <param name="ReadOnlyReason">Set when the format/variant is read-only ("RAR cannot be written; convert to CBZ/CB7", "self-extracting/prefixed zip", "encrypted zip").</param>
public sealed record ArchiveDetectionResult(
    ArchiveFormat Format,
    bool ExtensionMismatch,
    string ExpectedExtension,
    string? Error = null,
    string? ReadOnlyReason = null);

/// <summary>
/// Format detection (docs/spec/03-archives.md §4.2 "Port", §7.4): pass 1 extension (case-insensitive) + content check,
/// pass 2 content sniffing in the order Zip, 7z, RAR, TAR, Folder. Reads at most 8 bytes from the start, 512+ for TAR,
/// 64 KiB from the end (ZIP EOCD for SFX/prefixed zips). Opens with FileShare.ReadWrite. NEVER throws.
/// Module core-archives.
/// </summary>
public interface IArchiveDetector
{
    /// <summary>Detects the format of a file or directory (absolute, policy-checked path).</summary>
    ArchiveDetectionResult Detect(string path);
}

/// <summary>Default <see cref="IArchiveDetector"/> (module core-archives).</summary>
public sealed class ArchiveDetector : IArchiveDetector
{
    private const int ZipTail = 65535 + 22;

    /// <inheritdoc />
    public ArchiveDetectionResult Detect(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path))
            {
                return new ArchiveDetectionResult(ArchiveFormat.Unknown, false, "", "path is empty");
            }

            if (Directory.Exists(path))
            {
                return new ArchiveDetectionResult(ArchiveFormat.Folder, false, "");
            }

            if (!FileExistsAllowingForReplace(path))
            {
                return new ArchiveDetectionResult(ArchiveFormat.Unknown, false, "", "file not found");
            }

            var (format, prefixed) = SniffAllowingForReplace(path);
            var extension = System.IO.Path.GetExtension(path);
            if (format == ArchiveFormat.Unknown)
            {
                return new ArchiveDetectionResult(ArchiveFormat.Unknown, false, "");
            }

            var mismatch = !ExtensionsOf(format).Contains(extension, StringComparer.OrdinalIgnoreCase);
            var reason = format switch
            {
                ArchiveFormat.Rar => "RAR cannot be written; convert to CBZ/CB7",
                ArchiveFormat.Zip when prefixed => "self-extracting/prefixed zip is read-only",
                _ => null,
            };
            return new ArchiveDetectionResult(format, mismatch, NaturalExtension(format), null, reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ArchiveDetectionResult(ArchiveFormat.Unknown, false, "", ex.Message);
        }
    }

    /// <summary>Natural extension of a format (".cbz", ".cbr", ".cb7", ".cbt", "" for folders/unknown).</summary>
    public static string NaturalExtension(ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => ".cbz",
        ArchiveFormat.Rar => ".cbr",
        ArchiveFormat.SevenZip => ".cb7",
        ArchiveFormat.Tar => ".cbt",
        _ => "",
    };

    private static string[] ExtensionsOf(ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => [".cbz", ".zip"],
        ArchiveFormat.Rar => [".cbr", ".rar"],
        ArchiveFormat.SevenZip => [".cb7", ".7z"],
        ArchiveFormat.Tar => [".cbt", ".tar"],
        _ => [],
    };

    /// <summary>Content sniffing in the order Zip, 7z, RAR, TAR.</summary>
    /// <summary>
    /// File.Replace (used for atomic tag writes) leaves a window of a few milliseconds on Windows in which the target name
    /// does not resolve. A reader that opens the archive in that window must not report "file not found", so a missing
    /// file is re-checked briefly before it is considered really gone.
    /// </summary>
    private static bool FileExistsAllowingForReplace(string path)
    {
        const int attempts = 5;
        for (var i = 0; i < attempts; i++)
        {
            if (File.Exists(path))
            {
                return true;
            }

            if (i < attempts - 1)
            {
                Thread.Sleep(15);
            }
        }

        return false;
    }

    /// <summary>Sniffs the format; a file that vanishes or is briefly locked while a concurrent atomic replace swaps it is retried.</summary>
    private static (ArchiveFormat Format, bool Prefixed) SniffAllowingForReplace(string path)
    {
        const int attempts = 30;
        for (var i = 0; ; i++)
        {
            try
            {
                return Sniff(path);
            }
            catch (Exception ex) when (i < attempts - 1 && ex is FileNotFoundException or DirectoryNotFoundException or IOException and not PathTooLongException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static (ArchiveFormat Format, bool Prefixed) Sniff(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
        var head = new byte[32];
        var read = stream.Read(head, 0, head.Length);
        if (read >= 4 && head[0] == 0x50 && head[1] == 0x4B && ((head[2] == 3 && head[3] == 4) || (head[2] == 5 && head[3] == 6) || (head[2] == 7 && head[3] == 8)))
        {
            return (ArchiveFormat.Zip, false);
        }

        if (read >= 32 && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C
            && Crc32.Compute(head.AsSpan(12, 20)) == BitConverter.ToUInt32(head, 8))
        {
            return (ArchiveFormat.SevenZip, false);
        }

        if (read >= 8 && head[0] == 0x52 && head[1] == 0x61 && head[2] == 0x72 && head[3] == 0x21 && head[4] == 0x1A && head[5] == 0x07
            && (head[6] == 0 || (head[6] == 1 && head[7] == 0)))
        {
            return (ArchiveFormat.Rar, false);
        }

        if (read >= 4 && head[0] == 0x52 && head[1] == 0x45 && head[2] == 0x7E && head[3] == 0x5E)
        {
            return (ArchiveFormat.Rar, false);
        }

        if (stream.Length >= 262)
        {
            var tarHeader = new byte[5];
            stream.Seek(257, SeekOrigin.Begin);
            if (stream.Read(tarHeader, 0, 5) == 5 && tarHeader.AsSpan().SequenceEqual("ustar"u8))
            {
                return (ArchiveFormat.Tar, false);
            }
        }

        // Self-extracting / prefixed zip: end of central directory record somewhere in the last 64 KiB.
        var tailSize = (int)Math.Min(stream.Length, ZipTail);
        if (tailSize >= 22)
        {
            var tail = new byte[tailSize];
            stream.Seek(-tailSize, SeekOrigin.End);
            stream.ReadExactly(tail);
            for (var i = tail.Length - 22; i >= 0; i--)
            {
                if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 5 && tail[i + 3] == 6 && i + 22 + BitConverter.ToUInt16(tail, i + 20) <= tail.Length)
                {
                    return (ArchiveFormat.Zip, true);
                }
            }
        }

        return (ArchiveFormat.Unknown, false);
    }
}
