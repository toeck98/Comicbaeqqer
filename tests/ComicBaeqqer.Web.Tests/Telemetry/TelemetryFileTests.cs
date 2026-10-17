using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ComicBaeqqer.Web.Tests.Telemetry;

public sealed class TelemetryFileStoreTests : IDisposable
{
    private readonly string _dir = TelemetryTestHelper.NewTempDir();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private string[] Files() => Directory.GetFiles(_dir).Select(Path.GetFileName).Order().ToArray()!;

    [Fact]
    public void Writes_one_line_per_record_into_daily_files_per_signal()
    {
        var store = new TelemetryFileStore(_dir, 0, 0, _time);

        Assert.True(store.TryAppend(TelemetrySignal.Logs, "{\"a\":1}"));
        Assert.True(store.TryAppend(TelemetrySignal.Logs, "{\"a\":2}"));
        Assert.True(store.TryAppend(TelemetrySignal.Traces, "{\"t\":1}"));
        _time.Advance(TimeSpan.FromDays(1));
        Assert.True(store.TryAppend(TelemetrySignal.Logs, "{\"a\":3}"));

        Assert.Equal(["logs-20261017.jsonl", "logs-20261018.jsonl", "traces-20261017.jsonl"], Files());
        Assert.Equal(["{\"a\":1}", "{\"a\":2}"], File.ReadAllLines(Path.Combine(_dir, "logs-20261017.jsonl")));
        Assert.Equal(["{\"a\":3}"], File.ReadAllLines(Path.Combine(_dir, "logs-20261018.jsonl")));
    }

    [Fact]
    public void A_big_day_file_continues_in_numbered_parts()
    {
        var store = new TelemetryFileStore(_dir, 0, 0, _time, maxFileBytes: 100);

        for (var i = 0; i < 6; i++)
        {
            Assert.True(store.TryAppend(TelemetrySignal.Logs, new string('x', 40)));
        }

        Assert.Equal(["logs-20261017.2.jsonl", "logs-20261017.3.jsonl", "logs-20261017.jsonl"], Files());
        Assert.Equal(6, Directory.GetFiles(_dir).Sum(f => File.ReadAllLines(f).Length));
    }

    [Fact]
    public void A_new_store_continues_with_the_highest_existing_part()
    {
        var first = new TelemetryFileStore(_dir, 0, 0, _time, maxFileBytes: 100);
        for (var i = 0; i < 4; i++)
        {
            first.TryAppend(TelemetrySignal.Logs, new string('x', 40));
        }

        var second = new TelemetryFileStore(_dir, 0, 0, _time, maxFileBytes: 100);
        second.TryAppend(TelemetrySignal.Logs, "restart");

        Assert.Contains("restart", File.ReadAllText(Path.Combine(_dir, "logs-20261017.2.jsonl")), StringComparison.Ordinal);
    }

    [Fact]
    public void Size_limit_removes_the_oldest_files_first_and_keeps_the_newest()
    {
        var store = new TelemetryFileStore(_dir, maxBytes: 1000, 0, _time);
        for (var day = 0; day < 5; day++)
        {
            Assert.True(store.TryAppend(TelemetrySignal.Logs, new string('a', 299)));
            File.SetLastWriteTimeUtc(Path.Combine(_dir, TelemetryFileStore.FileNameFor(TelemetrySignal.Logs, _time.GetUtcNow())), _time.GetUtcNow().UtcDateTime);
            _time.Advance(TimeSpan.FromDays(1));
        }

        Assert.True(store.GetTotalBytes() <= 1000);
        var files = Files();
        Assert.Equal(3, files.Length);
        Assert.Equal("logs-20261021.jsonl", files[^1]);
        Assert.DoesNotContain("logs-20261017.jsonl", files);
    }

    [Fact]
    public void Size_limit_zero_means_unlimited()
    {
        var store = new TelemetryFileStore(_dir, maxBytes: 0, 0, _time);

        for (var i = 0; i < 50; i++)
        {
            Assert.True(store.TryAppend(TelemetrySignal.Logs, new string('a', 1000)));
        }

        Assert.Equal(0, store.DroppedLines);
        Assert.True(store.GetTotalBytes() > 50_000);
    }

