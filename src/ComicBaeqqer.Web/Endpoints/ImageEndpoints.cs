using System.Globalization;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Online.Images;
using Microsoft.Net.Http.Headers;

namespace ComicBaeqqer.Web.Endpoints;

/// <summary>
/// Minimal API endpoints for images (spec 03 §6 "Port (Blazor Server)", docs/plans/02-dateiexplorer.md "Thumbnails", spec 05
/// §8.4, spec 09 §0): bytes never travel through the SignalR circuit. Routes are FROZEN (mapped in
/// <see cref="EndpointRouteBuilderExtensions"/>, URLs built by IImageUrlBuilder); handler bodies are owned by module web-explorer-editor.
/// Rules: resolve root + path with IFileAccessPolicy.Resolve (Read) on EVERY request, 404 for unknown files / out of range,
/// 422 + placeholder + "X-Page-Error" header for unreadable pages (never silently another image, B-20/B-33), Content-Type from
/// magic bytes, ETag + Cache-Control: private, cancellation via HttpContext.RequestAborted. Remote images only through
/// IImageCache with its host allow-list (no hot-linking, SSRF protection).
/// </summary>
public static class ImageEndpoints
{
    private const int MaxWidth = 4096;

    private const string PlaceholderSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"200\" height=\"280\" viewBox=\"0 0 200 280\"><rect width=\"200\" height=\"280\" fill=\"#ddd\"/>" +
        "<text x=\"100\" y=\"140\" font-family=\"sans-serif\" font-size=\"16\" text-anchor=\"middle\" fill=\"#666\">Seite nicht lesbar</text></svg>";

    /// <summary>GET /api/page?root=&amp;path=&amp;index=&amp;w= – page image or scaled page.</summary>
    public static async Task<IResult> GetPageAsync(string root, string path, int index, int? w, IFileAccessPolicy policy, IThumbnailService thumbnails, HttpContext context)
    {
        if (index < 0 || !TryResolve(policy, root, path, out var fullPath))
        {
            return Results.NotFound();
        }

        return await ServeAsync(context, fullPath, index, cover: false, ClampWidth(w), thumbnails).ConfigureAwait(false);
    }

    /// <summary>GET /api/thumb?root=&amp;path=&amp;w= – cover thumbnail.</summary>
    public static async Task<IResult> GetThumbAsync(string root, string path, int? w, IFileAccessPolicy policy, IThumbnailService thumbnails, HttpContext context)
    {
        if (!TryResolve(policy, root, path, out var fullPath))
        {
            return Results.NotFound();
        }

        return await ServeAsync(context, fullPath, 0, cover: true, ClampWidth(w), thumbnails).ConfigureAwait(false);
    }

    /// <summary>GET /api/images/remote?url= – remote cover through the image cache.</summary>
    public static async Task<IResult> GetRemoteImageAsync(string url, IImageCache images, HttpContext context)
    {
        var ct = context.RequestAborted;
        if (string.IsNullOrWhiteSpace(url) || !images.IsAllowed(url))
        {
            return Results.NotFound(); // SSRF protection: only http/https hosts of the allow-list
        }

        try
        {
            var result = await images.GetAsync(url, ct).ConfigureAwait(false);
            if (result.Data is null || result.Data.Length == 0)
            {
                return Results.NotFound();
            }

            var type = ImageFormatSniffer.DetectContentType(result.Data);
            if (type is null)
            {
                return Results.NotFound();
            }

            Headers(context, "private, max-age=86400");
            return Results.File(result.Data, type);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(499);
        }
        catch (Exception ex)
        {
            Log(context).LogWarning(ex, "Remote image request failed");
            return Results.NotFound();
        }
    }

    private static bool TryResolve(IFileAccessPolicy policy, string root, string path, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(root) || path is null)
        {
            return false;
        }

