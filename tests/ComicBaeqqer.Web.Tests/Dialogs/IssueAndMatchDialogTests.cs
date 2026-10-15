using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Web.Dialogs;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Issue selection dialog (spec 09 §2; GD-06, GD-07, GD-09, GD-10, GD-12, GD-17, GD-18).</summary>
public sealed class IssueSelectionDialogTests : DialogTestBase
{
    private void Returns(string seriesId, params GenericMetadata[] issues) =>
        Source.FetchIssuesInSeriesAsync(seriesId, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<GenericMetadata>>(issues));

    private Task<IssueSelectionResult?> Open(string seriesId = "s1", string? number = "1")
    {
        var task = RealLauncher.ShowIssueSelectionAsync(new IssueSelectionRequest("comicvine", Series(seriesId, "Batman", 2016, 5), number));
        WaitUntil(() => Assert.True(Has("issue-title")));
        return task;
    }

    private string Numbers() => string.Join(",", All("issue-row").Select(r => r.QuerySelectorAll("td")[0].TextContent));

    private string? SelectedId() => All("issue-row").FirstOrDefault(r => r.GetAttribute("style")?.Contains("background", StringComparison.Ordinal) == true)?.GetAttribute("data-issue-id");

    [Fact]
    public async Task IssuesAreSortedNumericallyAndTheRequestedNumberIsPreselected()
    {
        Returns("s1", Issue("a", "10"), Issue("b", "2"), Issue("c", "1"));
        var task = Open(number: "002");

        WaitFor("issue-row");
        Assert.Equal("1,2,10", Numbers());
        WaitUntil(() => Assert.Equal("b", SelectedId()));
        El("issue-ok").Click();

        Assert.Equal(new IssueSelectionResult("b", "2"), await task);
    }

