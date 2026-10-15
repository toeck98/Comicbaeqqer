using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using RichardSzalay.MockHttp;

namespace ComicBaeqqer.Online.Tests.ComicVine;

/// <summary>Fake clock: every timer (Task.Delay) fires at once, advances the clock by its due time and is recorded.</summary>
internal sealed class InstantTimeProvider : FakeTimeProvider
{
    public List<TimeSpan> Delays { get; } = [];

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            lock (Delays)
            {
                Delays.Add(dueTime);
            }

            Advance(dueTime);
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new NoopTimer();
    }

    private sealed class NoopTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>In-memory <see cref="IOnlineCache"/> with the semantics of spec 05 §5 (rank order, no downgrade of complete rows, T6, T7, T9).</summary>
internal sealed class InMemoryOnlineCache : IOnlineCache
{
    private readonly TimeProvider _time;
    private readonly Dictionary<string, CacheRecord> _series = [];
    private readonly Dictionary<string, CacheRecord> _issues = [];
    private readonly Dictionary<string, (DateTimeOffset At, List<string> Ids)> _search = [];
    private readonly Dictionary<string, DateTimeOffset> _negative = [];

    public InMemoryOnlineCache(TimeProvider time) => _time = time;

    public int SeriesWrites { get; private set; }

    public int IssueWrites { get; private set; }

    public IReadOnlyDictionary<string, CacheRecord> Issues => _issues;

    public IReadOnlyDictionary<string, CacheRecord> Series => _series;

    public Task AddSearchResultsAsync(string source, string searchKey, IReadOnlyList<CacheRecord> series, CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        foreach (var s in series)
        {
            if (!ids.Contains(s.Id))
            {
                ids.Add(s.Id);
                Upsert(_series, source + "|" + s.Id, s with { TimestampUtc = _time.GetUtcNow() });
            }
        }

        _search[source + "|" + searchKey.ToLowerInvariant()] = (_time.GetUtcNow(), ids);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CacheRecord>?> GetSearchResultsAsync(string source, string searchKey, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        if (!_search.TryGetValue(source + "|" + searchKey.ToLowerInvariant(), out var entry) || _time.GetUtcNow() - entry.At > maxAge)
        {
            return Task.FromResult<IReadOnlyList<CacheRecord>?>(null);
        }

        var list = new List<CacheRecord>();
        foreach (var id in entry.Ids)
        {
            if (!_series.TryGetValue(source + "|" + id, out var rec))
            {
                return Task.FromResult<IReadOnlyList<CacheRecord>?>(null); // T7: missing series row = miss
            }

            list.Add(rec);
        }

        return Task.FromResult<IReadOnlyList<CacheRecord>?>(list);
    }

    public Task AddSeriesAsync(string source, CacheRecord series, CancellationToken cancellationToken)
    {
        SeriesWrites++;
        Upsert(_series, source + "|" + series.Id, series with { TimestampUtc = _time.GetUtcNow() });
        return Task.CompletedTask;
    }

    public Task<CacheRecord?> GetSeriesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) =>
        Task.FromResult(Fresh(_series, source + "|" + seriesId, maxAge));

    public Task AddIssuesAsync(string source, IReadOnlyList<CacheRecord> issues, CancellationToken cancellationToken)
    {
        IssueWrites += issues.Count;
        foreach (var i in issues)
        {
            Upsert(_issues, source + "|" + i.Id, i with { TimestampUtc = _time.GetUtcNow() });
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CacheRecord>> GetSeriesIssuesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        IReadOnlyList<CacheRecord> list = [.. _issues.Where(kv => kv.Key.StartsWith(source + "|", StringComparison.Ordinal) && kv.Value.SeriesId == seriesId && now - kv.Value.TimestampUtc <= maxAge).Select(kv => kv.Value)];
        return Task.FromResult(list);
    }

    public Task<CacheRecord?> GetIssueAsync(string source, string issueId, TimeSpan maxAge, CancellationToken cancellationToken) =>
        Task.FromResult(Fresh(_issues, source + "|" + issueId, maxAge));

    public Task AddNegativeLookupAsync(string source, string key, CancellationToken cancellationToken)
    {
        _negative[source + "|" + key] = _time.GetUtcNow();
        return Task.CompletedTask;
    }

    public Task<bool> HasNegativeLookupAsync(string source, string key, TimeSpan maxAge, CancellationToken cancellationToken) =>
        Task.FromResult(_negative.TryGetValue(source + "|" + key, out var at) && _time.GetUtcNow() - at <= maxAge);

    public Task<int> ExpireAsync(CancellationToken cancellationToken) => Task.FromResult(0);

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        _series.Clear();
        _issues.Clear();
        _search.Clear();
        _negative.Clear();
        return Task.CompletedTask;
    }