    [Fact]
    public void A_record_is_dropped_when_nothing_older_can_be_removed_to_make_room()
    {
        var store = new TelemetryFileStore(_dir, maxBytes: 100, 0, _time);

        Assert.True(store.TryAppend(TelemetrySignal.Logs, new string('a', 60)));
        Assert.False(store.TryAppend(TelemetrySignal.Logs, new string('b', 60)));

        Assert.Equal(1, store.DroppedLines);
        Assert.Contains("size limit", store.LastError, StringComparison.Ordinal);
        Assert.Single(File.ReadAllLines(Path.Combine(_dir, "logs-20261017.jsonl")));
    }

    [Fact]
    public void Cleanup_removes_files_older_than_the_maximum_age()
    {
        var store = new TelemetryFileStore(_dir, 0, maxAgeDays: 14, _time);
        var old = Path.Combine(_dir, "logs-20260901.jsonl");
        var recent = Path.Combine(_dir, "logs-20261015.jsonl");
        File.WriteAllText(old, "x\n");
        File.WriteAllText(recent, "x\n");
        File.SetLastWriteTimeUtc(old, _time.GetUtcNow().UtcDateTime.AddDays(-30));
        File.SetLastWriteTimeUtc(recent, _time.GetUtcNow().UtcDateTime.AddDays(-2));
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "not ours");

        var removed = store.Cleanup();

        Assert.Equal(1, removed);
        Assert.Equal(["logs-20261015.jsonl", "notes.txt"], Files());
    }

    [Fact]
    public void Max_age_zero_keeps_everything()
    {
        var store = new TelemetryFileStore(_dir, 0, maxAgeDays: 0, _time);
        var old = Path.Combine(_dir, "traces-20200101.jsonl");
        File.WriteAllText(old, "x\n");
        File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(0, store.Cleanup());
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Storage_errors_do_not_throw_and_are_remembered_and_cleared_on_recovery()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var store = new TelemetryFileStore(Path.Combine(blocker, "sub"), 0, 0, _time);

        Assert.False(store.TryAppend(TelemetrySignal.Logs, "{}"));
        Assert.False(store.TryAppend(TelemetrySignal.Logs, "{}"));

        Assert.Equal(2, store.DroppedLines);
        Assert.NotNull(store.LastError);
        Assert.NotNull(store.LastErrorAt);

        var healthy = new TelemetryFileStore(Path.Combine(_dir, "ok"), 0, 0, _time);
        Assert.True(healthy.TryAppend(TelemetrySignal.Logs, "{}"));
        Assert.Null(healthy.LastError);
    }

    [Fact]
    public void A_locked_file_is_tolerated_for_readers_and_does_not_block_writing()
    {
        var store = new TelemetryFileStore(_dir, 0, 0, _time);
        store.TryAppend(TelemetrySignal.Logs, "{\"n\":1}");
        var path = Path.Combine(_dir, "logs-20261017.jsonl");

        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        Assert.True(store.TryAppend(TelemetrySignal.Logs, "{\"n\":2}"));
        Assert.Equal(2, File.ReadAllLines(path).Length);
    }

    [Fact]
    public void Concurrent_appends_never_interleave_lines()
    {
        var store = new TelemetryFileStore(_dir, 0, 0, _time);

        Parallel.For(0, 200, i => store.TryAppend(TelemetrySignal.Logs, "{\"i\":" + i + ",\"pad\":\"" + new string('p', 200) + "\"}"));

        var lines = File.ReadAllLines(Path.Combine(_dir, "logs-20261017.jsonl"));
        Assert.Equal(200, lines.Length);
        Assert.All(lines, l => JsonDocument.Parse(l).Dispose());
    }
}

