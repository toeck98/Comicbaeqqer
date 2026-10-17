using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Serialises OpenTelemetry SDK batches to the OTLP JSON encoding (one <c>Export*ServiceRequest</c> object per call, written as
/// a single line). The files can be read by an OpenTelemetry Collector with the <c>otlpjsonfile</c> receiver. Trace and span
/// ids are lower-case hex, 64 bit integers are strings, as required by the OTLP JSON mapping.
/// </summary>
public static class OtlpJsonWriter
{
    private const long TicksPerNano = 100;

    /// <summary>Serialises a batch of finished activities as <c>ExportTraceServiceRequest</c>.</summary>
    public static string Traces(in Batch<Activity> batch, Resource resource)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("resourceSpans");
            w.WriteStartObject();
            WriteResource(w, resource);
            w.WriteStartArray("scopeSpans");

            var byScope = new Dictionary<(string Name, string? Version), List<Activity>>();
            foreach (var activity in batch)
            {
                var key = (activity.Source.Name, activity.Source.Version);
                if (!byScope.TryGetValue(key, out var list))
                {
                    byScope[key] = list = [];
                }

                list.Add(activity);
            }

            foreach (var (scope, activities) in byScope)
            {
                w.WriteStartObject();
                WriteScope(w, scope.Name, scope.Version);
                w.WriteStartArray("spans");
                foreach (var activity in activities)
                {
                    WriteSpan(w, activity);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Serialises a batch of log records as <c>ExportLogsServiceRequest</c>.</summary>
    public static string Logs(in Batch<LogRecord> batch, Resource resource)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("resourceLogs");
            w.WriteStartObject();
            WriteResource(w, resource);
            w.WriteStartArray("scopeLogs");

            // Log records are pooled: the batch enumerator recycles a record as soon as it moves on, so every record is
            // serialised while it is current and only the JSON fragments are grouped by scope.
            var byScope = new Dictionary<string, List<string>>();
            foreach (var record in batch)
            {
                var name = string.IsNullOrEmpty(record.CategoryName) ? "ComicBaeqqer" : record.CategoryName;
                if (!byScope.TryGetValue(name, out var list))
                {
                    byScope[name] = list = [];
                }

                list.Add(LogRecordJson(record));
            }

            foreach (var (scope, records) in byScope)
            {
                w.WriteStartObject();
                WriteScope(w, scope, null);
                w.WriteStartArray("logRecords");
                foreach (var fragment in records)
                {
                    w.WriteRawValue(fragment, skipInputValidation: true);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Serialises a batch of metrics as <c>ExportMetricsServiceRequest</c>.</summary>
    public static string Metrics(in Batch<Metric> batch, Resource resource)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("resourceMetrics");
            w.WriteStartObject();
            WriteResource(w, resource);
            w.WriteStartArray("scopeMetrics");

            var byScope = new Dictionary<(string Name, string? Version), List<Metric>>();
            foreach (var metric in batch)
            {
                var key = (metric.MeterName, metric.MeterVersion);
                if (!byScope.TryGetValue(key, out var list))
                {
                    byScope[key] = list = [];
                }

                list.Add(metric);
            }

            foreach (var (scope, metrics) in byScope)
            {
                w.WriteStartObject();
                WriteScope(w, scope.Name, scope.Version);
                w.WriteStartArray("metrics");
                foreach (var metric in metrics)
                {
                    WriteMetric(w, metric);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static void WriteResource(Utf8JsonWriter w, Resource resource)
    {
        w.WriteStartObject("resource");
        w.WriteStartArray("attributes");
        foreach (var attribute in resource.Attributes)
        {
            WriteKeyValue(w, attribute.Key, attribute.Value);
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteScope(Utf8JsonWriter w, string name, string? version)
    {
        w.WriteStartObject("scope");
        w.WriteString("name", name);
        if (!string.IsNullOrEmpty(version))
        {
            w.WriteString("version", version);
        }

        w.WriteEndObject();
    }

    private static void WriteSpan(Utf8JsonWriter w, Activity activity)
    {
        w.WriteStartObject();
        w.WriteString("traceId", activity.TraceId.ToHexString());
        w.WriteString("spanId", activity.SpanId.ToHexString());
        if (activity.ParentSpanId != default)
        {
            w.WriteString("parentSpanId", activity.ParentSpanId.ToHexString());
        }

        if (!string.IsNullOrEmpty(activity.TraceStateString))
        {
            w.WriteString("traceState", activity.TraceStateString);
        }

        w.WriteString("name", activity.DisplayName);
        w.WriteNumber("kind", activity.Kind switch
        {
            ActivityKind.Internal => 1,
            ActivityKind.Server => 2,
            ActivityKind.Client => 3,
            ActivityKind.Producer => 4,
            ActivityKind.Consumer => 5,
            _ => 0,
        });
        w.WriteString("startTimeUnixNano", Nanos(activity.StartTimeUtc));
        w.WriteString("endTimeUnixNano", Nanos(activity.StartTimeUtc + activity.Duration));

        w.WriteStartArray("attributes");
        foreach (var tag in activity.TagObjects)
        {
            WriteKeyValue(w, tag.Key, tag.Value);
        }

        w.WriteEndArray();

        var events = activity.Events.ToList();
        if (events.Count > 0)
        {
            w.WriteStartArray("events");
            foreach (var e in events)
            {
                w.WriteStartObject();
                w.WriteString("timeUnixNano", Nanos(e.Timestamp.UtcDateTime));
                w.WriteString("name", e.Name);
                w.WriteStartArray("attributes");
                foreach (var tag in e.Tags)
                {
                    WriteKeyValue(w, tag.Key, tag.Value);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        var links = activity.Links.ToList();
        if (links.Count > 0)
        {
            w.WriteStartArray("links");
            foreach (var link in links)
            {
                w.WriteStartObject();
                w.WriteString("traceId", link.Context.TraceId.ToHexString());
                w.WriteString("spanId", link.Context.SpanId.ToHexString());
                w.WriteStartArray("attributes");
                if (link.Tags is not null)
                {
                    foreach (var tag in link.Tags)
                    {
                        WriteKeyValue(w, tag.Key, tag.Value);
                    }
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteStartObject("status");
        if (!string.IsNullOrEmpty(activity.StatusDescription))
        {
            w.WriteString("message", activity.StatusDescription);
        }

        w.WriteNumber("code", activity.Status switch
        {
            ActivityStatusCode.Ok => 1,
            ActivityStatusCode.Error => 2,
            _ => 0,
        });
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static string LogRecordJson(LogRecord record)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            WriteLogRecord(w, record);
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static void WriteLogRecord(Utf8JsonWriter w, LogRecord record)
    {
        w.WriteStartObject();
        w.WriteString("timeUnixNano", Nanos(record.Timestamp));
        w.WriteString("observedTimeUnixNano", Nanos(DateTime.UtcNow));
        var level = record.LogLevel;
        w.WriteNumber("severityNumber", SeverityNumber(level));
        w.WriteString("severityText", level switch
        {
            Microsoft.Extensions.Logging.LogLevel.Trace => "TRACE",
            Microsoft.Extensions.Logging.LogLevel.Debug => "DEBUG",
            Microsoft.Extensions.Logging.LogLevel.Information => "INFO",
            Microsoft.Extensions.Logging.LogLevel.Warning => "WARN",
            Microsoft.Extensions.Logging.LogLevel.Error => "ERROR",
            Microsoft.Extensions.Logging.LogLevel.Critical => "FATAL",
            _ => "UNSPECIFIED",
        });

        string? body = record.FormattedMessage ?? record.Body;
        var attributes = new List<KeyValuePair<string, object?>>();
        if (record.Attributes is not null)
        {
            foreach (var attribute in record.Attributes)
            {
                if (attribute.Key == "{OriginalFormat}")
                {
                    body ??= attribute.Value?.ToString();
                    continue;
                }

                attributes.Add(attribute);
            }
        }

        if (body is not null)
        {
            w.WriteStartObject("body");
            w.WriteString("stringValue", body);
            w.WriteEndObject();
        }

        if (record.EventId.Id != 0 || !string.IsNullOrEmpty(record.EventId.Name))
        {
            attributes.Add(new("event.id", (long)record.EventId.Id));
            if (!string.IsNullOrEmpty(record.EventId.Name))
            {
                attributes.Add(new("event.name", record.EventId.Name));
            }
        }

        if (record.Exception is { } ex)
        {
            attributes.Add(new("exception.type", ex.GetType().FullName));
            attributes.Add(new("exception.message", ex.Message));
            attributes.Add(new("exception.stacktrace", ex.ToString()));
        }

        w.WriteStartArray("attributes");
        foreach (var attribute in attributes)
        {
            WriteKeyValue(w, attribute.Key, attribute.Value);
        }

        w.WriteEndArray();
        w.WriteNumber("flags", (int)record.TraceFlags);
        if (record.TraceId != default)
        {
            w.WriteString("traceId", record.TraceId.ToHexString());
        }

        if (record.SpanId != default)
        {
            w.WriteString("spanId", record.SpanId.ToHexString());
        }

        w.WriteEndObject();
    }

    /// <summary>OTLP severity number of a Microsoft log level (TRACE 1, DEBUG 5, INFO 9, WARN 13, ERROR 17, FATAL 21).</summary>
    public static int SeverityNumber(Microsoft.Extensions.Logging.LogLevel level) => level switch
    {
        Microsoft.Extensions.Logging.LogLevel.Trace => 1,
        Microsoft.Extensions.Logging.LogLevel.Debug => 5,
        Microsoft.Extensions.Logging.LogLevel.Information => 9,
        Microsoft.Extensions.Logging.LogLevel.Warning => 13,
        Microsoft.Extensions.Logging.LogLevel.Error => 17,
        Microsoft.Extensions.Logging.LogLevel.Critical => 21,
        _ => 0,
    };

    private static void WriteMetric(Utf8JsonWriter w, Metric metric)
    {
        w.WriteStartObject();
        w.WriteString("name", metric.Name);
        if (!string.IsNullOrEmpty(metric.Description))
        {
            w.WriteString("description", metric.Description);
        }

        if (!string.IsNullOrEmpty(metric.Unit))
        {
            w.WriteString("unit", metric.Unit);
        }

        var temporality = metric.Temporality == AggregationTemporality.Delta ? 1 : 2;
        switch (metric.MetricType)
        {
            case MetricType.LongSum:
            case MetricType.LongSumNonMonotonic:
            case MetricType.DoubleSum:
            case MetricType.DoubleSumNonMonotonic:
            {
                var isLong = metric.MetricType is MetricType.LongSum or MetricType.LongSumNonMonotonic;
                w.WriteStartObject("sum");
                w.WriteStartArray("dataPoints");
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    w.WriteStartObject();
                    WriteAttributes(w, point.Tags);
                    w.WriteString("startTimeUnixNano", Nanos(point.StartTime.UtcDateTime));
                    w.WriteString("timeUnixNano", Nanos(point.EndTime.UtcDateTime));
                    WriteNumberValue(w, isLong, isLong ? point.GetSumLong() : 0, isLong ? 0 : point.GetSumDouble());
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteNumber("aggregationTemporality", temporality);
                w.WriteBoolean("isMonotonic", metric.MetricType is MetricType.LongSum or MetricType.DoubleSum);
                w.WriteEndObject();
                break;
            }

            case MetricType.LongGauge:
            case MetricType.DoubleGauge:
            {
                var isLong = metric.MetricType == MetricType.LongGauge;
                w.WriteStartObject("gauge");
                w.WriteStartArray("dataPoints");
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    w.WriteStartObject();
                    WriteAttributes(w, point.Tags);
                    w.WriteString("startTimeUnixNano", Nanos(point.StartTime.UtcDateTime));
                    w.WriteString("timeUnixNano", Nanos(point.EndTime.UtcDateTime));
                    WriteNumberValue(w, isLong, isLong ? point.GetGaugeLastValueLong() : 0, isLong ? 0 : point.GetGaugeLastValueDouble());
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
                break;
            }

            case MetricType.Histogram:
            {
                w.WriteStartObject("histogram");
                w.WriteStartArray("dataPoints");
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    w.WriteStartObject();
                    WriteAttributes(w, point.Tags);
                    w.WriteString("startTimeUnixNano", Nanos(point.StartTime.UtcDateTime));
                    w.WriteString("timeUnixNano", Nanos(point.EndTime.UtcDateTime));
                    w.WriteString("count", point.GetHistogramCount().ToString(CultureInfo.InvariantCulture));
                    w.WriteNumber("sum", point.GetHistogramSum());
                    var counts = new List<long>();
                    var bounds = new List<double>();
                    foreach (var bucket in point.GetHistogramBuckets())
                    {
                        counts.Add(bucket.BucketCount);
                        if (!double.IsPositiveInfinity(bucket.ExplicitBound))
                        {
                            bounds.Add(bucket.ExplicitBound);
                        }
                    }

                    w.WriteStartArray("bucketCounts");
                    foreach (var count in counts)
                    {
                        w.WriteStringValue(count.ToString(CultureInfo.InvariantCulture));
                    }

                    w.WriteEndArray();
                    w.WriteStartArray("explicitBounds");
                    foreach (var bound in bounds)
                    {
                        w.WriteNumberValue(bound);
                    }

                    w.WriteEndArray();
                    if (point.TryGetHistogramMinMaxValues(out var min, out var max))
                    {
                        w.WriteNumber("min", min);
                        w.WriteNumber("max", max);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteNumber("aggregationTemporality", temporality);
                w.WriteEndObject();
                break;
            }

            default:
                // Exponential histograms and summaries are not produced by this application.
                break;
        }

        w.WriteEndObject();
    }

    private static void WriteNumberValue(Utf8JsonWriter w, bool isLong, long longValue, double doubleValue)
    {
        if (isLong)
        {
            w.WriteString("asInt", longValue.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            w.WriteNumber("asDouble", double.IsFinite(doubleValue) ? doubleValue : 0);
        }
    }

    private static void WriteAttributes(Utf8JsonWriter w, ReadOnlyTagCollection tags)
    {
        w.WriteStartArray("attributes");
        foreach (var tag in tags)
        {
            WriteKeyValue(w, tag.Key, tag.Value);
        }

        w.WriteEndArray();
    }

    private static void WriteKeyValue(Utf8JsonWriter w, string key, object? value)
    {
        if (value is null)
        {
            return;
        }

        w.WriteStartObject();
        w.WriteString("key", key);
        w.WritePropertyName("value");
        WriteAnyValue(w, value);
        w.WriteEndObject();
    }

    private static void WriteAnyValue(Utf8JsonWriter w, object value)
    {
        w.WriteStartObject();
        switch (value)
        {
            case string s:
                w.WriteString("stringValue", s);
                break;
            case bool b:
                w.WriteBoolean("boolValue", b);
                break;
            case sbyte or byte or short or ushort or int or uint or long:
                w.WriteString("intValue", Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                break;
            case ulong ul:
                w.WriteString("intValue", ul > long.MaxValue ? long.MaxValue.ToString(CultureInfo.InvariantCulture) : ul.ToString(CultureInfo.InvariantCulture));
                break;
            case float or double or decimal:
            {
                var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                w.WriteNumber("doubleValue", double.IsFinite(d) ? d : 0);
                break;
            }

            case byte[] bytes:
                w.WriteString("bytesValue", Convert.ToBase64String(bytes));
                break;
            case IEnumerable enumerable when value is not string:
                w.WriteStartObject("arrayValue");
                w.WriteStartArray("values");
                foreach (var item in enumerable)
                {
                    if (item is null)
                    {
                        continue;
                    }

                    WriteAnyValue(w, item);
                }

                w.WriteEndArray();
                w.WriteEndObject();
                break;
            default:
                w.WriteString("stringValue", Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                break;
        }

        w.WriteEndObject();
    }

    private static string Nanos(DateTime utc)
    {
        var ticks = utc.Kind == DateTimeKind.Utc ? utc.Ticks : utc.ToUniversalTime().Ticks;
        var nanos = (ticks - DateTime.UnixEpoch.Ticks) * TicksPerNano;
        return (nanos < 0 ? 0 : nanos).ToString(CultureInfo.InvariantCulture);
    }
}