    private CacheRecord? Fresh(Dictionary<string, CacheRecord> table, string key, TimeSpan maxAge) =>
        table.TryGetValue(key, out var rec) && _time.GetUtcNow() - rec.TimestampUtc <= maxAge ? rec : null;

    private static void Upsert(Dictionary<string, CacheRecord> table, string key, CacheRecord record)
    {
        if (table.TryGetValue(key, out var old) && old.Complete && !record.Complete)
        {
            table[key] = old with { TimestampUtc = record.TimestampUtc }; // incomplete never downgrades complete (T9: timestamp refreshed)
            return;
        }

        table[key] = record;
    }
}

/// <summary>Records limiter usage; never blocks.</summary>
internal sealed class FakeLimiterRegistry : IRateLimiterRegistry
{
    public List<(string Source, string Fingerprint, IReadOnlyList<RateLimitRule> Rules)> Requested { get; } = [];

    public List<(string Bucket, RateLimitAcquireOptions Options)> Acquires { get; } = [];

    public Func<string, RateLimitAcquireOptions, Task>? OnAcquire { get; set; }

    public IKeyedRateLimiter GetLimiter(string sourceId, string apiKeyFingerprint, IReadOnlyList<RateLimitRule> rules)
    {
        Requested.Add((sourceId, apiKeyFingerprint, rules));
        return new Limiter(this, rules);
    }

    private sealed class Limiter(FakeLimiterRegistry owner, IReadOnlyList<RateLimitRule> rules) : IKeyedRateLimiter
    {
        public IReadOnlyList<RateLimitRule> Rules => rules;

        public Task AcquireAsync(string bucketKey, RateLimitAcquireOptions options, CancellationToken cancellationToken)
        {
            owner.Acquires.Add((bucketKey, options));
            return owner.OnAcquire?.Invoke(bucketKey, options) ?? Task.CompletedTask;
        }

        public TimeSpan GetCurrentWait(string bucketKey) => TimeSpan.Zero;
    }
}

internal sealed class MockHttpClientFactory(HttpMessageHandler handler, bool withUserAgent = false) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
        var client = new HttpClient(handler, disposeHandler: false);
        if (withUserAgent)
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Preset/1.0");
        }

        return client;
    }
}

/// <summary>A recorded request.</summary>
internal sealed record Recorded(Uri Uri, string UserAgent)
{
    public string Path => Uri.AbsolutePath;

    public string Param(string name) => System.Web.HttpUtility.ParseQueryString(Uri.Query)[name] ?? "";

    public bool Has(string name) => System.Web.HttpUtility.ParseQueryString(Uri.Query)[name] is not null;
}

/// <summary>Full test environment around a <see cref="ComicVineSource"/>.</summary>
internal sealed class CvEnv
{
    public const string Api = "https://comicvine.gamespot.com/api/";

