using ComicBaeqqer.Core.Archives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ComicBaeqqer.Tagging.History;

/// <summary>DI registration of the change log (module change-log). Called from <c>AddComicBaeqqerTagging</c>.</summary>
public static class ChangeLogServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IChangeLog"/>, creates it at startup (path history needs the file event subscription from the beginning) and
    /// wraps the registered <see cref="IArchiveConverter"/> in <see cref="ChangeLoggingArchiveConverter"/>. Idempotent. Requires the
    /// core services (policy, event bus) and the app database.
    /// </summary>
    public static IServiceCollection AddComicBaeqqerChangeLog(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(ChangeLogRegistrationMarker)))
        {
            return services;
        }

        services.AddSingleton<ChangeLogRegistrationMarker>();
        services.TryAddSingleton<IChangeLog, ChangeLog>();
        services.TryAddSingleton<IPageOperationService, PageOperationService>();
        services.AddHostedService<ChangeLogActivator>();

        var index = services.ToList().FindLastIndex(d => d.ServiceType == typeof(IArchiveConverter) && d.ServiceKey is null);
        if (index >= 0)
        {
            var inner = services[index];
            services[index] = ServiceDescriptor.Describe(
                typeof(IArchiveConverter),
                sp => new ChangeLoggingArchiveConverter(
                    CreateInner(sp, inner),
                    sp.GetRequiredService<IChangeLog>(),
                    sp.GetRequiredService<Settings.ISettingsStore>(),
                    sp.GetRequiredService<Core.FileSystem.IFileAccessPolicy>(),
                    sp.GetRequiredService<Core.FileSystem.IFileEventBus>()),
                inner.Lifetime);
        }

        return services;
    }

    private static IArchiveConverter CreateInner(IServiceProvider provider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IArchiveConverter instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is { } factory)
        {
            return (IArchiveConverter)factory(provider);
        }

        return (IArchiveConverter)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType ?? typeof(ArchiveConverter));
    }

    private sealed class ChangeLogRegistrationMarker;

    /// <summary>Creates the <see cref="ChangeLog"/> singleton at startup so it receives all move events (constructor does no I/O).</summary>
    private sealed class ChangeLogActivator(IChangeLog log) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = log;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
