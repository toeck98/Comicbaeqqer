using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using Bunit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Web.Components.ImageReview;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.ImageReview;

// Plan 07 7.10: image review UI (German texts, keyboard, lists, cleanup start, dry run).
public sealed class ImageReviewLogicTests
{
    [Theory]
    [InlineData("x", ReviewDecision.NotPartOfComic)]
    [InlineData("X", ReviewDecision.NotPartOfComic)]
    [InlineData("j", ReviewDecision.PartOfComic)]
    [InlineData("J", ReviewDecision.PartOfComic)]
    [InlineData(" ", ReviewDecision.Later)]
    public void KeysMapToDecisions(string key, ReviewDecision expected) => Assert.Equal(expected, ImageReviewLogic.DecisionForKey(key));

    [Theory]
    [InlineData("a")]
    [InlineData("Enter")]
    [InlineData(null)]
    public void OtherKeysMapToNothing(string? key) => Assert.Null(ImageReviewLogic.DecisionForKey(key));

    [Theory]
    [InlineData(0, "0 offene Bildprüfungen")]
    [InlineData(1, "1 offene Bildprüfung")]
    [InlineData(12, "12 offene Bildprüfungen")]
    public void CounterText(int n, string expected) => Assert.Equal(expected, ImageReviewLogic.CounterText(n));

    [Fact]
    public void ThumbnailUriIsNullWithoutBytes()
    {
        Assert.Null(ImageReviewLogic.ThumbnailUri(null));
        Assert.Null(ImageReviewLogic.ThumbnailUri([]));
        Assert.StartsWith("data:image/png;base64,", ImageReviewLogic.ThumbnailUri([1, 2, 3]));
    }

    [Fact]
    public void ReasonsAndPositionsAreGerman()
    {
        Assert.Equal("häufig in vielen Dateien, sehr kleine Datei", ImageReviewLogic.ReasonText(CandidateReason.Frequency | CandidateReason.TinyFile));
        Assert.Equal("letzte Seite (4×), erste Seite (1×)", ImageReviewLogic.PositionsText([new ImagePosition("letzte Seite", 4), new ImagePosition("erste Seite", 1)]));
        Assert.Equal("in 1 Datei", ImageReviewLogic.FilesText(1));
        Assert.Equal("in 5 Dateien", ImageReviewLogic.FilesText(5));
    }

    [Theory]
    [InlineData(0, 1, 3, 1)]
    [InlineData(2, 1, 3, 2)]
    [InlineData(0, -1, 3, 0)]
    [InlineData(0, 1, 0, -1)]
    public void CursorIsClamped(int cur, int delta, int count, int expected) => Assert.Equal(expected, ImageReviewLogic.MoveCursor(cur, delta, count));

    [Fact]
    public void CursorStaysOnTheNextRemainingEntryAfterRemoval()
    {
        long[] ids = [1, 2, 3, 4];
        Assert.Equal(1, ImageReviewLogic.CursorAfterRemoval(ids, new HashSet<long> { 2 }, 1)); // 3 moved up
        Assert.Equal(2, ImageReviewLogic.CursorAfterRemoval(ids, new HashSet<long> { 4 }, 3)); // last removed -> new last
        Assert.Equal(-1, ImageReviewLogic.CursorAfterRemoval(ids, new HashSet<long> { 1, 2, 3, 4 }, 0));
    }

    [Theory]
    [InlineData("4", 4)]
    [InlineData("0", 0)]
    [InlineData("64", 64)]
    [InlineData("65", null)]
    [InlineData("-1", null)]
    [InlineData("x", null)]
    [InlineData(null, null)]
    public void ThresholdParsing(string? text, int? expected) => Assert.Equal(expected, ImageReviewLogic.ParseThreshold(text));