        try
        {
            var check = policy.Resolve(new FileLocation(root, path.Trim('/')), FileAccessKind.Read); // every request, KI-REQ-07
            if (!check.Allowed || check.FullPath is null || !(File.Exists(check.FullPath) || Directory.Exists(check.FullPath)))
            {
                return false; // denied and unknown look the same
            }

            fullPath = check.FullPath;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static int? ClampWidth(int? w) => w is null or <= 0 ? null : Math.Min(w.Value, MaxWidth);

    private static async Task<IResult> ServeAsync(HttpContext context, string fullPath, int index, bool cover, int? width, IThumbnailService thumbnails)
    {
        var ct = context.RequestAborted;
        try
        {
            PageImageResult result;
            try
            {
                result = cover
                    ? await thumbnails.GetCoverAsync(fullPath, width, ct).ConfigureAwait(false)
                    : await thumbnails.GetPageAsync(fullPath, index, width, ct).ConfigureAwait(false);
            }
            catch (NotImplementedException)
            {
                // thumbnail service not available yet: degrade to the original page image
                result = await ReadOriginalAsync(context, fullPath, index, ct).ConfigureAwait(false);
            }

            if (result.NotFound)
            {
                // "no such page" is a 404, but a corrupt/empty archive has no pages at all: that is an unreadable file (422 + placeholder)
                return await NotFoundOrUnreadableAsync(context, fullPath, index, cover, result.Error, ct).ConfigureAwait(false);
            }

            var type = result.Data is { Length: > 0 } data ? ImageFormatSniffer.DetectContentType(data) : null;
            if (result.Error is not null || type is null)
            {
                return Unreadable(context, result.Error ?? "not a supported image", fullPath);
            }

            Headers(context, "private, no-cache");
            return Results.File(result.Data!, type, entityTag: ToEntityTag(result.ETag));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(499);
        }
        catch (Exception ex)
        {
            Log(context).LogWarning(ex, "Image request for '{Path}' failed", fullPath);
            return Unreadable(context, ex.Message, fullPath);
        }
    }

    // Decides what a "not found" answer of the thumbnail service means: out of range page of a readable archive -> 404;
    // vanished file -> 404; archive that cannot be opened or holds no images -> 422 with the placeholder (never a silent 404).
    private static async Task<IResult> NotFoundOrUnreadableAsync(HttpContext context, string fullPath, int index, bool cover, string? error, CancellationToken ct)
    {
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return Results.NotFound();
        }

        var archives = context.RequestServices.GetService<IComicArchiveFactory>();
        if (archives is null)
        {
            return Results.NotFound();
        }

        try
        {
            var reason = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                using var archive = archives.Open(fullPath);
                var caps = archive.GetCapabilities();
                if (!caps.CanRead)
                {
                    return caps.UnsupportedReason ?? "the archive cannot be read";
                }

                var count = archive.PageCount;
                if (count == 0)
                {
                    return "the archive contains no readable images";
                }

                return cover || index < count ? error ?? "the page cannot be read" : null; // in range = a real read problem, beyond = no such page
            }, ct).ConfigureAwait(false);
            return reason is null ? Results.NotFound() : Unreadable(context, reason, fullPath);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(499);
        }
        catch (Exception ex)
        {
            Log(context).LogWarning(ex, "Opening '{Path}' for the image request failed", fullPath);
            return Unreadable(context, ex.Message, fullPath);
        }
    }

    private static async Task<PageImageResult> ReadOriginalAsync(HttpContext context, string fullPath, int index, CancellationToken ct)
    {
        var archives = context.RequestServices.GetService<IComicArchiveFactory>();
        if (archives is null)
        {
            return new PageImageResult(null, null, null, "image service not available");
        }

        try
        {
            using var archive = archives.Open(fullPath);
            if (archive.PageCount == 0)
            {
                return new PageImageResult(null, null, null, "the archive contains no readable images");
            }

            if (index >= archive.PageCount)
            {
                return new PageImageResult(null, null, null, null, NotFound: true);
            }

            var page = await archive.ReadPageAsync(index, ct).ConfigureAwait(false);
            if (!page.Success)
            {
                return new PageImageResult(null, null, null, page.Error ?? "page cannot be read");
            }

            var version = archive.Version;
            var etag = string.Create(CultureInfo.InvariantCulture, $"{version?.Length}-{version?.LastWriteUtc.Ticks}-{index}");
            return new PageImageResult(page.Data, page.ContentType, etag, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PageImageResult(null, null, null, ex.Message);
        }
    }

    private static EntityTagHeaderValue? ToEntityTag(string? etag)
    {
        var raw = etag?.Trim().Trim('"');
        return string.IsNullOrEmpty(raw) || raw.Any(c => c is '"' or < ' ') ? null : new EntityTagHeaderValue("\"" + raw + "\"");
    }

    // 422 + placeholder + X-Page-Error: the page is unreadable, never silently another image (B-20/B-33, GM-28)
    private static IResult Unreadable(HttpContext context, string error, string fullPath)
    {
        var text = error.Replace(fullPath, System.IO.Path.GetFileName(fullPath), StringComparison.OrdinalIgnoreCase);
        var header = new StringBuilder();
        foreach (var c in text)
        {
            if (header.Length >= 200)
            {
                break;
            }

            header.Append(c is < ' ' or > '~' ? ' ' : c); // header values: printable ASCII only
        }

        context.Response.Headers["X-Page-Error"] = header.ToString().Trim();
        Headers(context, "private, no-store");
        return Results.Text(PlaceholderSvg, "image/svg+xml", Encoding.UTF8, StatusCodes.Status422UnprocessableEntity);
    }

    private static void Headers(HttpContext context, string cacheControl)
    {
        context.Response.Headers.CacheControl = cacheControl;
        context.Response.Headers.XContentTypeOptions = "nosniff";
    }

    private static ILogger Log(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ComicBaeqqer.ImageEndpoints");
}
