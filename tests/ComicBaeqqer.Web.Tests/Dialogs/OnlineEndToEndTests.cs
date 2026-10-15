using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>
/// End-to-end flow with the REAL Comic Vine source: only the HTTP layer is replaced by a canned-response handler (the MockHttp package
/// is not part of the frozen web test project, so a small routing handler plays its role). The real dialogs, launcher and source run
/// together: search, ranking, series details, issue list, pre-selection, volume cards, rate-limit waiting, errors.
/// </summary>
public sealed class OnlineEndToEndTests : DialogTestBase
{
    private readonly CannedHttp _http = new();
    private readonly GateLimiterRegistry _limiters = new();
    private ComicVineSource _source = null!;

    protected override void ConfigureOnline()
    {
        var snapshot = new OnlineSettingsSnapshot(new ComicVineSettings { ApiKey = "test-key" }, new OnlineCacheSettings(), new ImageCacheSettings());
        _source = new ComicVineSource(new SingleClientFactory(_http), new NoCache(), _limiters, new DefaultOnlineSettingsProvider(snapshot), TimeProvider.System, NullLogger<ComicVineSource>.Instance);
        Services.AddSingleton<IMetadataSourceRegistry>(new MetadataSourceRegistry([_source]));
        Services.AddScoped<IDialogLauncher>(sp => new DialogLauncher(sp.GetRequiredService<IDialogService>()));
    }