public sealed class OtlpJsonExporterTests : IDisposable
{
    private readonly string _dir = TelemetryTestHelper.NewTempDir();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private List<JsonDocument> ReadLines(string prefix) =>
        Directory.GetFiles(_dir, prefix + "-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines).Select(l => JsonDocument.Parse(l)).ToList();

    private static string Attr(JsonElement attributes, string key)
    {
        foreach (var a in attributes.EnumerateArray())
        {
            if (a.GetProperty("key").GetString() == key)
            {
                var value = a.GetProperty("value");
                var prop = value.EnumerateObject().Single();
                return prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString()! : prop.Value.ToString();
            }
        }

        throw new KeyNotFoundException(key);
    }

    [Fact]
    public void Traces_are_written_in_otlp_json_with_resource_scope_ids_attributes_and_status()
    {
        var store = new TelemetryFileStore(_dir, 0, 0);
        using var source = new ActivitySource("ComicBaeqqer.Test", "1.2.3");
        using (var provider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(ResourceBuilder.CreateEmpty().AddService("svc-test", serviceVersion: "9.9"))
            .AddSource("ComicBaeqqer.Test")
            .AddProcessor(new SimpleActivityExportProcessor(new OtlpJsonFileTraceExporter(store)))
            .Build())
        {
            using var job = source.StartActivity("auto-tag job", ActivityKind.Internal)!;
            job.SetTag("files", 3);
            using (var file = source.StartActivity("auto-tag file", ActivityKind.Client)!)
            {
                file.SetTag("file.name", "Comics:/Batman 001.cbz");
                file.SetTag("ratio", 0.5);
                file.SetTag("ok", true);
                file.AddEvent(new ActivityEvent("matched", tags: new ActivityTagsCollection { ["id"] = 42 }));
                file.SetStatus(ActivityStatusCode.Error, "no match");
            }
        }

        var docs = ReadLines("traces");
        Assert.Equal(2, docs.Count);
        var fileDoc = docs[0].RootElement;
        var resource = fileDoc.GetProperty("resourceSpans")[0];
        Assert.Equal("svc-test", Attr(resource.GetProperty("resource").GetProperty("attributes"), "service.name"));
        Assert.Equal("9.9", Attr(resource.GetProperty("resource").GetProperty("attributes"), "service.version"));
        var scope = resource.GetProperty("scopeSpans")[0];
        Assert.Equal("ComicBaeqqer.Test", scope.GetProperty("scope").GetProperty("name").GetString());
        Assert.Equal("1.2.3", scope.GetProperty("scope").GetProperty("version").GetString());
        var span = scope.GetProperty("spans")[0];
        Assert.Equal("auto-tag file", span.GetProperty("name").GetString());
        Assert.Equal(32, span.GetProperty("traceId").GetString()!.Length);
        Assert.Equal(16, span.GetProperty("spanId").GetString()!.Length);
        Assert.Equal(16, span.GetProperty("parentSpanId").GetString()!.Length);
        Assert.Equal(3, span.GetProperty("kind").GetInt32());
        Assert.True(ulong.Parse(span.GetProperty("endTimeUnixNano").GetString()!) >= ulong.Parse(span.GetProperty("startTimeUnixNano").GetString()!));
        Assert.Equal("Comics:/Batman 001.cbz", Attr(span.GetProperty("attributes"), "file.name"));
        Assert.Equal("0.5", Attr(span.GetProperty("attributes"), "ratio"));
        Assert.Equal("True", Attr(span.GetProperty("attributes"), "ok"));
        Assert.Equal(2, span.GetProperty("status").GetProperty("code").GetInt32());
        Assert.Equal("no match", span.GetProperty("status").GetProperty("message").GetString());
        Assert.Equal("matched", span.GetProperty("events")[0].GetProperty("name").GetString());
        var jobSpan = docs[1].RootElement.GetProperty("resourceSpans")[0].GetProperty("scopeSpans")[0].GetProperty("spans")[0];
        Assert.False(jobSpan.TryGetProperty("parentSpanId", out _));
        Assert.Equal(span.GetProperty("parentSpanId").GetString(), jobSpan.GetProperty("spanId").GetString());
        Assert.Equal("3", Attr(jobSpan.GetProperty("attributes"), "files"));
        Assert.Equal(1, jobSpan.GetProperty("kind").GetInt32());
        docs.ForEach(d => d.Dispose());
    }

    [Fact]
    public void Logs_are_written_with_severity_message_attributes_exception_and_trace_link()
    {
        var store = new TelemetryFileStore(_dir, 0, 0);
        using var source = new ActivitySource("ComicBaeqqer.LogTest");
        using var tracer = Sdk.CreateTracerProviderBuilder().AddSource("ComicBaeqqer.LogTest").Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddOpenTelemetry(o =>
        {
            o.IncludeFormattedMessage = true;
            o.ParseStateValues = true;
            o.AddProcessor(new SimpleLogRecordExportProcessor(new OtlpJsonFileLogExporter(store)));
        }));
        string traceId;
        using (var sp = services.BuildServiceProvider())
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("My.Category");
            using var activity = source.StartActivity("work")!;
            traceId = activity.TraceId.ToHexString();
            logger.LogWarning(new EventId(7, "Seven"), new InvalidOperationException("kaputt"), "File {FileName} failed after {Seconds}s", "a.cbz", 3);
            logger.LogDebug("below information still written by the exporter");
        }

