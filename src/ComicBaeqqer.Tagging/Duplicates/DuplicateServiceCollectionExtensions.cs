using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>DI registration of the duplicate finder (docs/plans/07 section 7.11).</summary>
public static class DuplicateServiceCollectionExtensions
{
    /// <summary>Registers the ignore list, the finder and the background search service as singletons.</summary>
    public static IServiceCollection AddComicBaeqqerDuplicates(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDuplicateIgnoreStore, DuplicateIgnoreStore>();
        services.TryAddSingleton<IDuplicateFinder, DuplicateFinder>();
        services.TryAddSingleton<IDuplicateSearchService, DuplicateSearchService>();
        return services;
    }
}
