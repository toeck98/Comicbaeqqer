using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Periodic update check (plan 16 section 16.2): a short time after the start and then every 24 hours, but only while
/// <c>General.CheckForNewVersion</c> is on. A switched-off check never touches the network; the switch is looked at again every hour, so turning it on
/// takes effect without a restart. Failures are logged and never stop the host.
/// </summary>
public sealed class UpdateCheckService : BackgroundService
{
    /// <summary>Delay after the start before the first check (the application should be up first).</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    /// <summary>Interval between two checks.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>How often a switched-off check looks at the switch again.</summary>
    public static readonly TimeSpan DisabledPoll = TimeSpan.FromHours(1);

    private readonly IUpdateService _updates;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateCheckService> _logger;

    /// <summary>Creates the service.</summary>
    public UpdateCheckService(IUpdateService updates, ISettingsStore settings, TimeProvider time, ILogger<UpdateCheckService> logger)
    {
        _updates = updates;
        _settings = settings;
        _time = time;
        _logger = logger;
    }

    /// <summary>One pass: checks when the switch is on. Returns whether a check was made. Never throws (except cancellation).</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (!_settings.Current.General.CheckForNewVersion)
        {
            return false;
        }

        try
        {
            var result = await _updates.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (result.ErrorMessage is not null)
            {
                _logger.LogInformation("Update check: {Message}", result.ErrorMessage);
            }
            else if (result.HasUpdate)
            {
                _logger.LogInformation("A new version is available: {Version}{Skipped}", result.LatestRelease?.Version, result.IsSkipped ? " (skipped by the user)" : "");
            }
            else
            {
                _logger.LogDebug("Update check: the installed version is up to date");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The update check failed unexpectedly");
        }

        return true;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, _time, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                var checkedNow = await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(checkedNow ? Interval : DisabledPoll, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }
}
