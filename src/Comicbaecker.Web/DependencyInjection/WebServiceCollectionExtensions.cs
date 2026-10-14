using Comicbaecker.Core.Configuration;
using Comicbaecker.Tagging.Settings;
using Comicbaecker.Web.Services;
using Comicbaecker.Web.Services.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Comicbaecker.Web.DependencyInjection;

/// <summary>DI registration of the web layer (FROZEN shared file, owned by nobody).</summary>
public static class WebServiceCollectionExtensions
{
    /// <summary>Registers web services: jobs, workspace (per circuit), file sets, dialogs, file browser, image URLs, secrets. Requires Core/Online/Tagging.</summary>
    public static IServiceCollection AddComicbaeckerWeb(this IServiceCollection services, IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        services.AddDataProtection()
            .SetApplicationName("Comicbaecker")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(paths.DataDirectory, "keys")));

        services.Replace(ServiceDescriptor.Singleton<ISecretProtector, DataProtectionSecretProtector>());

        services.AddSingleton<JobService>();
        services.AddSingleton<IJobService>(sp => sp.GetRequiredService<JobService>());
        services.AddHostedService(sp => sp.GetRequiredService<JobService>());
        services.AddHostedService<MaintenanceService>();

        services.TryAddSingleton<IFileBrowserService, FileBrowserService>();
        services.TryAddSingleton<IImageUrlBuilder, ImageUrlBuilder>();

        services.TryAddScoped<IFileSetFactory, FileSetFactory>();
        services.TryAddScoped<IWorkspace, WorkspaceState>();
        services.TryAddScoped<IWorkspaceActions, WorkspaceActions>();
        services.TryAddScoped<IUiDialogService, UiDialogService>();
        services.TryAddScoped<IDialogLauncher, DialogLauncher>();
        services.TryAddScoped<IUserContext, UserContext>();
        return services;
    }
}
