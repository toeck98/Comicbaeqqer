using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.DependencyInjection;

/// <summary>
/// Creates the singletons that subscribe to <see cref="ComicBaeqqer.Core.FileSystem.IFileEventBus"/> in their constructors
/// (metadata index, project store, 7-Zip extract cache, thumbnail service) once at startup, so file moves/changes published
/// before anybody used them are not missed (plan 03 "Pfadänderungen"). FROZEN, complete. Constructors of these services must
/// not throw; a failing constructor is logged and does not stop the host.
/// </summary>
public sealed class FileEventSubscriberActivator : IHostedService
{
    private static readonly Type[] SubscriberTypes = [typeof(IMetadataIndex), typeof(IProjectStore), typeof(IExtractCache), typeof(IThumbnailService), typeof(ComicBaeqqer.Tagging.Folders.FolderSettingsFollower)];

    private readonly IServiceProvider _services;
    private readonly ILogger<FileEventSubscriberActivator> _logger;

    /// <summary>Creates the activator.</summary>
    public FileEventSubscriberActivator(IServiceProvider services, ILogger<FileEventSubscriberActivator> logger)
    {
        _services = services;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var type in SubscriberTypes)
        {
            try
            {
                _ = _services.GetService(type);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Creating file event subscriber {Service} failed", type.Name);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
