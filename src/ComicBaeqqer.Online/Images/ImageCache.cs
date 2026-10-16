using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Online.Images;

/// <summary>
/// Default <see cref="IImageCache"/> (module online-comicvine, spec 05 §8.4; KI-REQ-14, T35-T40, #843, #832, #41, SRC-26).
/// Files live under <c>&lt;ImageCacheDirectory&gt;/&lt;2 hex&gt;/&lt;sha256 of url&gt;.&lt;ext&gt;</c>, the index (relative paths) in the
/// shared cache database. The download is shared by all concurrent callers of the same URL and is not cancelled by a single
/// caller; it is bounded by the configured timeout and size limit. Failure to cache never loses a downloaded image (T39).
/// </summary>
public sealed class ImageCache : IImageCache
{
    /// <summary>HttpClient name registered by AddComicBaeqqerOnline.</summary>
    public const string HttpClientName = "images";

    private const int SchemaVersion = 1;
    private const long Megabyte = 1024L * 1024L;

    /// <summary>Real-clock grace period before an unreferenced file counts as orphan (a file may be written just before its index row).</summary>
    private static readonly TimeSpan OrphanGrace = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan AccessTouchInterval = TimeSpan.FromHours(1);

    private static readonly string[] Schema =
    [
        "CREATE TABLE IF NOT EXISTS Images(url TEXT NOT NULL PRIMARY KEY, file TEXT NOT NULL, content_type TEXT, size INTEGER NOT NULL, fetched_utc INTEGER NOT NULL, last_access_utc INTEGER NOT NULL);",
    ];

    private static readonly string[] Drop = ["DROP TABLE IF EXISTS Images;"];

    private readonly ILogger<ImageCache> _logger;
    private readonly SqliteStore _store;
    private readonly ConcurrentDictionary<string, Lazy<Task<ImageFetchResult>>> _inflight = new(StringComparer.Ordinal);

    /// <summary>Creates the cache (no I/O in the constructor).</summary>
    public ImageCache(IHttpClientFactory httpClientFactory, IAppPaths paths, IOnlineSettingsProvider settings, TimeProvider timeProvider, ILogger<ImageCache>? logger = null)
    {
        HttpClientFactory = httpClientFactory;
        Paths = paths;
        Settings = settings;
        TimeProvider = timeProvider;
        _logger = logger ?? NullLogger<ImageCache>.Instance;
        _store = new SqliteStore(() => paths.CacheDatabase, "image-index", SchemaVersion, Schema, Drop, _logger);
    }

    /// <summary>HTTP client factory.</summary>
    public IHttpClientFactory HttpClientFactory { get; }

    /// <summary>Paths.</summary>
    public IAppPaths Paths { get; }

    /// <summary>Settings provider (limits, allow-list).</summary>
    public IOnlineSettingsProvider Settings { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public async Task<ImageFetchResult> GetAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(url) || !IsAllowed(url))
        {
            return Fail(url ?? "", ImageFetchFailure.Blocked, $"Image URL is not allowed (only http/https on allowed hosts): {SourceUrls.RedactApiKey(url ?? "")}");
        }

        var lazy = _inflight.GetOrAdd(url, u => new Lazy<Task<ImageFetchResult>>(() => Task.Run(() => LoadAsync(u)), LazyThreadSafetyMode.ExecutionAndPublication));
        return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool IsAllowed(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return IsAllowed(uri);
    }

