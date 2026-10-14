using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Core.Archives;

/// <summary>Image bytes for the HTTP page/cover/thumbnail endpoints.</summary>
/// <param name="Data">Image bytes (null on failure).</param>
/// <param name="ContentType">MIME type from magic bytes.</param>
/// <param name="ETag">Strong ETag = hash(archive path + length + mtime + index + width).</param>
/// <param name="Error">Failure reason (endpoint answers 404 for out of range, 422 + placeholder + X-Page-Error header otherwise).</param>
/// <param name="NotFound">True when the index is out of range / file missing.</param>
public sealed record PageImageResult(byte[]? Data, string? ContentType, string? ETag, string? Error, bool NotFound = false);

/// <summary>
/// Page images and thumbnails for the UI (replaces Python <c>PageLoader</c>, docs/spec/03-archives.md §6 "Port";
/// docs/plans/02-dateiexplorer.md "Thumbnails"): pages and cover thumbnails (SkiaSharp, keeps aspect ratio, never upscales)
/// served through HTTP endpoints so bytes never travel through the SignalR circuit; thumbnails cached in
/// <see cref="IAppPaths.ThumbnailDirectory"/> keyed by path+size+mtime+width with size limit and LRU; RAR/solid 7z pages via
/// <see cref="IExtractCache"/> (through the archiver); real cancellation via the request token; concurrent requests for the same
/// archive are serialised/shared (GM-29, KI-REQ-12); the constructor subscribes to <see cref="IFileEventBus"/> and invalidates on
/// Changed/Moved/Deleted (the singleton is created at startup by the tagging layer's event-subscriber activator).
/// Module core-archives.
/// </summary>
public interface IThumbnailService
{
    /// <summary>Page <paramref name="index"/> (archive index), optionally scaled to <paramref name="maxWidth"/> pixels.</summary>
    Task<PageImageResult> GetPageAsync(string archivePath, int index, int? maxWidth, CancellationToken cancellationToken);

    /// <summary>Cover: first FrontCover of the archive's ComicInfo (or page 0), optionally scaled (explorer tiles, editor).</summary>
    Task<PageImageResult> GetCoverAsync(string archivePath, int? maxWidth, CancellationToken cancellationToken);

    /// <summary>Removes cached thumbnails of an archive.</summary>
    void Invalidate(string archivePath);

    /// <summary>
    /// Enforces the cache size limit (LRU by last access) and removes orphaned files; returns the number of removed files.
    /// Called at startup and periodically by the web maintenance service with <c>AppSettings.Explorer.ThumbnailCacheMaxMb</c>.
    /// </summary>
    /// <param name="maxBytes">Size limit of the thumbnail cache in bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> TrimAsync(long maxBytes, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IThumbnailService"/> (module core-archives).</summary>
public sealed class ThumbnailService : IThumbnailService
{
    private readonly ILogger<ThumbnailService> _logger;

    /// <summary>Creates the service (no I/O in the constructor; subscribing to <paramref name="events"/> is allowed).</summary>
    public ThumbnailService(IComicArchiveFactory archives, IAppPaths paths, IFileEventBus events, ILogger<ThumbnailService> logger)
    {
        Archives = archives;
        Paths = paths;
        Events = events;
        _logger = logger;
    }

    /// <summary>File events (cache invalidation).</summary>
    public IFileEventBus Events { get; }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>Application paths (thumbnail cache).</summary>
    public IAppPaths Paths { get; }

    /// <inheritdoc />
    public Task<PageImageResult> GetPageAsync(string archivePath, int index, int? maxWidth, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §6, docs/plans/02-dateiexplorer.md (Thumbnails)");

    /// <inheritdoc />
    public Task<PageImageResult> GetCoverAsync(string archivePath, int? maxWidth, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §6, docs/spec/08-gui-main-window.md §4");

    /// <inheritdoc />
    public void Invalidate(string archivePath) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §7.5");

    /// <inheritdoc />
    public Task<int> TrimAsync(long maxBytes, CancellationToken cancellationToken)
    {
        _logger.LogTrace("Thumbnail cache trim to {MaxBytes} bytes requested", maxBytes);
        throw new NotImplementedException("core-archives: see docs/plans/02-dateiexplorer.md (Thumbnails: Größenlimit und LRU)");
    }
}

/// <summary>Image content-type sniffing from magic bytes (complete helper; module core-archives may extend it).</summary>
public static class ImageFormatSniffer
{
    /// <summary>Returns the MIME type for JPEG, PNG, GIF, WebP, BMP, TIFF, AVIF/HEIF (ftyp), JPEG XL; null if unknown.</summary>
    public static string? DetectContentType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return "image/png";
        }

        if (data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8')
        {
            return "image/gif";
        }

        if (data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
        {
            return "image/webp";
        }

        if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
        {
            return "image/bmp";
        }

        if (data.Length >= 4 && ((data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0) || (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42)))
        {
            return "image/tiff";
        }

        if (data.Length >= 12 && data[4] == 'f' && data[5] == 't' && data[6] == 'y' && data[7] == 'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(data.Slice(8, 4));
            return brand is "avif" or "avis" ? "image/avif" : "image/heif";
        }

        if ((data.Length >= 2 && data[0] == 0xFF && data[1] == 0x0A) ||
            (data.Length >= 12 && data[..12].SequenceEqual(new byte[] { 0, 0, 0, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A })))
        {
            return "image/jxl";
        }

        return null;
    }
}
