using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Tests.Cache;
using ComicBaeqqer.Online.Tests.ComicVine;
using Microsoft.Extensions.Logging.Abstractions;
using RichardSzalay.MockHttp;

namespace ComicBaeqqer.Online.Tests.Integration;

/// <summary>ComicVineSource (P9) with the REAL SQLite cache and the REAL shared rate limiter, HTTP mocked.</summary>
public sealed class ComicVineEndToEndTests : IDisposable
{
    private readonly TempData _data = new();
    private readonly InstantTimeProvider _time = new();
    private readonly RateLimiterRegistry _registry;
    private readonly MockHttpMessageHandler _http = new();
    private readonly List<Recorded> _requests = [];

    public ComicVineEndToEndTests()
    {
        _time.SetUtcNow(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        _registry = new RateLimiterRegistry(_time);
        var router = Fixtures.Router();
        _http.When("*").Respond(req =>
        {
            lock (_requests)
            {
                _requests.Add(new Recorded(req.RequestUri!, ""));
            }

            return router(req);
        });
    }

    public void Dispose() => _data.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SqliteOnlineCache NewCache(OnlineCacheSettings? s = null) =>
        new(_data.Paths, _time, NullLogger<SqliteOnlineCache>.Instance, new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(new ComicVineSettings(), s ?? new OnlineCacheSettings(), new ImageCacheSettings())));

