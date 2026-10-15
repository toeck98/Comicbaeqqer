using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Images;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.Maintenance;

/// <summary>
/// Hosted service that expires cache rows and evicts images once per hour (spec 05 §5.9, §8.4). Failures are logged, never
/// crash the host.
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

    /// <summary>
    /// One maintenance pass: expires metadata cache rows, then evicts images. The two steps are independent: a failure of one
    /// is logged and the other still runs. Only cancellation propagates.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var expired = await Cache.ExpireAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("Online cache maintenance: {Count} metadata rows expired", expired);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Online metadata cache expiry failed");
        }

        try
        {
            var evicted = await Images.EvictAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("Online cache maintenance: {Count} image entries evicted", evicted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Image cache eviction failed");
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), TimeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Online cache maintenance failed");
            }
        }
    }
}
