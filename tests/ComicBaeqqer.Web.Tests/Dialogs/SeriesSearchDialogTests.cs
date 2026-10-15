using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Web.Dialogs;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Series search dialog (spec 09 §1; GD-01, GD-05, GD-07, GD-08, GD-11, GD-12, GD-16, GD-17, KI-REQ-06, KI-REQ-09).</summary>
public sealed class SeriesSearchDialogTests : DialogTestBase
{
    private static OnlineSearchRequest Request(string name = "Batman", string issue = "1", bool seriesOnly = false, bool autoIdentify = false, string? archive = null) =>
        new(name, issue, 2020, null, false, autoIdentify, archive, null) { SeriesOnly = seriesOnly };

    private void Returns(params ComicSeries[] list) =>
        Source.SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ComicSeries>>(list));

    private Task<OnlineSearchResult?> Open(OnlineSearchRequest request)
    {
        var task = RealLauncher.ShowOnlineSearchAsync(request);
        if (!request.AutoIdentify)
        {
            WaitUntil(() => Assert.True(Has("search-input")));
        }

        return task;
    }

    [Fact]
    public async Task ShowsTheRankedSeriesAndSelectsTheFirstRow()
    {
        Settings.IssueIdentifier.SortSeriesByYear = true;
        Returns(Series("1", "Batman Adventures", 1992, 36), Series("2", "Batman", 1940, 713), Series("3", "Batman", 2016, 158, description: null));
        Source.FetchSeriesAsync("3", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Series("3", "Batman", 2016, 158, description: "<p>Voll <script>x()</script>geladen</p>"));
        var task = Open(Request());

        WaitFor("series-row");
        Assert.Equal("3,2,1", SeriesIds()); // exact matches first, then newest year
        WaitUntil(() => Assert.True(!El("btn-ok").HasAttribute("disabled")));
        WaitUntil(() => Assert.Contains("Voll", El("series-description").InnerHtml));
        Assert.DoesNotContain("script", El("series-description").InnerHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Daten von", Provider.Markup);

        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task NeverSearchesWithAnEmptyName_KIREQ09()
    {
        var task = Open(Request(name: "   "));

        WaitFor("empty-hint");
        Assert.True(El("search-button").HasAttribute("disabled"));
        await Source.DidNotReceiveWithAnyArgs().SearchSeriesAsync(default!, default, default!, default);

        El("search-input").Input("Batman");
        Assert.False(El("search-button").HasAttribute("disabled"));
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task EmptyResultShowsTheDialogWithAnEmptyState_GD08()
    {
        Returns();
        var task = Open(Request());

        WaitFor("empty-state");
        Assert.Contains("Keine Treffer gefunden!", El("empty-state").TextContent);
        Assert.True(El("btn-ok").HasAttribute("disabled"));
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task ErrorIsShownInsideTheDialogAndRetryWorks_GD08()
    {
        var calls = 0;
        Source.SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1
                ? Task.FromException<IReadOnlyList<ComicSeries>>(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "boom"))
                : Task.FromResult<IReadOnlyList<ComicSeries>>([Series("1", "Batman", 2016, 5)]));
        var task = Open(Request());

        WaitFor("search-error");
        Assert.Contains("boom", El("search-error").TextContent);
        El("search-retry").Click();

        WaitFor("series-row");
        Assert.False(Has("search-error"));
        await Source.Received(1).SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Is<MetadataRequestOptions>(o => o.RefreshCache), Arg.Any<CancellationToken>());
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task PublisherFilterReRanksWithoutANewQuery_GD16()
    {
        Settings.AutoTag.PublisherFilter = ["Panini Comics"];
        Returns(Series("1", "Batman", 2016, 5), Series("2", "Batman", 2004, 12, publisher: "Panini Comics"));
        var task = Open(Request());
        WaitFor("series-row");
        Assert.Equal("1,2", SeriesIds());

        El("publisher-filter").Change(true);

        WaitUntil(() => Assert.Equal("1", SeriesIds()));
        await Source.Received(1).SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task FilterBoxIsTrimmedAndColumnSortIsNumericWithNullsLast_GD17()
    {
        Returns(Series("1", "Batman", 2016, 5), Series("2", "Batman Beyond", null, null), Series("3", "Batman Inc", 2004, 12));
        var task = Open(Request());
        WaitFor("series-row");

        El("series-filter").Input("beyond ");
        WaitUntil(() => Assert.Equal("2", SeriesIds()));
        El("series-filter").Input("");
        WaitUntil(() => Assert.Equal(3, All("series-row").Count));

        El("series-sort-year").Click();
        Assert.Equal("3,1,2", SeriesIds()); // ascending, no year last
        El("series-sort-year").Click();
        Assert.Equal("1,3,2", SeriesIds()); // descending, no year still last
        El("series-sort-issues").Click();
        Assert.Equal("1,3,2", SeriesIds()); // 5 < 12 < null
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task OkActsAsShowIssuesAndTheResultAlwaysCarriesTheIssueId_GD05()
    {
        Returns(Series("7", "Batman", 2016, 5));
        Launcher.ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>()).Returns(Task.FromResult<IssueSelectionResult?>(new IssueSelectionResult("i1", "1")));
        var task = Open(Request(issue: "001"));
        WaitFor("series-row");
        WaitUntil(() => Assert.False(El("btn-ok").HasAttribute("disabled")));

        El("btn-ok").Click();

        var result = await task;
        Assert.Equal(new OnlineSearchResult("comicvine", "7", "i1", "1"), result);
        await Launcher.Received(1).ShowIssueSelectionAsync(Arg.Is<IssueSelectionRequest>(r => r.Series.Id == "7" && r.IssueNumber == "001" && r.SourceId == "comicvine"));
    }

    [Fact]
    public async Task CancellingTheIssueSelectionKeepsTheSeriesDialogOpen()
    {
        Returns(Series("7", "Batman", 2016, 5));
        Launcher.ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>()).Returns(Task.FromResult<IssueSelectionResult?>(null));
        var task = Open(Request());
        WaitFor("series-row");

        El("btn-issues").Click();
        await Launcher.Received(1).ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>());

        Assert.False(task.IsCompleted);
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task DoubleClickOnARowShowsItsIssues()
    {
        Returns(Series("7", "Batman", 2016, 5), Series("8", "Batman Beyond", 1999, 5));
        Launcher.ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>()).Returns(Task.FromResult<IssueSelectionResult?>(new IssueSelectionResult("i9", "9")));
        var task = Open(Request());
        WaitFor("series-row");

        All("series-row").Single(r => r.GetAttribute("data-series-id") == "8").DoubleClick();

        Assert.Equal(new OnlineSearchResult("comicvine", "8", "i9", "9"), await task);
    }

    [Fact]
    public async Task SeriesOnlyEndsAfterTheVolumeWithoutAnIssue()
    {
        Returns(Series("7", "X-Men", 1991, 280));
        var task = Open(Request(name: "X-Men", issue: "", seriesOnly: true));
        WaitFor("series-row");
        Assert.False(Has("btn-issues"));
        Assert.Contains("Volume übernehmen", El("btn-ok").TextContent);

        El("btn-ok").Click();

        Assert.Equal(new OnlineSearchResult("comicvine", "7", null, ""), await task);
        await Launcher.DidNotReceiveWithAnyArgs().ShowIssueSelectionAsync(default!);
    }

    [Fact]
    public async Task VolumeIdFieldSkipsTheSeriesListAndOpensTheIssueSelection()
    {
        Returns();
        Source.FetchSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Series("4605", "X-Men", 1991, 280));
        Launcher.ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>()).Returns(Task.FromResult<IssueSelectionResult?>(new IssueSelectionResult("i5", "5")));
        var task = Open(Request(name: "X-Men", issue: "5"));
        WaitFor("empty-state");

        El("volume-input").Input("https://comicvine.gamespot.com/x-men/4050-4605/");
        El("volume-apply").Click();

        Assert.Equal(new OnlineSearchResult("comicvine", "4605", "i5", "5"), await task);
        await Launcher.Received(1).ShowIssueSelectionAsync(Arg.Is<IssueSelectionRequest>(r => r.Series.Id == "4605" && r.IssueNumber == "5"));
    }

    [Fact]
    public async Task VolumeIdFieldWorksWithoutASeriesName()
    {
        Source.FetchSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Series("4605", "X-Men", 1991, 280));
        var task = Open(Request(name: "", issue: "", seriesOnly: true));
        WaitFor("empty-hint");

        El("volume-input").Input("4605");
        El("volume-apply").Click();

        Assert.Equal(new OnlineSearchResult("comicvine", "4605", null, ""), await task);
        await Source.DidNotReceiveWithAnyArgs().SearchSeriesAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task IssueIdLoadsExactlyThatIssueAndShowsACardToConfirm()
    {
        Returns();
        Source.FetchIssueAsync("1234", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Issue("1234", "7", seriesId: "99"));
        var task = Open(Request());
        WaitFor("empty-state");

        El("volume-input").Input("4000-1234");
        El("volume-apply").Click();

        WaitFor("issue-card");
        Assert.False(task.IsCompleted);
        El("issue-card-ok").Click();
        Assert.Equal(new OnlineSearchResult("comicvine", "99", "1234", "7"), await task);
    }

    [Theory]
    [InlineData("abc", "Ungültige Eingabe")]
    [InlineData("4050-999", "Volume 4050-999 nicht gefunden")]
    public async Task WrongVolumeInputIsReportedRed(string input, string message)
    {
        Returns();
        var task = Open(Request());
        WaitFor("empty-state");

        El("volume-input").Input(input);
        El("volume-apply").Click();

        WaitFor("volume-error");
        Assert.Contains(message, El("volume-error").TextContent);
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task NetworkErrorOnVolumeLoadIsNotReportedAsNotFound()
    {
        Returns();
        Source.FetchSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Throws(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "offline"));
        var task = Open(Request());
        WaitFor("empty-state");

        El("volume-input").Input("4605");
        El("volume-apply").Click();

        WaitFor("volume-error");
        Assert.DoesNotContain("nicht gefunden", El("volume-error").TextContent);
        Assert.Contains("offline", El("volume-error").TextContent);
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task LateResultOfASupersededSearchIsIgnored_GD11()
    {
        var first = new TaskCompletionSource<IReadOnlyList<ComicSeries>>();
        var second = new TaskCompletionSource<IReadOnlyList<ComicSeries>>();
        var calls = 0;
        Source.SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1 ? first.Task : second.Task);
        var task = Open(Request());
        WaitFor("search-progress");

        El("btn-requery").Click();
        second.SetResult([Series("2", "Batman", 2016, 5)]);
        WaitFor("series-row");
        first.SetResult([Series("1", "Old", 1990, 1)]);
        await Task.Delay(100, Ct);

        Assert.Equal("2", SeriesIds());
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task CancelDuringTheSearchCancelsTheTokenAndClosesTheDialog_GD07()
    {
        CancellationToken seen = default;
        Source.SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                seen = call.ArgAt<CancellationToken>(3);
                return Task.Delay(Timeout.Infinite, seen).ContinueWith<IReadOnlyList<ComicSeries>>(_ => [], TaskScheduler.Default);
            });
        var task = Open(Request());
        WaitFor("search-cancel");

        El("search-cancel").Click();

        Assert.Null(await task);
        Assert.True(seen.IsCancellationRequested);
    }

    [Fact]
    public async Task RateLimitWaitIsVisibleWithCancel_KIREQ06()
    {
        var release = new TaskCompletionSource<IReadOnlyList<ComicSeries>>();
        Source.SearchSeriesAsync(Arg.Any<SeriesSearchRequest>(), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.ArgAt<MetadataRequestOptions>(2).RateLimitProgress!.Report(new RateLimitWait(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), "comicvine"));
                return release.Task;
            });
        var task = Open(Request());

        WaitFor("rate-limit");
        Assert.Contains("30 s", El("rate-limit-text").TextContent);
        Ui.Received().Notify(Arg.Is<string>(m => m.Contains("30 s")), Arg.Any<ComicBaeqqer.Web.Services.NotificationLevel>());
        Assert.True(Has("rate-limit-cancel"));

        release.SetResult([Series("1", "Batman", 2016, 5)]);
        WaitUntil(() => Assert.False(Has("rate-limit")));
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task SeriesDetailsAreStoredByIdAndKeepTheRankingPosition_GD12()
    {
        Returns(Series("1", "Batman", 2016, 5, description: null), Series("2", "Batman", 1940, 9, description: null));
        Source.FetchSeriesAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Series("1", "Batman", 2016, 5, description: "<p>Erste</p>"));
        Source.FetchSeriesAsync("2", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Series("2", "Batman", 1940, 9, description: "<p>Zweite</p>"));
        var task = Open(Request());
        WaitFor("series-row");
        WaitUntil(() => Assert.Contains("Erste", El("series-description").InnerHtml));

        All("series-row").Single(r => r.GetAttribute("data-series-id") == "2").Click();

        WaitUntil(() => Assert.Contains("Zweite", El("series-description").InnerHtml));
        Assert.Equal("1,2", SeriesIds());
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    // ---- auto identify ----

    private void IdentifyReturns(IdentificationOutcome outcome, params IssueResult[] candidates) =>
        Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<IdentificationHints>(), Arg.Any<IdentifierOptions>(), Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new IdentificationResult { Outcome = outcome, Status = OperationStatus.Success, Candidates = candidates }));

    private static IssueResult Candidate(string seriesId, string issue) =>
        new(new Score(5, "u", 0, "ahash", 0), Series(seriesId, "Batman", 2016, 5), Issue("i" + issue, issue, seriesId: seriesId));

    [Fact]
    public async Task AutoIdentifyWithASingleGoodMatchOpensTheIssueSelectionForThatIssue()
    {
        Returns(Series("7", "Batman", 2016, 5));
        IdentifyReturns(IdentificationOutcome.SingleGoodMatch, Candidate("7", "12"));
        ArchiveFactory.Open("/x/a.cbz").Returns(Substitute.For<IComicArchive>());
        Launcher.ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>()).Returns(Task.FromResult<IssueSelectionResult?>(new IssueSelectionResult("i12", "12")));
        var task = Open(Request(issue: "12", autoIdentify: true, archive: "/x/a.cbz"));

        Assert.Equal(new OnlineSearchResult("comicvine", "7", "i12", "12"), await task);
        await Launcher.Received(1).ShowIssueSelectionAsync(Arg.Is<IssueSelectionRequest>(r => r.Series.Id == "7" && r.IssueNumber == "12"));
    }

    [Fact]
    public async Task AutoIdentifyUsesTheDialogsPublisherFilterState_GD16()
    {
        Settings.AutoTag.UsePublisherFilter = false;
        Returns(Series("7", "Batman", 2016, 5));
        IdentifierOptions? used = null;
        Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<IdentificationHints>(), Arg.Do<IdentifierOptions>(o => used = o), Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new IdentificationResult { Outcome = IdentificationOutcome.NoMatches, Status = OperationStatus.NoMatch }));
        ArchiveFactory.Open("/x/a.cbz").Returns(Substitute.For<IComicArchive>());
        var task = Open(Request(issue: "1", archive: "/x/a.cbz"));
        WaitFor("series-row");

        El("publisher-filter").Change(true);
        El("btn-identify").Click();

        WaitUntil(() => Assert.NotNull(used));
        Assert.True(used!.UsePublisherFilter);
        await Ui.Received().ShowMessageAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("Keine Treffer")), Arg.Any<MudBlazor.Severity>());
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task AutoIdentifyWithMultipleMatchesOpensTheMatchSelection()
    {
        Returns(Series("7", "Batman", 2016, 5));
        var candidates = new[] { Candidate("7", "1"), Candidate("7", "2") };
        IdentifyReturns(IdentificationOutcome.MultipleGoodMatches, candidates);
        ArchiveFactory.Open("/x/a.cbz").Returns(Substitute.For<IComicArchive>());
        Launcher.ShowMatchSelectionAsync(Arg.Any<MatchSelectionRequest>()).Returns(Task.FromResult<IssueResult?>(candidates[1]));
        Launcher.ShowIssueSelectionAsync(Arg.Any<IssueSelectionRequest>()).Returns(Task.FromResult<IssueSelectionResult?>(new IssueSelectionResult("i2", "2")));
        var task = Open(Request(issue: "1", archive: "/x/a.cbz", autoIdentify: true));

        Assert.Equal(new OnlineSearchResult("comicvine", "7", "i2", "2"), await task);
        await Launcher.Received(1).ShowMatchSelectionAsync(Arg.Is<MatchSelectionRequest>(r => r.Candidates.Count == 2 && r.ArchivePath == "/x/a.cbz"));
        await Launcher.Received(1).ShowIssueSelectionAsync(Arg.Is<IssueSelectionRequest>(r => r.IssueNumber == "2"));
    }

    [Fact]
    public async Task AutoIdentifyNeedsAnIssueNumberAndALoadedComic()
    {
        Returns(Series("7", "Batman", 2016, 5));
        var task = Open(Request(issue: "", archive: "/x/a.cbz"));
        WaitFor("series-row");

        El("btn-identify").Click();

        await Identifier.DidNotReceiveWithAnyArgs().IdentifyAsync(default!, default!, default!, default!, default, default, default);
        await Ui.Received().ShowMessageAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("Heftnummer")), Arg.Any<MudBlazor.Severity>());
        El("btn-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task CancellingTheIdentificationEndsCleanlyWithoutAnErrorBox_GD02()
    {
        Returns(Series("7", "Batman", 2016, 5));
        ArchiveFactory.Open("/x/a.cbz").Returns(Substitute.For<IComicArchive>());
        Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<IdentificationHints>(), Arg.Any<IdentifierOptions>(), Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.Delay(Timeout.Infinite, call.ArgAt<CancellationToken>(6)).ContinueWith<IdentificationResult>(t => throw new OperationCanceledException(), TaskScheduler.Default));
        var task = Open(Request(issue: "1", archive: "/x/a.cbz"));
        WaitFor("series-row");

        El("btn-identify").Click();
        WaitFor("identify-cancel");
        El("identify-cancel").Click();

        WaitUntil(() => Assert.False(Has("identify-cancel")));
        await Ui.DidNotReceiveWithAnyArgs().ShowErrorAsync(default!, default!, default);
        Assert.Contains("Abgebrochen", El("identify-log").TextContent);
        El("btn-cancel").Click();
        Assert.Null(await task);
    }
}
