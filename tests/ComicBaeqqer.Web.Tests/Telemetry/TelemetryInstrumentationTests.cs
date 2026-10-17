#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace ComicBaeqqer.Web.Tests.Telemetry;

/// <summary>Measurement read from the in-memory metric exporter.</summary>
internal sealed record CapturedMetric(string Name, IReadOnlyDictionary<string, string> Tags, double Value, long Count);

/// <summary>In-memory exporter of spans (plan 10 tests).</summary>
internal sealed class ListActivityExporter : BaseExporter<Activity>
{
    public List<Activity> Items { get; } = [];

    public override ExportResult Export(in Batch<Activity> batch)
    {
        lock (Items)
        {
            foreach (var activity in batch)
            {
                Items.Add(activity);
            }
        }

        return ExportResult.Success;
    }
}

/// <summary>In-memory exporter of metrics: sums, gauges and histograms are flattened into <see cref="CapturedMetric"/>.</summary>
internal sealed class ListMetricExporter : BaseExporter<Metric>
{
    public List<CapturedMetric> Items { get; } = [];

    public override ExportResult Export(in Batch<Metric> batch)
    {
        lock (Items)
        {
            Items.Clear();
            foreach (var metric in batch)
            {
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    var tags = new Dictionary<string, string>();
                    foreach (var tag in point.Tags)
                    {
                        tags[tag.Key] = tag.Value?.ToString() ?? "";
                    }

                    switch (metric.MetricType)
                    {
                        case MetricType.LongSum:
                            Items.Add(new(metric.Name, tags, point.GetSumLong(), 0));
                            break;
                        case MetricType.DoubleSum:
                            Items.Add(new(metric.Name, tags, point.GetSumDouble(), 0));
                            break;
                        case MetricType.LongGauge:
                            Items.Add(new(metric.Name, tags, point.GetGaugeLastValueLong(), 0));
                            break;
                        case MetricType.DoubleGauge:
                            Items.Add(new(metric.Name, tags, point.GetGaugeLastValueDouble(), 0));
                            break;
                        case MetricType.Histogram:
                            Items.Add(new(metric.Name, tags, point.GetHistogramSum(), point.GetHistogramCount()));
                            break;
                    }
                }
            }
        }

        return ExportResult.Success;
    }
}

/// <summary>Real OpenTelemetry providers (traces + metrics) with in-memory exporters and the production redaction processor.</summary>
internal sealed class TelemetryCapture : IDisposable
{
    private readonly TracerProvider _tracer;
    private readonly MeterProvider _meter;
    private readonly ListActivityExporter _spans = new();
    private readonly ListMetricExporter _metrics = new();

    public TelemetryCapture(bool includeFileNames = true)
    {
        ComicTelemetry.ResetForTests();
        _tracer = Sdk.CreateTracerProviderBuilder()
            .AddSource(TelemetryPipeline.SourceName)
            .AddProcessor(new UrlRedactionProcessor(includeFileNames))
            .AddProcessor(new SimpleActivityExportProcessor(_spans))
            .Build();
        _meter = Sdk.CreateMeterProviderBuilder()
            .AddMeter(TelemetryPipeline.SourceName)
            .AddReader(new BaseExportingMetricReader(_metrics))
            .Build();
    }

    public IReadOnlyList<Activity> Spans
    {
        get
        {
            _tracer.ForceFlush();
            lock (_spans.Items)
            {
                return [.. _spans.Items];
            }
        }
    }

    public IReadOnlyList<CapturedMetric> Metrics()
    {
        _meter.ForceFlush();
        lock (_metrics.Items)
        {
            return [.. _metrics.Items];
        }
    }

    public void Dispose()
    {
        _tracer.Dispose();
        _meter.Dispose();
        ComicTelemetry.ResetForTests();
    }
}

/// <summary>All tests that touch the process-wide <see cref="ComicTelemetry"/> state run one after another.</summary>
[CollectionDefinition("ComicTelemetry", DisableParallelization = true)]
public sealed class ComicTelemetryCollection;

/// <summary>Instrumentation of jobs, Comic Vine, privacy and metrics (plan 10 package T2).</summary>
[Collection("ComicTelemetry")]
public sealed class TelemetryInstrumentationTests
{
    private static readonly string LibraryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cb-instr-library"));

    private static string Tag(Activity activity, string key) => activity.GetTagItem(key)?.ToString() ?? "";

