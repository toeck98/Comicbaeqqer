using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Images;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.Maintenance;

/// <summary>
/// Hosted service that expires cache rows and evicts images once per hour (spec 05 §5.9, §8.4). Failures are logged, never
/// crash the host. The stub does nothing until module online-comicvine implements <see cref="RunOnceAsync"/>.
/// </summary>
public sealed class OnlineCacheMaintenanceService : BackgroundService
{
    private readonly ILogger<OnlineCacheMaintenanceService> _logger;

    /// <summary>Creates the service.</summary>
    public OnlineCacheMaintenanceService(IOnlineCache cache, IImageCache images, TimeProvider timeProvider, ILogger<OnlineCacheMaintenanceService> logger)
    {
        Cache = cache;
        Images = images;
        TimeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Metadata cache.</summary>
    public IOnlineCache Cache { get; }

    /// <summary>Image cache.</summary>
    public IImageCache Images { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>One maintenance pass (expire + evict). Implemented by online-comicvine.</summary>
    public Task RunOnceAsync(CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.9, §8.4");

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // online-comicvine: replace this loop body (keep: catch everything except cancellation, hourly period).
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), TimeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (NotImplementedException)
            {
                _logger.LogDebug("Online cache maintenance not implemented yet");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Online cache maintenance failed");
            }
        }
    }
}
