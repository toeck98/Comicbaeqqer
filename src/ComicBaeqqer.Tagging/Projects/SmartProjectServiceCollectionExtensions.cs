using ComicBaeqqer.Tagging.Index;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>DI registration of the smart project services (module tagging-data, called from <c>AddComicBaeqqerTagging</c>).</summary>
public static class SmartProjectServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IIndexChangeNotifier"/>, <see cref="ISmartProjectEvaluator"/> and <see cref="ISmartProjectService"/> (implemented by <see cref="ProjectStore"/>).</summary>
    public static IServiceCollection AddComicBaeqqerSmartProjects(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IIndexChangeNotifier>(sp => sp.GetRequiredService<IMetadataIndex>() as IIndexChangeNotifier ?? new NoIndexChanges());
        services.TryAddSingleton<ISmartProjectEvaluator, SmartProjectEvaluator>();
        services.TryAddSingleton<ISmartProjectService>(sp => sp.GetRequiredService<IProjectStore>() as ISmartProjectService
            ?? throw new InvalidOperationException("The registered project store does not support smart projects."));
        return services;
    }

    private sealed class NoIndexChanges : IIndexChangeNotifier
    {
#pragma warning disable CS0067 // never raised
        public event Action? IndexChanged;
#pragma warning restore CS0067
    }
}
