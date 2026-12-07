using ComicBaeqqer.Core.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>DI registration of the telemetry module (plan 10).</summary>
public static class TelemetryServiceCollectionExtensions
{
    /// <summary>
    /// Reads <c>ComicBaeqqer:Telemetry</c>, derives the effective plan (with fallback to local storage), registers
    /// <see cref="TelemetryPlan"/>, <see cref="TelemetryStatus"/>, <see cref="ExportFailureTracker"/>,
    /// <see cref="TelemetryFileStore"/> and configures OpenTelemetry for the enabled signals. Never throws.
    /// Logging: Serilog stays the logger; the caller adds <see cref="OpenTelemetryLogSink"/> to the Serilog configuration so
    /// that log events also reach the OpenTelemetry logger provider registered here.
    /// </summary>
    public static IServiceCollection AddComicBaeqqerTelemetry(this IServiceCollection services, IConfiguration configuration, IAppPaths paths, string? environmentName = null)
    {
        var load = TelemetryOptionsLoader.Load(configuration);
        var plan = TelemetryPlanner.Create(load, paths.DataDirectory);
        var tracker = new ExportFailureTracker();
        var store = new TelemetryFileStore(plan.LocalDirectory, plan.LocalMaxBytes, plan.LocalMaxAgeDays);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(plan);
        services.AddSingleton(tracker);
        services.AddSingleton(store);
        services.AddSingleton(sp => new TelemetryStatus(plan, tracker, store, sp.GetService<TimeProvider>()));
        services.TryAddScoped<TelemetryBannerState>();
        services.AddHostedService<TelemetryStartupLogger>();
        services.AddHostedService<TelemetryFlushService>();
        services.AddHostedService<TelemetryInstrumentationService>();

        if (!plan.Active)
        {
            return services;
        }

        try
        {
            var resource = TelemetryPipeline.CreateResource(plan, environmentName);
            var builder = services.AddOpenTelemetry();
            if (plan.EnabledSignals.Contains(TelemetrySignal.Traces) && (plan.UsesServer || plan.LocalSignals.Contains(TelemetrySignal.Traces)))
            {
                builder.WithTracing(t => { t.SetResourceBuilder(resource); TelemetryPipeline.ConfigureTracing(t, plan, tracker, store); });
            }

            if (plan.EnabledSignals.Contains(TelemetrySignal.Metrics) && (plan.UsesServer || plan.LocalSignals.Contains(TelemetrySignal.Metrics)))
            {
                builder.WithMetrics(m => { m.SetResourceBuilder(resource); TelemetryPipeline.ConfigureMetrics(m, plan, tracker, store); });
            }

            if (plan.EnabledSignals.Contains(TelemetrySignal.Logs) && (plan.ServerTargets.ContainsKey(TelemetrySignal.Logs) || plan.LocalSignals.Contains(TelemetrySignal.Logs)))
            {
                services.AddLogging(logging => logging.AddOpenTelemetry(o => TelemetryPipeline.ConfigureLogging(o, plan, tracker, store, resource)));
            }
        }
        catch (Exception ex)
        {
            // Telemetry must never prevent the application from starting.
            services.AddSingleton(new TelemetrySetupFailure(ex.GetType().Name + ": " + ex.Message));
        }

        return services;
    }
}

/// <summary>Per-circuit state of the telemetry banner (dismissed for the session).</summary>
public sealed class TelemetryBannerState
{
    private readonly HashSet<string> _dismissed = [];

    /// <summary>Whether the user dismissed the banner with <paramref name="key"/> in this session.</summary>
    public bool IsDismissed(string key) => _dismissed.Contains(key);

    /// <summary>Dismisses the banner for the session.</summary>
    public void Dismiss(string key) => _dismissed.Add(key);
}

/// <summary>Records that configuring OpenTelemetry threw (logged at startup, never fatal).</summary>
public sealed record TelemetrySetupFailure(string Message);

/// <summary>Logs the effective telemetry configuration (without secrets) and every warning at startup.</summary>
public sealed class TelemetryStartupLogger(TelemetryPlan plan, ILogger<TelemetryStartupLogger> logger, IServiceProvider services) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("{Plan}", plan.ToString());
            foreach (var warning in plan.ConfigurationWarnings)
            {
                logger.LogWarning("Telemetry configuration: {Warning}", warning);
            }

            if (plan.Enabled && plan.Fallback != TelemetryFallbackReason.None)
            {
                logger.LogWarning("Telemetry falls back to local storage in {Directory}: {Reason}", plan.LocalDirectory, plan.FallbackDetail);
            }

            if (services.GetService(typeof(TelemetrySetupFailure)) is TelemetrySetupFailure failure)
            {
                logger.LogError("Setting up OpenTelemetry failed, telemetry is off: {Error}", failure.Message);
            }

            foreach (var note in plan.Notes)
            {
                logger.LogInformation("Telemetry: {Note}", note);
            }

        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Logging the telemetry configuration failed");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Flushes the logger, tracer and meter providers when the host stops, so that the last batch reaches the server or the local
/// files (the batch processors only export every few seconds). Never throws.
/// </summary>
public sealed class TelemetryFlushService(IServiceProvider services, ILogger<TelemetryFlushService> logger) : IHostedService
{
    private const int FlushTimeoutMilliseconds = 5000;
    private LoggerProvider? _loggerProvider;
    private TracerProvider? _tracerProvider;
    private MeterProvider? _meterProvider;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _loggerProvider = services.GetService<LoggerProvider>();
        _tracerProvider = services.GetService<TracerProvider>();
        _meterProvider = services.GetService<MeterProvider>();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            (_loggerProvider ?? TryGet<LoggerProvider>())?.ForceFlush(FlushTimeoutMilliseconds);
            (_tracerProvider ?? TryGet<TracerProvider>())?.ForceFlush(FlushTimeoutMilliseconds);
            (_meterProvider ?? TryGet<MeterProvider>())?.ForceFlush(FlushTimeoutMilliseconds);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Flushing telemetry at shutdown failed");
        }

        return Task.CompletedTask;
    }

    private T? TryGet<T>() where T : class
    {
        try
        {
            return services.GetService<T>();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }
}
