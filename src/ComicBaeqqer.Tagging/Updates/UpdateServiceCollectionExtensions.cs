using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>DI registration of the version information and the update check (plan 16 16.2).</summary>
public static class UpdateServiceCollectionExtensions
{
    /// <summary>
    /// Registers the named <see cref="HttpClient"/>, <see cref="IUpdateService"/> and the periodic <see cref="UpdateCheckService"/> (which only
    /// queries GitHub while <c>General.CheckForNewVersion</c> is on). Requires the settings store and <see cref="TimeProvider"/>.
    /// </summary>
    public static IServiceCollection AddComicBaeqqerUpdates(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(UpdateService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(FileSystemReleaseStore.DownloadHttpClientName, client => client.Timeout = TimeSpan.FromMinutes(10));
        services.TryAddSingleton<IUpdateService, UpdateService>();
        services.AddHostedService<UpdateCheckService>();
        services.TryAddSingleton<IBackupService, SnapshotBackupService>();
        services.AddHostedService<BackupCleanupService>();
        services.TryAddSingleton<IUpdateStateStore, UpdateStateStore>();
        services.TryAddSingleton<IReleaseStore, FileSystemReleaseStore>();
        services.TryAddSingleton<IUpdateMaintenanceCoordinator, NoOpUpdateMaintenanceCoordinator>();
        services.TryAddSingleton<IUpdateRestartTrigger, HostLifetimeUpdateRestartTrigger>();
        services.TryAddSingleton<IUpdateInstaller, UpdateInstaller>();
        services.AddHostedService<UpdateConfirmationService>();
        return services;
    }
}
