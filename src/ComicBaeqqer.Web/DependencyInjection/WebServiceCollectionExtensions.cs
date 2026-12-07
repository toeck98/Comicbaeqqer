using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Hosting;
using ComicBaeqqer.Web.Services.Layout;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Web.DependencyInjection;

/// <summary>DI registration of the web layer (FROZEN shared file, owned by nobody).</summary>
public static class WebServiceCollectionExtensions
{
    /// <summary>Registers web services: jobs, workspace (per circuit), file sets, dialogs, file browser, image URLs, secrets. Requires Core/Online/Tagging.</summary>
    public static IServiceCollection AddComicBaeqqerWeb(this IServiceCollection services, IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        services.AddDataProtection()
            .SetApplicationName("ComicBaeqqer")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(paths.DataDirectory, "keys")));

        services.Replace(ServiceDescriptor.Singleton<ISecretProtector, DataProtectionSecretProtector>());

        services.AddSingleton<JobService>();
        services.AddSingleton<IJobService>(sp => sp.GetRequiredService<JobService>());
        services.AddHostedService(sp => sp.GetRequiredService<JobService>());
        services.Replace(ServiceDescriptor.Singleton<IUpdateMaintenanceCoordinator, JobServiceMaintenanceCoordinator>());
        services.AddHostedService<MaintenanceService>();
        services.AddHostedService<ShortcutMapPublisher>();

        services.TryAddSingleton<HistoryRestoreService>();
        services.TryAddSingleton<IFileBrowserService, FileBrowserService>();
        services.TryAddSingleton<IImageUrlBuilder, ImageUrlBuilder>();

        services.TryAddScoped<IFileSetFactory, FileSetFactory>();
        services.TryAddScoped<IWorkspace, WorkspaceState>();
        services.TryAddScoped<IWorkspaceActions, WorkspaceActions>();
        services.TryAddScoped<IActionCatalog, ActionCatalog>();
        services.TryAddScoped<ComicBaeqqer.Web.Components.Shell.ShortcutHub>();
        services.TryAddScoped<IContextMenuService, ContextMenuService>();
        services.TryAddScoped<FolderMenuActions>();
        services.TryAddScoped<EditorJumpBridge>();
        services.TryAddScoped<IUiDialogService, UiDialogService>();
        services.TryAddScoped<IDialogLauncher, DialogLauncher>();
        services.TryAddScoped<IUserContext, UserContext>();
        services.TryAddScoped<IAdminAccess, AdminAccess>();
        services.TryAddScoped<SetupHintService>(); // setup hint of the library configuration (plan 11 11.2)

        // workspace layout (plan 08): server-wide storage, per-circuit controller with debounced save
        services.TryAddSingleton<IUserLayoutStore, UserLayoutStore>();
        services.TryAddScoped<LayoutController>();
        return services;
    }
}
