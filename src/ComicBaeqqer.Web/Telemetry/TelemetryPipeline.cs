using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Builds the OpenTelemetry pipelines from a <see cref="TelemetryPlan"/>: server export (OTLP gRPC or HTTP, wrapped by
/// <see cref="TrackingExporter{T}"/>) and/or local OTLP JSON files per signal. Public so that tests can build the same
/// pipeline without a web host.
/// </summary>
public static class TelemetryPipeline
{
    /// <summary>Name of the <see cref="ActivitySource"/> and the <see cref="System.Diagnostics.Metrics.Meter"/> (plan 10).</summary>
    public const string SourceName = "ComicBaeqqer";

    /// <summary>Export interval of the metric readers.</summary>
    public static readonly TimeSpan MetricInterval = TimeSpan.FromSeconds(60);

    /// <summary>Resource (service name, version, host, environment) of all signals.</summary>
    public static ResourceBuilder CreateResource(TelemetryPlan plan, string? environmentName)
    {
        var version = typeof(TelemetryPipeline).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var attributes = new List<KeyValuePair<string, object>>
        {
            new("host.name", Environment.MachineName),
        };
        if (!string.IsNullOrWhiteSpace(environmentName))
        {
            attributes.Add(new("deployment.environment", environmentName));
        }

        return ResourceBuilder.CreateDefault().AddService(plan.ServiceName, serviceVersion: version).AddAttributes(attributes);
    }

    /// <summary>Creates the exporter options of one signal for the server target.</summary>
    public static OtlpExporterOptions CreateOtlpOptions(TelemetryPlan plan, TelemetryServerTarget target)
    {
        var options = new OtlpExporterOptions
        {
            Endpoint = target.Endpoint,
            Protocol = target.Transport == OtlpTransport.Grpc ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf,
            TimeoutMilliseconds = (int)Math.Min(int.MaxValue, plan.Timeout.TotalMilliseconds),
            HttpClientFactory = () => new HttpClient(plan.Tls.CreateHandler(), disposeHandler: true),
        };
        if (plan.Authentication.Headers.Count > 0)
        {
            options.Headers = plan.Authentication.ToHeaderString();
        }

        return options;
    }

    /// <summary>Adds sources, instrumentation, sampler and the exporters of the traces signal.</summary>
    public static void ConfigureTracing(TracerProviderBuilder builder, TelemetryPlan plan, ExportFailureTracker tracker, TelemetryFileStore? store, bool instrumentation = true)
    {
        builder.AddSource(SourceName, SourceName + ".*");
        if (instrumentation)
        {
            builder.AddAspNetCoreInstrumentation(o => o.Filter = context => !IsFrameworkPath(context.Request.Path));
            builder.AddHttpClientInstrumentation();
        }

        if (plan.TraceSampling < 1.0)
        {
            builder.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(plan.TraceSampling)));
        }

        builder.AddProcessor(new UrlRedactionProcessor(plan.IncludeFileNames));
        if (plan.ServerTargets.TryGetValue(TelemetrySignal.Traces, out var target))
        {
            var exporter = new TrackingExporter<Activity>(new OtlpTraceExporter(CreateOtlpOptions(plan, target)), TelemetrySignal.Traces, tracker, Secrets(plan));
            builder.AddProcessor(new BatchActivityExportProcessor(exporter));
        }

        if (plan.LocalSignals.Contains(TelemetrySignal.Traces) && store is not null)
        {
            builder.AddProcessor(new BatchActivityExportProcessor(new OtlpJsonFileTraceExporter(store)));
        }
    }

    /// <summary>Adds meters, instrumentation and the readers of the metrics signal.</summary>
    public static void ConfigureMetrics(MeterProviderBuilder builder, TelemetryPlan plan, ExportFailureTracker tracker, TelemetryFileStore? store, bool instrumentation = true)
    {
        builder.AddMeter(SourceName, SourceName + ".*");
        if (instrumentation)
        {
            builder.AddAspNetCoreInstrumentation();
            builder.AddHttpClientInstrumentation();
            builder.AddRuntimeInstrumentation();
        }

        var interval = (int)MetricInterval.TotalMilliseconds;
        if (plan.ServerTargets.TryGetValue(TelemetrySignal.Metrics, out var target))
        {
            var exporter = new TrackingExporter<Metric>(new OtlpMetricExporter(CreateOtlpOptions(plan, target)), TelemetrySignal.Metrics, tracker, Secrets(plan));
            builder.AddReader(new PeriodicExportingMetricReader(exporter, interval));
        }

        if (plan.LocalSignals.Contains(TelemetrySignal.Metrics) && store is not null)
        {
            builder.AddReader(new PeriodicExportingMetricReader(new OtlpJsonFileMetricExporter(store), interval));
        }
    }

    /// <summary>Configures the OpenTelemetry logger provider: formatted messages and the exporters of the logs signal.</summary>
    public static void ConfigureLogging(OpenTelemetryLoggerOptions options, TelemetryPlan plan, ExportFailureTracker tracker, TelemetryFileStore? store, ResourceBuilder resource)
    {
        options.SetResourceBuilder(resource);
        options.IncludeFormattedMessage = true;
        options.IncludeScopes = false;
        options.ParseStateValues = true;
        var minimum = plan.MinimumLogLevel;
        options.AddProcessor(new LogRedactionProcessor());

        if (plan.ServerTargets.TryGetValue(TelemetrySignal.Logs, out var target))
        {
            var exporter = new TrackingExporter<LogRecord>(new OtlpLogExporter(CreateOtlpOptions(plan, target)), TelemetrySignal.Logs, tracker, Secrets(plan));
            options.AddProcessor(new MinimumLevelLogProcessor(exporter, minimum));
        }

        if (plan.LocalSignals.Contains(TelemetrySignal.Logs) && store is not null)
        {
            var exporter = new OtlpJsonFileLogExporter(store);
            options.AddProcessor(new MinimumLevelLogProcessor(exporter, minimum));
        }
    }

    private static string[] Secrets(TelemetryPlan plan) =>
        plan.Authentication.Headers.Select(h => h.Value).Concat(plan.Authentication.Headers.Select(h => h.Value.Split(' ').Last())).ToArray();

    private static bool IsFrameworkPath(PathString path) =>
        path.StartsWithSegments("/_blazor") || path.StartsWithSegments("/_framework") || path.StartsWithSegments("/_content");
}

