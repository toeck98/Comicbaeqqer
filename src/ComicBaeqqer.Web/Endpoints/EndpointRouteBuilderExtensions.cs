namespace ComicBaeqqer.Web.Endpoints;

/// <summary>Maps all minimal API endpoints (FROZEN shared file; handlers in <see cref="ImageEndpoints"/>; URLs built by IImageUrlBuilder).</summary>
public static class EndpointRouteBuilderExtensions
{
    /// <summary>Maps the image endpoints below <c>/api</c> (authorization follows the app's fallback policy).</summary>
    public static IEndpointRouteBuilder MapComicBaeqqerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api");
        api.MapGet("/page", ImageEndpoints.GetPageAsync).WithName("PageImage");
        api.MapGet("/thumb", ImageEndpoints.GetThumbAsync).WithName("Thumbnail");
        api.MapGet("/images/remote", ImageEndpoints.GetRemoteImageAsync).WithName("RemoteImage");
        return endpoints;
    }
}