    [Fact]
    public void SummaryAndOutcomeTexts()
    {
        var result = new CleanupResult(Guid.NewGuid(),
        [
            new CleanupFileResult("/a.cbz", CleanupOutcome.WouldRemove, [new CleanupMatch(5, "z.jpg", 1), new CleanupMatch(6, "zz.jpg", 1)], ""),
            new CleanupFileResult("/b.cbz", CleanupOutcome.CoverProtected, [], ""),
            new CleanupFileResult("/c.cbz", CleanupOutcome.NoMatch, [], ""),
        ], false);
        Assert.Equal("2 Seiten in 1 Dateien würden entfernt; 1 Dateien zur Prüfung; 3 Dateien untersucht.", ImageReviewLogic.SummaryText(result, dryRun: true));
        Assert.Contains("entfernt;", ImageReviewLogic.SummaryText(result, dryRun: false));
        foreach (var outcome in Enum.GetValues<CleanupOutcome>())
        {
            Assert.False(string.IsNullOrWhiteSpace(ImageReviewLogic.OutcomeText(outcome)));
        }
    }
}

public abstract class ImageReviewTestBase : ProjectComponentTestBase
{
    protected IImageListStore Lists { get; } = Substitute.For<IImageListStore>();

    protected IImageCleanupService Cleanup { get; } = Substitute.For<IImageCleanupService>();

    protected IRenderedComponent<MudBlazor.MudDialogProvider> DialogProvider { get; }

    protected ImageReviewTestBase()
    {
        UseRealJobService();
        Services.AddSingleton(Lists);
        Services.AddSingleton(Cleanup);
        Services.AddSingleton<IImageUrlBuilder>(new ImageUrlBuilder());
        Lists.ListQueueAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<ReviewCandidate>());
        Lists.ListAsync(Arg.Any<ImageListKind>(), Arg.Any<CancellationToken>()).Returns(new List<ImageListEntry>());
        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(0);
        DialogProvider = Render<MudBlazor.MudDialogProvider>();
        Render<MudBlazor.MudPopoverProvider>();
    }

    protected static ImageHashSet Hash(string b) => new(b, 1, 2, 3);

    protected static ReviewCandidate Candidate(long id, int archives = 5, string path = "", ReviewState state = ReviewState.Open) => new(
        id, Hash("h" + id), [1, 2, 3], archives, [new ImagePosition("letzte Seite", archives)], string.IsNullOrEmpty(path) ? [] : [path], string.IsNullOrEmpty(path) ? [] : [7],
        CandidateReason.Frequency, state, DateTime.UtcNow);

    protected static ImageListEntry Entry(long id, ImageListKind kind, int threshold = 4, string note = "") =>
        new(id, kind, Hash("e" + id), threshold, [1], "review", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), note);
}

public sealed class ImageReviewPageTests : ImageReviewTestBase
{
    private IRenderedComponent<ImageReviewPage> Open(params ReviewCandidate[] candidates)
    {
        Lists.ListQueueAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(candidates.ToList());
        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(candidates.Length);
        return Track(Render<ImageReviewPage>());
    }

    [Fact]
    public async Task ShowsCandidatesWithThumbnailCountPositionsAndExamples()
    {
        var path = Env.FullPath(Env.Touch("Comics", "A/b.cbz"));
        var page = Open(Candidate(1, 5, path));

        await Eventually(() => Assert.Single(page.FindAll("[data-testid='review-card']")));
        Assert.Contains("in 5 Dateien", page.Find("[data-testid='review-files']").TextContent);
        Assert.Contains("letzte Seite (5×)", page.Find("[data-testid='review-positions']").TextContent);
        Assert.StartsWith("data:image/png", page.Find("[data-testid='review-thumb']").GetAttribute("src"));
        Assert.Contains("(Seite 8)", page.Find("[data-testid='review-example']").TextContent);
        Assert.Contains("1 offene Bildprüfung", page.Find("[data-testid='review-counter']").TextContent);
    }

