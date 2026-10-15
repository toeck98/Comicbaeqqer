using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Archives;

/// <summary>Factory for <see cref="ZipArchiver"/> (complete). Writes go through <see cref="ISafeFileOperations"/> when available.</summary>
public sealed class ZipArchiverFactory : IArchiverFactory
{
    private readonly ISafeFileOperations? _fileOperations;

    /// <summary>Creates the factory.</summary>
    public ZipArchiverFactory(ISafeFileOperations? fileOperations = null)
    {
        _fileOperations = fileOperations;
    }

    /// <inheritdoc />
    public IReadOnlySet<ArchiveFormat> Formats { get; } = new HashSet<ArchiveFormat> { ArchiveFormat.Zip };

    /// <inheritdoc />
    public IArchiver Open(string path, ArchiveFormat format) => new ZipArchiver(path, _fileOperations);
}

/// <summary>Factory for <see cref="FolderArchiver"/> (complete).</summary>
public sealed class FolderArchiverFactory : IArchiverFactory
{
    /// <inheritdoc />
    public IReadOnlySet<ArchiveFormat> Formats { get; } = new HashSet<ArchiveFormat> { ArchiveFormat.Folder };

    /// <inheritdoc />
    public IArchiver Open(string path, ArchiveFormat format) => new FolderArchiver(path);
}