    [Fact]
    public async Task EmptyWantedNumberMeansOneAndTheFirstDuplicateWins_GD10()
    {
        Returns("s1", Issue("x", "0"), Issue("first", "1"), Issue("second", "1"), Issue("y", "2"));
        var task = Open(number: "");

        WaitFor("issue-row");
        WaitUntil(() => Assert.Equal("first", SelectedId()));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task NoMatchSelectsNothingAndKeepsOkDisabled()
    {
        Returns("s1", Issue("a", "1"), Issue("b", "2"));
        var task = Open(number: "13");

        WaitFor("issue-row");
        Assert.Null(SelectedId());
        Assert.True(El("issue-ok").HasAttribute("disabled"));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task SecondDialogDoesNotInheritTheSelectionOfTheFirst_GD10()
    {
        Returns("s1", Issue("a", "5"), Issue("b", "6"));
        Returns("s2", Issue("c", "5"), Issue("d", "7"));
        var first = Open("s1", "5");
        WaitFor("issue-row");
        All("issue-row").Single(r => r.GetAttribute("data-issue-id") == "b").Click();
        El("issue-cancel").Click();
        Assert.Null(await first);

        var second = Open("s2", "7");
        WaitFor("issue-row");

        WaitUntil(() => Assert.Equal("d", SelectedId()));
        El("issue-cancel").Click();
        Assert.Null(await second);
    }

    [Fact]
    public async Task DoubleClickAcceptsTheRow()
    {
        Returns("s1", Issue("a", "1"), Issue("b", "2"));
        var task = Open(number: "1");
        WaitFor("issue-row");

        All("issue-row").Single(r => r.GetAttribute("data-issue-id") == "b").DoubleClick();

        Assert.Equal(new IssueSelectionResult("b", "2"), await task);
    }

    [Fact]
    public async Task DateColumnAndTooltipAreTheSameText_GD18()
    {
        Returns("s1", Issue("a", "1", year: 2019, month: 4), Issue("b", "2", year: null, month: 4), Issue("c", "3", year: null, month: null));
        var task = Open(number: "1");
        WaitFor("issue-row");

        var dates = All("issue-row").Select(r => r.QuerySelectorAll("td")[1]).ToList();
        Assert.Equal(["2019-04", "04", ""], dates.Select(d => d.TextContent));
        Assert.All(dates, d => Assert.Equal(d.TextContent, d.GetAttribute("title") ?? ""));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task FilterIsTrimmedAndHeadersSurviveAReload_GD09_GD17()
    {
        var calls = 0;
        Source.FetchIssuesInSeriesAsync("s1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1
                ? Task.FromException<IReadOnlyList<GenericMetadata>>(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "offline"))
                : Task.FromResult<IReadOnlyList<GenericMetadata>>([Issue("a", "1", title: "Pilot"), Issue("b", "2", title: "Finale")]));
        var task = Open(number: "9");

        WaitFor("issue-error"); // GD-06: shown with retry, the progress indicator is gone
        Assert.False(Has("issue-loading"));
        El("issue-retry").Click();
        WaitFor("issue-row");
        Assert.Contains("Ausgabe", Provider.Markup);
        Assert.Contains("Datum", Provider.Markup);
        Assert.Contains("Titel", Provider.Markup);

        El("issue-filter").Input("finale ");
        WaitUntil(() => Assert.Equal("2", Numbers()));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task CancellingTheLoadCancelsTheFetchAndClosesTheDialog_GD07()
    {
        CancellationToken seen = default;
        Source.FetchIssuesInSeriesAsync("s1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                seen = call.ArgAt<CancellationToken>(2);
                return Task.Delay(Timeout.Infinite, seen).ContinueWith<IReadOnlyList<GenericMetadata>>(_ => [], TaskScheduler.Default);
            });
        var task = Open();
        WaitFor("issue-cancel-load");

        El("issue-cancel-load").Click();

        Assert.Null(await task);
        Assert.True(seen.IsCancellationRequested);
    }

    [Fact]
    public async Task IssuesWithoutAnIdAreDroppedAndDetailsAreFetchedLazilyByIdAndStoredBack_GD12()
    {
        var thin = new GenericMetadata { IssueId = "a", Issue = "1" };
        Returns("s1", thin, new GenericMetadata { Issue = "2" });
        Source.FetchIssueAsync("a", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Issue("a", "1", title: "Voll geladen"));
        var task = Open(number: "1");

        WaitFor("issue-row");
        Assert.Single(All("issue-row"));
        WaitUntil(() => Assert.Contains("Heft", El("issue-description").InnerHtml));
        WaitUntil(() => Assert.Contains("Voll geladen", Provider.Markup));
        WaitUntil(() => Assert.NotNull(Provider.Find("[data-testid='cover-img']")));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task RateLimitWaitIsVisible_KIREQ06()
    {
        var release = new TaskCompletionSource<IReadOnlyList<GenericMetadata>>();
        Source.FetchIssuesInSeriesAsync("s1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.ArgAt<MetadataRequestOptions>(1).RateLimitProgress!.Report(new RateLimitWait(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(12), "comicvine"));
                return release.Task;
            });
        var task = Open();

        WaitFor("rate-limit");
        Assert.Contains("12 s", El("rate-limit-text").TextContent);
        release.SetResult([Issue("a", "1")]);
        WaitUntil(() => Assert.False(Has("rate-limit")));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }
}

/// <summary>Match selection dialog (spec 09 §3; GD-19).</summary>
public sealed class MatchSelectionDialogTests : DialogTestBase
{
    private static IssueResult Candidate(string seriesId, string name, string issue, int? year, int? month, string publisher = "DC Comics", bool cover = true)
    {
        var md = Issue("i" + seriesId + issue, issue, year, month, seriesId: seriesId);
        if (!cover)
        {
            md.CoverImage = null;
        }

        return new IssueResult(new Score(3, "u", 0, "ahash", 0), Series(seriesId, name, 2016, 5, publisher), md);
    }

    private Task<IssueResult?> Open(params IssueResult[] candidates)
    {
        var task = RealLauncher.ShowMatchSelectionAsync(new MatchSelectionRequest("/x/Batman 001.cbz", candidates));
        WaitUntil(() => Assert.True(Has("match-table")));
        return task;
    }

    private string Names() => string.Join(",", All("match-row").Select(r => r.QuerySelectorAll("td")[0].TextContent));

    [Fact]
    public async Task CandidatesAreSortedByTheDateTextAndTheFirstRowIsPreselected()
    {
        var unknown = Candidate("1", "Unknown", "1", null, null);
        var late = Candidate("2", "Late", "1", 2020, 5);
        var early = Candidate("3", "Early", "1", 1999, 12);
        var task = Open(unknown, late, early);

        Assert.Equal("Early,Late,Unknown", Names()); // "????" sorts after digits
        Assert.Equal("????", All("match-row")[2].QuerySelectorAll("td")[2].TextContent);
        Assert.Contains("Batman 001.cbz", El("match-title").TextContent);
        El("match-ok").Click();

        Assert.Same(early, await task);
    }

    [Fact]
    public async Task MissingPublisherReadsUnbekanntAndACandidateWithoutCoverShowsAPlaceholder_GD19()
    {
        var task = Open(Candidate("1", "NoCover", "1", 2020, 1, publisher: "", cover: false));

        Assert.Equal("Unbekannt", All("match-row")[0].QuerySelectorAll("td")[1].TextContent);
        WaitUntil(() => Assert.True(Has("cover-placeholder")));
        El("match-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task DoubleClickChoosesTheRowAndAlternateCoversCanBeBrowsed()
    {
        var a = Candidate("1", "A", "1", 2001, 1);
        a.Metadata.AlternateImages.Add(new ImageHash(1, "alt", "https://img.example/alt.jpg"));
        var b = Candidate("2", "B", "1", 2002, 1);
        var task = Open(a, b);

        WaitFor("cover-next");
        Assert.Equal("1 / 2", El("cover-index").TextContent);
        El("cover-next").Click();
        Assert.Equal("2 / 2", El("cover-index").TextContent);

        All("match-row")[1].DoubleClick();
        Assert.Same(b, await task);
    }
}
