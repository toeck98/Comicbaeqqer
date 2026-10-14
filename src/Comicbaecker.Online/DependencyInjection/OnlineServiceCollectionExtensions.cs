using System.Net;
using Comicbaecker.Online.Cache;
using Comicbaecker.Online.ComicVine;
using Comicbaecker.Online.Images;
using Comicbaecker.Online.Maintenance;
using Comicbaecker.Online.RateLimiting;
using Comicbaecker.Online.Settings;
using Comicbaecker.Online.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Comicbaecker.Online.DependencyInjection;

/// <summary>DI registration of Comicbaecker.Online. FROZEN shared file (owned by nobody).</summary>
public static class OnlineServiceCollectionExtensions
{
    /// <summary>Registers metadata sources, cache, rate limiters, image cache and the maintenance service. Requires AddComicbaeckerCore.</summary>
    public static IServiceCollection AddComicbaeckerOnline(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOnlineSettingsProvider>(_ => new DefaultOnlineSettingsProvider());

        services.AddHttpClient(ComicVineConstants.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Comicbaecker/" + (typeof(ComicVineSource).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });

        services.AddHttpClient(ImageCache.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Comicbaecker image fetcher/" + (typeof(ImageCache).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"));
        });

        services.TryAddSingleton<IOnlineCache, SqliteOnlineCache>();
        services.TryAddSingleton<IRateLimiterRegistry, RateLimiterRegistry>();
        services.TryAddSingleton<IImageCache, ImageCache>();
        services.AddSingleton<IMetadataSource, ComicVineSource>();
        services.TryAddSingleton<IMetadataSourceRegistry, MetadataSourceRegistry>();
        services.AddHostedService<OnlineCacheMaintenanceService>();
        return services;
    }
}
