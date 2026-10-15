using System.Text.Json;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Web.Components.Dialogs;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Vector tests of the dialog logic (gui-dialogs-*.json) and regression tests for GD-01/03/04/10/17/18.</summary>
public sealed class OnlineSearchLogicTests
{
    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static ComicSeries ToSeries(JsonElement e) => new()
    {
        Id = Str(e, "id") ?? "",
        Name = Str(e, "name") ?? "",
        StartYear = Int(e, "startYear"),
        CountOfIssues = Int(e, "countOfIssues"),
        Publisher = Str(e, "publisher") ?? "",
    };

    public static TheoryData<int> RankingCases()
    {
        using var doc = TestData.ReadJson("gui-dialogs-series-ranking.json");
        var data = new TheoryData<int>();
        for (var i = 0; i < doc.RootElement.GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RankingCases))]
    public void RankingMatchesTheVector(int index)
    {
        using var doc = TestData.ReadJson("gui-dialogs-series-ranking.json");
        var c = doc.RootElement[index];
        var series = c.GetProperty("results").EnumerateArray().Select(ToSeries).ToList();
        if (c.GetProperty("usePublisherFilter").GetBoolean())
        {
            series = [.. SeriesRanking.FilterPublishers(series, c.GetProperty("publisherFilter").EnumerateArray().Select(x => x.GetString()!))];
        }

        var exactFirst = c.GetProperty("exactSeriesMatchesFirst").GetBoolean();
        var ranked = SeriesRanking.Rank(c.GetProperty("search").GetString()!, series, c.GetProperty("sortSeriesByYear").GetBoolean(), exactFirst);

        Assert.Equal(c.GetProperty("expectedOrder").EnumerateArray().Select(x => x.GetString()), ranked.Select(r => r.Series.Id));
        foreach (var r in ranked)
        {
            var expected = c.GetProperty("expectedScores").GetProperty(r.Series.Id);
            Assert.Equal(expected.GetProperty("ratioFull").GetDouble(), Math.Round(r.RatioFull, 6), 6);
            Assert.Equal(expected.GetProperty("ratioBasic").GetDouble(), Math.Round(r.RatioBasic, 6), 6);
            if (exactFirst)
            {
                Assert.Equal(expected.GetProperty("category").GetInt32(), r.Category);
            }
        }
    }

    [Fact]
    public void ExactMatchesFirstWorksWithoutYearSort_GD01()
    {
        List<ComicSeries> series =
        [
            new() { Id = "a", Name = "Batman Adventures", StartYear = 2000 },
            new() { Id = "b", Name = "Batman", StartYear = 1940 },
        ];
        var ranked = SeriesRanking.Rank("Batman", series, sortByYear: false, exactMatchesFirst: true);
        Assert.Equal(["b", "a"], ranked.Select(r => r.Series.Id));
        Assert.Equal(["b", "a"], SeriesRanking.Rank("Batman", series, false, false).Select(r => r.Series.Id)); // ratio only
    }

    [Fact]
    public void SeriesWithoutYearSortLastInTheYearSort_GD04()
    {
        List<ComicSeries> series =
        [
            new() { Id = "none", Name = "Batman" },
            new() { Id = "old", Name = "Batman", StartYear = 1940, CountOfIssues = 5 },
            new() { Id = "new", Name = "Batman", StartYear = 2016, CountOfIssues = 5 },
        ];
        Assert.Equal(["new", "old", "none"], SeriesRanking.Rank("Batman", series, true, false).Select(r => r.Series.Id));
    }

    [Fact]
    public void FullAndBasicRatiosCompareLikeWithLike_GD03()
    {
        var ranked = SeriesRanking.Rank("The Joker", [new ComicSeries { Id = "1", Name = "The Joker" }], false, true);
        Assert.Equal(1.0, ranked[0].RatioFull);
        Assert.Equal(1.0, ranked[0].RatioBasic);
        Assert.Equal(0, ranked[0].Category);
    }

    [Fact]
    public void ListFilterVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-list-filter.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var rows = c.GetProperty("rows").EnumerateArray().Select(r => r.EnumerateArray().Select(x => x.GetString()).ToList()).ToList();
            var filter = c.GetProperty("filter").GetString();
            var visible = Enumerable.Range(0, rows.Count).Where(i => SeriesRanking.MatchesFilter(filter, rows[i])).ToList();
            Assert.Equal(c.GetProperty("expectedVisibleRows").EnumerateArray().Select(x => x.GetInt32()), visible);
        }
    }

    [Fact]
    public void TrailingSpaceInTheFilterIsTrimmed_GD17() =>
        Assert.True(SeriesRanking.MatchesFilter("batman ", ["Batman", "2016"]));

    [Fact]
    public void DateColumnVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-date-column.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var year = Int(c, "year");
            var month = Int(c, "month");
            Assert.Equal(c.GetProperty("issueWindowText").GetString(), OnlineDialogText.IssueDate(year, month));
            Assert.Equal(c.GetProperty("matchWindowText").GetString(), OnlineDialogText.MatchDate(year, month));
        }
    }

    [Fact]
    public void RateLimitMessageVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-ratelimit-message.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var full = c.GetProperty("fullTime").GetDouble();
            var sleep = c.GetProperty("sleepTime").GetDouble();
            Assert.Equal(c.GetProperty("expected").GetString(), OnlineDialogText.RateLimitMessage(full, sleep));
            Assert.Equal(c.GetProperty("toastDurationMs").GetInt32(), OnlineDialogText.RateLimitToastMs(sleep));
        }
    }

    [Fact]
    public void GermanRateLimitMessageNamesBothTimes()
    {
        var text = OnlineDialogText.RateLimitMessageGerman(new RateLimitWait(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3.5), "comicvine"));
        Assert.Contains("10 s", text);
        Assert.Contains("4 s", text);
    }

    [Fact]
    public void IssueSortVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-issue-sort.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var issues = c.GetProperty("issues").EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Null ? null : x.GetString()).ToList();
            var sorted = OnlineDialogText.SortIssues(issues, x => x);
            Assert.Equal(c.GetProperty("expectedAscending").EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Null ? null : x.GetString()), sorted);
        }
    }

    [Fact]
    public void IssuePreselectVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-issue-preselect.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var wanted = c.GetProperty("wantedIssue").GetString();
            Assert.Equal(c.GetProperty("effectiveWanted").GetString(), OnlineDialogText.EffectiveWanted(wanted));
            Assert.Equal(c.GetProperty("expectedMatch").GetBoolean(), OnlineDialogText.SameIssue(c.GetProperty("listIssue").GetString(), wanted));
        }
    }

    [Fact]
    public void PreselectTakesTheFirstMatchInSortedOrder_GD10()
    {
        string?[] issues = ["0", "1", "1", "2"];
        Assert.Equal(1, OnlineDialogText.PreselectIndex(issues, "001"));
        Assert.Equal(-1, OnlineDialogText.PreselectIndex(issues, "13"));
    }

    [Theory]
    [InlineData("4605", ComicVineIdKind.Volume, "4605")]
    [InlineData("4050-4605", ComicVineIdKind.Issue, "4605")]
    [InlineData(" 4000-12 ", ComicVineIdKind.Volume, "12")]
    [InlineData("https://comicvine.gamespot.com/x-men/4050-4605/", ComicVineIdKind.Issue, "4605")]
    [InlineData("https://comicvine.gamespot.com/x-men/4050-4605/?x=1#top", ComicVineIdKind.Issue, "4605")]
    [InlineData("http://comicvine.gamespot.com/x-men-1/4000-1234", ComicVineIdKind.Volume, "1234")]
    public void IdsAndUrlsParse(string text, ComicVineIdKind defaultKind, string id)
    {
        Assert.True(VolumeInput.TryParse(text, defaultKind, out var parsed));
        Assert.Equal(id, parsed!.Id);
        if (text.Contains("4050-", StringComparison.Ordinal))
        {
            Assert.Equal(ComicVineIdKind.Volume, parsed.Kind);
        }
        else if (text.Contains("4000-", StringComparison.Ordinal))
        {
            Assert.Equal(ComicVineIdKind.Issue, parsed.Kind);
        }
        else
        {
            Assert.Equal(defaultKind, parsed.Kind);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("4050-")]
    [InlineData("0")]
    [InlineData("https://example.com/x-men/")]
    [InlineData("ftp://comicvine.gamespot.com/x/4050-1/")]
    [InlineData("4060-12")]
    public void InvalidInputIsRejected(string text) => Assert.False(VolumeInput.TryParse(text, ComicVineIdKind.Volume, out _));

    [Fact]
    public void ListSplitsOnCommaAndLinesAndReportsInvalid()
    {
        var (ids, invalid) = VolumeInput.ParseList("4605, 4050-4606\nhttps://comicvine.gamespot.com/a/4050-4607/\nxyz 4605", ComicVineIdKind.Volume);
        Assert.Equal(["4605", "4606", "4607"], ids.Select(i => i.Id));
        Assert.Equal(["xyz"], invalid);
    }

    [Fact]
    public void DescriptionHtmlRemovesScriptsAndOpensLinksSafely()
    {
        var html = DescriptionHtml.Sanitize("<p onclick=\"x()\">Hi<script>alert(1)</script></p><figure><a href=\"https://a.example/\">l</a></figure><a href=\"javascript:alert(1)\">bad</a>");
        Assert.DoesNotContain("script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<figure", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("noopener noreferrer", html, StringComparison.Ordinal);
    }
}
