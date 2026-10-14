using Comicbaecker.Core.Configuration;
using Comicbaecker.Core.FileSystem;
using Microsoft.Extensions.Options;

namespace Comicbaecker.Core.Archives.SevenZip;

/// <summary>
/// Full-extraction cache for RAR / solid 7z archives (plan 01 "Entpack-Cache"): on first page access the archive is extracted
/// once to <c>&lt;ExtractCache&gt;/&lt;hash(path+size+mtime)&gt;/</c>; pages, thumbnails and identification hashes are read
/// from there. Entries become invalid when size/mtime change; LRU bounded by <see cref="SevenZipOptions.ExtractCacheMaxMB"/>;
/// cleaned at startup; concurrent requests for the same archive extract once. Invalidated on IFileEventBus Changed/Moved/Deleted.
/// Thread-safe singleton. Module core-sevenzip.
/// </summary>
public interface IExtractCache
{
    /// <summary>Returns the directory with the fully extracted archive (extracting if needed).</summary>
    Task<string> GetExtractedDirectoryAsync(string archivePath, FileVersion version, CancellationToken cancellationToken);

    /// <summary>Drops the cache entries of an archive.</summary>
    void Invalidate(string archivePath);

    /// <summary>Enforces the size limit / removes orphaned directories. Returns the number of removed entries.</summary>
    Task<int> TrimAsync(CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IExtractCache"/> (module core-sevenzip).</summary>
public sealed class ExtractCache : IExtractCache
{
    /// <summary>Creates the cache (no I/O in the constructor).</summary>
    public ExtractCache(ISevenZipRunner runner, IAppPaths paths, IOptions<SevenZipOptions> options, IFileEventBus events)
    {
        ArgumentNullException.ThrowIfNull(options);
        Runner = runner;
        Paths = paths;
        Options = options.Value;
        Events = events;
    }

    /// <summary>7-Zip runner.</summary>
    public ISevenZipRunner Runner { get; }

    /// <summary>Paths (cache directory).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Options (size limit).</summary>
    public SevenZipOptions Options { get; }

    /// <summary>File events (invalidation).</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public Task<string> GetExtractedDirectoryAsync(string archivePath, FileVersion version, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Entpack-Cache)");

    /// <inheritdoc />
    public void Invalidate(string archivePath) =>
        throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Entpack-Cache)");

    /// <inheritdoc />
    public Task<int> TrimAsync(CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Entpack-Cache: LRU, Start)");
}
