using Comicbaecker.Core.Archives;
using Comicbaecker.Core.FileSystem;
using Comicbaecker.Online.Images;

namespace Comicbaecker.Web.Endpoints;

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
    /// <summary>GET /api/page?root=&amp;path=&amp;index=&amp;w= – page image or scaled page.</summary>
    public static Task<IResult> GetPageAsync(string root, string path, int index, int? w, IFileAccessPolicy policy, IThumbnailService thumbnails, HttpContext context) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/03-archives.md §6 Port, docs/plans/02-dateiexplorer.md");

    /// <summary>GET /api/thumb?root=&amp;path=&amp;w= – cover thumbnail.</summary>
    public static Task<IResult> GetThumbAsync(string root, string path, int? w, IFileAccessPolicy policy, IThumbnailService thumbnails, HttpContext context) =>
        throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Thumbnails), docs/spec/08-gui-main-window.md §4");

    /// <summary>GET /api/images/remote?url= – remote cover through the image cache.</summary>
    public static Task<IResult> GetRemoteImageAsync(string url, IImageCache images, HttpContext context) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/05-talkers-cache-images.md §8.4, docs/spec/09-gui-dialogs.md §0");
}
