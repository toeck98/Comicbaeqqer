using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Connects the shared <see cref="ComicTelemetry"/> of the library projects with the host (plan 10 "Datenschutz" and "Metriken"):
/// privacy switch (<c>IncludeFileNames</c>), the path mapper ("share:relative/path", never an absolute server path) and the
/// gauges for the indexing queue, change log and trash. The polling of the change log usage only runs while telemetry is
/// active and the metrics signal is enabled, so that the disabled case costs nothing.
/// </summary>
public sealed class TelemetryInstrumentationService(TelemetryPlan plan, IServiceProvider services, ILogger<TelemetryInstrumentationService> logger, IFileAccessPolicy? policy = null) : BackgroundService
{
    /// <summary>Interval of the change log usage polling.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

    private long _changeLogBytes;
    private long _trashBytes;

    /// <summary>Maps an absolute path to "share:relative/path"; null if it is below no share.</summary>
    public static string? MapPath(IFileAccessPolicy policy, string path)
    {
        var root = policy.FindRoot(path);
        if (root is null)
        {
            return null;
        }

        var full = Path.GetFullPath(path);
        var rootPath = root.FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var relative = full.Length > rootPath.Length ? full[rootPath.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : "";
        return root.Name + ":" + relative.Replace('\\', '/');
    }

    /// <summary>Installs the privacy settings and providers (also used by tests).</summary>
    public void Configure()
    {
        ComicTelemetry.IncludeFileNames = plan.IncludeFileNames;
        if (policy is not null)
        {
            ComicTelemetry.PathMapper = path =>
            {
                try
                {
                    return MapPath(policy, path);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
                {
                    return null;
                }
            };
        }

        if (services.GetService(typeof(MetadataIndexingService)) is MetadataIndexingService indexing)
        {
            ComicTelemetry.IndexQueueLength = () => indexing.PendingCount;
        }

        ComicTelemetry.ChangeLogBytes = () => Interlocked.Read(ref _changeLogBytes);
        ComicTelemetry.TrashBytes = () => Interlocked.Read(ref _trashBytes);
    }

    /// <summary>Reads the change log usage once and updates the gauges (never throws).</summary>
    public async Task PollAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (services.GetService(typeof(IChangeLog)) is not IChangeLog changeLog)
            {
                return;
            }

            var usage = await changeLog.GetUsageAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Exchange(ref _changeLogBytes, usage.LogBytes);
            Interlocked.Exchange(ref _trashBytes, usage.TrashBytes);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Reading the change log usage for telemetry failed");
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            Configure();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Connecting the telemetry instrumentation failed");
            return;
        }

        if (!plan.Active || !plan.EnabledSignals.Contains(TelemetrySignal.Metrics))
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(PollInterval);
            await PollAsync(stoppingToken).ConfigureAwait(false);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await PollAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // host is stopping
        }
    }
}
