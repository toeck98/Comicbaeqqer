using System.Text.Json.Nodes;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Online.Tests.ComicVine;

/// <summary>Series search, series fetch, paging (spec 05 §7.7, §7.9; T5, T6, T7, T13, T22, T25, T26, T27, SRC-21).</summary>
public sealed class CvSearchTests
{
    private static JsonObject Volume(int id, string name, string? startYear = "2000", int? count = 3, bool nullEverything = false)
    {
        if (nullEverything)
        {
            return new JsonObject { ["id"] = id, ["name"] = name, ["aliases"] = null, ["image"] = null, ["publisher"] = null, ["start_year"] = null, ["description"] = null, ["count_of_issues"] = null, ["site_detail_url"] = null };
        }

        return new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["start_year"] = startYear,
            ["count_of_issues"] = count,
            ["aliases"] = "Alias One\n Alias Two \n\n",
            ["publisher"] = new JsonObject { ["name"] = "Pub" },
            ["image"] = new JsonObject { ["super_url"] = "https://img/x.jpg" },
            ["site_detail_url"] = $"https://comicvine.gamespot.com/x/4050-{id}/",
            ["description"] = "<p>Hello</p>",
        };
    }

    private static SeriesSearchRequest Req(string name, bool literal = false) => new() { SeriesName = name, Literal = literal };

    private static Task<IReadOnlyList<Core.Metadata.ComicSeries>> Search(CvEnv env, SeriesSearchRequest request, IProgress<SearchProgress>? progress = null, bool refresh = false) =>
        env.Source.SearchSeriesAsync(request, progress, new MetadataRequestOptions { RefreshCache = refresh }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Search_SendsSanitisedQueryAndFieldList_MapsAllFields()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "The X-Men"))));
        var result = await Search(env, Req("The X-Men!"));
        var r = Assert.Single(env.Requests);
        Assert.Equal("/api/search/", r.Path);
        Assert.Equal("volume", r.Param("resources"));
        Assert.Equal("100", r.Param("limit"));
        Assert.Equal("1", r.Param("page"));
        Assert.Contains("count_of_issues", r.Param("field_list"), StringComparison.Ordinal);
        Assert.DoesNotContain("the ", r.Param("query"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("!", r.Param("query"), StringComparison.Ordinal);

        var s = Assert.Single(result);
        Assert.Equal("1", s.Id);
        Assert.Equal("The X-Men", s.Name);
        Assert.Equal(2000, s.StartYear);
        Assert.Equal(3, s.CountOfIssues);
        Assert.Equal(["Alias One", "Alias Two"], s.Aliases);
        Assert.Equal("Pub", s.Publisher);
        Assert.Equal("https://img/x.jpg", s.ImageUrl);
        Assert.Equal("<p>Hello</p>", s.Description);
        Assert.Equal("https://comicvine.gamespot.com/x/4050-1/", s.WebLinks.Single().Raw);
    }

    [Fact]
    public async Task Search_Literal_SendsRawNameAndUsesOwnCacheKey_T13()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "X-Men"))));
        await Search(env, Req("The X-Men", literal: true));
        Assert.Equal("The X-Men", env.Requests[0].Param("query"));

        // A non-literal search for the same name must NOT be served from the literal cache entry.
        await Search(env, Req("The X-Men", literal: false));
        Assert.Equal(2, env.Requests.Count);
        // ... and both are cached afterwards.
        await Search(env, Req("The X-Men", literal: true));
        await Search(env, Req("The X-Men", literal: false));
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_Cache_Hit_Refresh_Bypasses()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "Batman"))));
        await Search(env, Req("Batman"));
        await Search(env, Req("Batman"));
        Assert.Single(env.Requests);
        await Search(env, Req("Batman"), refresh: true);
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_Cache_ExpiresAfterTtl()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "Batman"))));
        await Search(env, Req("Batman"));
        env.Time.Advance(TimeSpan.FromHours(25));
        await Search(env, Req("Batman"));
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_CachedSeriesRowMissing_IsAMiss_T7()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "Batman"))));
        await Search(env, Req("Batman"));
        await env.Cache.ClearAsync(TestContext.Current.CancellationToken); // everything gone: miss
        await Search(env, Req("Batman"));
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_PreservesRelevanceOrder_AndDeduplicates_T6()
    {
        var env = new CvEnv();
        var page = 0;
        env.Router = req =>
        {
            page++;
            var rows = page == 1
                ? new JsonArray(Volume(3, "Batman"), Volume(1, "Batman Beyond"), Volume(2, "Batman Eternal"))
                : new JsonArray(Volume(2, "Batman Eternal"), Volume(4, "Batman Inc"));
            return CvEnv.Json(CvEnv.Envelope(rows, total: 5));
        };
        var result = await Search(env, Req("batman", literal: true));
        Assert.Equal(["3", "1", "2", "4"], result.Select(s => s.Id));
        Assert.Equal(2, env.Requests.Count);
        Assert.Equal("2", env.Requests[1].Param("page"));

        // The cached result keeps the order and the single copy.
        var cached = await Search(env, Req("batman", literal: true));
        Assert.Equal(["3", "1", "2", "4"], cached.Select(s => s.Id));
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_EmptyPageEndsPaging_T5()
    {
        var env = new CvEnv();
        var calls = 0;
        env.Router = _ => CvEnv.Json(++calls == 1
            ? CvEnv.Envelope(new JsonArray(Volume(1, "Batman")), total: 450)
            : CvEnv.Envelope(new JsonArray(), total: 450, pageCount: 0));
        var result = await Search(env, Req("batman"));
        Assert.Single(result);
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_MaxFivePages_500Results()
    {
        var env = new CvEnv();
        var calls = 0;
        env.Router = _ =>
        {
            var page = ++calls;
            var rows = new JsonArray();
            for (var i = 0; i < 100; i++)
            {
                rows.Add(Volume(page * 1000 + i, "Batman " + (page * 1000 + i)));
            }

            return CvEnv.Json(CvEnv.Envelope(rows, total: 5000));
        };
        var progress = new List<SearchProgress>();
        var result = await Search(env, Req("batman", literal: true), new Progress(progress));
        Assert.Equal(500, result.Count);
        Assert.Equal(5, env.Requests.Count);
        Assert.Equal(new SearchProgress(500, 500), progress[^1]);
        Assert.Equal(new SearchProgress(100, 500), progress[0]);
    }

    [Fact]
    public async Task Search_NonLiteral_StopsWhenPageHasNoTitleMatch()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "Batman"), Volume(2, "Completely Unrelated Title")), total: 300));
        var result = await Search(env, Req("batman"));
        Assert.Equal(2, result.Count);
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task Search_Literal_IgnoresTitleStopCriterion()
    {
        var env = new CvEnv();
        var calls = 0;
        env.Router = _ => CvEnv.Json(++calls == 1
            ? CvEnv.Envelope(new JsonArray(Volume(1, "Batman"), Volume(2, "Completely Unrelated Title")), total: 4)
            : CvEnv.Envelope(new JsonArray(Volume(3, "Zzz"), Volume(4, "Yyy")), total: 4));
        Assert.Equal(4, (await Search(env, Req("batman", literal: true))).Count);
        Assert.Equal(2, env.Requests.Count);
    }

    [Fact]
    public async Task Search_NullFields_AreSafe_KI_REQ_08()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(7, "Nullish", nullEverything: true))));
        var s = Assert.Single(await Search(env, Req("nullish")));
        Assert.Equal("7", s.Id);
        Assert.Empty(s.Aliases);
        Assert.Null(s.CountOfIssues);
        Assert.Null(s.StartYear);
        Assert.Equal("", s.Publisher);
        Assert.Equal("", s.ImageUrl);
        Assert.Null(s.Description);
        Assert.Empty(s.WebLinks);
    }

    [Fact]
    public async Task Search_ResultsNullOrWrongType_IsEmpty()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("""{"status_code":1,"error":"OK","number_of_total_results":3,"results":null}""");
        Assert.Empty(await Search(env, Req("x")));
        env.Router = _ => CvEnv.Json("""{"status_code":1,"error":"OK","number_of_total_results":"many","results":{"a":1}}""");
        Assert.Empty(await Search(env, Req("y")));
    }

    [Theory]
    [InlineData("2007", 2007)]
    [InlineData("c. 2007", 2007)]
    [InlineData("2007-2008", 2007)]
    [InlineData("", null)]
    public async Task Search_StartYear_Strict_T22(string raw, int? expected)
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "Batman", startYear: raw))));
        Assert.Equal(expected, (await Search(env, Req("batman"))).Single().StartYear);
    }

    [Fact]
    public async Task Search_NumericIdsAndYear_AsNumbers()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("""{"status_code":1,"error":"OK","number_of_total_results":1,"results":[{"id":"55","name":"N","start_year":1999,"count_of_issues":"12"}]}""");
        var s = Assert.Single(await Search(env, Req("n")));
        Assert.Equal("55", s.Id);
        Assert.Equal(1999, s.StartYear);
        Assert.Equal(12, s.CountOfIssues);
    }

    [Fact]
    public async Task Search_EmptyName_NoRequest_AndSanitisedToNothing_FallsBackToRaw()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray(Volume(1, "The"))));
        Assert.Empty(await Search(env, Req("   ")));
        Assert.Empty(env.Requests);

        await Search(env, Req("The"));
        Assert.Equal("The", env.Requests[0].Param("query")); // KI-REQ-09: never an empty query
    }

    [Fact]
    public async Task Search_Errors_AreExceptions_NotEmptyLists_SRC27()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("", System.Net.HttpStatusCode.Unauthorized);
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => Search(env, Req("batman")));
        Assert.Equal(MetadataSourceErrorKind.ApiKey, ex.Kind);
    }

    // ---- FetchSeries ----

    [Theory]
    [InlineData("abc")]
    [InlineData("12x")]
    [InlineData("")]
    [InlineData("-5")]
    [InlineData("4050-123")]
    public async Task FetchSeries_InvalidId_DataException_T27(string id)
    {
        var env = new CvEnv();
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => env.Source.FetchSeriesAsync(id, MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.Equal(MetadataSourceErrorKind.DataUnexpected, ex.Kind);
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task FetchSeries_ResultsEmptyArray_IsNull()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(new JsonArray()));
        Assert.Null(await env.Source.FetchSeriesAsync("5", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FetchSeries_Ttl_And_Refresh_T1()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(Volume(5, "S", count: 5)));
        await env.Source.FetchSeriesAsync("5", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        await env.Source.FetchSeriesAsync("5", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(env.Requests);
        env.Time.Advance(TimeSpan.FromHours(25)); // short series TTL: count_of_issues cannot stay frozen for a year
        await env.Source.FetchSeriesAsync("5", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count);
        await env.Source.FetchSeriesAsync("5", new MetadataRequestOptions { RefreshCache = true }, TestContext.Current.CancellationToken);
        Assert.Equal(3, env.Requests.Count);
    }

    [Fact]
    public async Task FetchSeries_ConfiguredTtl()
    {
        var env = new CvEnv(cacheSettings: new OnlineCacheSettings { SeriesTtlHours = 1 });
        env.Router = _ => CvEnv.Json(CvEnv.Envelope(Volume(5, "S")));
        await env.Source.FetchSeriesAsync("5", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        env.Time.Advance(TimeSpan.FromMinutes(61));
        await env.Source.FetchSeriesAsync("5", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count);
    }

    private sealed class Progress(List<SearchProgress> sink) : IProgress<SearchProgress>
    {
        public void Report(SearchProgress value) => sink.Add(value);
    }
}