    [Fact]
    public async Task EmptyQueueShowsMessage()
    {
        var page = Open();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='review-empty']")));
    }

    [Fact]
    public async Task ButtonDecidesTheCandidateUnderTheCursor()
    {
        var page = Open(Candidate(1), Candidate(2));
        await Eventually(() => Assert.Equal(2, page.FindAll("[data-testid='review-card']").Count));

        page.Find("[data-testid='review-notpart']").Click();

        await Eventually(() => Lists.Received(1).DecideAsync(1, ReviewDecision.NotPartOfComic, ImageMatcher.DefaultThreshold, "", Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task KeyboardXJAndSpaceDecide()
    {
        var page = Open(Candidate(1), Candidate(2), Candidate(3));
        await Eventually(() => Assert.Equal(3, page.FindAll("[data-testid='review-card']").Count));

        await page.Find("[data-testid='review-list']").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "x" });
        await Eventually(() => Lists.Received(1).DecideAsync(1, ReviewDecision.NotPartOfComic, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>()));

        await page.Find("[data-testid='review-list']").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "j" });
        await Eventually(() => Lists.Received(1).DecideAsync(Arg.Any<long>(), ReviewDecision.PartOfComic, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>()));

        await page.Find("[data-testid='review-list']").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = " " });
        await Eventually(() => Lists.Received(1).DecideAsync(Arg.Any<long>(), ReviewDecision.Later, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task MultiSelectDecidesAllTickedCandidates()
    {
        var page = Open(Candidate(1), Candidate(2), Candidate(3));
        await Eventually(() => Assert.Equal(3, page.FindAll("[data-testid='review-card']").Count));

        page.FindAll("[data-testid='review-check']")[0].Change(true);
        page.FindAll("[data-testid='review-check']")[2].Change(true);
        page.Find("[data-testid='review-part']").Click();

        await Eventually(() =>
        {
            Lists.Received(1).DecideAsync(1, ReviewDecision.PartOfComic, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
            Lists.Received(1).DecideAsync(3, ReviewDecision.PartOfComic, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        });
        _ = Lists.DidNotReceive().DecideAsync(2, Arg.Any<ReviewDecision>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SelectAllTicksEveryCandidate()
    {
        var page = Open(Candidate(1), Candidate(2));
        await Eventually(() => Assert.Equal(2, page.FindAll("[data-testid='review-card']").Count));
        page.Find("[data-testid='review-select-all']").Click();
        page.Find("[data-testid='review-later']").Click();

        await Eventually(() => Lists.Received(2).DecideAsync(Arg.Any<long>(), ReviewDecision.Later, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task ThresholdFromTheInputIsPassedToTheDecision()
    {
        var page = Open(Candidate(1));
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='review-card']")));
        page.Find("[data-testid='review-threshold']").Change("2");
        page.Find("[data-testid='review-notpart']").Click();

        await Eventually(() => Lists.Received(1).DecideAsync(1, ReviewDecision.NotPartOfComic, 2, Arg.Any<string>(), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task ShowLaterReloadsWithPostponedCandidates()
    {
        var page = Open(Candidate(1));
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='review-card']")));
        page.Find("[data-testid='review-show-later']").Change(true);

        await Eventually(() => Lists.Received().ListQueueAsync(true, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task StoreFailureIsShownAndOtherCandidatesAreStillDecided()
    {
        var page = Open(Candidate(1), Candidate(2));
        await Eventually(() => Assert.Equal(2, page.FindAll("[data-testid='review-card']").Count));
        Lists.DecideAsync(1, Arg.Any<ReviewDecision>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<Task<ImageListEntry?>>(_ => throw new IOException("disk"));
        page.Find("[data-testid='review-select-all']").Click();
        page.Find("[data-testid='review-notpart']").Click();

        await Eventually(() =>
        {
            Assert.Contains("disk", page.Find("[data-testid='review-error']").TextContent);
            Lists.Received(1).DecideAsync(2, ReviewDecision.NotPartOfComic, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task ClickingAnExampleOpensThePageDialog()
    {
        var path = Env.FullPath(Env.Touch("Comics", "A/b.cbz"));
        var page = Open(Candidate(1, 3, path));
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='review-example']")));

        page.Find("[data-testid='review-example']").Click();

        var provider = DialogProvider;
        await Eventually(() =>
        {
            provider.Render();
            Assert.Contains("/api/page?", provider.Find("[data-testid='example-image']").GetAttribute("src"));
            Assert.Contains("Seite 8", provider.Find("[data-testid='example-title']").TextContent);
        });
    }
}

public sealed class ImageReviewNavButtonTests : ImageReviewTestBase
{
    [Fact]
    public async Task ShowsTheOpenCounterAsBadgeAndTitle()
    {
        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(3);
        var cut = Render<ImageReviewNavButton>();

        await Eventually(() =>
        {
            cut.Render();
            Assert.Contains("3", cut.Find("[data-testid='review-badge']").TextContent);
            Assert.Equal("3 offene Bildprüfungen", cut.Find("[data-testid='nav-review']").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task RefreshesTheCounterWhenTheReviewQueueChanges()
    {
        // Regression R6: the menu badge stayed on the old number after a decision on the review page.
        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(2);
        var cut = Render<ImageReviewNavButton>();
        await Eventually(() => Assert.Equal("2 offene Bildprüfungen", cut.Find("[data-testid='nav-review']").GetAttribute("title")));

        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(1);
        ImageReviewCounter.Notify();

        await Eventually(() =>
        {
            cut.Render();
            Assert.Equal("1 offene Bildprüfung", cut.Find("[data-testid='nav-review']").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task NoBadgeWhenNothingIsOpenAndFailuresAreSwallowed()
    {
        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns<Task<int>>(_ => throw new IOException("db"));
        var cut = Render<ImageReviewNavButton>();

        await Eventually(() => Assert.Equal("Bildprüfung", cut.Find("[data-testid='nav-review']").GetAttribute("title")));
    }

    [Fact]
    public async Task RefreshesTheCounterAfterNavigation()
    {
        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(1);
        var cut = Render<ImageReviewNavButton>();
        await Eventually(() => Assert.Equal("1 offene Bildprüfung", cut.Find("[data-testid='nav-review']").GetAttribute("title")));

        Lists.CountOpenAsync(Arg.Any<CancellationToken>()).Returns(4);
        Services.GetRequiredService<NavigationManager>().NavigateTo("/bildpruefung");

        await Eventually(() =>
        {
            cut.Render();
            Assert.Equal("4 offene Bildprüfungen", cut.Find("[data-testid='nav-review']").GetAttribute("title"));
        });
    }
}

public sealed class ImageListsPageTests : ImageReviewTestBase
{
    private IRenderedComponent<ImageListsPage> Open(IReadOnlyList<ImageListEntry>? black = null, IReadOnlyList<ImageListEntry>? white = null)
    {
        Lists.ListAsync(ImageListKind.Blacklist, Arg.Any<CancellationToken>()).Returns(black ?? []);
        Lists.ListAsync(ImageListKind.Whitelist, Arg.Any<CancellationToken>()).Returns(white ?? []);
        return Track(Render<ImageListsPage>());
    }

    [Fact]
    public async Task ShowsBothListsWithCounts()
    {
        var page = Open([Entry(1, ImageListKind.Blacklist), Entry(2, ImageListKind.Blacklist)], [Entry(3, ImageListKind.Whitelist, note: "Autor-Seite")]);

        await Eventually(() =>
        {
            Assert.Equal("2", page.Find("[data-testid='count-black']").TextContent);
            Assert.Equal("1", page.Find("[data-testid='count-white']").TextContent);
            Assert.Equal("Autor-Seite", page.Find("[data-testid='list-white'] [data-testid='entry-note']").GetAttribute("value"));
        });
    }

    [Fact]
    public async Task EmptyListsShowHint()
    {
        var page = Open();
        await Eventually(() =>
        {
            Assert.NotEmpty(page.FindAll("[data-testid='empty-black']"));
            Assert.NotEmpty(page.FindAll("[data-testid='empty-white']"));
        });
    }

    [Fact]
    public async Task ChangingTheThresholdUpdatesTheEntry()
    {
        var page = Open([Entry(1, ImageListKind.Blacklist)]);
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='entry-threshold']")));

        page.Find("[data-testid='entry-threshold']").Change("2");

        await Eventually(() => Lists.Received(1).UpdateAsync(ImageListKind.Blacklist, 1, 2, null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task InvalidThresholdIsRejectedWithoutCallingTheStore()
    {
        var page = Open([Entry(1, ImageListKind.Blacklist)]);
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='entry-threshold']")));

        page.Find("[data-testid='entry-threshold']").Change("999");

        await Eventually(() => Assert.Contains("0 bis 64", page.Find("[data-testid='lists-error']").TextContent));
        _ = Lists.DidNotReceive().UpdateAsync(Arg.Any<ImageListKind>(), Arg.Any<long>(), Arg.Any<int?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChangingTheNoteUpdatesTheEntry()
    {
        var page = Open(white: [Entry(7, ImageListKind.Whitelist)]);
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='entry-note']")));

        page.Find("[data-testid='entry-note']").Change("Kommentar");

        await Eventually(() => Lists.Received(1).UpdateAsync(ImageListKind.Whitelist, 7, null, "Kommentar", Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task MovingSwitchesTheList()
    {
        var page = Open([Entry(1, ImageListKind.Blacklist)]);
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='entry-move']")));
        Assert.Equal("Auf Whitelist", page.Find("[data-testid='entry-move']").TextContent.Trim());

        page.Find("[data-testid='entry-move']").Click();

        await Eventually(() => Lists.Received(1).MoveAsync(ImageListKind.Blacklist, 1, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task DeleteAsksFirstAndOnlyDeletesAfterYes()
    {
        var page = Open([Entry(1, ImageListKind.Blacklist)]);
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='entry-delete']")));

        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(false);
        page.Find("[data-testid='entry-delete']").Click();
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        _ = Lists.DidNotReceive().DeleteAsync(Arg.Any<ImageListKind>(), Arg.Any<long>(), Arg.Any<CancellationToken>());

        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        page.Find("[data-testid='entry-delete']").Click();
        await Eventually(() => Lists.Received(1).DeleteAsync(ImageListKind.Blacklist, 1, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task ImportReportsAddedAndSkippedEntries()
    {
        Lists.ImportAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns(new ImageListImportResult(3, 1));
        var page = Open();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='lists-import']")));

        var input = page.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>();
        input.UploadFiles(InputFileContent.CreateFromText("{}", "lists.json"));

        await Eventually(() => Assert.Contains("3 Einträge hinzugefügt, 1 übersprungen", page.Find("[data-testid='lists-message']").TextContent));
    }

    [Fact]
    public async Task ImportOfAnInvalidFileShowsAnError()
    {
        Lists.ImportAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns<Task<ImageListImportResult>>(_ => throw new InvalidDataException("x"));
        var page = Open();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='lists-import']")));

        page.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>()
            .UploadFiles(InputFileContent.CreateFromText("nope", "bad.json"));

        await Eventually(() => Assert.Contains("kein gültiges Listenformat", page.Find("[data-testid='lists-error']").TextContent));
    }

    [Fact]
    public async Task ExportWritesTheListsThroughTheStoreAndDownload()
    {
        Lists.ExportAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var page = Open();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='lists-export']")));

        page.Find("[data-testid='lists-export']").Click();

        await Eventually(() => Lists.Received(1).ExportAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>()));
    }
}

public sealed class ImageCleanupPageTests : ImageReviewTestBase
{
    private IRenderedComponent<ImageCleanupPage> Open()
    {
        Cleanup.EnumerateArchives(Arg.Any<string>(), Arg.Any<bool>()).Returns(ci => new[] { Path.Combine(ci.Arg<string>(), "a.cbz"), Path.Combine(ci.Arg<string>(), "b.cbz") });
        var page = Track(Render<ImageCleanupPage>());
        page.Find("[data-testid='scope-folder']").Change(true);
        return page;
    }

    private static CleanupResult Result(params CleanupFileResult[] files) => new(Guid.NewGuid(), files, false);

    [Fact]
    public async Task ChangedValuesAreStoredAndLoadedAgain()
    {
        var store = Services.GetRequiredService<ComicBaeqqer.Tagging.Settings.ISettingsStore>();
        ComicBaeqqer.Tagging.Settings.AppSettings? saved = null;
        store.SaveAsync(Arg.Do<ComicBaeqqer.Tagging.Settings.AppSettings>(s => saved = s), Arg.Any<CancellationToken>())
            .Returns(new ComicBaeqqer.Tagging.Settings.SettingsValidationResult(new Dictionary<string, string>()));
        var page = Open();

        page.Find("[data-testid='auto-remove']").Change(false);
        page.Find("[data-testid='min-pages']").Change("6");
        page.Find("[data-testid='min-archives']").Change("4");

        await Eventually(() =>
        {
            Assert.NotNull(saved);
            Assert.False(saved.ImageCleanup.AutoRemove);
            Assert.Equal(6, saved.ImageCleanup.MinimumPages);
            Assert.Equal(4, saved.ImageCleanup.MinArchives);
        });

        // a fresh page starts with the stored values
        var settings = new ComicBaeqqer.Tagging.Settings.AppSettings();
        settings.ImageCleanup.AutoRemove = false;
        settings.ImageCleanup.MinimumPages = 8;
        settings.ImageCleanup.MinArchives = 6;
        store.Current.Returns(settings);
        var again = Track(Render<ImageCleanupPage>());
        Assert.False(again.Find("[data-testid='auto-remove']").HasAttribute("checked"));
        Assert.Equal("8", again.Find("[data-testid='min-pages']").GetAttribute("value"));
        Assert.Equal("6", again.Find("[data-testid='min-archives']").GetAttribute("value"));
    }

    [Fact]
    public void AutomaticRemovalIsOnByDefaultAndOffShowsAHint()
    {
        var page = Open();
        Assert.Empty(page.FindAll("[data-testid='auto-off-hint']"));
        page.Find("[data-testid='auto-remove']").Change(false);
        Assert.NotEmpty(page.FindAll("[data-testid='auto-off-hint']"));
    }

    [Fact]
    public async Task StartingAFolderCleanupConfirmsAndRunsWithTheOptions()
    {
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CleanupOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(new CleanupFileResult("/x/a.cbz", CleanupOutcome.Removed, [new CleanupMatch(9, "z", 1)], "")));
        var page = Open();
        page.Find("[data-testid='min-pages']").Change("5");

        page.Find("[data-testid='start-cleanup']").Click();

        await Eventually(() =>
        {
            Cleanup.Received(1).CleanupAsync(Arg.Is<IReadOnlyList<string>>(p => p.Count == 2), Arg.Is<CleanupOptions>(o => o.AutoRemove && !o.DryRun && o.MinimumPages == 5), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>());
            Assert.Contains("1 Seiten in 1 Dateien entfernt", page.Find("[data-testid='cleanup-message']").TextContent);
        });
    }

    [Fact]
    public async Task DecliningTheConfirmationStartsNothing()
    {
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(false);
        var page = Open();

        page.Find("[data-testid='start-cleanup']").Click();
        await Task.Delay(150, Xunit.TestContext.Current.CancellationToken);

        _ = Cleanup.DidNotReceive().CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CleanupOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EmptyScopeShowsAnErrorInsteadOfRunning()
    {
        Cleanup.EnumerateArchives(Arg.Any<string>(), Arg.Any<bool>()).Returns(Array.Empty<string>());
        var page = Track(Render<ImageCleanupPage>());
        page.Find("[data-testid='scope-folder']").Change(true);

        page.Find("[data-testid='start-dryrun']").Click();

        await Eventually(() => Assert.Contains("keine Archive", page.Find("[data-testid='cleanup-error']").TextContent));
    }

    [Fact]
    public async Task DryRunShowsThePreviewAndApplyingRunsOnlyTheAffectedFiles()
    {
        var removable = new CleanupFileResult("/x/a.cbz", CleanupOutcome.WouldRemove, [new CleanupMatch(9, "z.jpg", 1)], "");
        var cover = new CleanupFileResult("/x/b.cbz", CleanupOutcome.CoverProtected, [], "");
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<CleanupOptions>(o => o.DryRun), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(removable, cover));
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<CleanupOptions>(o => !o.DryRun), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(removable with { Outcome = CleanupOutcome.Removed }));
        var page = Open();

        page.Find("[data-testid='start-dryrun']").Click();

        var provider = DialogProvider;
        await Eventually(() =>
        {
            provider.Render();
            Assert.Contains("1 Seiten in 1 Dateien würden entfernt", provider.Find("[data-testid='preview-summary']").TextContent);
            Assert.Equal(2, provider.FindAll("[data-testid='preview-row']").Count);
            Assert.Contains("10", provider.Find("[data-outcome='WouldRemove'] [data-testid='preview-pages']").TextContent);
        });

        provider.Find("[data-testid='preview-apply']").Click();

        await Eventually(() => Cleanup.Received(1).CleanupAsync(
            Arg.Is<IReadOnlyList<string>>(p => p.Count == 1 && p[0] == "/x/a.cbz"),
            Arg.Is<CleanupOptions>(o => !o.DryRun),
            Arg.Any<IProgress<CleanupProgress>?>(),
            Arg.Any<CancellationToken>()));
        await Eventually(() => Assert.Contains("1 Seiten in 1 Dateien entfernt", page.Find("[data-testid='cleanup-message']").TextContent));
    }

    [Fact]
    public async Task DryRunWithoutHitsOnlyShowsTheSummary()
    {
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CleanupOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(new CleanupFileResult("/x/a.cbz", CleanupOutcome.NoMatch, [], "")));
        var page = Open();

        page.Find("[data-testid='start-dryrun']").Click();

        await Eventually(() => Assert.Contains("0 Seiten in 0 Dateien", page.Find("[data-testid='cleanup-message']").TextContent));
    }

    [Fact]
    public async Task MarkedFilesAreOfferedForReleaseAndReleasedWithAutoRemove()
    {
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        var marked = new CleanupFileResult("/x/a.cbz", CleanupOutcome.Marked, [new CleanupMatch(4, "z", 1)], "");
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<CleanupOptions>(o => !o.AutoRemove), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(marked, new CleanupFileResult("/x/b.cbz", CleanupOutcome.TooFewPages, [], "")));
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<CleanupOptions>(o => o.AutoRemove), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(marked with { Outcome = CleanupOutcome.Removed }));
        var page = Open();
        page.Find("[data-testid='auto-remove']").Change(false);

        page.Find("[data-testid='start-cleanup']").Click();

        await Eventually(() =>
        {
            Assert.Single(page.FindAll("[data-testid='marked-file']"));
            Assert.Single(page.FindAll("[data-testid='blocked-file']"));
        });

        page.Find("[data-testid='release-marked']").Click();

        await Eventually(() => Cleanup.Received(1).CleanupAsync(
            Arg.Is<IReadOnlyList<string>>(p => p.Count == 1 && p[0] == "/x/a.cbz"),
            Arg.Is<CleanupOptions>(o => o.AutoRemove && !o.DryRun),
            Arg.Any<IProgress<CleanupProgress>?>(),
            Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task DetectionPassesTheMinimumArchivesAndReportsTheResult()
    {
        Cleanup.DetectCandidatesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<DetectionOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new DetectionResult(2, [], 4, 1, false));
        var page = Open();
        page.Find("[data-testid='min-archives']").Change("6");

        page.Find("[data-testid='start-detect']").Click();

        await Eventually(() =>
        {
            Cleanup.Received(1).DetectCandidatesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<DetectionOptions>(o => o.MinArchives == 6), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>());
            Assert.Contains("4 neue Kandidaten", page.Find("[data-testid='cleanup-message']").TextContent);
        });
    }

    [Fact]
    public async Task ServiceFailureIsShown()
    {
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CleanupOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns<Task<CleanupResult>>(_ => throw new IOException("boom"));
        var page = Open();

        page.Find("[data-testid='start-cleanup']").Click();

        await Eventually(() => Assert.Contains("boom", page.Find("[data-testid='cleanup-error']").TextContent));
    }

    [Fact]
    public async Task ProjectScopeUsesTheExistingFilesOfTheProject()
    {
        Env.Touch("Comics", "p/one.cbz");
        var project = Proj("Mein Projekt", 2);
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([project]);
        Env.Store.GetItemsAsync(project.Id, Arg.Any<CancellationToken>()).Returns(
        [
            new ComicBaeqqer.Tagging.Projects.ProjectItem { ItemId = Guid.NewGuid(), ProjectId = project.Id, Location = new FileLocation("Comics", "p/one.cbz"), SortOrder = 0 },
            new ComicBaeqqer.Tagging.Projects.ProjectItem { ItemId = Guid.NewGuid(), ProjectId = project.Id, Location = null, SortOrder = 1 },
        ]);
        Cleanup.DetectCandidatesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<DetectionOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new DetectionResult(1, [], 0, 0, false));
        var page = Track(Render<ImageCleanupPage>());
        page.Find("[data-testid='scope-project']").Change(true);
        await Eventually(() => Assert.Single(page.FindAll("[data-testid='project-select'] option")));

        page.Find("[data-testid='start-detect']").Click();

        await Eventually(() => Cleanup.Received(1).DetectCandidatesAsync(
            Arg.Is<IReadOnlyList<string>>(p => p.Count == 1 && p[0].EndsWith("one.cbz", StringComparison.Ordinal)),
            Arg.Any<DetectionOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task TheCleanupRunsAsAJobOfTheGeneralJobList()
    {
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CleanupOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(
                new CleanupFileResult("/x/a.cbz", CleanupOutcome.Removed, [new CleanupMatch(9, "z", 1)], ""),
                new CleanupFileResult("/x/b.cbz", CleanupOutcome.CoverProtected, [], "cover")));
        var page = Open();

        page.Find("[data-testid='start-cleanup']").Click();

        await Eventually(() => Assert.Contains("1 Seiten in 1 Dateien entfernt", page.Find("[data-testid='cleanup-message']").TextContent));
        var job = Assert.Single(Services.GetRequiredService<ComicBaeqqer.Web.Services.IJobService>().GetJobs());
        Assert.Equal(BatchKind.ImageCleanup, job.Kind);
        Assert.Equal("Bildbereinigung (2 Dateien)", job.Title);
        Assert.Equal(2, job.Paths.Count);
        Assert.Equal(ComicBaeqqer.Web.Services.JobState.CompletedWithErrors, job.State); // the protected cover is shown, not hidden
        Assert.Equal([OperationStatus.Success, OperationStatus.Unsupported], job.Results.Select(r => r.Status));
    }

    [Fact]
    public async Task ACleanupWithoutProblemsIsASucceededJob()
    {
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CleanupOptions>(), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(new CleanupFileResult("/x/a.cbz", CleanupOutcome.Removed, [new CleanupMatch(9, "z", 1)], "")));
        var page = Open();

        page.Find("[data-testid='start-cleanup']").Click();

        await Eventually(() => Assert.Contains("entfernt", page.Find("[data-testid='cleanup-message']").TextContent));
        Assert.Equal(ComicBaeqqer.Web.Services.JobState.Succeeded, Services.GetRequiredService<ComicBaeqqer.Web.Services.IJobService>().GetJobs().Single().State);
    }

    [Fact]
    public async Task TheDryRunStaysOutOfTheJobList()
    {
        Cleanup.CleanupAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<CleanupOptions>(o => o.DryRun), Arg.Any<IProgress<CleanupProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Result(new CleanupFileResult("/x/a.cbz", CleanupOutcome.NoMatch, [], "")));
        var page = Open();

        page.Find("[data-testid='start-dryrun']").Click();

        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='cleanup-message']")));
        Assert.Empty(Services.GetRequiredService<ComicBaeqqer.Web.Services.IJobService>().GetJobs());
    }
}

public sealed class CleanupScopeTests
{
    [Fact]
    public void FolderOutsideTheSharesThrows()
    {
        using var env = new ProjectTestEnv();
        var service = Substitute.For<IImageCleanupService>();
        Assert.Throws<InvalidOperationException>(() => CleanupScope.FromFolder("Unbekannt", "", true, env.Policy, service));
    }

    [Fact]
    public void FolderScopeDeduplicatesArchives()
    {
        using var env = new ProjectTestEnv();
        var service = Substitute.For<IImageCleanupService>();
        service.EnumerateArchives(Arg.Any<string>(), true).Returns(["/a/x.cbz", "/A/X.cbz", "/a/y.cbz"]);
        Assert.Equal(2, CleanupScope.FromFolder("Comics", "", true, env.Policy, service).Count);
    }
}