        var docs = ReadLines("logs");
        var records = docs.SelectMany(d => d.RootElement.GetProperty("resourceLogs")[0].GetProperty("scopeLogs").EnumerateArray()).SelectMany(s => s.GetProperty("logRecords").EnumerateArray()).ToList();
        var warning = records.Single(r => r.GetProperty("severityNumber").GetInt32() == 13);
        Assert.Equal("WARN", warning.GetProperty("severityText").GetString());
        Assert.Equal("File a.cbz failed after 3s", warning.GetProperty("body").GetProperty("stringValue").GetString());
        Assert.Equal("a.cbz", Attr(warning.GetProperty("attributes"), "FileName"));
        Assert.Equal("kaputt", Attr(warning.GetProperty("attributes"), "exception.message"));
        Assert.Equal("System.InvalidOperationException", Attr(warning.GetProperty("attributes"), "exception.type"));
        Assert.Equal("7", Attr(warning.GetProperty("attributes"), "event.id"));
        Assert.Equal(traceId, warning.GetProperty("traceId").GetString());
        Assert.Equal("My.Category", docs[0].RootElement.GetProperty("resourceLogs")[0].GetProperty("scopeLogs")[0].GetProperty("scope").GetProperty("name").GetString());
        docs.ForEach(d => d.Dispose());
    }

    [Fact]
    public void Metrics_are_written_for_counters_gauges_and_histograms()
    {
        var store = new TelemetryFileStore(_dir, 0, 0);
        using var meter = new Meter("ComicBaeqqer.MetricTest", "1.0");
        var counter = meter.CreateCounter<long>("files.processed", "{file}", "Processed files");
        var histogram = meter.CreateHistogram<double>("job.duration", "s");
        meter.CreateObservableGauge("queue.length", () => 7, "{item}");
        using (var provider = Sdk.CreateMeterProviderBuilder()
            .AddMeter("ComicBaeqqer.MetricTest")
            .AddReader(new PeriodicExportingMetricReader(new OtlpJsonFileMetricExporter(store), 3_600_000))
            .Build())
        {
            counter.Add(2, new KeyValuePair<string, object?>("status", "Success"));
            counter.Add(1, new KeyValuePair<string, object?>("status", "Error"));
            histogram.Record(0.2);
            histogram.Record(3.0);
            provider.ForceFlush();
        }

        var docs = ReadLines("metrics");
        var metrics = docs.Take(1).SelectMany(d => d.RootElement.GetProperty("resourceMetrics")[0].GetProperty("scopeMetrics").EnumerateArray())
            .SelectMany(s => s.GetProperty("metrics").EnumerateArray()).ToList();
        var sum = metrics.Single(m => m.GetProperty("name").GetString() == "files.processed");
        Assert.Equal("{file}", sum.GetProperty("unit").GetString());
        Assert.True(sum.GetProperty("sum").GetProperty("isMonotonic").GetBoolean());
        Assert.Equal(2, sum.GetProperty("sum").GetProperty("aggregationTemporality").GetInt32());
        var points = sum.GetProperty("sum").GetProperty("dataPoints").EnumerateArray().ToList();
        Assert.Equal(2, points.Count);
        Assert.Equal("2", points.Single(p => Attr(p.GetProperty("attributes"), "status") == "Success").GetProperty("asInt").GetString());
        var hist = metrics.Single(m => m.GetProperty("name").GetString() == "job.duration").GetProperty("histogram").GetProperty("dataPoints")[0];
        Assert.Equal("2", hist.GetProperty("count").GetString());
        Assert.Equal(3.2, hist.GetProperty("sum").GetDouble(), 6);
        Assert.Equal(hist.GetProperty("explicitBounds").GetArrayLength() + 1, hist.GetProperty("bucketCounts").GetArrayLength());
        var gauge = metrics.Single(m => m.GetProperty("name").GetString() == "queue.length").GetProperty("gauge").GetProperty("dataPoints")[0];
        Assert.Equal("7", gauge.GetProperty("asInt").GetString());
        docs.ForEach(d => d.Dispose());
    }

    [Fact]
    public void Exporting_into_a_broken_directory_reports_failure_without_throwing()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var store = new TelemetryFileStore(Path.Combine(blocker, "t"), 0, 0);
        using var source = new ActivitySource("ComicBaeqqer.Broken");

        using var provider = Sdk.CreateTracerProviderBuilder().AddSource("ComicBaeqqer.Broken").AddProcessor(new SimpleActivityExportProcessor(new OtlpJsonFileTraceExporter(store))).Build();
        var ex = Record.Exception(() => source.StartActivity("x")!.Dispose());

        Assert.Null(ex);
        Assert.Equal(1, store.DroppedLines);
    }

    [Fact]
    public void Log_exporter_filters_below_the_minimum_level_and_pipeline_builds_from_the_plan()
    {
        var dir = Path.Combine(_dir, "pipeline");
        var plan = TelemetryTestHelper.Plan(("Local:Directory", dir), ("MinimumLogLevel", "Warning"));
        var store = new TelemetryFileStore(plan.LocalDirectory, 0, 0);
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddOpenTelemetry(o => TelemetryPipeline.ConfigureLogging(o, plan, new ExportFailureTracker(), store, TelemetryPipeline.CreateResource(plan, "Test"))));
        using (var sp = services.BuildServiceProvider())
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("x");
            logger.LogInformation("hidden");
            logger.LogWarning("shown");
        }

        var text = string.Join("\n", Directory.GetFiles(dir, "logs-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines));
        Assert.Contains("shown", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", text, StringComparison.Ordinal);
        Assert.Contains("deployment.environment", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Url_redaction_processor_removes_api_keys_from_span_tags()
    {
        var store = new TelemetryFileStore(_dir, 0, 0);
        using var source = new ActivitySource("ComicBaeqqer.Url");
        using (var provider = Sdk.CreateTracerProviderBuilder().AddSource("ComicBaeqqer.Url")
            .AddProcessor(new UrlRedactionProcessor())
            .AddProcessor(new SimpleActivityExportProcessor(new OtlpJsonFileTraceExporter(store))).Build())
        {
            using var a = source.StartActivity("GET")!;
            a.SetTag("url.full", "https://comicvine.gamespot.com/api/issues/?api_key=SECRETKEY123&format=json");
            a.SetTag("url.query", "api_key=SECRETKEY123&format=json");
        }

        var text = File.ReadAllText(Directory.GetFiles(_dir, "traces-*.jsonl").Single());
        Assert.DoesNotContain("SECRETKEY123", text, StringComparison.Ordinal);
        Assert.Contains("api_key=REDACTED", text, StringComparison.Ordinal);
        Assert.Contains("format=json", text, StringComparison.Ordinal);
    }
}