/// <summary>
/// Removes secrets from URL tags of finished spans (for example the Comic Vine <c>api_key</c> in <c>url.full</c>) before
/// they are exported (plan 10 "Datenschutz").
/// </summary>
public sealed class UrlRedactionProcessor(bool includeFileNames = true) : BaseProcessor<Activity>
{
    private static readonly string[] UrlTags = ["url.full", "url.query", "http.url", "http.target", "url.path"];

    /// <inheritdoc />
    public override void OnEnd(Activity data)
    {
        foreach (var name in UrlTags)
        {
            if (data.GetTagItem(name) is string value)
            {
                var redacted = name == "url.query" ? TelemetryRedactor.RedactUrl("?" + value)[1..] : TelemetryRedactor.RedactUrl(value);
                if (!includeFileNames)
                {
                    redacted = name == "url.query" ? TelemetryRedactor.HashFileParameters("?" + redacted)[1..] : TelemetryRedactor.HashFileParameters(redacted);
                }

                if (!string.Equals(redacted, value, StringComparison.Ordinal))
                {
                    data.SetTag(name, redacted);
                }
            }
        }
    }
}

/// <summary>
/// Removes secrets and absolute paths from log records before any exporter sees them (plan 10 "Datenschutz"). Message, string
/// attributes and the exception (type, message, stack trace as attributes) are redacted with <see cref="TelemetryRedactor.RedactText"/>.
/// Never throws.
/// </summary>
public sealed class LogRedactionProcessor : BaseProcessor<LogRecord>
{
    /// <inheritdoc />
    public override void OnEnd(LogRecord data)
    {
        try
        {
            if (data.FormattedMessage is not null)
            {
                data.FormattedMessage = TelemetryRedactor.RedactText(data.FormattedMessage);
            }

            if (data.Body is not null)
            {
                data.Body = TelemetryRedactor.RedactText(data.Body);
            }

            var attributes = new List<KeyValuePair<string, object?>>();
            if (data.Attributes is not null)
            {
                foreach (var attribute in data.Attributes)
                {
                    attributes.Add(attribute.Value is string text && attribute.Key != "{OriginalFormat}"
                        ? new KeyValuePair<string, object?>(attribute.Key, TelemetryRedactor.RedactText(text))
                        : attribute);
                }
            }

            if (data.Exception is { } exception)
            {
                attributes.Add(new("exception.type", exception.GetType().FullName));
                attributes.Add(new("exception.message", TelemetryRedactor.RedactText(exception.Message)));
                attributes.Add(new("exception.stacktrace", TelemetryRedactor.RedactText(exception.ToString())));
                data.Exception = null;
            }

            data.Attributes = attributes;
        }
        catch (Exception)
        {
            // Redaction must never break logging; on failure the record is dropped from export by clearing its content.
            data.FormattedMessage = TelemetryRedactor.Redacted;
            data.Body = TelemetryRedactor.Redacted;
            data.Attributes = null;
            data.Exception = null;
        }
    }
}
