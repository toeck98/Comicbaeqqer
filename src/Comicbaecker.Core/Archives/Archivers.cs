namespace Comicbaecker.Core.Archives;

/// <summary>
/// ZIP/CBZ archiver: reading via System.IO.Compression (entries with unsupported compression methods such as LZMA/BZip2/PPMd/Zstd are read through ISevenZipRunner when available, else reported as ArchiveReadException), writing
/// by atomic full rewrite with raw entry copy where possible (docs/spec/03-archives.md §5.1, §7.1, §7.2; KI-REQ-02,
/// SRC-08, SRC-09, #710 round-trip of names/flags/timestamps/ZIP64). Encrypted/SFX zips are read-only. Module core-archives.
/// </summary>
public sealed class ZipArchiver : IArchiver
{
    /// <summary>Creates the archiver (no I/O).</summary>
    public ZipArchiver(string path)
    {
        Path = path;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveFormat Format => ArchiveFormat.Zip;

    /// <inheritdoc />
    public string Name => "ZIP";

    /// <inheritdoc />
    public string PreferredExtension => ".cbz";

    /// <inheritdoc />
    public bool IsHashable => true;

    /// <inheritdoc />
    public bool SupportsComment => true;

    /// <inheritdoc />
    public bool SupportsFiles => true;

    /// <inheritdoc />
    public bool IsWritable => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.2 (encrypted/SFX zips read-only)");

    /// <inheritdoc />
    public string? ReadOnlyReason => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.2");

    /// <inheritdoc />
    public IReadOnlyList<string> GetEntryNames() => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §5.1.1");

    /// <inheritdoc />
    public byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §5.1.2");

    /// <inheritdoc />
    public Stream OpenEntry(string entryName) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §5.1.2");

    /// <inheritdoc />
    public string GetComment() => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §5.1.5, SRC-09");

    /// <inheritdoc />
    public void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.2");

    /// <inheritdoc />
    public IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.5");

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

/// <summary>
/// Folder archive: images + ComicInfo.xml in a directory (docs/spec/03-archives.md §5.4, §7.3). Entry names are resolved
/// below the folder with containment checks (B-27); writes are atomic per file; comment file
/// "ComicTaggerFolderComment.txt" read UTF-8 with Latin1 fallback (B-26); not hashable (B-12). Module core-archives.
/// </summary>
public sealed class FolderArchiver : IArchiver
{
    /// <summary>Comment file name inside the folder.</summary>
    public const string CommentFileName = "ComicTaggerFolderComment.txt";

    /// <summary>Creates the archiver (no I/O).</summary>
    public FolderArchiver(string path)
    {
        Path = path;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveFormat Format => ArchiveFormat.Folder;

    /// <inheritdoc />
    public string Name => "Folder";

    /// <inheritdoc />
    public string PreferredExtension => "";

    /// <inheritdoc />
    public bool IsHashable => false;

    /// <inheritdoc />
    public bool SupportsComment => true;

    /// <inheritdoc />
    public bool SupportsFiles => true;

    /// <inheritdoc />
    public bool IsWritable => true;

    /// <inheritdoc />
    public string? ReadOnlyReason => null;

    /// <inheritdoc />
    public IReadOnlyList<string> GetEntryNames() => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.3");

    /// <inheritdoc />
    public byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.3, B-27");

    /// <inheritdoc />
    public Stream OpenEntry(string entryName) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.3");

    /// <inheritdoc />
    public string GetComment() => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.3, B-26");

    /// <inheritdoc />
    public void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.3");

    /// <inheritdoc />
    public IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default) => throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.3");

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

/// <summary>Factory for <see cref="ZipArchiver"/> (complete).</summary>
public sealed class ZipArchiverFactory : IArchiverFactory
{
    /// <inheritdoc />
    public IReadOnlySet<ArchiveFormat> Formats { get; } = new HashSet<ArchiveFormat> { ArchiveFormat.Zip };

    /// <inheritdoc />
    public IArchiver Open(string path, ArchiveFormat format) => new ZipArchiver(path);
}

/// <summary>Factory for <see cref="FolderArchiver"/> (complete).</summary>
public sealed class FolderArchiverFactory : IArchiverFactory
{
    /// <inheritdoc />
    public IReadOnlySet<ArchiveFormat> Formats { get; } = new HashSet<ArchiveFormat> { ArchiveFormat.Folder };

    /// <inheritdoc />
    public IArchiver Open(string path, ArchiveFormat format) => new FolderArchiver(path);
}
