using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Tagging.ImageCleanup;

/// <summary>DI registration of the image cleanup (plan 07 section 7.10). Called from <c>AddComicBaeqqerTagging</c>.</summary>
public static class ImageCleanupServiceCollectionExtensions
{
    /// <summary>Registers the fingerprint store, the image lists and the cleanup service (idempotent).</summary>
    public static IServiceCollection AddComicBaeqqerImageCleanup(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPageFingerprintStore, PageFingerprintStore>();
        services.TryAddSingleton<IImageListStore, ImageListStore>();
        services.TryAddSingleton<IImageCleanupService, ImageCleanupService>();
        return services;
    }
}
