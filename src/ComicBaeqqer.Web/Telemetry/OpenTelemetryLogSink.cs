using System.Collections.Concurrent;
using OpenTelemetry.Logs;
using Serilog.Core;
using Serilog.Events;
using MsLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Serilog sink that forwards every log event to the OpenTelemetry logger provider of this host (plan 10: Serilog stays the
/// logger, OpenTelemetry comes additionally). Used instead of Serilog's <c>writeToProviders</c>, which routes through shared
/// state and lost events when several hosts live in one process. The provider is resolved lazily; without telemetry logs the
/// sink does nothing. It never throws.
/// </summary>
public sealed class OpenTelemetryLogSink : ILogEventSink
{
    private readonly IServiceProvider _services;
    private readonly ConcurrentDictionary<string, Microsoft.Extensions.Logging.ILogger> _loggers = new();
    private static readonly Serilog.Formatting.Display.MessageTemplateTextFormatter MessageFormatter = new("{Message:lj}", System.Globalization.CultureInfo.InvariantCulture);
    private OpenTelemetryLoggerProvider? _provider;
    private bool _resolved;

    /// <summary>Creates the sink.</summary>
    public OpenTelemetryLogSink(IServiceProvider services)
    {
        _services = services;
    }

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        try
        {
            var provider = Resolve();
            if (provider is null)
            {
                return;
            }

            var category = logEvent.Properties.TryGetValue("SourceContext", out var source) && source is ScalarValue { Value: string name } ? name : "ComicBaeqqer";
            var logger = _loggers.GetOrAdd(category, provider.CreateLogger);
            var state = new List<KeyValuePair<string, object?>>(logEvent.Properties.Count + 1);
            foreach (var (key, value) in logEvent.Properties)
            {
                if (key == "SourceContext")
                {
                    continue;
                }

                state.Add(new KeyValuePair<string, object?>(key, value is ScalarValue scalar ? scalar.Value : value.ToString()));
            }

            state.Add(new KeyValuePair<string, object?>("{OriginalFormat}", logEvent.MessageTemplate.Text));
            using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            MessageFormatter.Format(logEvent, writer);
            var message = writer.ToString();
            logger.Log(Map(logEvent.Level), default, state, logEvent.Exception, (_, _) => message);
        }
        catch (Exception)
        {
            // A logging sink must never break the application.
        }
    }

    private OpenTelemetryLoggerProvider? Resolve()
    {
        if (_resolved)
        {
            return _provider;
        }

        if (_services.GetService(typeof(TelemetryPlan)) is not TelemetryPlan plan)
        {
            return null;
        }

        var logsActive = plan.Active && plan.EnabledSignals.Contains(TelemetrySignal.Logs)
            && (plan.ServerTargets.ContainsKey(TelemetrySignal.Logs) || plan.LocalSignals.Contains(TelemetrySignal.Logs));
        if (!logsActive)
        {
            _resolved = true;
            return null;
        }

        // Only a found provider is cached: a lookup that happens while the container is still being built must be retried.
        var provider = (_services.GetService(typeof(IEnumerable<Microsoft.Extensions.Logging.ILoggerProvider>)) as IEnumerable<Microsoft.Extensions.Logging.ILoggerProvider>)
            ?.OfType<OpenTelemetryLoggerProvider>().FirstOrDefault();
        if (provider is not null)
        {
            _provider = provider;
            _resolved = true;
        }

        return provider;
    }

    private static MsLogLevel Map(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => MsLogLevel.Trace,
        LogEventLevel.Debug => MsLogLevel.Debug,
        LogEventLevel.Information => MsLogLevel.Information,
        LogEventLevel.Warning => MsLogLevel.Warning,
        LogEventLevel.Error => MsLogLevel.Error,
        _ => MsLogLevel.Critical,
    };
}
