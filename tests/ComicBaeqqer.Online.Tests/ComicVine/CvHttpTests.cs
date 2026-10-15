#pragma warning disable xUnit1051 // helper methods take an optional token on purpose
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using RichardSzalay.MockHttp;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Online.Tests.ComicVine;

/// <summary>HTTP layer: error mapping, retries, back-off, Retry-After, redaction, limiter, parameters (spec 05 §7.4, T14-T18, T42, SRC-24).</summary>
public sealed class CvHttpTests
{
    private static Task<ComicBaeqqer.Core.Metadata.ComicSeries?> FetchSeries(CvEnv env, MetadataRequestOptions? options = null, CancellationToken ct = default) =>
        env.Source.FetchSeriesAsync("23437", options ?? MetadataRequestOptions.Default, ct);

    private static async Task<MetadataSourceException> Fails(CvEnv env, MetadataRequestOptions? options = null)
    {
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => FetchSeries(env, options));
        Assert.DoesNotContain("testing", ex.Message.Replace("Comic Vine encountered", "", StringComparison.Ordinal), StringComparison.Ordinal);
        return ex;
    }

    [Fact]
    public async Task Success_SendsUserAgentWithVersion_Key_Format()
    {
        var env = new CvEnv();
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        var r = Assert.Single(env.Requests);
        Assert.Matches(@"^ComicBaeqqer/\d+\.\d+\.\d+", r.UserAgent);
        Assert.Equal("testing", r.Param("api_key"));
        Assert.Equal("json", r.Param("format"));
        Assert.Equal("/api/volume/4050-23437/", r.Path);
    }

    [Fact]
    public async Task ConfiguredUserAgentOfTheClientIsKept()
    {
        var env = new CvEnv();
        env.Router = Fixtures.Router();
        var source = new ComicVineSource(new MockHttpClientFactory(env.Http, withUserAgent: true), env.Cache, env.Limiters, new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(env.Settings, new OnlineCacheSettings(), new ImageCacheSettings())), env.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ComicVineSource>.Instance);
        await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal("Preset/1.0", env.Requests[0].UserAgent);
    }

    [Fact]
    public async Task NotConfigured_NoRequest()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "  " });
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => FetchSeries(env));
        Assert.Equal(MetadataSourceErrorKind.NotConfigured, ex.Kind);
        Assert.Empty(env.Requests);
        Assert.False(env.Source.IsConfigured);
    }

    [Fact]
    public async Task ApiKeyIsTrimmed_T29()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "  abc123\n" });
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        Assert.Equal("abc123", env.Requests[0].Param("api_key"));
    }

    [Fact]
    public async Task CustomApiUrl_IsUsedAndNormalised()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", ApiUrl = "http://mirror.local:8080/cv" });
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        Assert.Equal("http://mirror.local:8080/cv/volume/4050-23437/", env.Requests[0].Uri.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task InvalidApiUrl_General()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", ApiUrl = "mirror.local/cv" });
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => FetchSeries(env));
        Assert.Equal(MetadataSourceErrorKind.General, ex.Kind);
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task CustomParameters_LowestPriority()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", CustomUrlParameters = "refresh_cache=true&format=xml&api_key=evil" });
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        var r = env.Requests[0];
        Assert.Equal("true", r.Param("refresh_cache"));
        Assert.Equal("json", r.Param("format"));
        Assert.Equal("k", r.Param("api_key"));
    }

    [Theory]
    [InlineData(401, """{"status_code":100,"error":"Invalid API Key"}""")]
    [InlineData(401, "")]
    [InlineData(200, """{"status_code":100,"error":"Invalid API Key","results":[]}""")]
    public async Task InvalidKey_ApiKeyKind_NoRetry(int http, string body)
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(body, (HttpStatusCode)http);
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.ApiKey, ex.Kind);
        Assert.Single(env.Requests);
        Assert.Empty(env.Time.Delays);
    }

    [Fact]
    public async Task Forbidden_Blocked_NoRetry()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("<html>blocked</html>", HttpStatusCode.Forbidden);
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.Blocked, ex.Kind);
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task NotFound_Status101_ReturnsNullForSeries()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.NotFound());
        Assert.Null(await FetchSeries(env));
        env.Router = _ => CvEnv.Json(CvEnv.NotFound(), HttpStatusCode.NotFound);
        Assert.Null(await FetchSeries(env));
    }

    [Fact]
    public async Task Http404WithoutCvBody_IsAnErrorNotNull()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("<html>nginx 404</html>", HttpStatusCode.NotFound);
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.Network, ex.Kind);
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task ServerErrors_ExponentialBackoff_ThenRetriesExceeded()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("oops", HttpStatusCode.ServiceUnavailable);
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.RetriesExceeded, ex.Kind);
        Assert.Equal(4, env.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], env.Time.Delays);
        Assert.Contains("503", ex.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(504)]
    public async Task ServerError_ThenSuccess(int code)
    {
        var env = new CvEnv();
        var fixture = Fixtures.Router();
        var calls = 0;
        env.Router = req => ++calls == 1 ? CvEnv.Json("", (HttpStatusCode)code) : fixture(req);
        Assert.NotNull(await FetchSeries(env));
        Assert.Equal(2, env.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1)], env.Time.Delays);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(420)]
    public async Task RateLimited_RetryAfterHeader_IsHonouredAndReported(int code)
    {
        var env = new CvEnv();
        var fixture = Fixtures.Router();
        var calls = 0;
        env.Router = req =>
        {
            if (++calls > 1)
            {
                return fixture(req);
            }

            var resp = CvEnv.Json("", (HttpStatusCode)code);
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return resp;
        };
        var waits = new List<RateLimitWait>();
        var progress = new SyncProgress<RateLimitWait>(waits.Add);
        Assert.NotNull(await FetchSeries(env, new MetadataRequestOptions { RateLimitProgress = progress }));
        Assert.Equal([TimeSpan.FromSeconds(7)], env.Time.Delays);
        Assert.Equal(new RateLimitWait(TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7), "comicvine"), Assert.Single(waits));
    }

    [Fact]
    public async Task RateLimited_NoRetryAfter_Waits10Seconds_ThenGivesUpAfterFourAttempts()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("", (HttpStatusCode)429);
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.RateLimit, ex.Kind);
        Assert.Equal(Core.Results.OperationStatus.RateLimited, ex.Status);
        Assert.Equal(4, env.Requests.Count);
        Assert.Equal(3, env.Time.Delays.Count);
        Assert.All(env.Time.Delays, d => Assert.Equal(TimeSpan.FromSeconds(10), d));
    }

    [Fact]
    public async Task RateLimited_Status107InBody_TreatedLike429()
    {
        var env = new CvEnv();
        var fixture = Fixtures.Router();
        var calls = 0;
        env.Router = req => ++calls == 1 ? CvEnv.Json("""{"status_code":107,"error":"Rate limit exceeded","results":[]}""") : fixture(req);
        Assert.NotNull(await FetchSeries(env));
        Assert.Equal([TimeSpan.FromSeconds(10)], env.Time.Delays);
    }

    [Fact]
    public async Task RetryAfterLongerThanMaxWait_FailsImmediatelyAsRateLimited()
    {
        var env = new CvEnv();
        env.Router = _ =>
        {
            var resp = CvEnv.Json("", (HttpStatusCode)429);
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(30));
            return resp;
        };
        var ex = await Fails(env, new MetadataRequestOptions { MaxRateLimitWait = TimeSpan.FromSeconds(60) });
        Assert.Equal(MetadataSourceErrorKind.RateLimit, ex.Kind);
        Assert.Single(env.Requests);
        Assert.Empty(env.Time.Delays);
    }

    [Fact]
    public async Task RetryAfterAsHttpDate_IsConvertedToDelay()
    {
        var env = new CvEnv();
        var fixture = Fixtures.Router();
        var calls = 0;
        env.Router = req =>
        {
            if (++calls > 1)
            {
                return fixture(req);
            }

            var resp = CvEnv.Json("", (HttpStatusCode)429);
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(env.Time.GetUtcNow().AddSeconds(30));
            return resp;
        };
        await FetchSeries(env);
        var delay = Assert.Single(env.Time.Delays);
        Assert.InRange(delay.TotalSeconds, 28, 31);
    }

    [Fact]
    public async Task Timeout_IsRetried_ThenTimeoutKind()
    {
        var env = new CvEnv();
        env.Http.Clear();
        env.Http.When("*").Throw(new TaskCanceledException("timeout"));
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.Timeout, ex.Kind);
        Assert.Equal(3, env.Time.Delays.Count);
    }

    [Fact]
    public async Task ConnectionRefused_Kind()
    {
        var env = new CvEnv();
        env.Http.Clear();
        env.Http.When("*").Throw(new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)));
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.ConnectionRefused, ex.Kind);
    }

    [Fact]
    public async Task NetworkError_MessageNeverContainsApiKey_T16()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "SUPERSECRET" });
        env.Http.Clear();
        env.Http.When("*").Throw(new HttpRequestException("No such host: https://comicvine.gamespot.com/api/volume/4050-1/?api_key=SUPERSECRET&format=json"));
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => FetchSeries(env));
        Assert.Equal(MetadataSourceErrorKind.Network, ex.Kind);
        Assert.DoesNotContain("SUPERSECRET", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SUPERSECRET", ex.Description, StringComparison.Ordinal);
        Assert.Contains("api_key=[REDACTED]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkError_RecoversOnRetry()
    {
        var env = new CvEnv();
        var fixture = Fixtures.Router();
        var calls = 0;
        env.Router = req => ++calls == 1 ? throw new HttpRequestException("boom") : fixture(req);
        Assert.NotNull(await FetchSeries(env));
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task HtmlBodyWith200_IsDataMalformed_T15()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("<html><body>Maintenance</body></html>");
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.DataMalformed, ex.Kind);
        Assert.Contains("did not provide JSON", ex.Description, StringComparison.Ordinal);
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task JsonWithoutStatusCode_IsDataUnexpected()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("""{"foo":1}""");
        Assert.Equal(MetadataSourceErrorKind.DataUnexpected, (await Fails(env)).Kind);
    }

    [Fact]
    public async Task OtherCvStatus_IsGeneralWithCode_T17()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("""{"status_code":104,"error":"Filter Error","results":[]}""");
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.General, ex.Kind);
        Assert.Contains("104: Filter Error", ex.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OtherHttpStatus_IsGeneral()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("", HttpStatusCode.BadRequest);
        var ex = await Fails(env);
        Assert.Equal(MetadataSourceErrorKind.General, ex.Kind);
        Assert.Contains("400", ex.Description, StringComparison.Ordinal);
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task Cancellation_StopsBeforeRequest_AndDuringLimiterWait()
    {
        var env = new CvEnv();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FetchSeries(env, null, cts.Token));
        Assert.Empty(env.Requests);

        using var cts2 = new CancellationTokenSource();
        env.Limiters.OnAcquire = (_, _) =>
        {
            cts2.Cancel();
            return Task.FromCanceled(cts2.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FetchSeries(env, null, cts2.Token));
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task Limiter_RunsInsideEveryAttempt_WithPerResourceBuckets()
    {
        var env = new CvEnv();
        var fixture = Fixtures.Router();
        var calls = 0;
        env.Router = req => ++calls == 1 ? CvEnv.Json("", HttpStatusCode.BadGateway) : fixture(req);
        await FetchSeries(env, new MetadataRequestOptions { MaxRateLimitWait = TimeSpan.FromSeconds(42) });
        Assert.Equal(2, env.Limiters.Acquires.Count);
        Assert.All(env.Limiters.Acquires, a =>
        {
            Assert.Equal("volume", a.Bucket);
            Assert.Equal("comicvine", a.Options.SourceId);
            Assert.Equal(TimeSpan.FromSeconds(42), a.Options.MaxWait);
        });
        var (source, fingerprint, rules) = env.Limiters.Requested[0];
        Assert.Equal("comicvine", source);
        Assert.DoesNotContain("testing", fingerprint, StringComparison.Ordinal);
        Assert.Equal(ComicVineConstants.PersonalKeyRules, rules);
    }

    [Fact]
    public async Task SharedKey_UsesSlowRulesAndSingleBucket()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", IsSharedKey = true });
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        Assert.Equal("cv", env.Limiters.Acquires[0].Bucket);
        Assert.Equal(ComicVineConstants.SharedKeyRules, env.Limiters.Requested[0].Rules);
    }

    [Fact]
    public async Task DisabledRateLimiting_SkipsLimiter_KI_REQ_06()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", DisableRateLimiting = true });
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        Assert.Empty(env.Limiters.Acquires);
        Assert.Empty(env.Limiters.Requested);
    }

    [Fact]
    public async Task LimiterMaxWaitExceeded_PropagatesAsRateLimited()
    {
        var env = new CvEnv();
        env.Limiters.OnAcquire = (_, _) => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.RateLimit, "max wait");
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => FetchSeries(env));
        Assert.Equal(Core.Results.OperationStatus.RateLimited, ex.Status);
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task DefaultMaxWait_FromSettings()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", MaxRateLimitWaitSeconds = 77 });
        env.Router = Fixtures.Router();
        await FetchSeries(env);
        Assert.Equal(TimeSpan.FromSeconds(77), env.Limiters.Acquires[0].Options.MaxWait);
    }

    [Fact]
    public async Task CacheFailures_AreSwallowed_RequestStillSucceeds()
    {
        var env = new CvEnv();
        env.Router = Fixtures.Router();
        var source = new ComicVineSource(new MockHttpClientFactory(env.Http), new ThrowingCache(), env.Limiters, new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(env.Settings, new OnlineCacheSettings(), new ImageCacheSettings())), env.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ComicVineSource>.Instance);
        Assert.NotNull(await source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.NotNull(await source.FetchIssueAsync("140529", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
    }

    // ---- API key test (T18) ----

    private static CvEnv KeyTestEnv(Func<HttpRequestMessage, HttpResponseMessage> router)
    {
        var env = new CvEnv();
        env.Router = router;
        return env;
    }

    [Fact]
    public async Task TestApiKey_Valid()
    {
        var env = KeyTestEnv(_ => CvEnv.Json(CvEnv.Envelope(new JsonObject { ["id"] = 1 })));
        var status = await env.Source.TestApiKeyAsync(new SourceCredentials("  newkey ", null), TestContext.Current.CancellationToken);
        Assert.True(status.Ok);
        Assert.Null(status.ErrorKind);
        var r = Assert.Single(env.Requests);
        Assert.Equal("/api/team/1/", r.Path);
        Assert.Equal("newkey", r.Param("api_key"));
        Assert.Equal("team/1/", env.Limiters.Acquires[0].Bucket);
        Assert.Equal(TimeSpan.FromSeconds(10), env.Limiters.Acquires[0].Options.MaxWait);
    }

    [Fact]
    public async Task TestApiKey_UsesCandidateUrl_AndIgnoresCustomParameters()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "stored", CustomUrlParameters = "x=1" });
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonObject()));
        await env.Source.TestApiKeyAsync(new SourceCredentials("k", "http://mirror.test/api"), TestContext.Current.CancellationToken);
        Assert.Equal("http://mirror.test/api/team/1/", env.Requests[0].Uri.GetLeftPart(UriPartial.Path));
        Assert.False(env.Requests[0].Has("x"));
    }

    [Theory]
    [InlineData(401, """{"status_code":100,"error":"Invalid API Key"}""")]
    [InlineData(200, """{"status_code":100,"error":"Invalid API Key"}""")]
    public async Task TestApiKey_Invalid(int http, string body)
    {
        var env = KeyTestEnv(_ => CvEnv.Json(body, (HttpStatusCode)http));
        var status = await env.Source.TestApiKeyAsync(new SourceCredentials("bad", null), TestContext.Current.CancellationToken);
        Assert.False(status.Ok);
        Assert.Equal(MetadataSourceErrorKind.ApiKey, status.ErrorKind);
        Assert.Equal("The API key is INVALID!", status.Message);
    }

    [Theory]
    [InlineData(429, "")]
    [InlineData(200, """{"status_code":107,"error":"Rate limit exceeded"}""")]
    public async Task TestApiKey_RateLimited_IsNotValid_T18(int http, string body)
    {
        var env = KeyTestEnv(_ => CvEnv.Json(body, (HttpStatusCode)http));
        var status = await env.Source.TestApiKeyAsync(new SourceCredentials("k", null), TestContext.Current.CancellationToken);
        Assert.False(status.Ok);
        Assert.Equal(MetadataSourceErrorKind.RateLimit, status.ErrorKind);
        Assert.Contains("could not be verified", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestApiKey_LimiterMaxWait_IsRateLimited()
    {
        var env = KeyTestEnv(_ => CvEnv.Json(CvEnv.Envelope(null)));
        env.Limiters.OnAcquire = (_, _) => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.RateLimit, "x");
        var status = await env.Source.TestApiKeyAsync(new SourceCredentials("k", null), TestContext.Current.CancellationToken);
        Assert.Equal(MetadataSourceErrorKind.RateLimit, status.ErrorKind);
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task TestApiKey_Blocked()
    {
        var env = KeyTestEnv(_ => CvEnv.Json("denied", HttpStatusCode.Forbidden));
        var status = await env.Source.TestApiKeyAsync(new SourceCredentials("k", null), TestContext.Current.CancellationToken);
        Assert.False(status.Ok);
        Assert.Equal(MetadataSourceErrorKind.Blocked, status.ErrorKind);
    }

    [Fact]
    public async Task TestApiKey_NotJson_AndUnexpectedStatus()
    {
        var env = KeyTestEnv(_ => CvEnv.Json("<html/>"));
        var html = await env.Source.TestApiKeyAsync(new SourceCredentials("k", null), TestContext.Current.CancellationToken);
        Assert.Equal(MetadataSourceErrorKind.DataMalformed, html.ErrorKind);

        env.Router = _ => CvEnv.Json("""{"status_code":101,"error":"Object Not Found"}""");
        var odd = await env.Source.TestApiKeyAsync(new SourceCredentials("k", null), TestContext.Current.CancellationToken);
        Assert.False(odd.Ok);
        Assert.Equal(MetadataSourceErrorKind.DataUnexpected, odd.ErrorKind);
    }

    [Fact]
    public async Task TestApiKey_NetworkError_RedactsKey_AndNeverThrows()
    {
        var env = new CvEnv();
        env.Http.Clear();
        env.Http.When("*").Throw(new HttpRequestException("dns failure for ?api_key=TOPSECRET&format=json"));
        var status = await env.Source.TestApiKeyAsync(new SourceCredentials("TOPSECRET", null), TestContext.Current.CancellationToken);
        Assert.False(status.Ok);
        Assert.Equal(MetadataSourceErrorKind.Network, status.ErrorKind);
        Assert.StartsWith("Failed to connect to the URL!", status.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("TOPSECRET", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestApiKey_Timeout_AndEmptyKey_AndBadUrl()
    {
        var env = new CvEnv();
        env.Http.Clear();
        env.Http.When("*").Throw(new TaskCanceledException());
        Assert.Equal(MetadataSourceErrorKind.Timeout, (await env.Source.TestApiKeyAsync(new SourceCredentials("k", null), TestContext.Current.CancellationToken)).ErrorKind);

        Assert.Equal(MetadataSourceErrorKind.ApiKey, (await env.Source.TestApiKeyAsync(new SourceCredentials("  ", null), TestContext.Current.CancellationToken)).ErrorKind);
        var bad = await env.Source.TestApiKeyAsync(new SourceCredentials("k", "not a url"), TestContext.Current.CancellationToken);
        Assert.Equal(MetadataSourceErrorKind.General, bad.ErrorKind);
    }

    [Fact]
    public async Task TestApiKey_CallerCancellation_Propagates()
    {
        var env = new CvEnv();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Source.TestApiKeyAsync(new SourceCredentials("k", null), cts.Token));
    }

    [Fact]
    public void ExceptionMessage_Format()
    {
        var ex = new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.ApiKey, "bad");
        Assert.Equal("Comic Vine encountered a Network error. bad", ex.Message);
        Assert.Equal("Data", new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.DataMalformed, "x").Category);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class ThrowingCache : Online.Cache.IOnlineCache
    {
        public Task AddSearchResultsAsync(string source, string searchKey, IReadOnlyList<Online.Cache.CacheRecord> series, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<IReadOnlyList<Online.Cache.CacheRecord>?> GetSearchResultsAsync(string source, string searchKey, TimeSpan maxAge, CancellationToken cancellationToken) => throw new InvalidOperationException("db locked");

        public Task AddSeriesAsync(string source, Online.Cache.CacheRecord series, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<Online.Cache.CacheRecord?> GetSeriesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) => throw new InvalidOperationException("db locked");

        public Task AddIssuesAsync(string source, IReadOnlyList<Online.Cache.CacheRecord> issues, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<IReadOnlyList<Online.Cache.CacheRecord>> GetSeriesIssuesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<Online.Cache.CacheRecord?> GetIssueAsync(string source, string issueId, TimeSpan maxAge, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task AddNegativeLookupAsync(string source, string key, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<bool> HasNegativeLookupAsync(string source, string key, TimeSpan maxAge, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<int> ExpireAsync(CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task ClearAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
