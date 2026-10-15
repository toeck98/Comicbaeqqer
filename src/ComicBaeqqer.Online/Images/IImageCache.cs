using ComicBaeqqer.Core.Configuration;


namespace ComicBaeqqer.Online.Images;

/// <summary>Why an image could not be delivered.</summary>
public enum ImageFetchFailure
{
    /// <summary>HTTP 404 / gone.</summary>
    NotFound,

    /// <summary>Body is not a decodable image (HTML error page etc.).</summary>
    NotAnImage,

    /// <summary>Network error / non-2xx status.</summary>
    Network,

    /// <summary>Exceeded the max image size.</summary>
    TooLarge,

    /// <summary>URL not http/https or host not in the allow-list (SSRF protection).</summary>
    Blocked,

    /// <summary>Timeout.</summary>
    Timeout,
}

/// <summary>Result of <see cref="IImageCache.GetAsync"/>.</summary>
/// <param name="Url">Requested URL.</param>
/// <param name="Data">Image bytes or null.</param>
/// <param name="ContentType">Detected MIME type.</param>
/// <param name="Failure">Failure kind when <paramref name="Data"/> is null.</param>
/// <param name="Message">Failure detail incl. URL and HTTP status (KI-REQ-11).</param>
/// <param name="FromCache">True when served from the cache.</param>
public sealed record ImageFetchResult(string Url, byte[]? Data, string? ContentType, ImageFetchFailure? Failure, string? Message, bool FromCache)
{
    /// <summary>True if data is available.</summary>
    public bool Success => Data is not null;
}

/// <summary>
/// Cover image fetcher + disk cache (Python <c>ImageFetcher</c>, spec 05 §8.4 "Port design"; KI-REQ-14, T35-T40, #843,
/// #832, #41): http/https only with host allow-list, IHttpClientFactory client "images" with timeout, 2xx required, size
/// cap, image validation (SkiaSharp codec / magic bytes), files named by SHA-256 of the URL under
/// <see cref="IAppPaths.ImageCacheDirectory"/>/&lt;2 hex&gt;/, atomic temp+move writes, index table in the cache DB with
/// relative paths, self-healing (corrupt/missing file -> delete + refetch, missing table -> recreate), in-flight
/// de-duplication per URL, LRU eviction by size/age. Download succeeds even if caching fails (T39). Thread-safe singleton.
/// Module online-comicvine.
/// </summary>
public interface IImageCache
{
    /// <summary>Gets an image (cache first). Never throws for network/content problems (result carries the failure); throws only OperationCanceledException.</summary>
    Task<ImageFetchResult> GetAsync(string url, CancellationToken cancellationToken);

    /// <summary>True if the URL may be fetched (scheme + allow-list).</summary>
    bool IsAllowed(string url);

    /// <summary>Evicts by age/size; returns the number of removed entries (incl. orphan files).</summary>
    Task<int> EvictAsync(CancellationToken cancellationToken);

    /// <summary>Removes all cached images and index rows (safe while running).</summary>
    Task ClearAsync(CancellationToken cancellationToken);
}
