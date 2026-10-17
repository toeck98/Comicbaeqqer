using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Services.Hosting;

/// <summary>
/// Periodic housekeeping of the local caches (FROZEN, complete): shortly after startup and then every 6 hours it trims the
/// 7-Zip extract cache (plan 01 "wird beim Start aufgeräumt", LRU by <c>ExtractCacheMaxMB</c>), the thumbnail cache (plan 02,
/// <c>AppSettings.Explorer.ThumbnailCacheMaxMb</c>) and the change log (plan 07 7.1, size limits and optional age limit from <c>AppSettings.History</c>; it also backs the bulk edit undo, plan 04, formerly retention/size from
/// <c>AppSettings.BulkEdit</c>). Each step is isolated: failures (incl. not yet implemented services) are logged and never
/// stop the host. The online cache has its own maintenance service in ComicBaeqqer.Online.
/// </summary>
public sealed class MaintenanceService : BackgroundService
{
    /// <summary>Delay after startup before the first run.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    /// <summary>Interval between runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly IExtractCache _extractCache;
    private readonly IThumbnailService _thumbnails;
    private readonly IUndoJournal _undo;
    private readonly IChangeLog _changeLog;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MaintenanceService> _logger;
    private readonly Telemetry.TelemetryFileStore? _telemetry;

    /// <summary>Creates the service.</summary>
    public MaintenanceService(IExtractCache extractCache, IThumbnailService thumbnails, IUndoJournal undo, IChangeLog changeLog, ISettingsStore settings, TimeProvider timeProvider, ILogger<MaintenanceService> logger, Telemetry.TelemetryFileStore? telemetry = null)
    {
        _telemetry = telemetry;
        _extractCache = extractCache;
        _thumbnails = thumbnails;
        _undo = undo;
        _changeLog = changeLog;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>One maintenance pass (all steps, each isolated).</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await RunStepAsync("extract cache", ct => _extractCache.TrimAsync(ct), cancellationToken).ConfigureAwait(false);
        var thumbnailLimit = Math.Max(1, _settings.Current.Explorer.ThumbnailCacheMaxMb) * 1024L * 1024L;
        await RunStepAsync("thumbnail cache", ct => _thumbnails.TrimAsync(thumbnailLimit, ct), cancellationToken).ConfigureAwait(false);
        await RunStepAsync("undo journal", ct => _undo.CleanupAsync(ct), cancellationToken).ConfigureAwait(false);
        await RunStepAsync("change log", async ct => { var r = await _changeLog.CleanupAsync(ct).ConfigureAwait(false); return r.EntriesRemoved + r.TrashEntriesEmptied; }, cancellationToken).ConfigureAwait(false);
        if (_telemetry is not null)
        {
            // Plan 10: age and size limits of the local telemetry files.
            await RunStepAsync("telemetry files", _ => Task.FromResult(_telemetry.Cleanup()), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, _timeProvider, stoppingToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(Interval, _timeProvider);
            do
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    private async Task RunStepAsync(string name, Func<CancellationToken, Task<int>> step, CancellationToken cancellationToken)
    {
        try
        {
            var removed = await step(cancellationToken).ConfigureAwait(false);
            if (removed > 0)
            {
                _logger.LogInformation("Maintenance of the {Cache}: {Removed} entries removed", name, removed);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Maintenance of the {Cache} failed", name);
        }
    }
}