    private static string Volume(int id, string name, int year, int issues, string publisher = "Marvel") =>
        new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["start_year"] = year.ToString(),
            ["count_of_issues"] = issues,
            ["description"] = $"<p>Beschreibung von {name}</p><script>x()</script>",
            ["publisher"] = new JsonObject { ["name"] = publisher },
            ["image"] = new JsonObject { ["super_url"] = $"https://cdn.example/{id}.jpg" },
            ["site_detail_url"] = $"https://comicvine.gamespot.com/v/4050-{id}/",
        }.ToJsonString();

    private static JsonNode IssueNode(int id, string number, string title, int volumeId = 4605) => new JsonObject
    {
        ["id"] = id,
        ["issue_number"] = number,
        ["name"] = title,
        ["cover_date"] = "1991-0" + (id % 9 + 1) + "-01",
        ["description"] = $"<p>{title}</p>",
        ["volume"] = new JsonObject { ["id"] = volumeId, ["name"] = "X-Men" },
        ["image"] = new JsonObject { ["super_url"] = $"https://cdn.example/i{id}.jpg" },
        ["site_detail_url"] = $"https://comicvine.gamespot.com/i/4000-{id}/",
    };

    private static string Envelope(JsonNode results, int status = 1) => new JsonObject
    {
        ["error"] = status == 1 ? "OK" : "Object Not Found",
        ["limit"] = 100,
        ["offset"] = 0,
        ["number_of_page_results"] = results is JsonArray a ? a.Count : 1,
        ["number_of_total_results"] = results is JsonArray b ? b.Count : 1,
        ["status_code"] = status,
        ["results"] = results,
    }.ToJsonString();

    private void Route()
    {
        _http.Router = request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            if (path.EndsWith("/api/search/", StringComparison.Ordinal))
            {
                return Json(Envelope(new JsonArray(JsonNode.Parse(Volume(4605, "X-Men", 1991, 280)), JsonNode.Parse(Volume(4606, "X-Men Annual", 1991, 12)), JsonNode.Parse(Volume(4000, "Uncanny X-Men", 1981, 544)))));
            }

            if (path.EndsWith("/api/volume/4050-4605/", StringComparison.Ordinal))
            {
                return Json(Envelope(JsonNode.Parse(Volume(4605, "X-Men", 1991, 280))!));
            }

            if (path.EndsWith("/api/issues/", StringComparison.Ordinal) && (query["filter"] ?? "").Contains("volume:4605", StringComparison.Ordinal))
            {
                return Json(Envelope(new JsonArray(IssueNode(1001, "1", "Pilot"), IssueNode(1002, "2", "Zweites"), IssueNode(1010, "10", "Zehntes"))));
            }

            if (path.EndsWith("/api/issue/4000-1002/", StringComparison.Ordinal))
            {
                return Json(Envelope(IssueNode(1002, "2", "Zweites")));
            }

            return Json(Envelope(new JsonArray(), 101), HttpStatusCode.OK);
        };
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static OnlineSearchRequest Request(string name = "X-Men", string issue = "2", bool seriesOnly = false) =>
        new(name, issue, null, null, false, false, null, null) { SeriesOnly = seriesOnly };

    [Fact]
    public async Task SearchSeriesThenIssueEndsWithTheChosenIssueAndFetchesItsData()
    {
        Route();
        var task = RealLauncher.ShowOnlineSearchAsync(Request());

        WaitUntil(() => Assert.Equal(3, All("series-row").Count));
        Assert.Equal("4605,4606,4000", SeriesIds()); // exact name first, then by year/issues
        WaitUntil(() => Assert.Contains("Beschreibung von X-Men", El("series-description").InnerHtml));
        Assert.DoesNotContain("script", El("series-description").InnerHtml, StringComparison.OrdinalIgnoreCase);

        El("btn-ok").Click(); // OK behaves like "Ausgaben anzeigen"
        WaitUntil(() => Assert.Equal(3, All("issue-row").Count));
        Assert.Equal("1,2,10", string.Join(",", All("issue-row").Select(r => r.QuerySelectorAll("td")[0].TextContent)));
        WaitUntil(() => Assert.False(El("issue-ok").HasAttribute("disabled"))); // issue 2 pre-selected
        El("issue-ok").Click();

        var result = await task;
        Assert.Equal(new OnlineSearchResult("comicvine", "4605", "1002", "2"), result);
        var issue = await _source.FetchIssueAsync(result!.IssueId!, MetadataRequestOptions.Default, Ct);
        Assert.Equal("Zweites", issue!.Title);
        Assert.Equal(1, _http.Count("/api/search/"));
        Assert.Equal(1, _http.Count("/api/issues/"));
    }

    [Fact]
    public async Task VolumeUrlSkipsTheSeriesListAndSeriesOnlyEndsWithTheVolume()
    {
        Route();
        var task = RealLauncher.ShowOnlineSearchAsync(Request(name: "", issue: "", seriesOnly: true));
        WaitUntil(() => Assert.True(Has("volume-input")));

        El("volume-input").Input("https://comicvine.gamespot.com/x-men/4050-4605/");
        El("volume-apply").Click();

        Assert.Equal(new OnlineSearchResult("comicvine", "4605", null, ""), await task);
        Assert.Equal(0, _http.Count("/api/search/")); // never an empty search
        Assert.Equal(1, _http.Count("/api/volume/"));
    }

    [Fact]
    public async Task SourceErrorIsShownInsideTheDialogAndRetryRecovers()
    {
        Route();
        var inner = _http.Router;
        var failing = true;
        _http.Router = request =>
        {
            if (failing && request.RequestUri!.AbsolutePath.EndsWith("/api/search/", StringComparison.Ordinal))
            {
                failing = false;
                return Json(Envelope(new JsonArray(), 100)); // "Invalid API Key": a non-retryable source error
            }

            return inner(request);
        };
        var task = RealLauncher.ShowOnlineSearchAsync(Request());

        WaitUntil(() => Assert.True(Has("search-error")));
        El("search-retry").Click();

        WaitUntil(() => Assert.Equal(3, All("series-row").Count));
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task RateLimitWaitIsVisibleDuringTheSearchAndTheListAppearsAfterwards()
    {
        Route();
        _limiters.BlockFirstAcquire(new RateLimitWait(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), "comicvine"));
        var task = RealLauncher.ShowOnlineSearchAsync(Request());

        WaitUntil(() => Assert.True(Has("rate-limit")));
        Assert.Contains("30 s", El("rate-limit-text").TextContent);
        Assert.Empty(All("series-row"));

        _limiters.Release();
        WaitUntil(() => Assert.Equal(3, All("series-row").Count));
        WaitUntil(() => Assert.False(Has("rate-limit")));
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task AutoTagVolumeCardsComeFromTheRealSourceAndWrongIdsAreMarked()
    {
        Route();
        var task = RealLauncher.ShowAutoTagStartAsync(new AutoTagStartRequest(2, "ComicRack", [new Core.FileSystem.FileLocation("Comics", "X-Men")], null, null));
        WaitUntil(() => Assert.True(Has("scope-volumes")));
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4605, 4050-46050");

        WaitUntil(() => Assert.True(Has("volume-card-name")));
        Assert.Equal("X-Men (1991)", El("volume-card-name").TextContent);
        Assert.Contains("280 Hefte", El("volume-card-details").TextContent);
        WaitUntil(() => Assert.Contains("Volume 4050-46050 nicht gefunden", El("volume-card-error").TextContent));
        Assert.True(El("start-ok").HasAttribute("disabled"));

        El("volume-ids").Change("4605");
        WaitUntil(() => Assert.False(Has("volume-card-error")));
        El("start-ok").Click();
        var result = await task;
        Assert.Equal(["4605"], result!.Options.VolumeIds);
    }

    [Fact]
    public async Task AutoTagVolumeCardWaitsVisiblyOnTheRateLimitInsteadOfReportingNotFound()
    {
        Route();
        _limiters.BlockFirstAcquire(new RateLimitWait(TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(45), "comicvine"));
        var task = RealLauncher.ShowAutoTagStartAsync(new AutoTagStartRequest(1, "ComicRack", [new Core.FileSystem.FileLocation("Comics", "X-Men")], null, null));
        WaitUntil(() => Assert.True(Has("scope-volumes")));
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4605");

        WaitUntil(() => Assert.True(Has("rate-limit")));
        Assert.Contains("45 s", El("rate-limit-text").TextContent);
        Assert.False(Has("volume-card-error"));
        _limiters.Release();
        WaitUntil(() => Assert.True(Has("volume-card-name")));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    // ---- fakes ----

    private sealed class CannedHttp : HttpMessageHandler
    {
        private readonly List<string> _paths = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Router { get; set; } = _ => Json("{}");

        public int Count(string pathPart)
        {
            lock (_paths)
            {
                return _paths.Count(p => p.Contains(pathPart, StringComparison.Ordinal));
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_paths)
            {
                _paths.Add(request.RequestUri!.AbsolutePath);
            }

            return Task.FromResult(Router(request));
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class NoCache : IOnlineCache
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

    /// <summary>Limiter that never limits, except for one scripted wait: it reports it and blocks until released.</summary>
    private sealed class GateLimiterRegistry : IRateLimiterRegistry
    {
        private readonly object _gate = new();
        private RateLimitWait? _scripted;
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void BlockFirstAcquire(RateLimitWait wait)
        {
            lock (_gate)
            {
                _scripted = wait;
            }
        }

        public void Release() => _release.TrySetResult();

        public IKeyedRateLimiter GetLimiter(string sourceId, string apiKeyFingerprint, IReadOnlyList<RateLimitRule> rules) => new Limiter(this, rules);

        private async Task AcquireAsync(RateLimitAcquireOptions options, CancellationToken cancellationToken)
        {
            RateLimitWait? wait;
            lock (_gate)
            {
                wait = _scripted;
                _scripted = null;
            }

            if (wait is { } w)
            {
                options.Progress?.Report(w);
                await _release.Task.WaitAsync(cancellationToken);
            }
        }

        private sealed class Limiter(GateLimiterRegistry owner, IReadOnlyList<RateLimitRule> rules) : IKeyedRateLimiter
        {
            public IReadOnlyList<RateLimitRule> Rules => rules;

            public Task AcquireAsync(string bucketKey, RateLimitAcquireOptions options, CancellationToken cancellationToken) => owner.AcquireAsync(options, cancellationToken);

            public TimeSpan GetCurrentWait(string bucketKey) => TimeSpan.Zero;
        }
    }
}