    public CvEnv(ComicVineSettings? settings = null, OnlineCacheSettings? cacheSettings = null)
    {
        Time = new InstantTimeProvider();
        Time.SetUtcNow(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        Cache = new InMemoryOnlineCache(Time);
        Limiters = new FakeLimiterRegistry();
        Settings = settings ?? new ComicVineSettings { ApiKey = "testing" };
        var snapshot = new OnlineSettingsSnapshot(Settings, cacheSettings ?? new OnlineCacheSettings(), new ImageCacheSettings());
        var factory = new MockHttpClientFactory(Http);
        Http.When("*").Respond(req =>
        {
            lock (Requests)
            {
                Requests.Add(new Recorded(req.RequestUri!, req.Headers.UserAgent.ToString()));
            }

            return Router(req);
        });
        Source = new ComicVineSource(factory, Cache, Limiters, new DefaultOnlineSettingsProvider(snapshot), Time, NullLogger<ComicVineSource>.Instance);
    }

    public MockHttpMessageHandler Http { get; } = new();

    public InstantTimeProvider Time { get; }

    public InMemoryOnlineCache Cache { get; }

    public FakeLimiterRegistry Limiters { get; }

    public ComicVineSettings Settings { get; }

    public ComicVineSource Source { get; }

    public List<Recorded> Requests { get; } = [];

    /// <summary>Answers a request; default = "not found" envelope.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Router { get; set; } = _ => Json(NotFound());

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static string NotFound() => """{"error":"Object Not Found","limit":0,"offset":0,"number_of_page_results":0,"number_of_total_results":0,"status_code":101,"results":[]}""";

    public static string Envelope(JsonNode? results, int? total = null, int? pageCount = null, int status = 1, string error = "OK")
    {
        var count = pageCount ?? (results is JsonArray a ? a.Count : 1);
        var node = new JsonObject
        {
            ["error"] = error,
            ["limit"] = 100,
            ["offset"] = 0,
            ["number_of_page_results"] = count,
            ["number_of_total_results"] = total ?? count,
            ["status_code"] = status,
            ["results"] = results,
            ["version"] = "1.0",
        };
        return node.ToJsonString();
    }

    public static IEnumerable<string> FilterParts(Recorded r) => r.Param("filter").Split(',');
}

/// <summary>Fixture data of talker-comicvine-fixtures.json.</summary>
internal static class Fixtures
{
    public static JsonObject Root()
    {
        using var doc = TestData.ReadJson("talker-comicvine-fixtures.json");
        return JsonNode.Parse(doc.RootElement.GetRawText())!.AsObject();
    }

    public static JsonNode VolumeResult() => Root()["cv_volume_result"]!["results"]!.DeepClone();

    public static JsonNode IssueResult() => Root()["cv_issue_result"]!["results"]!.DeepClone();

    public static string VolumeEnvelope() => Root()["cv_volume_result"]!.ToJsonString();

    public static string IssueEnvelope() => Root()["cv_issue_result"]!.ToJsonString();

    public static string ListEnvelope(JsonNode result) => CvEnv.Envelope(new JsonArray(result));

    /// <summary>Routes like mock_http_routing of the fixture file.</summary>
    public static Func<HttpRequestMessage, HttpResponseMessage> Router() => req =>
    {
        var r = new Recorded(req.RequestUri!, "");
        var path = r.Path;
        if (path.EndsWith("/api/volume/4050-23437/", StringComparison.Ordinal))
        {
            return CvEnv.Json(VolumeEnvelope());
        }

        if (path.EndsWith("/api/issue/4000-140529/", StringComparison.Ordinal))
        {
            return CvEnv.Json(IssueEnvelope());
        }

        if (path.EndsWith("/api/issues/", StringComparison.Ordinal))
        {
            var parts = CvEnv.FilterParts(r).ToList();
            if (parts.Contains("volume:23437") && (!r.Param("filter").Contains("issue_number", StringComparison.Ordinal) || parts.Contains("issue_number:1")))
            {
                return CvEnv.Json(ListEnvelope(IssueResult()));
            }

            if (r.Param("filter") == "id:140529")
            {
                return CvEnv.Json(ListEnvelope(IssueResult()));
            }
        }

        if (path.EndsWith("/api/volumes/", StringComparison.Ordinal) && r.Param("filter") == "id:23437")
        {
            return CvEnv.Json(ListEnvelope(VolumeResult()));
        }

        if (path.EndsWith("/api/search/", StringComparison.Ordinal) && r.Param("resources") == "volume")
        {
            return CvEnv.Json(ListEnvelope(VolumeResult()));
        }

        return CvEnv.Json(CvEnv.NotFound());
    };
}
