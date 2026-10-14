using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Opening/listing/reading an archive failed. Wraps every library/tool error (zlib, 7-Zip exit codes, I/O) so one corrupt file
/// only fails that file (KI-REQ-03/-11, #818, SRC-11). Message names the archive and, if known, the entry.
/// </summary>
public sealed class ArchiveReadException : ComicBaeqqerException
{
    /// <summary>Creates the exception.</summary>
    public ArchiveReadException(string path, string reason, string? entryName = null, Exception? inner = null)
        : base(entryName is null ? $"Cannot read archive '{path}': {reason}" : $"Cannot read '{entryName}' in archive '{path}': {reason}", path, OperationStatus.ReadFailed, inner)
    {
        EntryName = entryName;
        Reason = reason;
    }

    /// <summary>Entry that failed, if any.</summary>
    public string? EntryName { get; }

    /// <summary>Concrete reason (English).</summary>
    public string Reason { get; }
}

/// <summary>Writing an archive failed or verification failed; the original archive is untouched (KI-REQ-02).</summary>
public sealed class ArchiveWriteException : ComicBaeqqerException
{
    /// <summary>Creates the exception.</summary>
    public ArchiveWriteException(string path, string reason, Exception? inner = null)
        : base($"Cannot write archive '{path}': {reason}", path, OperationStatus.WriteFailed, inner)
    {
        Reason = reason;
    }

    /// <summary>Concrete reason (English).</summary>
    public string Reason { get; }
}
