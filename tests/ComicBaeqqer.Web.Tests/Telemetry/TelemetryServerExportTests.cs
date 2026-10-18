using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ComicBaeqqer.Web.Tests.Telemetry;

/// <summary>Minimal in-process OTLP receiver (HTTP/1.1 protobuf or cleartext gRPC) that records requests.</summary>
internal sealed class TestOtlpReceiver : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestOtlpReceiver(WebApplication app, string address)
    {
        _app = app;
        Address = address;
    }

    public string Address { get; }

    public ConcurrentQueue<ReceivedRequest> Requests { get; } = new();

    public int StatusCode { get; set; } = 200;

    public static async Task<TestOtlpReceiver> StartAsync(HttpProtocols protocols)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(System.Net.IPAddress.Loopback, 0, o => o.Protocols = protocols));
        var app = builder.Build();
        TestOtlpReceiver? receiver = null;
        app.Map("/{**path}", async (HttpContext context) =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            receiver!.Requests.Enqueue(new ReceivedRequest(context.Request.Method, context.Request.Path.Value ?? "", context.Request.ContentType, context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body.ToArray()));
            if (context.Request.ContentType?.StartsWith("application/grpc", StringComparison.Ordinal) == true)
            {
                context.Response.ContentType = "application/grpc";
                await context.Response.Body.WriteAsync(new byte[5]);
                context.Response.AppendTrailer("grpc-status", receiver.StatusCode == 200 ? "0" : "13");
                return;
            }

            context.Response.StatusCode = receiver.StatusCode;
        });
        await app.StartAsync();
        var address = app.Urls.First();
        receiver = new TestOtlpReceiver(app, address);
        return receiver;
    }

    public async Task<ReceivedRequest> WaitForRequestAsync(string pathContains, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            var hit = Requests.FirstOrDefault(r => r.Path.Contains(pathContains, StringComparison.Ordinal));
            if (hit is not null)
            {
                return hit;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("No request with " + pathContains + "; got: " + string.Join(", ", Requests.Select(r => r.Path)));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed record ReceivedRequest(string Method, string Path, string? ContentType, Dictionary<string, string> Headers, byte[] Body)
{
    public bool BodyContains(string text) => Encoding.UTF8.GetString(Body).Contains(text, StringComparison.Ordinal);
}

public sealed class TelemetryServerExportTests
{
    private static TelemetryPlan ServerPlan(string address, params (string Key, string? Value)[] extra) =>
        TelemetryTestHelper.Plan([("Mode", "Server"), ("Server:Endpoint", address), ("ServiceName", "svc-recv"), .. extra]);

    private static TracerProvider Tracing(TelemetryPlan plan, ExportFailureTracker tracker, string source) =>
        Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(TelemetryPipeline.CreateResource(plan, "Test"))
            .Also(b => TelemetryPipeline.ConfigureTracing(b, plan, tracker, null, instrumentation: false))
            .AddSource(source)
            .Build()!;

    [Fact]
    public async Task Http_export_posts_protobuf_to_the_signal_path_with_bearer_header_and_resource()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtocols.Http1);
        var plan = ServerPlan(receiver.Address, ("Server:Protocol", "HttpProtobuf"), ("Server:Authentication:Type", "Bearer"), ("Server:Authentication:Token", "tok-123"));
        Assert.Equal(TelemetryFallbackReason.None, plan.Fallback);
        var tracker = new ExportFailureTracker();
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, tracker, "ComicBaeqqer");

        using (var activity = source.StartActivity("auto-tag file"))
        {
            activity!.SetTag("file", "x.cbz");
        }

        Assert.True(provider.ForceFlush(15000));
        var request = await receiver.WaitForRequestAsync("/v1/traces");

        Assert.Equal("POST", request.Method);
        Assert.Equal("/v1/traces", request.Path);
        Assert.Equal("application/x-protobuf", request.ContentType);
        Assert.Equal("Bearer tok-123", request.Headers["Authorization"]);
        Assert.True(request.BodyContains("svc-recv"), "resource attributes must be exported");
        Assert.True(request.BodyContains("auto-tag file"));
        Assert.Equal(0, tracker.TotalFailures);
        Assert.NotNull(tracker.LastSuccessUtc);
    }

    [Fact]
    public async Task Http_export_uses_api_key_header_and_preset_paths_for_seq()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtobuf());
        var plan = ServerPlan(receiver.Address, ("Server:Preset", "Seq"), ("Server:Authentication:Type", "ApiKeyHeader"), ("Server:Authentication:Token", "seq-key"));
        var tracker = new ExportFailureTracker();
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, tracker, "ComicBaeqqer");

        source.StartActivity("work")!.Dispose();
        provider.ForceFlush(15000);
        var request = await receiver.WaitForRequestAsync("otlp");

        Assert.Equal("/ingest/otlp/v1/traces", request.Path);
        Assert.Equal("seq-key", request.Headers["X-Seq-ApiKey"]);
    }

    [Fact]
    public async Task Http_export_sends_basic_authentication()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtobuf());
        var plan = ServerPlan(receiver.Address, ("Server:Protocol", "HttpProtobuf"), ("Server:Authentication:Type", "Basic"), ("Server:Authentication:Username", "alice"), ("Server:Authentication:Password", "pw"));
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, new ExportFailureTracker(), "ComicBaeqqer");

        source.StartActivity("work")!.Dispose();
        provider.ForceFlush(15000);
        var request = await receiver.WaitForRequestAsync("/v1/traces");

        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:pw")), request.Headers["Authorization"]);
    }

    [Fact]
    public async Task Rejected_exports_are_counted_by_the_failure_tracker_and_never_throw()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtobuf());
        receiver.StatusCode = 400;
        var plan = ServerPlan(receiver.Address, ("Server:Protocol", "HttpProtobuf"), ("Server:WarnAfterFailureMinutes", "0"));
        var tracker = new ExportFailureTracker();
        var status = new TelemetryStatus(plan, tracker);
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, tracker, "ComicBaeqqer");

        source.StartActivity("work")!.Dispose();
        var flushed = Record.Exception(() => provider.ForceFlush(15000));

        Assert.Null(flushed);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (tracker.GetState(TelemetrySignal.Traces).ConsecutiveFailures == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, Xunit.TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, tracker.GetState(TelemetrySignal.Traces).ConsecutiveFailures);
        Assert.Contains(status.GetNotices(), n => n.Key == "unreachable");
        Assert.Equal(1, status.ExportFailures);
    }

    [Fact]
    public async Task An_unreachable_server_is_reported_as_failure_without_blocking()
    {
        var plan = ServerPlan("127.0.0.1:1", ("Server:Protocol", "HttpProtobuf"), ("Server:TimeoutSeconds", "2"));
        var tracker = new ExportFailureTracker();
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, tracker, "ComicBaeqqer");

        source.StartActivity("work")!.Dispose();
        provider.ForceFlush(20000);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (tracker.TotalFailures == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        }

        Assert.True(tracker.TotalFailures >= 1);
        Assert.NotNull(tracker.GetState(TelemetrySignal.Traces).LastError);
    }

    [Fact]
    public async Task Grpc_export_calls_the_trace_service_with_authorization_metadata()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtocols.Http2);
        var plan = ServerPlan(receiver.Address, ("Server:Authentication:Type", "Bearer"), ("Server:Authentication:Token", "grpc-tok"));
        Assert.Equal(OtlpTransport.Grpc, plan.Transport);
        var tracker = new ExportFailureTracker();
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, tracker, "ComicBaeqqer");

        source.StartActivity("work")!.Dispose();
        provider.ForceFlush(15000);
        var request = await receiver.WaitForRequestAsync("TraceService/Export");

        Assert.Equal("/opentelemetry.proto.collector.trace.v1.TraceService/Export", request.Path);
        Assert.StartsWith("application/grpc", request.ContentType, StringComparison.Ordinal);
        Assert.Equal("Bearer grpc-tok", request.Headers["Authorization"]);
        Assert.Equal(0, tracker.TotalFailures);
    }

    [Fact]
    public async Task Logs_and_metrics_go_to_their_own_signal_paths()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtobuf());
        var plan = ServerPlan(receiver.Address, ("Server:Protocol", "HttpProtobuf"));
        var tracker = new ExportFailureTracker();
        var resource = TelemetryPipeline.CreateResource(plan, "Test");
        using var meter = new System.Diagnostics.Metrics.Meter("ComicBaeqqer");
        var counter = meter.CreateCounter<long>("things");

        using (var metrics = Sdk.CreateMeterProviderBuilder().SetResourceBuilder(resource).Also(b => TelemetryPipeline.ConfigureMetrics(b, plan, tracker, null, instrumentation: false)).Build()!)
        {
            counter.Add(1);
            Assert.True(metrics.ForceFlush(15000));
        }

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddOpenTelemetry(o => TelemetryPipeline.ConfigureLogging(o, plan, tracker, null, resource)));
        using (var sp = services.BuildServiceProvider())
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("c").LogWarning("hello server");
        }

        var metricRequest = await receiver.WaitForRequestAsync("/v1/metrics");
        var logRequest = await receiver.WaitForRequestAsync("/v1/logs");
        Assert.True(metricRequest.BodyContains("things"));
        Assert.True(logRequest.BodyContains("hello server"));
        Assert.True(logRequest.BodyContains("svc-recv"));
        Assert.Equal(0, tracker.TotalFailures);
    }

    [Fact]
    public async Task Also_write_local_writes_files_and_exports_in_parallel()
    {
        var dir = TelemetryTestHelper.NewTempDir();
        try
        {
            await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtobuf());
            var plan = ServerPlan(receiver.Address, ("Server:Protocol", "HttpProtobuf"), ("Server:AlsoWriteLocal:Enabled", "true"), ("Local:Directory", dir));
            var store = new TelemetryFileStore(plan.LocalDirectory, 0, 0);
            using var source = new ActivitySource("ComicBaeqqer");
            using var provider = Sdk.CreateTracerProviderBuilder()
                .SetResourceBuilder(TelemetryPipeline.CreateResource(plan, null))
                .Also(b => TelemetryPipeline.ConfigureTracing(b, plan, new ExportFailureTracker(), store, instrumentation: false))
                .AddSource("ComicBaeqqer").Build()!;

            source.StartActivity("both")!.Dispose();
            provider.ForceFlush(15000);
            await receiver.WaitForRequestAsync("/v1/traces");

            Assert.Contains("both", File.ReadAllText(Directory.GetFiles(dir, "traces-*.jsonl").Single()), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Api_keys_in_span_urls_never_reach_the_server()
    {
        await using var receiver = await TestOtlpReceiver.StartAsync(HttpProtobuf());
        var plan = ServerPlan(receiver.Address, ("Server:Protocol", "HttpProtobuf"));
        using var source = new ActivitySource("ComicBaeqqer");
        using var provider = Tracing(plan, new ExportFailureTracker(), "ComicBaeqqer");

        using (var activity = source.StartActivity("GET")!)
        {
            activity.SetTag("url.full", "https://comicvine.gamespot.com/api/?api_key=TOPSECRETKEY&format=json");
        }

        provider.ForceFlush(15000);
        var request = await receiver.WaitForRequestAsync("/v1/traces");

        Assert.False(request.BodyContains("TOPSECRETKEY"));
        Assert.True(request.BodyContains("api_key=REDACTED"));
    }

    private static HttpProtocols HttpProtobuf() => HttpProtocols.Http1;
}

internal static class BuilderExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
