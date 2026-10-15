using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Online.Tests.ComicVine;

/// <summary>Issues: lists, details, bulk and multi-volume lookups, mapping fixes, URL/id recognition.</summary>
public sealed class CvIssueTests
{
    private static JsonObject Vol(int id, string name = "Series", int count = 3, string start = "2010") => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["count_of_issues"] = count,
        ["start_year"] = start,
        ["publisher"] = new JsonObject { ["name"] = "Pub" },
        ["site_detail_url"] = $"https://comicvine.gamespot.com/s/4050-{id}/",
    };

    private static JsonObject Issue(int id, int volume, string number, string? coverDate = "2011-05-01", string? name = null) => new()
    {
        ["id"] = id,
        ["volume"] = new JsonObject { ["id"] = volume, ["name"] = "Series" },
        ["issue_number"] = number,
        ["name"] = name ?? $"Issue {number}",
        ["cover_date"] = coverDate,
        ["site_detail_url"] = $"https://comicvine.gamespot.com/i/4000-{id}/",
        ["description"] = "<p>Desc</p>",
    };

    /// <summary>Router with series + issue tables (like a tiny Comic Vine).</summary>
    private sealed class FakeCv
    {
        public Dictionary<int, JsonObject> Volumes { get; } = [];

        public List<JsonObject> Issues { get; } = [];

        public int PageSize { get; set; } = 100;

        public HttpResponseMessage Handle(HttpRequestMessage req)
        {
            var r = new Recorded(req.RequestUri!, "");
            var filter = r.Param("filter");
            if (r.Path.EndsWith("/volumes/", StringComparison.Ordinal))
            {
                var ids = filter["id:".Length..].Split('|').Select(int.Parse).ToList();
                var rows = new JsonArray(ids.Where(Volumes.ContainsKey).Select(i => (JsonNode)Volumes[i].DeepClone()).ToArray());
                return CvEnv.Json(CvEnv.Envelope(rows));
            }

            var m = System.Text.RegularExpressions.Regex.Match(r.Path, @"/volume/4050-(\d+)/");
            if (m.Success)
            {
                return Volumes.TryGetValue(int.Parse(m.Groups[1].Value), out var v) ? CvEnv.Json(CvEnv.Envelope(v.DeepClone())) : CvEnv.Json(CvEnv.NotFound());
            }

            m = System.Text.RegularExpressions.Regex.Match(r.Path, @"/issue/4000-(\d+)/");
            if (m.Success)
            {
                var found = Issues.FirstOrDefault(i => (int)i["id"]! == int.Parse(m.Groups[1].Value));
                return found is null ? CvEnv.Json(CvEnv.NotFound()) : CvEnv.Json(CvEnv.Envelope(Detail(found)));
            }

            if (r.Path.EndsWith("/issues/", StringComparison.Ordinal))
            {
                IEnumerable<JsonObject> all = Issues;
                foreach (var part in CvEnv.FilterParts(r))
                {
                    var kv = part.Split(':', 2);
                    switch (kv[0])
                    {
                        case "id":
                            var ids = kv[1].Split('|').Select(int.Parse).ToHashSet();
                            all = all.Where(i => ids.Contains((int)i["id"]!));
                            break;
                        case "volume":
                            var vols = kv[1].Split('|').Select(int.Parse).ToHashSet();
                            all = all.Where(i => vols.Contains((int)i["volume"]!["id"]!));
                            break;
                        case "issue_number":
                            all = all.Where(i => (string?)i["issue_number"] == kv[1]);
                            break;
                        case "cover_date":
                            var range = kv[1].Split('|');
                            var lo = int.Parse(range[0].Split('-')[0]);
                            var hi = int.Parse(range[1].Split('-')[0]);
                            all = all.Where(i => int.TryParse(((string?)i["cover_date"])?.Split('-')[0], out var y) && y >= lo && y <= hi);
                            break;
                    }
                }

                var list = all.ToList();
                var offset = int.TryParse(r.Param("offset"), out var o) ? o : 0;
                var page = list.Skip(offset).Take(PageSize).Select(i => (JsonNode)i.DeepClone()).ToArray();
                return CvEnv.Json(CvEnv.Envelope(new JsonArray(page), total: list.Count));
            }

            return CvEnv.Json(CvEnv.NotFound());
        }

        private static JsonNode Detail(JsonObject issue)
        {
            var d = (JsonObject)issue.DeepClone();
            if (!d.ContainsKey("person_credits"))
            {
                d["person_credits"] = new JsonArray(new JsonObject { ["name"] = "Ann Writer", ["role"] = "writer, artist" });
            }

            return d;
        }
    }

    private static (CvEnv Env, FakeCv Cv) Setup(ComicVineSettings? settings = null)
    {
        var env = new CvEnv(settings);
        var cv = new FakeCv();
        env.Router = cv.Handle;
        return (env, cv);
    }

    private static MetadataRequestOptions Refresh => new() { RefreshCache = true };

    // ---- issue lists ----

    [Fact]
    public async Task IssueList_PagesWithOffset_UntilTotal()
    {
        var (env, cv) = Setup();
        cv.PageSize = 2;
        cv.Volumes[1] = Vol(1, count: 5);
        for (var i = 1; i <= 5; i++)
        {
            cv.Issues.Add(Issue(100 + i, 1, i.ToString()));
        }

        var list = await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["1", "2", "3", "4", "5"], list.Select(m => m.Issue));
        var issueRequests = env.Requests.Where(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, issueRequests.Count);
        Assert.False(issueRequests[0].Has("offset"));
        Assert.Equal("2", issueRequests[1].Param("offset"));
        Assert.Equal("4", issueRequests[2].Param("offset"));
        Assert.All(issueRequests, r => Assert.Equal("volume:1", r.Param("filter")));
    }

    [Fact]
    public async Task IssueList_EmptyPageTerminates_T5()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 10);
        cv.Issues.Add(Issue(101, 1, "1"));
        var calls = 0;
        env.Router = req =>
        {
            var r = new Recorded(req.RequestUri!, "");
            if (r.Path.EndsWith("/issues/", StringComparison.Ordinal))
            {
                // CV announces 250 results but only ever delivers one page of one row, then empty pages.
                return CvEnv.Json(++calls == 1 ? CvEnv.Envelope(new JsonArray(Issue(101, 1, "1")), total: 250) : CvEnv.Envelope(new JsonArray(), total: 250, pageCount: 0));
            }

            return cv.Handle(req);
        };
        var list = await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(list);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task IssueList_CachedWhenCountMatches_RefreshReloads_T1()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 2);
        cv.Issues.AddRange([Issue(101, 1, "1"), Issue(102, 1, "2")]);
        await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        var before = env.Requests.Count;
        var cached = await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(before, env.Requests.Count);
        Assert.Equal(2, cached.Count);

        // New issue appears; the series count changes; a refresh ("einmal frisch laden") picks it up.
        cv.Volumes[1]["count_of_issues"] = 3;
        cv.Issues.Add(Issue(103, 1, "3"));
        var fresh = await env.Source.FetchIssuesInSeriesAsync("1", Refresh, TestContext.Current.CancellationToken);
        Assert.Equal(3, fresh.Count);
    }

    [Fact]
    public async Task IssueList_FrozenCountIsRefreshedAfterShortTtl_T1()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 1);
        cv.Issues.Add(Issue(101, 1, "1"));
        await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        cv.Volumes[1]["count_of_issues"] = 2;
        cv.Issues.Add(Issue(102, 1, "2"));
        env.Time.Advance(TimeSpan.FromHours(25));
        var list = await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public async Task IssueList_CountOfIssuesNull_DoesNotCrash_T26()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Volumes[1]["count_of_issues"] = null;
        cv.Issues.Add(Issue(101, 1, "1"));
        var list = await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(list);
        Assert.Null(list[0].IssueCount);
        // Unknown count: never treated as complete -> reloaded online each time.
        await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task IssueList_SeriesMissing_IsEmpty_T25()
    {
        var (env, _) = Setup();
        Assert.Empty(await env.Source.FetchIssuesInSeriesAsync("99", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IssueList_SortedNaturallyFromCache()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 3);
        cv.Issues.AddRange([Issue(103, 1, "10"), Issue(101, 1, "2"), Issue(102, 1, "1")]);
        await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        var cached = await env.Source.FetchIssuesInSeriesAsync("1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["1", "2", "10"], cached.Select(m => m.Issue));
    }

    // ---- by number ----

    [Fact]
    public async Task ByNumber_NormalisesAndLoadsDetailWithCredits()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 2);
        cv.Issues.AddRange([Issue(101, 1, "1"), Issue(102, 1, "2.5")]);
        var md = await env.Source.FetchIssueBySeriesAndNumberAsync("1", "002.50", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal("102", md!.IssueId);
        Assert.Equal(["Writer", "Artist"], md.Credits.Select(c => c.Role));
    }

    [Fact]
    public async Task ByNumber_Missing_NullAndNoExtraOnlineQueryWhenCacheIsComplete()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 1);
        cv.Issues.Add(Issue(101, 1, "1"));
        Assert.Null(await env.Source.FetchIssueBySeriesAndNumberAsync("1", "7", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        var requests = env.Requests.Count;
        Assert.Null(await env.Source.FetchIssueBySeriesAndNumberAsync("1", "7", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.Equal(requests, env.Requests.Count);
    }

    [Fact]
    public async Task ByNumber_IssueAddedLater_FoundWithRefresh_T1()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 1);
        cv.Issues.Add(Issue(101, 1, "1"));
        Assert.Null(await env.Source.FetchIssueBySeriesAndNumberAsync("1", "2", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        cv.Volumes[1]["count_of_issues"] = 2;
        cv.Issues.Add(Issue(102, 1, "2"));
        var md = await env.Source.FetchIssueBySeriesAndNumberAsync("1", "2", Refresh, TestContext.Current.CancellationToken);
        Assert.Equal("102", md!.IssueId);
    }

    // ---- details ----

    [Fact]
    public async Task IssueDetail_NotFound_Null_And_InvalidId()
    {
        var (env, _) = Setup();
        Assert.Null(await env.Source.FetchIssueAsync("12345", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => env.Source.FetchIssueAsync("x1", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.Equal(MetadataSourceErrorKind.DataUnexpected, ex.Kind);
    }

    [Fact]
    public async Task IssueDetail_RecentIssueExpiresAfter7Days_OldAfter180_T2()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Issues.Add(Issue(101, 1, "1", coverDate: "2026-05-20")); // "now" is 2026-06-01 -> recent
        cv.Issues.Add(Issue(102, 1, "2", coverDate: "2010-01-01"));
        await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        await env.Source.FetchIssueAsync("102", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        var n = IssueDetailRequests(env);

        env.Time.Advance(TimeSpan.FromDays(3));
        await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        await env.Source.FetchIssueAsync("102", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(n, IssueDetailRequests(env)); // both still cached

        env.Time.Advance(TimeSpan.FromDays(5)); // 8 days: recent one stale
        await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Contains(env.Requests.Skip(n), r => r.Path.Contains("4000-101", StringComparison.Ordinal));
        n = IssueDetailRequests(env);
        await env.Source.FetchIssueAsync("102", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(env.Requests.Skip(n), r => r.Path.Contains("4000-102", StringComparison.Ordinal));

        env.Time.Advance(TimeSpan.FromDays(181));
        n = IssueDetailRequests(env);
        await env.Source.FetchIssueAsync("102", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Contains(env.Requests.Skip(n), r => r.Path.Contains("4000-102", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IssueDetail_SeriesDeleted_FallsBackToEmbeddedVolume_T25()
    {
        var (env, cv) = Setup();
        cv.Issues.Add(Issue(101, 5, "1")); // volume 5 does not exist
        var md = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal("Series", md!.Series);
        Assert.Equal("5", md.SeriesId);
        Assert.Null(md.Publisher);
    }

    private static int IssueDetailRequests(CvEnv env) => env.Requests.Count(r => r.Path.Contains("/issue/4000-", StringComparison.Ordinal));

    // ---- mapping fixes ----

    [Fact]
    public async Task Mapping_NullCreditsAndImages_T19()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        var issue = Issue(101, 1, "1");
        foreach (var f in new[] { "associated_images", "character_credits", "location_credits", "team_credits", "story_arc_credits", "person_credits", "aliases", "image" })
        {
            issue[f] = null;
        }

        cv.Issues.Add(issue);
        var md = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.NotNull(md);
        Assert.Empty(md.Characters);
        Assert.Empty(md.Credits);
        Assert.Empty(md.AlternateImages);
        Assert.Null(md.CoverImage);
        Assert.Empty(md.TitleAliases);
    }

    [Fact]
    public async Task Mapping_WrongTypesAndNullEntries_AreIgnored()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        var issue = Issue(101, 1, "1");
        issue["character_credits"] = new JsonArray(null, new JsonObject { ["name"] = null }, new JsonObject { ["name"] = "Hero" }, 5);
        issue["person_credits"] = "none";
        issue["associated_images"] = new JsonArray(new JsonObject { ["original_url"] = null }, new JsonObject { ["original_url"] = "https://img/a.jpg" });
        issue["story_arc_credits"] = new JsonArray(new JsonObject { ["name"] = "Arc" }, new JsonObject { ["name"] = "Arc" });
        cv.Issues.Add(issue);
        var md = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["Hero"], md!.Characters);
        Assert.Equal(["https://img/a.jpg"], md.AlternateImages.Select(a => a.Url));
        Assert.Equal(["Arc", "Arc"], md.StoryArcs); // order and duplicates kept
    }

    [Fact]
    public async Task Mapping_VolumeIsNeverTakenFromVolumeObject_T20_AndOptionalStartYear()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, start: "2011");
        cv.Issues.Add(Issue(101, 1, "1"));
        Assert.Null((await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken))!.Volume);

        var (env2, cv2) = Setup(new ComicVineSettings { ApiKey = "k", UseSeriesStartAsVolume = true });
        cv2.Volumes[1] = Vol(1, start: "2011");
        cv2.Issues.Add(Issue(101, 1, "1"));
        Assert.Equal(2011, (await env2.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken))!.Volume);
    }

    [Fact]
    public async Task Mapping_NoCoverDate_NoFabricatedYear_T21_OptionalFallback()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, start: "2011");
        cv.Issues.Add(Issue(101, 1, "120", coverDate: null));
        var md = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Null(md!.Year);

        var (env2, cv2) = Setup(new ComicVineSettings { ApiKey = "k", UseSeriesStartYearAsFallbackYear = true });
        cv2.Volumes[1] = Vol(1, start: "2011");
        cv2.Issues.Add(Issue(101, 1, "120", coverDate: null));
        Assert.Equal(2011, (await env2.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken))!.Year);
    }

    [Fact]
    public async Task Mapping_ZeroDayAndMonth_AreNull_T23()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Issues.Add(Issue(101, 1, "1", coverDate: "2007-10-00"));
        var md = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal((2007, 10, (int?)null), (md!.Year, md.Month, md.Day));
    }

    [Fact]
    public async Task Mapping_IssueNumberNormalisedAndMissingFieldsNull()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        var issue = Issue(101, 1, "001");
        issue["name"] = "";
        issue["description"] = null;
        cv.Issues.Add(issue);
        var md = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal("1", md!.Issue);
        Assert.Null(md.Title);
        Assert.Null(md.Description);
        Assert.Equal("Pub", md.Publisher);
    }

    [Fact]
    public async Task Mapping_DescriptionStaysRawHtml()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Issues.Add(Issue(101, 1, "1"));
        Assert.Equal("<p>Desc</p>", (await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken))!.Description);
    }

    [Fact]
    public async Task Mapping_ReturnedInstances_AreNewPerCall()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Issues.Add(Issue(101, 1, "1"));
        var a = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        var b = await env.Source.FetchIssueAsync("101", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.NotSame(a, b);
        a!.Series = "Changed";
        Assert.Equal("Series", b!.Series);
    }

    // ---- multi-volume candidate lookup ----

    [Fact]
    public async Task MultiVolume_OneRequestWithPipeFilter()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, "A");
        cv.Volumes[2] = Vol(2, "B");
        cv.Volumes[3] = Vol(3, "C");
        cv.Issues.AddRange([Issue(101, 1, "5"), Issue(201, 2, "5"), Issue(202, 2, "6"), Issue(301, 3, "4")]);
        var result = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1", "2", "3"], "005", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["101", "201"], result.Select(m => m.IssueId));
        Assert.Equal(["1", "2"], result.Select(m => m.SeriesId));
        var issueRequests = env.Requests.Where(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).ToList();
        var one = Assert.Single(issueRequests);
        Assert.Equal("volume:1|2|3,issue_number:5", one.Param("filter"));
        Assert.Contains("associated_images", one.Param("field_list"), StringComparison.Ordinal);
        // series details come in ONE bulk request
        Assert.Single(env.Requests, r => r.Path.EndsWith("/volumes/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MultiVolume_ResultOrderFollowsInputOrder_AndDeduplicatesInput()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, "A");
        cv.Volumes[2] = Vol(2, "B");
        cv.Issues.AddRange([Issue(101, 1, "5"), Issue(201, 2, "5")]);
        var result = await env.Source.FetchIssuesBySeriesAndNumberAsync(["2", "1", "2"], "5", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["2", "1"], result.Select(m => m.SeriesId));
    }

    [Fact]
    public async Task MultiVolume_YearFilter_WithTolerance_SameForOnlineAndCache_T3()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 5);
        cv.Issues.AddRange([
            Issue(101, 1, "1", "2009-06-01"),
            Issue(102, 1, "1", "2010-06-01"),
            Issue(103, 1, "1", "2011-06-01"),
            Issue(104, 1, "1", "2012-06-01"),
            Issue(105, 1, "2", "2010-06-01")]);

        // year 2010, tolerance 0 -> [2010, 2011]
        var online = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1", 2010, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["102", "103"], online.Select(m => m.IssueId));
        Assert.Equal("volume:1,issue_number:1,cover_date:2010-1-1|2011-12-31", env.Requests.First(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).Param("filter"));

        // Same call again: served from the cache with the SAME predicate, no request.
        var n = env.Requests.Count;
        var cached = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1", 2010, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(n, env.Requests.Count);
        Assert.Equal(["102", "103"], cached.Select(m => m.IssueId));

        // Tolerance 1 -> [2009, 2012]: cache holds 102/103 only, so the lookup goes online for the wider window.
        var wide = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1", 2010, 1, Refresh, TestContext.Current.CancellationToken);
        Assert.Equal(["101", "102", "103", "104"], wide.Select(m => m.IssueId).Order());
        Assert.Equal("volume:1,issue_number:1,cover_date:2009-1-1|2012-12-31", env.Requests.Last(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).Param("filter"));

        // Cached path with a year outside the window must not return the cached candidates (SRC-23).
        var other = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1", 2000, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Empty(other);
    }

    [Fact]
    public async Task MultiVolume_CachedMatchWithNormalisedNumber_T3()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 1);
        cv.Issues.Add(Issue(101, 1, "1"));
        await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        var n = env.Requests.Count;
        // "01" from a filename must match the cached "1".
        var result = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "01", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(result);
        Assert.Equal(n, env.Requests.Count);
    }

    [Fact]
    public async Task MultiVolume_SeparatorsInNumber_AreMatchedLocally_T28()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 3);
        cv.Issues.AddRange([Issue(101, 1, "1,5"), Issue(102, 1, "1|2"), Issue(103, 1, "2")]);
        var result = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1,5", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["101"], result.Select(m => m.IssueId));
        // The number never appears in a filter.
        Assert.All(env.Requests, r => Assert.DoesNotContain("1,5", r.Param("filter"), StringComparison.Ordinal));
        Assert.Equal(["volume:1"], env.Requests.Where(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).Select(r => r.Param("filter")));

        var pipe = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1|2", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["102"], pipe.Select(m => m.IssueId));
    }

    [Fact]
    public async Task MultiVolume_NotFound_IsNegativeCached_ThenRefreshTriesAgain()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 9); // list is NOT complete in the cache
        cv.Issues.Add(Issue(101, 1, "1"));
        Assert.Empty(await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "7", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        var n = env.Requests.Count;
        Assert.Empty(await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "7", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.Equal(n, env.Requests.Count); // negative cache

        cv.Issues.Add(Issue(107, 1, "7"));
        Assert.Single(await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "7", null, 0, Refresh, TestContext.Current.CancellationToken));

        env.Time.Advance(TimeSpan.FromHours(25)); // negative entry expired
        var m = env.Requests.Count;
        await env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "8", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.True(env.Requests.Count > m);
    }

    [Fact]
    public async Task MultiVolume_PagesThroughResults()
    {
        var (env, cv) = Setup();
        cv.PageSize = 1;
        cv.Volumes[1] = Vol(1, count: 9);
        cv.Volumes[2] = Vol(2, count: 9);
        cv.Issues.AddRange([Issue(101, 1, "1"), Issue(201, 2, "1")]);
        var result = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1", "2"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Count);
        var pages = env.Requests.Where(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, pages.Count);
        Assert.Equal("1", pages[1].Param("offset"));
    }

    [Fact]
    public async Task MultiVolume_DeletedSeries_CandidateSkipped_T25()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1, count: 9);
        cv.Issues.AddRange([Issue(101, 1, "1"), Issue(901, 9, "1")]); // volume 9 vanished
        var result = await env.Source.FetchIssuesBySeriesAndNumberAsync(["1", "9"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["101"], result.Select(m => m.IssueId));
    }

    [Fact]
    public async Task MultiVolume_InvalidIds_AndEmptyList()
    {
        var (env, _) = Setup();
        Assert.Empty(await env.Source.FetchIssuesBySeriesAndNumberAsync([], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<MetadataSourceException>(() => env.Source.FetchIssuesBySeriesAndNumberAsync(["1", "x"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task MultiVolume_Network_Error_IsException_NotEmpty_SRC27()
    {
        var env = new CvEnv();
        env.Router = _ => CvEnv.Json("", System.Net.HttpStatusCode.Unauthorized);
        await Assert.ThrowsAsync<MetadataSourceException>(() => env.Source.FetchIssuesBySeriesAndNumberAsync(["1"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
    }

    // ---- bulk by ids (T4, SRC-22) ----

    [Fact]
    public async Task Bulk_MissingIds_AreAbsent_NoCrash_T4()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Issues.Add(Issue(101, 1, "1"));
        var result = await env.Source.FetchIssuesAsync(["555", "666"], MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Empty(result);

        var mixed = await env.Source.FetchIssuesAsync(["666", "101", "101"], MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(["101"], mixed.Select(m => m.IssueId));
        Assert.Equal("Pub", mixed[0].Publisher);
    }

    [Fact]
    public async Task Bulk_ChunksOf100_InputOrder_AndWritesEachBatchOnce_T4()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        for (var i = 1; i <= 230; i++)
        {
            cv.Issues.Add(Issue(1000 + i, 1, i.ToString()));
        }

        var ids = Enumerable.Range(1, 230).Select(i => (1000 + i).ToString()).Reverse().ToList();
        var result = await env.Source.FetchIssuesAsync(ids, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(ids, result.Select(m => m.IssueId));
        var issueRequests = env.Requests.Where(r => r.Path.EndsWith("/issues/", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, issueRequests.Count);
        Assert.All(issueRequests, r => Assert.True(r.Param("filter").Split('|').Length <= 100));
        Assert.Equal(230, env.Cache.IssueWrites); // no O(n^2) re-upserts
        Assert.Equal(1, env.Requests.Count(r => r.Path.EndsWith("/volumes/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Bulk_UsesCache_AndRefreshBypasses()
    {
        var (env, cv) = Setup();
        cv.Volumes[1] = Vol(1);
        cv.Issues.AddRange([Issue(101, 1, "1"), Issue(102, 1, "2")]);
        await env.Source.FetchIssuesAsync(["101", "102"], MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        var n = env.Requests.Count;
        var again = await env.Source.FetchIssuesAsync(["101", "102"], MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, again.Count);
        Assert.Equal(n, env.Requests.Count);
        await env.Source.FetchIssuesAsync(["101", "102"], Refresh, TestContext.Current.CancellationToken);
        Assert.True(env.Requests.Count > n);
    }

    [Fact]
    public async Task Bulk_InvalidId_Throws_AndEmptyIsEmpty()
    {
        var (env, _) = Setup();
        Assert.Empty(await env.Source.FetchIssuesAsync([], MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<MetadataSourceException>(() => env.Source.FetchIssuesAsync(["1", "abc"], MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Bulk_DeletedSeries_UsesEmbeddedVolume()
    {
        var (env, cv) = Setup();
        cv.Issues.Add(Issue(101, 7, "1"));
        var md = Assert.Single(await env.Source.FetchIssuesAsync(["101"], MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
        Assert.Equal("Series", md.Series);
        Assert.Equal("7", md.SeriesId);
    }

    // ---- URL / id recognition ----

    [Theory]
    [InlineData("https://comicvine.gamespot.com/x-men/4050-4605/", SourceUrlKind.Series, "4605")]
    [InlineData("https://comicvine.gamespot.com/cory/4000-140529/", SourceUrlKind.Issue, "140529")]
    [InlineData("https://comicvine.gamespot.com/api/issue/4000-140529/?api_key=x&format=json", SourceUrlKind.Issue, "140529")]
    [InlineData("https://comicvine.gamespot.com/api/volume/4050-23437/", SourceUrlKind.Series, "23437")]
    [InlineData("https://comicvine.gamespot.com/a/4000-1/#frag", SourceUrlKind.Issue, "1")]
    [InlineData("comicvine.gamespot.com/a/4050-12/", SourceUrlKind.Series, "12")]
    [InlineData("http://www.comicvine.gamespot.com/a/4050-12", SourceUrlKind.Series, "12")]
    [InlineData("4050-4605", SourceUrlKind.Series, "4605")]
    [InlineData(" 4000-77 ", SourceUrlKind.Issue, "77")]
    public void ParseUrl_Recognised(string url, SourceUrlKind kind, string id)
    {
        var parsed = new CvEnv().Source.ParseUrl(url);
        Assert.Equal(new SourceUrlReference(kind, id), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("4010-5")]
    [InlineData("https://comicvine.gamespot.com/x-men/")]
    [InlineData("https://evil.example.com/4050-1/")]
    [InlineData("https://comicvine.gamespot.com.evil.com/4050-1/")]
    [InlineData("https://comicvine.gamespot.com/a/4050-1x/")]
    [InlineData("not a url 4050-5")]
    public void ParseUrl_Rejected(string url) => Assert.Null(new CvEnv().Source.ParseUrl(url));

    [Fact]
    public void ParseUrl_ConfiguredMirrorHostIsAccepted()
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "k", ApiUrl = "http://mirror.local:8080/cv" });
        Assert.Equal(new SourceUrlReference(SourceUrlKind.Issue, "9"), env.Source.ParseUrl("http://mirror.local:8080/cv/issue/4000-9/"));
    }

    [Fact]
    public void FindIssueId_FromNotesAndLinks()
    {
        var src = new CvEnv().Source;
        Assert.Equal("140529", src.FindIssueId(new GenericMetadata { Notes = "Tagged with ComicTagger 1.3 using info from Comic Vine on 2020-01-01.  [Issue ID 140529]" }));
        Assert.Equal("99", src.FindIssueId(new GenericMetadata { Notes = "old style [CVDB99] here" }));
        Assert.Equal("5", src.FindIssueId(new GenericMetadata { Notes = "[issue id 5]" }));
        Assert.Equal("7", src.FindIssueId(new GenericMetadata { WebLinks = [WebLink.TryParse("https://comicvine.gamespot.com/x/4000-7/")!] }));
        Assert.Equal("8", src.FindIssueId(new GenericMetadata { DataOrigin = new MetadataOrigin("comicvine", "Comic Vine"), IssueId = "8" }));
        Assert.Null(src.FindIssueId(new GenericMetadata { DataOrigin = new MetadataOrigin("other", "Other"), IssueId = "8" }));
        Assert.Null(src.FindIssueId(new GenericMetadata { Notes = "nothing [Issue ID abc]" }));
        Assert.Null(src.FindIssueId(new GenericMetadata()));
        Assert.Null(src.FindIssueId(new GenericMetadata { WebLinks = [WebLink.TryParse("https://comicvine.gamespot.com/x/4050-7/")!] }));
    }

    [Fact]
    public void FindSeriesId_FromOriginAndLinks()
    {
        var src = new CvEnv().Source;
        Assert.Equal("23437", src.FindSeriesId(new GenericMetadata { DataOrigin = new MetadataOrigin("comicvine", "Comic Vine"), SeriesId = "23437" }));
        Assert.Equal("4605", src.FindSeriesId(new GenericMetadata { WebLinks = [WebLink.TryParse("https://comicvine.gamespot.com/x-men/4050-4605/")!] }));
        Assert.Null(src.FindSeriesId(new GenericMetadata { SeriesId = "23437" })); // origin unknown: not trusted
        Assert.Null(src.FindSeriesId(new GenericMetadata { DataOrigin = new MetadataOrigin("comicvine", "Comic Vine"), SeriesId = "abc" }));
        Assert.Null(src.FindSeriesId(new GenericMetadata { WebLinks = [WebLink.TryParse("https://comicvine.gamespot.com/x/4000-7/")!] }));
        Assert.Null(src.FindSeriesId(new GenericMetadata()));
    }

    [Fact]
    public void Properties_Metadata()
    {
        var src = new CvEnv().Source;
        Assert.Equal("comicvine", src.Id);
        Assert.Equal("Comic Vine", src.Name);
        Assert.Contains("Metadata provided by", src.AttributionHtml, StringComparison.Ordinal);
        Assert.True(src.IsConfigured);
    }
}
