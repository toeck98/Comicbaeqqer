using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;

namespace ComicBaeqqer.Core.Archives;

/// <summary>Default <see cref="IComicArchive"/> (module core-archives). See the interface for the contract.</summary>
public sealed class ComicArchive : IComicArchive
{
    /// <summary>Creates the facade (no I/O except what the caller already did for detection).</summary>
    public ComicArchive(
        string path,
        ArchiveDetectionResult detection,
        IArchiver? archiver,
        IMetadataFormatRegistry formats,
        IFileAccessPolicy policy,
        IPathLockProvider locks,
        ISafeFileOperations fileOperations,
        IFileEventBus events)
    {
        Events = events;
        Path = path;
        Detection = detection;
        Archiver = archiver;
        Formats = formats;
        Policy = policy;
        Locks = locks;
        FileOperations = fileOperations;
    }

    /// <summary>The low-level archiver (null for unknown/unreadable files).</summary>
    public IArchiver? Archiver { get; }

    /// <summary>Format registry.</summary>
    public IMetadataFormatRegistry Formats { get; }

    /// <summary>File access policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Per-path locks.</summary>
    public IPathLockProvider Locks { get; }

    /// <summary>Atomic file operations.</summary>
    public ISafeFileOperations FileOperations { get; }

    /// <summary>File events (publish Changed after writes).</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveDetectionResult Detection { get; }

    /// <inheritdoc />
    public ArchiveFormat Format => Detection.Format;

    /// <inheritdoc />
    public string FormatName => Archiver?.Name ?? "Unknown";

    /// <inheritdoc />
    public string PreferredExtension => Archiver?.PreferredExtension ?? "";

    /// <inheritdoc />
    public bool IsZip => Format == ArchiveFormat.Zip;

    /// <inheritdoc />
    public bool ExtensionMismatch => Detection.ExtensionMismatch;

    /// <inheritdoc />
    public int PageCount => GetPageNames().Count;

    /// <inheritdoc />
    public FileVersion? Version => throw new NotImplementedException("core-archives: see docs/plans/02-dateiexplorer.md (Gleichzeitiges Arbeiten)");

    /// <inheritdoc />
    public ArchiveCapabilities GetCapabilities() =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (ArchiveCapabilities), docs/spec/03-archives.md §4.5, B-19");

    /// <inheritdoc />
    public bool SeemsToBeAComicArchive() =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.6");

    /// <inheritdoc />
    public IReadOnlyList<string> GetPageNames() =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.7");

    /// <inheritdoc />
    public Task<PageReadResult> ReadPageAsync(int index, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.7, B-16, B-20");

    /// <inheritdoc />
    public int? GetScannerPageIndex() =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.8");

    /// <inheritdoc />
    public IReadOnlyList<string> GetPresentFormats() =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4, B-07");

    /// <inheritdoc />
    public bool HasTags(string formatId) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4, B-07, B-08");

    /// <inheritdoc />
    public Task<TagReadResult> ReadTagsAsync(string formatId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4, B-15, SRC-28");

    /// <inheritdoc />
    public Task<string> ReadRawTagsAsync(string formatId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4");

    /// <inheritdoc />
    public Task<byte[]?> ReadRawTagBytesAsync(string formatId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4, docs/plans/04-massenbearbeitung.md (Rückgängig machen)");

    /// <inheritdoc />
    public Task<FileResult> WriteRawTagsAsync(string formatId, byte[]? content, WriteTagsOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/plans/04-massenbearbeitung.md (Rückgängig machen), KI-REQ-02");

    /// <inheritdoc />
    public Task<ArchiveInfo> GetArchiveInfoAsync(ArchiveInfoOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.9, SRC-13");

    /// <inheritdoc />
    public Task<GenericMetadata> ApplyArchiveInfoAsync(GenericMetadata metadata, ArchiveInfoOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.9, B-20, B-21");

    /// <inheritdoc />
    public Task<FileResult> WriteTagsAsync(GenericMetadata metadata, IReadOnlyList<string> formatIds, WriteTagsOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4, §7.2, KI-REQ-02, CLI-11");

    /// <inheritdoc />
    public Task<FileResult> RemoveTagsAsync(IReadOnlyList<string> formatIds, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.4, B-08");

    /// <inheritdoc />
    public string GetComment() =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §5.1.5");

    /// <inheritdoc />
    public void Dispose() => Archiver?.Dispose();
}

/// <summary>Default <see cref="IComicArchiveFactory"/> (module core-archives).</summary>
public sealed class ComicArchiveFactory : IComicArchiveFactory
{
    /// <summary>Creates the factory.</summary>
    public ComicArchiveFactory(
        IArchiveDetector detector,
        IEnumerable<IArchiverFactory> archiverFactories,
        IMetadataFormatRegistry formats,
        IFileAccessPolicy policy,
        IPathLockProvider locks,
        ISafeFileOperations fileOperations,
        IFileEventBus events)
    {
        Events = events;
        Detector = detector;
        ArchiverFactories = [.. archiverFactories];
        Formats = formats;
        Policy = policy;
        Locks = locks;
        FileOperations = fileOperations;
    }

    /// <summary>Detector.</summary>
    public IArchiveDetector Detector { get; }

    /// <summary>Archiver factories in registration order.</summary>
    public IReadOnlyList<IArchiverFactory> ArchiverFactories { get; }

    /// <summary>Format registry.</summary>
    public IMetadataFormatRegistry Formats { get; }

    /// <summary>File access policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Locks.</summary>
    public IPathLockProvider Locks { get; }

    /// <summary>Atomic file operations.</summary>
    public ISafeFileOperations FileOperations { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public IComicArchive Open(string path) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.2");
}