    /// <inheritdoc />
    public async Task<int> EvictAsync(CancellationToken cancellationToken)
    {
        var limits = Settings.Current.Images;
        var now = Now();
        var maxAge = (long)TimeSpan.FromDays(Math.Max(1, limits.MaxAgeDays)).TotalMilliseconds;
        var maxBytes = Math.Max(1, limits.MaxSizeMb) * Megabyte;
        var root = Paths.ImageCacheDirectory;

        var rows = await _store.RunAsync(
            connection =>
            {
                var list = new List<(string Url, string File, long Size, long Access)>();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT url, file, size, last_access_utc FROM Images;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3)));
                }

                return list;
            },
            cancellationToken).ConfigureAwait(false);

        var remove = new List<(string Url, string File)>();
        var keep = new List<(string Url, string File, long Size, long Access)>();
        foreach (var row in rows)
        {
            var full = ResolveInside(root, row.File);
            if (now - row.Access > maxAge || full is null || !File.Exists(full))
            {
                remove.Add((row.Url, row.File));
            }
            else
            {
                keep.Add(row);
            }
        }

        var total = keep.Sum(r => r.Size);
        if (total > maxBytes)
        {
            foreach (var row in keep.OrderBy(r => r.Access).ThenBy(r => r.Url, StringComparer.Ordinal).ToList())
            {
                if (total <= maxBytes)
                {
                    break;
                }

                total -= row.Size;
                keep.Remove(row);
                remove.Add((row.Url, row.File));
            }
        }

        if (remove.Count > 0)
        {
            await _store.RunAsync(
                connection =>
                {
                    using var tx = connection.BeginTransaction(deferred: false);
                    foreach (var (url, _) in remove)
                    {
                        using var cmd = connection.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = "DELETE FROM Images WHERE url=$u;";
                        cmd.Parameters.AddWithValue("$u", url);
                        cmd.ExecuteNonQuery();
                    }

                    tx.Commit();
                    return 0;
                },
                cancellationToken).ConfigureAwait(false);
            foreach (var (_, file) in remove)
            {
                DeleteFileQuietly(ResolveInside(root, file));
            }
        }

        var removed = remove.Count + RemoveOrphans(root, keep.Select(r => r.File), cancellationToken);
        if (removed > 0)
        {
            _logger.LogDebug("Image cache eviction removed {Count} entries/files", removed);
        }

        return removed;
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken)
    {
        await _store.RunAsync(
            connection =>
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "DELETE FROM Images;";
                return cmd.ExecuteNonQuery();
            },
            cancellationToken).ConfigureAwait(false);

        var root = Paths.ImageCacheDirectory;
        try
        {
            if (Directory.Exists(root))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (Directory.Exists(entry))
                        {
                            Directory.Delete(entry, true);
                        }
                        else
                        {
                            File.Delete(entry);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex, "Could not delete cached image entry {Entry}", entry);
                    }
                }
            }

            Directory.CreateDirectory(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not clear the image cache directory {Directory}", root);
        }
    }

    private static ImageFetchResult Fail(string url, ImageFetchFailure failure, string message) => new(url, null, null, failure, message, false);

    private static string ExtensionOf(string contentType) => contentType switch
    {
        "image/jpeg" => "jpg",
        "image/png" => "png",
        "image/gif" => "gif",
        "image/webp" => "webp",
        "image/bmp" => "bmp",
        "image/tiff" => "tif",
        "image/avif" => "avif",
        "image/heif" => "heif",
        "image/jxl" => "jxl",
        _ => "img",
    };

    private static string HashOf(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();

    /// <summary>Resolves a stored relative path below <paramref name="root"/>; null if it would escape the cache directory.</summary>
    private static string? ResolveInside(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
        {
            return null;
        }

        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static void DeleteFileQuietly(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort; eviction removes it later as orphan
        }
    }

    private long Now() => TimeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    private bool IsAllowed(Uri uri)
    {
        if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        foreach (var raw in Settings.Current.Images.AllowedHosts)
        {
            var pattern = raw?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            if (pattern.StartsWith("*.", StringComparison.Ordinal))
            {
                if (host.EndsWith(pattern[1..], StringComparison.Ordinal) && host.Length > pattern.Length - 1)
                {
                    return true;
                }
            }
            else if (host == pattern)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<ImageFetchResult> LoadAsync(string url)
    {
        try
        {
            var cached = await TryReadCacheAsync(url).ConfigureAwait(false);
            if (cached is not null)
            {
                return cached;
            }

            var fetched = await DownloadAsync(url).ConfigureAwait(false);
            if (fetched.Data is not null && fetched.ContentType is not null)
            {
                try
                {
                    await StoreAsync(url, fetched.Data, fetched.ContentType).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not cache image {Url}; delivering the downloaded data anyway", SourceUrls.RedactApiKey(url));
                }
            }

            return fetched;
        }
        finally
        {
            _inflight.TryRemove(url, out _);
        }
    }

    private async Task<ImageFetchResult?> TryReadCacheAsync(string url)
    {
        try
        {
            var row = await _store.RunAsync(
                connection =>
                {
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = "SELECT file, content_type, size, last_access_utc FROM Images WHERE url=$u;";
                    cmd.Parameters.AddWithValue("$u", url);
                    using var reader = cmd.ExecuteReader();
                    return reader.Read() ? (File: reader.GetString(0), Type: reader.IsDBNull(1) ? null : reader.GetString(1), Size: reader.GetInt64(2), Access: reader.GetInt64(3)) : ((string File, string? Type, long Size, long Access)?)null;
                },
                CancellationToken.None).ConfigureAwait(false);
            if (row is null)
            {
                return null;
            }

            var full = ResolveInside(Paths.ImageCacheDirectory, row.Value.File);
            byte[]? data = null;
            if (full is not null)
            {
                try
                {
                    data = await File.ReadAllBytesAsync(full).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug(ex, "Cached image file missing or unreadable for {Url}", SourceUrls.RedactApiKey(url));
                }
            }

            var sniffed = data is null ? null : ImageFormatSniffer.DetectContentType(data);
            if (data is null || sniffed is null || data.Length != row.Value.Size)
            {
                _logger.LogWarning("Purging corrupt or missing cached image for {Url}", SourceUrls.RedactApiKey(url));
                await PurgeAsync(url, full).ConfigureAwait(false);
                return null;
            }

            var now = Now();
            if (now - row.Value.Access > AccessTouchInterval.TotalMilliseconds)
            {
                try
                {
                    await _store.RunAsync(
                        connection =>
                        {
                            using var cmd = connection.CreateCommand();
                            cmd.CommandText = "UPDATE Images SET last_access_utc=$t WHERE url=$u;";
                            cmd.Parameters.AddWithValue("$t", now);
                            cmd.Parameters.AddWithValue("$u", url);
                            return cmd.ExecuteNonQuery();
                        },
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (SqliteException ex)
                {
                    _logger.LogDebug(ex, "Could not update the image access time");
                }
            }

            return new ImageFetchResult(url, data, sniffed, null, null, true);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Image cache lookup failed for {Url}; treating as miss", SourceUrls.RedactApiKey(url));
            return null;
        }
    }

    private async Task PurgeAsync(string url, string? fullPath)
    {
        DeleteFileQuietly(fullPath);
        try
        {
            await _store.RunAsync(
                connection =>
                {
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = "DELETE FROM Images WHERE url=$u;";
                    cmd.Parameters.AddWithValue("$u", url);
                    return cmd.ExecuteNonQuery();
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            _logger.LogDebug(ex, "Could not delete the image index row");
        }
    }

    private async Task<ImageFetchResult> DownloadAsync(string url)
    {
        var limits = Settings.Current.Images;
        var maxBytes = Math.Max(1, limits.MaxImageSizeMb) * Megabyte;
        var safeUrl = SourceUrls.RedactApiKey(url);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, limits.TimeoutSeconds)), TimeProvider);
        try
        {
            var client = HttpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null && !IsAllowed(finalUri))
            {
                return Fail(url, ImageFetchFailure.Blocked, $"Image request was redirected to a host that is not allowed: {SourceUrls.RedactApiKey(finalUri.ToString())}");
            }

            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return Fail(url, ImageFetchFailure.NotFound, $"Image not found (HTTP {status}): {safeUrl}");
            }

            if (!response.IsSuccessStatusCode)
            {
                return Fail(url, ImageFetchFailure.Network, $"Image download failed (HTTP {status}): {safeUrl}");
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrEmpty(mediaType) && !IsImageLike(mediaType))
            {
                return Fail(url, ImageFetchFailure.NotAnImage, $"Server answered with content type '{mediaType}', not an image: {safeUrl}");
            }

            if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
            {
                return Fail(url, ImageFetchFailure.TooLarge, $"Image is larger than the allowed {maxBytes / Megabyte} MB: {safeUrl}");
            }

            using var body = new MemoryStream();
            await using (var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false)) > 0)
                {
                    if (body.Length + read > maxBytes)
                    {
                        return Fail(url, ImageFetchFailure.TooLarge, $"Image is larger than the allowed {maxBytes / Megabyte} MB: {safeUrl}");
                    }

                    body.Write(buffer, 0, read);
                }
            }

            var data = body.ToArray();
            var detected = ImageFormatSniffer.DetectContentType(data);
            if (detected is null)
            {
                return Fail(url, ImageFetchFailure.NotAnImage, $"Downloaded data is not a supported image ({data.Length} bytes): {safeUrl}");
            }

            return new ImageFetchResult(url, data, detected, null, null, false);
        }
        catch (OperationCanceledException)
        {
            return Fail(url, ImageFetchFailure.Timeout, $"Image download timed out after {Math.Max(1, limits.TimeoutSeconds)} s: {safeUrl}");
        }
        catch (HttpRequestException ex)
        {
            return Fail(url, ImageFetchFailure.Network, $"Image download failed ({SourceUrls.RedactApiKey(ex.Message)}): {safeUrl}");
        }
    }

    private static bool IsImageLike(string mediaType) =>
        mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("binary/octet-stream", StringComparison.OrdinalIgnoreCase);

    private async Task StoreAsync(string url, byte[] data, string contentType)
    {
        var hash = HashOf(url);
        var relative = hash[..2] + "/" + hash + "." + ExtensionOf(contentType);
        var root = Paths.ImageCacheDirectory;
        var full = ResolveInside(root, relative) ?? throw new IOException("Invalid image cache path.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, data).ConfigureAwait(false);
            File.Move(temp, full, true);
        }
        catch
        {
            DeleteFileQuietly(temp);
            throw;
        }

        var now = Now();
        var previous = await _store.RunAsync(
            connection =>
            {
                using var tx = connection.BeginTransaction(deferred: false);
                string? old = null;
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = tx;
                    read.CommandText = "SELECT file FROM Images WHERE url=$u;";
                    read.Parameters.AddWithValue("$u", url);
                    old = read.ExecuteScalar() as string;
                }

                using (var upsert = connection.CreateCommand())
                {
                    upsert.Transaction = tx;
                    upsert.CommandText =
                        "INSERT INTO Images(url, file, content_type, size, fetched_utc, last_access_utc) VALUES($u,$f,$c,$s,$t,$t) " +
                        "ON CONFLICT(url) DO UPDATE SET file=excluded.file, content_type=excluded.content_type, size=excluded.size, fetched_utc=excluded.fetched_utc, last_access_utc=excluded.last_access_utc;";
                    upsert.Parameters.AddWithValue("$u", url);
                    upsert.Parameters.AddWithValue("$f", relative);
                    upsert.Parameters.AddWithValue("$c", contentType);
                    upsert.Parameters.AddWithValue("$s", (long)data.Length);
                    upsert.Parameters.AddWithValue("$t", now);
                    upsert.ExecuteNonQuery();
                }

                tx.Commit();
                return old;
            },
            CancellationToken.None).ConfigureAwait(false);

        if (previous is not null && !string.Equals(previous, relative, StringComparison.Ordinal))
        {
            DeleteFileQuietly(ResolveInside(root, previous)); // T37: no orphan left behind by a replaced entry
        }
    }

    private int RemoveOrphans(string root, IEnumerable<string> referenced, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
        {
            return 0;
        }

        var known = new HashSet<string>(referenced.Select(r => Path.GetFullPath(Path.Combine(root, r.Replace('/', Path.DirectorySeparatorChar)))), StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (known.Contains(Path.GetFullPath(file)))
                {
                    continue;
                }

                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < OrphanGrace)
                    {
                        continue;
                    }

                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug(ex, "Could not delete orphan image file {File}", file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not scan the image cache directory {Directory}", root);
        }

        return removed;
    }
}