    private ComicVineSource NewSource(ComicVineSettings settings, IOnlineCache? cache = null, OnlineCacheSettings? cacheSettings = null) =>
        new(new MockHttpClientFactory(_http), cache ?? NewCache(cacheSettings), _registry,
            new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(settings, cacheSettings ?? new OnlineCacheSettings(), new ImageCacheSettings())), _time, NullLogger<ComicVineSource>.Instance);

    private static ComicVineSettings Personal(string key = "personal-key") => new() { ApiKey = key };

    private static ComicVineSettings Shared(string key = "shared-key") => new() { ApiKey = key, IsSharedKey = true };

    [Fact]
    public async Task SeriesIsCached_InSqlite_AcrossSourceInstances()
    {
        var first = await NewSource(Personal()).FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.NotNull(first);
        Assert.Single(_requests);
        var second = await NewSource(Personal()).FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct); // fresh source + fresh cache object (app restart)
        Assert.Single(_requests);
        Assert.Equal(first.Name, second!.Name);
        Assert.Equal(first.CountOfIssues, second.CountOfIssues);
    }

    [Fact]
    public async Task RefreshFromSource_BypassesTheCache_AndRewritesIt()
    {
        var source = NewSource(Personal());
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        await source.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        Assert.Equal(2, _requests.Count);
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task CacheExpiry_UsesTheConfiguredSeriesTtl()
    {
        var settings = new OnlineCacheSettings { SeriesTtlHours = 2 };
        var source = NewSource(Personal(), cacheSettings: settings);
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        _time.Advance(TimeSpan.FromHours(1));
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.Single(_requests);
        _time.Advance(TimeSpan.FromHours(2));
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task IssueDetail_CachedAndMappedOnEveryRead()
    {
        var source = NewSource(Personal());
        var a = await source.FetchIssueAsync("140529", MetadataRequestOptions.Default, Ct);
        var before = _requests.Count;
        var b = await source.FetchIssueAsync("140529", MetadataRequestOptions.Default, Ct);
        Assert.Equal(before, _requests.Count);
        Assert.Equal(a!.Series, b!.Series);
        Assert.Equal(a.Issue, b.Issue);
    }

    [Fact]
    public async Task SearchResults_CachedWithRank_AndRefreshable()
    {
        _http.Clear();
        _http.When("*").Respond(req =>
        {
            lock (_requests)
            {
                _requests.Add(new Recorded(req.RequestUri!, ""));
            }

            var arr = new JsonArray();
            foreach (var id in new[] { 30, 10, 20 })
            {
                arr.Add(new JsonObject { ["id"] = id, ["name"] = "Batman " + id, ["start_year"] = "2000", ["count_of_issues"] = 1, ["publisher"] = new JsonObject { ["name"] = "DC" } });
            }

            return CvEnv.Json(CvEnv.Envelope(arr));
        });
        var source = NewSource(Personal());
        var request = new SeriesSearchRequest { SeriesName = "Batman" };
        var live = await source.SearchSeriesAsync(request, null, MetadataRequestOptions.Default, Ct);
        var count = _requests.Count;
        var cached = await source.SearchSeriesAsync(request, null, MetadataRequestOptions.Default, Ct);
        Assert.Equal(count, _requests.Count);
        Assert.Equal(live.Select(s => s.Id), cached.Select(s => s.Id));
        await source.SearchSeriesAsync(request, null, new MetadataRequestOptions { RefreshCache = true }, Ct);
        Assert.True(_requests.Count > count);
    }

    [Fact]
    public async Task SharedKey_SpacesRequestsTenSeconds_AndReportsTheWait()
    {
        var source = NewSource(Shared());
        var waits = new List<RateLimitWait>();
        var options = new MetadataRequestOptions { RateLimitProgress = new Progress(waits.Add) };
        await source.FetchSeriesAsync("23437", options, Ct);
        Assert.Empty(waits);
        await source.FetchIssueAsync("140529", options, Ct);
        Assert.Contains(waits, w => w.UntilNextRequest == TimeSpan.FromSeconds(10) && w.SourceId == ComicVineConstants.SourceId);
        Assert.Contains(TimeSpan.FromSeconds(10), _time.Delays);
    }

    private sealed class Progress(Action<RateLimitWait> add) : IProgress<RateLimitWait>
    {
        public void Report(RateLimitWait value) => add(value);
    }

    [Fact]
    public async Task PersonalKey_AllowsABurstWithoutWaiting()
    {
        var source = NewSource(Personal());
        await source.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        await source.FetchIssueAsync("140529", new MetadataRequestOptions { RefreshCache = true }, Ct);
        await source.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        Assert.DoesNotContain(TimeSpan.FromSeconds(10), _time.Delays);
        Assert.Equal(3, _requests.Count);
    }

    [Fact]
    public async Task TwoSessionsWithTheSameKey_ShareOneLimiter_DifferentKeysDoNot()
    {
        var sessionA = NewSource(Shared("same-key"));
        var sessionB = NewSource(Shared("same-key"));
        var other = NewSource(Shared("other-key"));
        await sessionA.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        await other.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        Assert.Empty(_time.Delays); // other key: its own quota
        await sessionB.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        Assert.Contains(TimeSpan.FromSeconds(10), _time.Delays); // same key: B waited for A's request
    }

    [Fact]
    public async Task MaxRateLimitWait_Exceeded_EndsAsRateLimited_NotAsNoMatch()
    {
        var settings = Shared();
        var source = NewSource(settings);
        await source.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() =>
            source.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true, MaxRateLimitWait = TimeSpan.FromSeconds(5) }, Ct));
        Assert.Equal(MetadataSourceErrorKind.RateLimit, ex.Kind);
        Assert.Equal(OperationStatus.RateLimited, ex.Status);
        Assert.Equal(1, _requests.Count);
    }

    [Fact]
    public async Task DisabledRateLimiting_NeverWaits()
    {
        var settings = Shared();
        settings.DisableRateLimiting = true;
        var source = NewSource(settings);
        for (var i = 0; i < 3; i++)
        {
            await source.FetchSeriesAsync("23437", new MetadataRequestOptions { RefreshCache = true }, Ct);
        }

        Assert.Empty(_time.Delays);
    }

    [Fact]
    public async Task RetryAfter_FromTheServer_BlocksTheSharedBucketForOtherSessions()
    {
        var calls = 0;
        _http.Clear();
        _http.When("*").Respond(req =>
        {
            lock (_requests)
            {
                _requests.Add(new Recorded(req.RequestUri!, ""));
            }

            if (Interlocked.Increment(ref calls) == 1)
            {
                var r = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
                return r;
            }

            return Fixtures.Router()(req);
        });
        var settings = Personal("retry-key");
        await NewSource(settings).FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.Contains(TimeSpan.FromSeconds(60), _time.Delays);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task ClearingTheCache_WhileTheSourceIsUsed_Works()
    {
        var cache = NewCache();
        var source = NewSource(Personal(), cache);
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        await cache.ClearAsync(Ct);
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task BrokenCacheDatabase_NeverFailsTheLookup()
    {
        var cache = NewCache();
        var source = NewSource(Personal(), cache);
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(_data.Paths.CacheDatabase, new string('q', 3000), Ct);
        File.Delete(_data.Paths.CacheDatabase + "-wal");
        File.Delete(_data.Paths.CacheDatabase + "-shm");
        var again = await NewSource(Personal(), NewCache()).FetchSeriesAsync("23437", MetadataRequestOptions.Default, Ct);
        Assert.NotNull(again);
    }
}
