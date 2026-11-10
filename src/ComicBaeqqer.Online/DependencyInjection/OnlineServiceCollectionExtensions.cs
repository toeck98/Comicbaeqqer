using System.Net;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Maintenance;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Online.DependencyInjection;

/// <summary>DI registration of ComicBaeqqer.Online. Shared file (the freeze was lifted with plan 15).</summary>
public static class OnlineServiceCollectionExtensions
{
    /// <summary>Registers metadata sources, cache, rate limiters, image cache and the maintenance service. Requires AddComicBaeqqerCore.</summary>
    public static IServiceCollection AddComicBaeqqerOnline(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOnlineSettingsProvider>(_ => new DefaultOnlineSettingsProvider());

        services.AddHttpClient(ComicVineConstants.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ComicBaeqqer/" + (typeof(ComicVineSource).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });

        services.AddHttpClient(ImageCache.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ComicBaeqqer image fetcher/" + (typeof(ImageCache).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"));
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
