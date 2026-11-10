using System.Text.Json;
using System.Text.Json.Nodes;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Online.Tests.ComicVine;

/// <summary>Port of tests/comicvinetalker_test.py with the vectors of talker-comicvine-fixtures.json (request counts included).</summary>
public sealed class CvFixtureTests
{
    private static CvEnv NewEnv(bool writeIssueCount = true)
    {
        var env = new CvEnv(new ComicVineSettings { ApiKey = "testing", WriteIssueCount = writeIssueCount });
        env.Router = Fixtures.Router();
        return env;
    }

    private static JsonElement Expected(string name)
    {
        using var doc = TestData.ReadJson("talker-comicvine-fixtures.json");
        return doc.RootElement.GetProperty("expected").GetProperty(name).Clone();
    }

    internal static void AssertSeries(ComicSeries actual, JsonElement e)
    {
        Assert.Equal(e.GetProperty("id").GetString(), actual.Id);
        Assert.Equal(e.GetProperty("name").GetString(), actual.Name);
        Assert.Equal(e.GetProperty("aliases").EnumerateArray().Select(x => x.GetString()), actual.Aliases);
        Assert.Equal(e.GetProperty("count_of_issues").GetInt32(), actual.CountOfIssues);
        Assert.Null(actual.CountOfVolumes);
        Assert.Equal(e.GetProperty("description").GetString(), actual.Description);
        Assert.Equal(e.GetProperty("image_url").GetString(), actual.ImageUrl);
        Assert.Equal(e.GetProperty("publisher").GetString(), actual.Publisher);
        Assert.Equal(e.GetProperty("start_year").GetInt32(), actual.StartYear);
        Assert.Null(actual.Format);
        Assert.Equal(e.GetProperty("web_links").EnumerateArray().Select(x => x.GetString()), actual.WebLinks.Select(w => w.Raw));
    }

    internal static void AssertMetadata(GenericMetadata md, JsonElement e)
    {
        static int? I(JsonElement p) => p.ValueKind == JsonValueKind.Null ? null : p.GetInt32();
        static string? S(JsonElement p) => p.ValueKind == JsonValueKind.Null ? null : p.GetString();

        Assert.Equal(e.GetProperty("data_origin").GetProperty("id").GetString(), md.DataOrigin?.Id);
        Assert.Equal(e.GetProperty("data_origin").GetProperty("name").GetString(), md.DataOrigin?.Name);
        Assert.Equal(S(e.GetProperty("issue_id")), md.IssueId);
        Assert.Equal(S(e.GetProperty("series_id")), md.SeriesId);
        Assert.Equal(S(e.GetProperty("series")), md.Series);
        Assert.Equal(e.GetProperty("series_aliases").EnumerateArray().Select(x => x.GetString()).Order(), md.SeriesAliases.Order());
        Assert.Equal(S(e.GetProperty("issue")), md.Issue);
        Assert.Equal(S(e.GetProperty("title")), md.Title);
        Assert.Equal(e.GetProperty("title_aliases").EnumerateArray().Select(x => x.GetString()).Order(), md.TitleAliases.Order());
        Assert.Equal(S(e.GetProperty("publisher")), md.Publisher);
        Assert.Equal(I(e.GetProperty("day")), md.Day);
        Assert.Equal(I(e.GetProperty("month")), md.Month);
        Assert.Equal(I(e.GetProperty("year")), md.Year);
        Assert.Equal(I(e.GetProperty("issue_count")), md.IssueCount);
        Assert.Equal(I(e.GetProperty("volume")), md.Volume);
        Assert.Equal(I(e.GetProperty("volume_count")), md.VolumeCount);
        Assert.Equal(S(e.GetProperty("format")), md.Format);
        Assert.Equal(S(e.GetProperty("description")), md.Description);
        Assert.Equal(e.GetProperty("web_links").EnumerateArray().Select(x => x.GetString()), md.WebLinks.Select(w => w.Raw));
        var cover = e.GetProperty("_cover_image");
        Assert.NotNull(md.CoverImage);
        Assert.Equal(cover.GetProperty("URL").GetString(), md.CoverImage!.Url);
        Assert.Equal((ulong)cover.GetProperty("Hash").GetInt64(), md.CoverImage.Hash);
        Assert.Equal(cover.GetProperty("Kind").GetString(), md.CoverImage.Kind);
        Assert.Equal(e.GetProperty("_alternate_images").EnumerateArray().Select(x => x.GetProperty("URL").GetString()), md.AlternateImages.Select(a => a.Url));
        Assert.Equal(e.GetProperty("characters").EnumerateArray().Select(x => x.GetString()).Order(), md.Characters.Order());
        Assert.Equal(e.GetProperty("teams").EnumerateArray().Select(x => x.GetString()).Order(), md.Teams.Order());
        Assert.Equal(e.GetProperty("locations").EnumerateArray().Select(x => x.GetString()).Order(), md.Locations.Order());
        Assert.Equal(e.GetProperty("story_arcs").EnumerateArray().Select(x => x.GetString()), md.StoryArcs);
        var expectedCredits = e.GetProperty("credits").EnumerateArray().Select(c => (c.GetProperty("person").GetString(), c.GetProperty("role").GetString(), c.GetProperty("primary").GetBoolean(), c.GetProperty("language").GetString())).ToList();
        Assert.Equal(expectedCredits, md.Credits.Select(c => ((string?)c.Person, (string?)c.Role, c.Primary, (string?)c.Language)).ToList());
        Assert.Null(md.Notes);
    }

