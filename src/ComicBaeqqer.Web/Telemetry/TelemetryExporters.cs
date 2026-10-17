using System.Diagnostics;
using System.Reflection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Writes every export batch as one OTLP JSON line into the <see cref="TelemetryFileStore"/> (plan 10 "OtlpJsonFileExporter").
/// A storage problem returns <see cref="ExportResult.Failure"/> but never throws.
/// </summary>
public abstract class OtlpJsonFileExporter<T> : BaseExporter<T>
    where T : class
{
    private readonly TelemetryFileStore _store;
    private readonly TelemetrySignal _signal;

    /// <summary>Creates the exporter.</summary>
    protected OtlpJsonFileExporter(TelemetryFileStore store, TelemetrySignal signal)
    {
        _store = store;
        _signal = signal;
    }

    /// <inheritdoc />
    public override ExportResult Export(in Batch<T> batch)
    {
        try
        {
            var line = Serialize(in batch, ParentProvider?.GetResource() ?? Resource.Empty);
            return _store.TryAppend(_signal, line) ? ExportResult.Success : ExportResult.Failure;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ExportResult.Failure;
        }
    }

    /// <summary>Serialises the batch as one JSON object (no line breaks).</summary>
    protected abstract string Serialize(in Batch<T> batch, Resource resource);
}

/// <summary>OTLP JSON file exporter for traces.</summary>
public sealed class OtlpJsonFileTraceExporter(TelemetryFileStore store) : OtlpJsonFileExporter<Activity>(store, TelemetrySignal.Traces)
{
    /// <inheritdoc />
    protected override string Serialize(in Batch<Activity> batch, Resource resource) => OtlpJsonWriter.Traces(in batch, resource);
}

/// <summary>OTLP JSON file exporter for logs.</summary>
public sealed class OtlpJsonFileLogExporter(TelemetryFileStore store) : OtlpJsonFileExporter<LogRecord>(store, TelemetrySignal.Logs)
{
    /// <inheritdoc />
    protected override string Serialize(in Batch<LogRecord> batch, Resource resource) => OtlpJsonWriter.Logs(in batch, resource);
}

/// <summary>OTLP JSON file exporter for metrics.</summary>
public sealed class OtlpJsonFileMetricExporter(TelemetryFileStore store) : OtlpJsonFileExporter<Metric>(store, TelemetrySignal.Metrics)
{
    /// <inheritdoc />
    protected override string Serialize(in Batch<Metric> batch, Resource resource) => OtlpJsonWriter.Metrics(in batch, resource);
}

/// <summary>
/// Wraps an exporter (the OTLP exporter) and reports success and failure to the <see cref="ExportFailureTracker"/>. Optionally
/// drops log records below a minimum level (the Serilog bridge does not apply the logging filter rules of the provider).
/// </summary>
public class TrackingExporter<T> : BaseExporter<T>
    where T : class
{
    private static readonly PropertyInfo? ParentProviderProperty = typeof(BaseExporter<T>).GetProperty("ParentProvider", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private readonly BaseExporter<T> _inner;
    private readonly TelemetrySignal _signal;
    private readonly ExportFailureTracker? _tracker;
    private readonly Func<T, bool>? _accept;
    private readonly string[] _secrets;
    private bool _providerPassed;

    /// <summary>Creates the wrapper.</summary>
    /// <param name="inner">Wrapped exporter (disposed with the wrapper).</param>
    /// <param name="signal">Signal for the tracker.</param>
    /// <param name="tracker">Tracker (null = no tracking).</param>
    /// <param name="accept">Optional filter, false drops the item.</param>
    /// <param name="secrets">Secrets scrubbed from error messages.</param>
    public TrackingExporter(BaseExporter<T> inner, TelemetrySignal signal, ExportFailureTracker? tracker, Func<T, bool>? accept = null, params string[] secrets)
    {
        _inner = inner;
        _signal = signal;
        _tracker = tracker;
        _accept = accept;
        _secrets = secrets;
    }

    /// <inheritdoc />
    public override ExportResult Export(in Batch<T> batch)
    {
        PassProvider();
        try
        {
            ExportResult result;
            if (_accept is null)
            {
                result = _inner.Export(in batch);
            }
            else
            {
                var items = new List<T>();
                foreach (var item in batch)
                {
                    if (_accept(item))
                    {
                        items.Add(item);
                    }
                }

                if (items.Count == 0)
                {
                    return ExportResult.Success;
                }

                var array = items.ToArray();
                var filtered = new Batch<T>(array, array.Length);
                result = _inner.Export(in filtered);
            }

            if (_tracker is not null)
            {
                if (result == ExportResult.Success)
                {
                    _tracker.RecordSuccess(_signal);
                }
                else
                {
                    _tracker.RecordFailure(_signal, "The server did not accept the export");
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _tracker?.RecordFailure(_signal, TelemetryRedactor.Scrub(ex.GetType().Name + ": " + ex.Message, _secrets));
            return ExportResult.Failure;
        }
    }

    /// <inheritdoc />
    protected override bool OnForceFlush(int timeoutMilliseconds) => _inner.ForceFlush(timeoutMilliseconds);

    /// <inheritdoc />
    protected override bool OnShutdown(int timeoutMilliseconds) => _inner.Shutdown(timeoutMilliseconds);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    // The SDK attaches the provider (resource) to the exporter it was given. The wrapped exporter needs it too.
    private void PassProvider()
    {
        if (_providerPassed || ParentProvider is null)
        {
            return;
        }

        _providerPassed = true;
        try
        {
            ParentProviderProperty?.SetValue(_inner, ParentProvider);
        }
        catch (Exception ex) when (ex is TargetInvocationException or MethodAccessException or ArgumentException)
        {
            // Without the resource the data is still exported, only the resource attributes are missing.
        }
    }
}