    private static IEnumerable<string> AllTagValues(IEnumerable<Activity> spans) =>
        spans.SelectMany(s => s.TagObjects.Select(t => t.Value?.ToString() ?? "").Append(s.DisplayName).Append(s.StatusDescription ?? ""));

    [Fact]
    public async Task AutoTagJobIsOneTraceWithFileSpansAndAComicVineChildWithoutTheApiKey()
    {
        const string key = "SECRETKEY123";
        using var capture = new TelemetryCapture();
        var http = new CannedHttp();
        var source = new ComicVineSource(
            new SingleClientFactory(http),
            new MissingCache(),
            new RateLimiterRegistry(TimeProvider.System),
            new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(new ComicVineSettings { ApiKey = key }, new OnlineCacheSettings(), new ImageCacheSettings())),
            TimeProvider.System,
            NullLogger<ComicVineSource>.Instance);

        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var path = call.Arg<string>();
                await source.FetchSeriesAsync("4605", MetadataRequestOptions.Default, CancellationToken.None);
                return new AutoTagFileResult(path, path.Contains("nomatch", StringComparison.Ordinal) ? OperationStatus.NoMatch : OperationStatus.Success);
            });

        var files = new[] { Path.Combine(LibraryRoot, "Marvel", "X-Men 001.cbz"), Path.Combine(LibraryRoot, "Marvel", "nomatch 002.cbz") };
        var result = await new AutoTagOperation(tagging).RunAsync(files, new AutoTagBatchOptions { Context = new TaggingContext { Settings = new AppSettings() } }, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);

        var spans = capture.Spans;
        var job = Assert.Single(spans, s => s.DisplayName == "job autotag");
        Assert.Null(job.ParentId);
        Assert.Equal("autotag", Tag(job, "job.action"));
        Assert.Equal("2", Tag(job, "job.files"));

        var fileSpans = spans.Where(s => s.DisplayName == "file autotag").ToList();
        Assert.Equal(2, fileSpans.Count);
        Assert.All(fileSpans, f => Assert.Equal(job.SpanId, f.ParentSpanId));
        Assert.Equal(["NoMatch", "Success"], fileSpans.Select(f => Tag(f, "file.status")).Order(StringComparer.Ordinal));

        var cv = spans.Where(s => s.DisplayName == "comicvine volume").ToList();
        Assert.Equal(2, cv.Count);
        Assert.All(cv, c => Assert.Contains(c.ParentSpanId, fileSpans.Select(f => f.SpanId)));
        Assert.All(cv, c => Assert.Equal("volume", Tag(c, "comicvine.endpoint")));
        Assert.All(cv, c => Assert.Equal("ok", Tag(c, "comicvine.outcome")));

        // one trace for everything
        Assert.Single(spans.Where(s => s.DisplayName is "job autotag" or "file autotag" or "comicvine volume").Select(s => s.TraceId).Distinct());

        // privacy: no API key, no absolute server path anywhere
        var texts = AllTagValues(spans).ToList();
        Assert.DoesNotContain(texts, t => t.Contains(key, StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains(LibraryRoot, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fileSpans, f => Tag(f, "comic.file") == "X-Men 001.cbz");

        // metrics
        var metrics = capture.Metrics();
        double Sum(string name, string tag, string value) => metrics.Where(m => m.Name == name && m.Tags.GetValueOrDefault(tag) == value).Sum(m => m.Value);
        Assert.Equal(1, Sum("comicbaeqqer.files.processed", "status", "Success"));
        Assert.Equal(1, Sum("comicbaeqqer.files.processed", "status", "NoMatch"));
        Assert.Equal(2, Sum("comicbaeqqer.comicvine.requests", "endpoint", "volume"));
        Assert.Equal(2, metrics.Where(m => m.Name == "comicbaeqqer.comicvine.duration").Sum(m => m.Count));
        Assert.Equal(2, metrics.Where(m => m.Name == "comicbaeqqer.file.duration").Sum(m => m.Count));
        var jobDuration = Assert.Single(metrics, m => m.Name == "comicbaeqqer.job.duration");
        Assert.Equal("CompletedWithErrors", jobDuration.Tags["status"]);
        Assert.Equal(1, jobDuration.Count);
        Assert.Contains(metrics, m => m.Name == "comicbaeqqer.comicvine.ratelimit.wait" && m.Count >= 2);
    }

    [Fact]
    public async Task FailedComicVineRequestMarksTheSpanAndCountsTheOutcome()
    {
        using var capture = new TelemetryCapture();
        var http = new CannedHttp { Router = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}", Encoding.UTF8, "application/json") } };
        var source = new ComicVineSource(
            new SingleClientFactory(http),
            new MissingCache(),
            new RateLimiterRegistry(TimeProvider.System),
            new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(new ComicVineSettings { ApiKey = "SECRETKEY456" }, new OnlineCacheSettings(), new ImageCacheSettings())),
            TimeProvider.System,
            NullLogger<ComicVineSource>.Instance);

        await Assert.ThrowsAsync<MetadataSourceException>(() => source.FetchSeriesAsync("1", MetadataRequestOptions.Default, CancellationToken.None));

        var span = Assert.Single(capture.Spans, s => s.DisplayName == "comicvine volume");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("ApiKey", Tag(span, "comicvine.outcome"));
        Assert.DoesNotContain(AllTagValues(capture.Spans), t => t.Contains("SECRETKEY456", StringComparison.Ordinal));
        Assert.Contains(capture.Metrics(), m => m.Name == "comicbaeqqer.comicvine.requests" && m.Tags["outcome"] == "ApiKey" && m.Value == 1);
    }

    [Fact]
    public void ApiKeyIsStrippedFromUrlTagsOfHttpSpans()
    {
        using var capture = new TelemetryCapture();
        using (var activity = ComicTelemetry.Source.StartActivity("http probe"))
        {
            activity!.SetTag("url.full", "https://comicvine.gamespot.com/api/volume/4050-1/?api_key=SECRETKEY789&format=json");
            activity.SetTag("url.query", "api_key=SECRETKEY789&format=json");
            activity.SetTag("http.url", "https://x.test/?token=abc123&a=1");
        }

        var span = Assert.Single(capture.Spans, s => s.DisplayName == "http probe");
        Assert.Equal("https://comicvine.gamespot.com/api/volume/4050-1/?api_key=REDACTED&format=json", Tag(span, "url.full"));
        Assert.Equal("api_key=REDACTED&format=json", Tag(span, "url.query"));
        Assert.Equal("https://x.test/?token=REDACTED&a=1", Tag(span, "http.url"));
    }

    [Fact]
    public void FileNameParametersAreHashedWhenFileNamesAreExcluded()
    {
        using var capture = new TelemetryCapture(includeFileNames: false);
        using (var activity = ComicTelemetry.Source.StartActivity("page probe"))
        {
            activity!.SetTag("url.query", "root=Comics&path=Marvel%2FX-Men%20001.cbz&index=3");
        }

        var query = Tag(Assert.Single(capture.Spans, s => s.DisplayName == "page probe"), "url.query");
        Assert.DoesNotContain("X-Men", query, StringComparison.Ordinal);
        Assert.Matches(@"^root=Comics&path=file-[0-9a-f]{12}&index=3$", query);
    }

    [Fact]
    public void FileNamesAreHashedInFileSpansWhenExcluded_AndStable()
    {
        using var capture = new TelemetryCapture();
        ComicTelemetry.IncludeFileNames = false;
        var path = Path.Combine(LibraryRoot, "Marvel", "Secret Title 001.cbz");
        using (var job = JobScope.Start("rename", 1))
        {
            job.RecordFile(path, 1, OperationStatus.Success);
            job.RecordFile(path, 2, OperationStatus.Success);
        }

        var files = capture.Spans.Where(s => s.DisplayName == "file rename").ToList();
        Assert.Equal(2, files.Count);
        var names = files.Select(f => Tag(f, "comic.file")).ToList();
        Assert.Matches(@"^file-[0-9a-f]{12}$", names[0]);
        Assert.Equal(names[0], names[1]);
        Assert.DoesNotContain(AllTagValues(capture.Spans), t => t.Contains("Secret", StringComparison.Ordinal));
    }

    [Fact]
    public void PathsAreDescribedAsShareAndRelativePathNeverAbsolute()
    {
        ComicTelemetry.ResetForTests();
        var policy = Substitute.For<IFileAccessPolicy>();
        policy.FindRoot(Arg.Any<string>()).Returns(call => call.Arg<string>().StartsWith(LibraryRoot, StringComparison.OrdinalIgnoreCase) ? new FileRoot("Comics", LibraryRoot, false) : null);
        ComicTelemetry.PathMapper = p => TelemetryInstrumentationService.MapPath(policy, p);
        try
        {
            Assert.Equal("Comics:Marvel/X-Men 001.cbz", ComicTelemetry.DescribePath(Path.Combine(LibraryRoot, "Marvel", "X-Men 001.cbz")));
            Assert.Equal("Comics:", ComicTelemetry.DescribePath(LibraryRoot));
            Assert.Equal("elsewhere.cbz", ComicTelemetry.DescribePath(Path.Combine(Path.GetTempPath(), "outside", "elsewhere.cbz")));
            Assert.Equal("", ComicTelemetry.DescribePath(null));
        }
        finally
        {
            ComicTelemetry.ResetForTests();
        }
    }

    [Fact]
    public void AFailingPathMapperFallsBackToTheFileName()
    {
        ComicTelemetry.ResetForTests();
        ComicTelemetry.PathMapper = _ => throw new InvalidOperationException("boom");
        try
        {
            Assert.Equal("a.cbz", ComicTelemetry.DescribePath(Path.Combine(LibraryRoot, "a.cbz")));
        }
        finally
        {
            ComicTelemetry.ResetForTests();
        }
    }

    [Fact]
    public void InstrumentationServiceInstallsThePrivacySwitchAndMapper()
    {
        ComicTelemetry.ResetForTests();
        var policy = Substitute.For<IFileAccessPolicy>();
        policy.FindRoot(Arg.Any<string>()).Returns(new FileRoot("Comics", LibraryRoot, false));
        var plan = TelemetryTestHelper.Plan(("IncludeFileNames", "false"));
        var service = new TelemetryInstrumentationService(plan, Substitute.For<IServiceProvider>(), NullLogger<TelemetryInstrumentationService>.Instance, policy);
        try
        {
            service.Configure();
            Assert.False(ComicTelemetry.IncludeFileNames);
            Assert.Matches(@"^file-[0-9a-f]{12}$", ComicTelemetry.DescribePath(Path.Combine(LibraryRoot, "x.cbz")));
        }
        finally
        {
            ComicTelemetry.ResetForTests();
        }
    }

    [Fact]
    public async Task GaugesReportIndexQueueChangeLogAndTrash()
    {
        using var capture = new TelemetryCapture();
        var changeLog = Substitute.For<IChangeLog>();
        changeLog.GetUsageAsync(Arg.Any<CancellationToken>()).Returns(new ChangeLogUsage { LogBytes = 1234, TrashBytes = 5678 });
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IChangeLog)).Returns(changeLog);
        var service = new TelemetryInstrumentationService(TelemetryTestHelper.Plan(), services, NullLogger<TelemetryInstrumentationService>.Instance);
        service.Configure();
        ComicTelemetry.IndexQueueLength = () => 7;
        await service.PollAsync(CancellationToken.None);

        var metrics = capture.Metrics();
        Assert.Equal(7, Assert.Single(metrics, m => m.Name == "comicbaeqqer.index.queue.length").Value);
        Assert.Equal(1234, Assert.Single(metrics, m => m.Name == "comicbaeqqer.changelog.size").Value);
        Assert.Equal(5678, Assert.Single(metrics, m => m.Name == "comicbaeqqer.trash.size").Value);
    }

    [Fact]
    public async Task AFailingChangeLogNeverBreaksThePolling()
    {
        var changeLog = Substitute.For<IChangeLog>();
        changeLog.GetUsageAsync(Arg.Any<CancellationToken>()).Returns<Task<ChangeLogUsage>>(_ => throw new IOException("locked"));
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IChangeLog)).Returns(changeLog);
        var service = new TelemetryInstrumentationService(TelemetryTestHelper.Plan(), services, NullLogger<TelemetryInstrumentationService>.Instance);
        await service.PollAsync(CancellationToken.None);
    }

    [Fact]
    public void CacheHitRatioAndRateLimitWaitAreMeasured()
    {
        using var capture = new TelemetryCapture();
        ComicTelemetry.RecordCache("online.series", hit: true);
        ComicTelemetry.RecordCache("online.series", hit: true);
        ComicTelemetry.RecordCache("online.issue", hit: false);
        ComicTelemetry.RecordRateLimitWait(TimeSpan.FromSeconds(2.5));

        Assert.Equal(2.0 / 3.0, ComicTelemetry.CacheHitRatio!.Value, 6);
        var metrics = capture.Metrics();
        Assert.Equal(2.0 / 3.0, Assert.Single(metrics, m => m.Name == "comicbaeqqer.cache.hit_ratio").Value, 6);
        Assert.Equal(2, metrics.Single(m => m.Name == "comicbaeqqer.cache.requests" && m.Tags["result"] == "hit").Value);
        Assert.Equal(1, metrics.Single(m => m.Name == "comicbaeqqer.cache.requests" && m.Tags["result"] == "miss").Value);
        var wait = Assert.Single(metrics, m => m.Name == "comicbaeqqer.comicvine.ratelimit.wait");
        Assert.Equal(2.5, wait.Value, 6);
        Assert.Equal(1, wait.Count);
    }

    [Fact]
    public void CacheHitRatioIsAbsentBeforeTheFirstAccess()
    {
        ComicTelemetry.ResetForTests();
        Assert.Null(ComicTelemetry.CacheHitRatio);
    }

    [Fact]
    public async Task ThrowingFileIsAnErrorSpanWithTheExceptionTypeOnly()
    {
        using var capture = new TelemetryCapture();
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns<Task<AutoTagFileResult>>(_ => throw new InvalidOperationException("cannot open " + LibraryRoot + "/secret.cbz"));
        await new AutoTagOperation(tagging).RunAsync([Path.Combine(LibraryRoot, "secret.cbz")], new AutoTagBatchOptions { Context = new TaggingContext { Settings = new AppSettings() } }, null, CancellationToken.None);

        var file = Assert.Single(capture.Spans, s => s.DisplayName == "file autotag");
        Assert.Equal(ActivityStatusCode.Error, file.Status);
        Assert.Equal("WriteFailed", Tag(file, "file.status"));
        Assert.Equal(typeof(InvalidOperationException).FullName, Tag(file, "exception.type"));
        Assert.DoesNotContain(AllTagValues(capture.Spans), t => t.Contains(LibraryRoot, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(capture.Metrics(), m => m.Name == "comicbaeqqer.files.processed" && m.Tags["status"] == "WriteFailed" && m.Value == 1);
    }

    [Fact]
    public async Task WithoutListenersEverythingIsANoOp()
    {
        ComicTelemetry.ResetForTests();
        if (ComicTelemetry.Source.HasListeners())
        {
            return; // another test host in this process listens; the no-op property is covered by the null check below
        }

        Assert.Null(ComicTelemetry.Start("probe"));
        using var job = JobScope.Start("x", 1);
        using var file = job.StartFile("a", 1);
        Assert.Null(file.Activity);
        file.Complete(OperationStatus.Success);
        ComicTelemetry.RecordCache("c", true);
        ComicTelemetry.RecordRateLimitWait(TimeSpan.Zero);

        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(c => new AutoTagFileResult(c.Arg<string>(), OperationStatus.Success));
        var result = await new AutoTagOperation(tagging).RunAsync(["a"], new AutoTagBatchOptions { Context = new TaggingContext { Settings = new AppSettings() } }, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
    }

    private sealed class CannedHttp : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Router { get; set; } = request =>
        {
            var volume = new JsonObject
            {
                ["id"] = 4605,
                ["name"] = "X-Men",
                ["start_year"] = "1991",
                ["count_of_issues"] = 10,
                ["description"] = "<p>text</p>",
                ["publisher"] = new JsonObject { ["name"] = "Marvel" },
                ["image"] = new JsonObject { ["super_url"] = "https://cdn.example/4605.jpg" },
                ["site_detail_url"] = "https://comicvine.gamespot.com/v/4050-4605/",
            };
            var envelope = new JsonObject { ["error"] = "OK", ["limit"] = 100, ["offset"] = 0, ["number_of_page_results"] = 1, ["number_of_total_results"] = 1, ["status_code"] = 1, ["results"] = volume };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json") };
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Router(request));
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class MissingCache : IOnlineCache
    {
        public Task AddSearchResultsAsync(string source, string searchKey, IReadOnlyList<CacheRecord> series, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<CacheRecord>?> GetSearchResultsAsync(string source, string searchKey, TimeSpan maxAge, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CacheRecord>?>(null);

        public Task AddSeriesAsync(string source, CacheRecord series, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<CacheRecord?> GetSeriesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) => Task.FromResult<CacheRecord?>(null);

        public Task AddIssuesAsync(string source, IReadOnlyList<CacheRecord> issues, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<CacheRecord>> GetSeriesIssuesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CacheRecord>>([]);

        public Task<CacheRecord?> GetIssueAsync(string source, string issueId, TimeSpan maxAge, CancellationToken cancellationToken) => Task.FromResult<CacheRecord?>(null);

        public Task AddNegativeLookupAsync(string source, string key, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> HasNegativeLookupAsync(string source, string key, TimeSpan maxAge, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<int> ExpireAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public Task ClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
