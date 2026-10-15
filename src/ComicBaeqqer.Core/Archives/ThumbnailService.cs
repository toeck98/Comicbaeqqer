using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Tags;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Default <see cref="IThumbnailService"/> (module core-archives). Scaled images are decoded with SkiaSharp, never upscaled and
/// cached on disk as <c>&lt;pathhash&gt;_&lt;variant&gt;.jpg|webp</c> (the path hash allows per-archive invalidation; the variant
/// hash contains length, mtime, index and width so a changed file never hits a stale entry). Undecodable pages yield a
/// placeholder plus an error text instead of an exception (#817, #732, KI-REQ-14). Identical concurrent requests are produced once.
/// </summary>
public sealed class ThumbnailService : IThumbnailService, IDisposable
{
    private const int Quality = 80;
    private static readonly TimeSpan OrphanTempAge = TimeSpan.FromHours(1);
    private static readonly Lazy<byte[]> PlaceholderBytes = new(CreatePlaceholder);

    private readonly ILogger<ThumbnailService> _logger;
    private readonly IDisposable _subscription;
    private readonly ConcurrentDictionary<string, Lazy<Task<PageImageResult>>> _inFlight = new();
    private readonly SemaphoreSlim _decodeGate = new(Math.Max(1, Environment.ProcessorCount));
    private readonly Lock _trimLock = new();
    private int _produced;

    /// <summary>Creates the service (no I/O in the constructor; subscribing to <paramref name="events"/> is allowed).</summary>
    public ThumbnailService(IComicArchiveFactory archives, IAppPaths paths, IFileEventBus events, ILogger<ThumbnailService> logger)
    {
        Archives = archives;
        Paths = paths;
        Events = events;
        _logger = logger;
        _subscription = events.Subscribe(OnFileEvent);
    }

    /// <summary>File events (cache invalidation).</summary>
    public IFileEventBus Events { get; }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>Application paths (thumbnail cache).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Number of times a page/cover was actually produced from the archive (tests and diagnostics).</summary>
    internal int ProducedCount => Volatile.Read(ref _produced);

    /// <inheritdoc />
    public Task<PageImageResult> GetPageAsync(string archivePath, int index, int? maxWidth, CancellationToken cancellationToken) =>
        GetAsync(archivePath, index, cover: false, maxWidth, cancellationToken);

    /// <inheritdoc />
    public Task<PageImageResult> GetCoverAsync(string archivePath, int? maxWidth, CancellationToken cancellationToken) =>
        GetAsync(archivePath, -1, cover: true, maxWidth, cancellationToken);

    /// <inheritdoc />
    public void Invalidate(string archivePath)
    {
        if (string.IsNullOrEmpty(archivePath))
        {
            return;
        }

        try
        {
            var dir = Paths.ThumbnailDirectory;
            if (!Directory.Exists(dir))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(dir, PathHash(archivePath) + "_*"))
            {
                TryDelete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not invalidate thumbnails of {Path}", archivePath);
        }
    }

    /// <inheritdoc />
    public Task<int> TrimAsync(long maxBytes, CancellationToken cancellationToken)
    {
        _logger.LogTrace("Thumbnail cache trim to {MaxBytes} bytes requested", maxBytes);
        return Task.Run(() => Trim(Math.Max(0, maxBytes), cancellationToken), cancellationToken);
    }

    /// <summary>Unsubscribes from the file event bus.</summary>
    public void Dispose() => _subscription.Dispose();

    private static PageImageResult Placeholder(string etag, string error) => new(PlaceholderBytes.Value, "image/png", etag, error);