    [Fact]
    public async Task SearchForSeries_MatchesCache_OneRequest()
    {
        var env = NewEnv();
        var result = await env.Source.SearchSeriesAsync(new SeriesSearchRequest { SeriesName = "cory doctorows futuristic tales of the here and now" }, null, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(env.Requests);
        AssertSeries(Assert.Single(result), Expected("comic_series_result"));

        // The cache holds the raw record: re-reading it equals the direct result.
        var again = await env.Source.SearchSeriesAsync(new SeriesSearchRequest { SeriesName = "cory doctorows futuristic tales of the here and now" }, null, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(env.Requests);
        AssertSeries(Assert.Single(again), Expected("comic_series_result"));
    }

    [Fact]
    public async Task FetchSeries_MatchesCache_OneRequest()
    {
        var env = NewEnv();
        var series = await env.Source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(env.Requests);
        AssertSeries(series!, Expected("comic_series_result"));
        Assert.True(env.Cache.Series["comicvine|23437"].Complete);
        AssertSeries((await env.Source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken))!, Expected("comic_series_result"));
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task CacheOnly_MissReturnsNullWithoutARequest_HitIsServedFromTheCache()
    {
        var env = NewEnv();
        var cacheOnly = new MetadataRequestOptions { CacheOnly = true };

        Assert.Null(await env.Source.FetchSeriesAsync("23437", cacheOnly, TestContext.Current.CancellationToken));
        Assert.Null(await env.Source.FetchIssueAsync("111265", cacheOnly, TestContext.Current.CancellationToken));
        Assert.Empty(env.Requests);

        await env.Source.FetchSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Single(env.Requests);
        AssertSeries((await env.Source.FetchSeriesAsync("23437", cacheOnly, TestContext.Current.CancellationToken))!, Expected("comic_series_result"));
        Assert.Single(env.Requests);
    }

    [Fact]
    public async Task FetchIssuesInSeries_TwoRequests_NoCredits()
    {
        var env = NewEnv();
        var issues = await env.Source.FetchIssuesInSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count);
        var md = Assert.Single(issues);
        AssertMetadata(md, Expected("cv_md__fetch_comic_data_issue_id_140529"), withCredits: false);

        // Complete list now cached (count_of_issues == 1 == cached): no more requests.
        var second = await env.Source.FetchIssuesInSeriesAsync("23437", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count);
        Assert.Single(second);
    }

    private static void AssertMetadata(GenericMetadata md, JsonElement e, bool withCredits)
    {
        if (withCredits)
        {
            AssertMetadata(md, e);
            return;
        }

        // The list record carries credits in the fixture (it IS the detail record); compare everything but credits.
        var copy = md.Clone();
        var expectedCredits = e.GetProperty("credits").GetArrayLength();
        Assert.Equal(expectedCredits, copy.Credits.Count);
        copy.Credits.Clear();
        var node = JsonNode.Parse(e.GetRawText())!.AsObject();
        node["credits"] = new JsonArray();
        using var doc = JsonDocument.Parse(node.ToJsonString());
        AssertMetadata(copy, doc.RootElement);
    }

    [Fact]
    public async Task FetchComicData_ByIssueId_TwoRequests()
    {
        var env = NewEnv();
        var md = await env.Source.FetchIssueAsync("140529", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count);
        AssertMetadata(md!, Expected("cv_md__fetch_comic_data_issue_id_140529"));
        Assert.True(env.Cache.Issues["comicvine|140529"].Complete);

        // Second call: complete issue and series from the cache.
        var again = await env.Source.FetchIssueAsync("140529", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count);
        AssertMetadata(again!, Expected("cv_md__fetch_comic_data_issue_id_140529"));
    }

    [Fact]
    public async Task FetchIssuesBySeriesAndNumber_CachingSequence()
    {
        var env = NewEnv();
        var first = await env.Source.FetchIssuesBySeriesAndNumberAsync(["23437"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count); // issues list + series
        AssertMetadata(Assert.Single(first), Expected("cv_md__fetch_comic_data_issue_id_140529"), withCredits: false);

        var second = await env.Source.FetchIssuesBySeriesAndNumberAsync(["23437"], "1", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Requests.Count); // all from the cache
        Assert.Single(second);

        // Negative caching: the cached series says count_of_issues == 1 and exactly 1 issue is cached.
        var third = await env.Source.FetchIssuesBySeriesAndNumberAsync(["23437"], "2", null, 0, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Empty(third);
        Assert.Equal(2, env.Requests.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("001")]
    [InlineData("1.0")]
    public async Task FetchIssueBySeriesAndNumber_FindsNumberOne(string number)
    {
        var env = NewEnv();
        var md = await env.Source.FetchIssueBySeriesAndNumberAsync("23437", number, MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        AssertMetadata(md!, Expected("cv_md__fetch_comic_data_issue_id_140529"));
    }

    [Fact]
    public async Task FetchIssueBySeriesAndNumber_MissingNumber_Null()
    {
        var env = NewEnv();
        Assert.Null(await env.Source.FetchIssueBySeriesAndNumberAsync("23437", "0", MetadataRequestOptions.Default, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IssueCount_OffByDefault_SRC21()
    {
        var env = NewEnv(writeIssueCount: false);
        var md = await env.Source.FetchIssueAsync("140529", MetadataRequestOptions.Default, TestContext.Current.CancellationToken);
        Assert.Null(md!.IssueCount);
    }
}
