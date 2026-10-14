namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// One atomic modification of an archive (docs/spec/03-archives.md §3 "Port interface", §7.2): any number of root-level
/// entries added/replaced/deleted plus an optional comment change, applied in ONE rewrite.
/// </summary>
public sealed class ArchiveChangeSet
{
    /// <summary>
    /// Entry name -> new content, or null to delete. Names are matched CASE-INSENSITIVELY against existing entries; every
    /// existing entry that matches (incl. duplicates) is removed before the new content is added (B-07, B-29, SRC-08).
    /// </summary>
    public Dictionary<string, byte[]?> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>New archive comment, or null to keep the original raw comment bytes unchanged (SRC-09).</summary>
    public string? NewComment { get; set; }

    /// <summary>
    /// Optional verification run against the TEMP result before it replaces the original (KI-REQ-02): e.g. re-read and parse
    /// ComicInfo.xml. Returning false (or throwing) aborts the write; the original stays untouched.
    /// </summary>
    public Func<IArchiver, bool>? Verify { get; set; }

    /// <summary>Restore the original last-write time after the replace (setting, cheap option from #851).</summary>
    public bool PreserveLastWriteTime { get; set; }

    /// <summary>True if nothing would change.</summary>
    public bool IsEmpty => Entries.Count == 0 && NewComment is null;
}

/// <summary>
/// Low-level container access (Python <c>Archiver</c>, docs/spec/03-archives.md §3, §5, §7). Instances are created per
/// operation by an <see cref="IArchiverFactory"/> and are NOT thread-safe; dispose them promptly (file handles).
/// All failures throw <see cref="ArchiveReadException"/> / <see cref="ArchiveWriteException"/> with path, entry and
/// reason – a corrupt archive never looks like an empty one (B-32, SRC-11). Module core-archives.
/// </summary>
public interface IArchiver : IDisposable
{
    /// <summary>Absolute path of the archive file or folder.</summary>
    string Path { get; }

    /// <summary>Container format.</summary>
    ArchiveFormat Format { get; }

    /// <summary>Display name: "ZIP", "RAR", "Seven Zip", "TAR", "Folder".</summary>
    string Name { get; }

    /// <summary>Natural extension: ".cbz", ".cbr", ".cb7", ".cbt" or "" (folder).</summary>
    string PreferredExtension { get; }

    /// <summary>False for folders (no original hash, B-12).</summary>
    bool IsHashable { get; }

    /// <summary>Whether the format has an archive comment (ZIP, RAR read-only, folder comment file).</summary>
    bool SupportsComment { get; }

    /// <summary>Whether arbitrary non-image files can be stored (needed for ComicInfo.xml).</summary>
    bool SupportsFiles { get; }

    /// <summary>Capability of the FORMAT to be written (ZIP/folder true; RAR/7z/TAR false; encrypted/SFX zip false). Not file permissions.</summary>
    bool IsWritable { get; }

    /// <summary>Reason when <see cref="IsWritable"/> is false (English).</summary>
    string? ReadOnlyReason { get; }

    /// <summary>All non-directory entry names in container order, '/' separated, duplicates kept; zero-byte files included (B-31). Cached per instance.</summary>
    IReadOnlyList<string> GetEntryNames();

    /// <summary>Reads an entry completely. Enforces a max size for metadata entries (zip-bomb protection, §7.5).</summary>
    byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default);

    /// <summary>Opens an entry for streaming (pages). The caller disposes the stream before the next call on this instance.</summary>
    Stream OpenEntry(string entryName);

    /// <summary>Archive comment decoded tolerantly (UTF-8 if valid, else CP437/legacy; never throws for odd bytes, #548, SRC-09). "" if none.</summary>
    string GetComment();

    /// <summary>Applies all changes in one atomic, verified rewrite (§7.2 / §7.3). Throws <see cref="ArchiveWriteException"/> when not writable or on failure.</summary>
    void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forward-only enumeration of all entries (name + stream) – used for full scans of SOLID RAR/7z (page sizes, hashing,
    /// export) instead of N random reads (fixes O(n²), §7.5).
    /// </summary>
    IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default);
}

/// <summary>Creates <see cref="IArchiver"/> instances for one format (registered in DI in the order Zip, SevenZip/Rar/Tar, Folder).</summary>
public interface IArchiverFactory
{
    /// <summary>Formats this factory can open.</summary>
    IReadOnlySet<ArchiveFormat> Formats { get; }

    /// <summary>Opens an archiver for a path whose format was detected by <see cref="IArchiveDetector"/>. No I/O beyond opening.</summary>
    IArchiver Open(string path, ArchiveFormat format);
}
