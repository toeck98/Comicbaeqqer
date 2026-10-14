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
    /// <inheritdoc />
    public ArchiveDetectionResult Detect(string path) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.2, §7.4");
}