    private static byte[] CreatePlaceholder()
    {
        using var surface = SKSurface.Create(new SKImageInfo(200, 280));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0x55, 0x55, 0x55));
        using var paint = new SKPaint { Color = new SKColor(0xCC, 0xCC, 0xCC), IsAntialias = true, StrokeWidth = 6, Style = SKPaintStyle.Stroke };
        canvas.DrawRect(30, 50, 140, 180, paint);
        canvas.DrawLine(30, 50, 170, 230, paint);
        canvas.DrawLine(170, 50, 30, 230, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string PathHash(string path) =>
        Hash(OperatingSystem.IsWindows() ? path.Replace('/', '\\').ToUpperInvariant() : path)[..16];

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int SafePageCount(IComicArchive archive)
    {
        try
        {
            return archive.PageCount;
        }
        catch (ArchiveReadException)
        {
            return 0;
        }
    }

    private int Trim(long maxBytes, CancellationToken ct)
    {
        var dir = Paths.ThumbnailDirectory;
        if (!Directory.Exists(dir))
        {
            return 0;
        }

        var removed = 0;
        lock (_trimLock)
        {
            var entries = new List<FileInfo>();
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                var ext = info.Extension.ToLowerInvariant();
                if (ext is ".jpg" or ".webp" && info.Name.Contains('_', StringComparison.Ordinal))
                {
                    entries.Add(info);
                    continue;
                }

                // Orphans: stale temp files and anything that is not a cache entry (recent temp files may be in use).
                if (ext == ".tmp" && DateTime.UtcNow - info.LastWriteTimeUtc < OrphanTempAge)
                {
                    continue;
                }

                if (TryDelete(path))
                {
                    removed++;
                }
            }

            var total = entries.Sum(e => e.Length);
            foreach (var file in entries.OrderBy(e => e.LastWriteTimeUtc))
            {
                if (total <= maxBytes)
                {
                    break;
                }

                ct.ThrowIfCancellationRequested();
                var length = file.Length;
                if (TryDelete(file.FullName))
                {
                    total -= length;
                    removed++;
                }
            }
        }

        return removed;
    }

    private void OnFileEvent(FileEvent e)
    {
        Invalidate(e.Path);
        if (e.NewPath is not null)
        {
            Invalidate(e.NewPath);
        }
    }

    private Task<PageImageResult> GetAsync(string archivePath, int index, bool cover, int? maxWidth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        FileInfo info;
        try
        {
            info = new FileInfo(archivePath);
            if (!info.Exists)
            {
                return Task.FromResult(new PageImageResult(null, null, null, "File not found.", NotFound: true));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Task.FromResult(new PageImageResult(null, null, null, ex.Message, NotFound: true));
        }

        var width = maxWidth is > 0 ? maxWidth : null;
        var what = cover ? "cover" : index.ToString(CultureInfo.InvariantCulture);
        var variant = string.Create(CultureInfo.InvariantCulture, $"{info.Length}|{info.LastWriteTimeUtc.Ticks}|{what}|{width}");
        var key = PathHash(archivePath) + "_" + Hash(variant)[..24];
        var etag = "\"" + Hash(archivePath + "|" + variant)[..32] + "\"";

        var lazy = _inFlight.GetOrAdd(key, k => new Lazy<Task<PageImageResult>>(() => Task.Run(async () =>
        {
            try
            {
                return await ProduceAsync(archivePath, index, cover, width, key, etag).ConfigureAwait(false);
            }
            finally
            {
                _inFlight.TryRemove(key, out _);
            }
        })));
        return lazy.Value.WaitAsync(ct);
    }

    private async Task<PageImageResult> ProduceAsync(string archivePath, int index, bool cover, int? width, string key, string etag)
    {
        if (width is not null)
        {
            var cached = TryReadCache(key, etag);
            if (cached is not null)
            {
                return cached;
            }
        }

        await _decodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref _produced);
            using var archive = Archives.Open(archivePath);
            var pageIndex = cover ? await ResolveCoverIndexAsync(archive).ConfigureAwait(false) : index;
            var page = await archive.ReadPageAsync(pageIndex, CancellationToken.None).ConfigureAwait(false);
            if (page.Data is null)
            {
                var outOfRange = pageIndex < 0 || pageIndex >= SafePageCount(archive);
                return outOfRange
                    ? new PageImageResult(null, null, etag, page.Error ?? "Page not found.", NotFound: true)
                    : Placeholder(etag, page.Error ?? "The page could not be read.");
            }

            return width is null
                ? new PageImageResult(page.Data, page.ContentType ?? ImageFormatSniffer.DetectContentType(page.Data), etag, null)
                : Scale(page.Data, width.Value, key, etag);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Thumbnail for {Path} failed", archivePath);
            return Placeholder(etag, "The page could not be read: " + ex.Message);
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    private async Task<int> ResolveCoverIndexAsync(IComicArchive archive)
    {
        try
        {
            if (archive.HasTags(ComicInfoFormat.FormatId))
            {
                var read = await archive.ReadTagsAsync(ComicInfoFormat.FormatId, CancellationToken.None).ConfigureAwait(false);
                if (read.Success)
                {
                    var list = read.Metadata.GetCoverPageIndexList();
                    if (list.Count > 0 && list[0] >= 0 && list[0] < SafePageCount(archive))
                    {
                        return list[0];
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ArchiveReadException or IOException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "Cover lookup in tags failed, using page 0");
        }

        return 0;
    }

    private PageImageResult Scale(byte[] data, int width, string key, string etag)
    {
        try
        {
            using var bitmap = SKBitmap.Decode(data);
            if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return Placeholder(etag, "The image could not be decoded.");
            }

            var sourceType = ImageFormatSniffer.DetectContentType(data);
            if (bitmap.Width <= width && sourceType is "image/jpeg" or "image/png" or "image/gif" or "image/webp")
            {
                // Never upscale; browser-friendly sources that are already small enough are served as they are.
                return new PageImageResult(data, sourceType, etag, null);
            }

            SKBitmap? resized = null;
            try
            {
                var target = bitmap;
                if (bitmap.Width > width)
                {
                    var height = Math.Max(1, (int)Math.Round(bitmap.Height * (double)width / bitmap.Width));
                    resized = bitmap.Resize(new SKImageInfo(width, height, bitmap.ColorType, bitmap.AlphaType), new SKSamplingOptions(SKCubicResampler.Mitchell));
                    if (resized is null)
                    {
                        return Placeholder(etag, "The image could not be scaled.");
                    }

                    target = resized;
                }

                var hasAlpha = target.AlphaType != SKAlphaType.Opaque && target.Pixels.Any(p => p.Alpha < 255);
                using var image = SKImage.FromBitmap(target);
                using var encoded = image.Encode(hasAlpha ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg, Quality);
                if (encoded is null)
                {
                    return Placeholder(etag, "The image could not be encoded.");
                }

                var bytes = encoded.ToArray();
                WriteCache(key, hasAlpha ? ".webp" : ".jpg", bytes);
                return new PageImageResult(bytes, hasAlpha ? "image/webp" : "image/jpeg", etag, null);
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Image decoding failed");
            return Placeholder(etag, "The image could not be decoded: " + ex.Message);
        }
    }

    private PageImageResult? TryReadCache(string key, string etag)
    {
        try
        {
            foreach (var ext in new[] { ".jpg", ".webp" })
            {
                var file = Path.Combine(Paths.ThumbnailDirectory, key + ext);
                if (!File.Exists(file))
                {
                    continue;
                }

                var bytes = File.ReadAllBytes(file);
                var type = ImageFormatSniffer.DetectContentType(bytes);
                if (type is not ("image/jpeg" or "image/webp"))
                {
                    TryDelete(file); // corrupt entry: purge and regenerate (KI-REQ-14)
                    return null;
                }

                try
                {
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // LRU stamp
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // best effort
                }

                return new PageImageResult(bytes, type, etag, null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Thumbnail cache read failed");
        }

        return null;
    }

    private void WriteCache(string key, string ext, byte[] bytes)
    {
        string? temp = null;
        try
        {
            var dir = Paths.ThumbnailDirectory;
            Directory.CreateDirectory(dir);
            temp = Path.Combine(dir, key + "." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, Path.Combine(dir, key + ext), overwrite: true);
            temp = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Thumbnail cache write failed");
            if (temp is not null)
            {
                TryDelete(temp);
            }
        }
    }
}
