using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Test hasher: the first byte is the number of set bits of all three hashes (so the Hamming distance is the byte difference).</summary>
public sealed class FakeImageHasher : IImageHasher
{
    /// <inheritdoc />
    public DecodedImage? Decode(ReadOnlySpan<byte> encodedImage) => null;

    /// <inheritdoc />
    public ulong ComputeHash(DecodedImage image, HashKind kind) => 0;

    /// <inheritdoc />
    public ImageHashes? ComputeHashes(ReadOnlySpan<byte> encodedImage)
    {
        if (encodedImage.Length == 0 || encodedImage[0] == 255)
        {
            return null;
        }

        var n = Math.Min(encodedImage[0], (byte)64);
        var h = n >= 64 ? ulong.MaxValue : (1UL << n) - 1;
        return new ImageHashes(h, h, h);
    }
}

public sealed class CoverCompareLogicTests
{
    [Theory]
    [InlineData(0, 100)]
    [InlineData(8, 88)]
    [InlineData(16, 75)]
    [InlineData(32, 50)]
    [InlineData(64, 0)]
    [InlineData(-5, 100)]
    [InlineData(100, 0)]
    public void PercentFollowsTheDistance(double distance, int percent) => Assert.Equal(percent, CoverCompareLogic.Percent(distance));

    [Theory]
    [InlineData(0, MatchLight.Green)]
    [InlineData(8, MatchLight.Green)]
    [InlineData(8.1, MatchLight.Yellow)]
    [InlineData(14, MatchLight.Yellow)]
    [InlineData(14.5, MatchLight.Red)]
    [InlineData(64, MatchLight.Red)]
    public void TrafficLightThresholds(double mean, MatchLight light) => Assert.Equal(light, CoverCompareLogic.Light(mean));

    [Fact]
    public void ScoreUsesAllThreeHashes()
    {
        var a = new ImageHashes(0b1111UL, 0UL, 0UL);
        var b = new ImageHashes(0UL, 0b11UL, 0b111UL);
        var s = CoverCompareLogic.Score(a, b);

        Assert.Equal((4, 2, 3), (s.AHashDistance, s.DHashDistance, s.PHashDistance));
        Assert.Equal(3.0, s.MeanDistance);
        Assert.Equal(95, s.Percent); // (64-3)/64 = 95.3
        Assert.Equal(MatchLight.Green, s.Light);
    }

    [Fact]
    public void BestIndexPicksTheSmallestMeanDistanceFirstOnTies()
    {
        CoverPairScore?[] scores = [null, new(10, 10, 10), new(4, 4, 4), new(4, 4, 4)];

        Assert.Equal(2, CoverCompareLogic.BestIndex(scores));
        Assert.Equal(-1, CoverCompareLogic.BestIndex([null, null]));
        Assert.Equal(-1, CoverCompareLogic.BestIndex([]));
    }

    [Fact]
    public void EffectiveScoreUsesTheChosenCoverWhenComparableElseTheBest()
    {
        CoverPairScore?[] scores = [new(2, 2, 2), new(20, 20, 20), null];

        Assert.Equal(scores[1], CoverCompareLogic.EffectiveScore(scores, 1));
        Assert.Equal(scores[0], CoverCompareLogic.EffectiveScore(scores, null));
        Assert.Equal(scores[0], CoverCompareLogic.EffectiveScore(scores, 2)); // chosen but not comparable
        Assert.Equal(scores[0], CoverCompareLogic.EffectiveScore(scores, 9));
        Assert.Null(CoverCompareLogic.EffectiveScore([null], null));
    }

    [Fact]
    public void ChoiceMemoryIsKeyedByFileAndCandidate()
    {
        CoverChoiceMemory.Remember("/a/B.cbz", "i1", 2);

        Assert.Equal(2, CoverChoiceMemory.Recall("/A/b.CBZ", "i1"));
        Assert.Null(CoverChoiceMemory.Recall("/a/B.cbz", "i2"));
        CoverChoiceMemory.Forget("/a/B.cbz", "i1");
        Assert.Null(CoverChoiceMemory.Recall("/a/B.cbz", "i1"));
    }

    [Fact]
    public void LabelsAreGerman()
    {
        Assert.Equal("Sehr ähnlich", CoverCompareLogic.LightLabel(MatchLight.Green));
        Assert.Equal("Unsicher", CoverCompareLogic.LightLabel(MatchLight.Yellow));
        Assert.Equal("Verschieden", CoverCompareLogic.LightLabel(MatchLight.Red));
        Assert.Equal("Nicht vergleichbar", CoverCompareLogic.LightLabel(MatchLight.None));
    }
}

public sealed class CoverCompareComponentTests : DialogTestBase
{
    private const string File = "/x/cover-test.cbz";
    private readonly string[] _urls = ["https://img.example/a.jpg", "https://img.example/b.jpg", "https://img.example/c.jpg"];

    public CoverCompareComponentTests()
    {
        CoverChoiceMemory.Clear();
        Thumbnails.GetCoverAsync(File, Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(new PageImageResult([10], "image/jpeg", null, null));
        SetRemote(_urls[0], 40);
        SetRemote(_urls[1], 20);
        SetRemote(_urls[2], 10);
    }

    private void SetRemote(string url, byte bits) =>
        ImageCache.GetAsync(url, Arg.Any<CancellationToken>()).Returns(new ImageFetchResult(url, [bits], "image/jpeg", null, null, false));

    private IRenderedComponent<CoverCompare> Cut(Action<ComponentParameterCollectionBuilder<CoverCompare>>? extra = null) => Render<CoverCompare>(p =>
    {
        p.Add(c => c.FilePath, File).Add(c => c.OwnUrl, "/api/thumb?x").Add(c => c.CandidateKey, "i1").Add(c => c.Urls, _urls);
        extra?.Invoke(p);
    });

    private static string Score(IRenderedComponent<CoverCompare> cut, int i) => cut.Find($"[data-testid='cmp-score-{i}']").TextContent.Trim();

    [Fact]
    public void ShowsPercentAndTrafficLightPerPairAndMarksTheBestOne()
    {
        var cut = Cut();

        cut.WaitForAssertion(() => Assert.Contains("100", Score(cut, 2)), TimeSpan.FromSeconds(10));
        Assert.Contains("84", Score(cut, 1)); // distance 10
        Assert.Contains("53", Score(cut, 0)); // distance 30
        Assert.Equal("Green", cut.Find("[data-testid='cmp-score-2']").GetAttribute("data-light"));
        Assert.Equal("Yellow", cut.Find("[data-testid='cmp-score-1']").GetAttribute("data-light"));
        Assert.Equal("Red", cut.Find("[data-testid='cmp-score-0']").GetAttribute("data-light"));
        Assert.Single(cut.FindAll("[data-testid='cmp-best']"));
        Assert.Contains("Sehr ähnlich", cut.Find("[data-testid='cmp-summary']").TextContent);
        // the best pair is preselected and shown large
        Assert.Contains("c.jpg", cut.Find("[data-testid='cmp-remote']").GetAttribute("src")!);
    }

    [Fact]
    public void ClickingAnAlternateCoverRemembersTheChoiceAndFeedsTheScore()
    {
        CoverPairScore? reported = null;
        var cut = Cut(p => p.Add(c => c.OnScoreChanged, EventCallback.Factory.Create<CoverPairScore?>(this, s => reported = s)));
        cut.WaitForAssertion(() => Assert.NotNull(reported), TimeSpan.FromSeconds(10));
        Assert.Equal(100, reported!.Percent);

        cut.Find("[data-testid='cmp-thumb-0']").Click();

        Assert.Equal(0, CoverChoiceMemory.Recall(File, "i1"));
        Assert.Equal(53, reported!.Percent);
        Assert.Contains("a.jpg", cut.Find("[data-testid='cmp-remote']").GetAttribute("src")!);
        Assert.Contains("Verschieden", cut.Find("[data-testid='cmp-summary']").TextContent);
    }

    [Fact]
    public void AChoiceIsStoredInTheSettingsAndStoredChoicesArePreselected()
    {
        ComicBaeqqer.Tagging.Settings.AppSettings? saved = null;
        SettingsStore.SaveAsync(Arg.Do<ComicBaeqqer.Tagging.Settings.AppSettings>(s => saved = s), Arg.Any<CancellationToken>())
            .Returns(new ComicBaeqqer.Tagging.Settings.SettingsValidationResult(new Dictionary<string, string>()));
        var cut = Cut();
        cut.WaitForAssertion(() => Assert.Contains("100", Score(cut, 2)), TimeSpan.FromSeconds(10));

        cut.Find("[data-testid='cmp-thumb-1']").Click();

        var entry = Assert.Single(saved!.CoverCompare.Choices);
        Assert.Equal(CoverCompareLogic.ChoiceKey(File, "i1"), entry.Key);
        Assert.Equal(1, entry.Index);

        // after a restart the memory is empty; the stored choice is loaded from the settings
        CoverChoiceMemory.Clear();
        Settings.CoverCompare.Choices = [new ComicBaeqqer.Tagging.Settings.CoverChoiceEntry { Key = CoverCompareLogic.ChoiceKey(File, "i1"), Index = 0 }];
        var again = Cut();
        again.WaitForAssertion(() => Assert.Contains("a.jpg", again.Find("[data-testid='cmp-remote']").GetAttribute("src")!), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ARememberedChoiceIsPreselectedOnTheNextRender()
    {
        CoverChoiceMemory.Remember(File, "i1", 1);
        var cut = Cut();

        cut.WaitForAssertion(() => Assert.Contains("84", Score(cut, 1)), TimeSpan.FromSeconds(10));
        Assert.Contains("b.jpg", cut.Find("[data-testid='cmp-remote']").GetAttribute("src")!);
        Assert.Contains("Übereinstimmung 84", cut.Find("[data-testid='cmp-summary']").TextContent);
    }

    [Fact]
    public void ModesSwitchBetweenSideBySideOverlayAndDifference()
    {
        var cut = Cut();
        Assert.Empty(cut.FindAll("[data-testid='cmp-layers']"));

        cut.Find("[data-testid='cmp-mode-overlay']").Click();
        Assert.Single(cut.FindAll("[data-testid='cmp-layers']"));
        cut.Find("[data-testid='cmp-slider']").Input(30);
        Assert.Contains("inset(0 70% 0 0)", cut.Find("[data-testid='cmp-remote']").GetAttribute("style"));

        cut.Find("[data-testid='cmp-mode-diff']").Click();
        Assert.Contains("mix-blend-mode:difference", cut.Find("[data-testid='cmp-remote']").GetAttribute("style"));
        Assert.Empty(cut.FindAll("[data-testid='cmp-slider']"));

        cut.Find("[data-testid='cmp-mode-side']").Click();
        Assert.Empty(cut.FindAll("[data-testid='cmp-layers']"));
    }

    [Fact]
    public void ZoomCyclesOneToThreeAndBack()
    {
        var cut = Cut();
        Assert.Contains("Zoom 1x", cut.Find("[data-testid='cmp-zoom']").TextContent);
        cut.Find("[data-testid='cmp-zoom']").Click();
        Assert.Contains("Zoom 2x", cut.Find("[data-testid='cmp-zoom']").TextContent);
        cut.Find("[data-testid='cmp-zoom']").Click();
        Assert.Contains("Zoom 3x", cut.Find("[data-testid='cmp-zoom']").TextContent);
        cut.Find("[data-testid='cmp-zoom']").Click();
        Assert.Contains("Zoom 1x", cut.Find("[data-testid='cmp-zoom']").TextContent);
    }

    [Fact]
    public void KeyboardLeftRightEnterAndSRaiseTheCallbacks()
    {
        var keys = new List<string>();
        var cut = Cut(p => p
            .Add(c => c.OnPreviousCandidate, EventCallback.Factory.Create(this, () => keys.Add("prev")))
            .Add(c => c.OnNextCandidate, EventCallback.Factory.Create(this, () => keys.Add("next")))
            .Add(c => c.OnAccept, EventCallback.Factory.Create(this, () => keys.Add("accept")))
            .Add(c => c.OnSkip, EventCallback.Factory.Create(this, () => keys.Add("skip"))));
        var root = cut.Find("[data-testid='cover-compare']");

        root.KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        root.KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        root.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        root.KeyDown(new KeyboardEventArgs { Key = "s" });
        root.KeyDown(new KeyboardEventArgs { Key = "S" });
        root.KeyDown(new KeyboardEventArgs { Key = "x" });

        Assert.Equal(["prev", "next", "accept", "skip", "skip"], keys);
    }

    [Fact]
    public void NoOnlineCoverShowsAPlaceholderAndNoScore()
    {
        var cut = Render<CoverCompare>(p => p.Add(c => c.FilePath, File).Add(c => c.OwnUrl, "/api/thumb?x").Add(c => c.Urls, new string?[] { null, " " }));

        Assert.NotEmpty(cut.FindAll("[data-testid='cmp-remote-placeholder']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='cmp-nocover']"));
        Assert.Empty(cut.FindAll("[data-testid='cmp-thumb-0']"));
    }

    [Fact]
    public void UndecodableOrFailingCoversAreSkippedWithoutBreakingTheOthers()
    {
        SetRemote(_urls[0], 255); // undecodable
        ImageCache.GetAsync(_urls[1], Arg.Any<CancellationToken>()).Returns<Task<ImageFetchResult>>(_ => throw new InvalidOperationException("boom"));
        var cut = Cut();

        cut.WaitForAssertion(() => Assert.Contains("100", Score(cut, 2)), TimeSpan.FromSeconds(10));
        Assert.Equal("None", cut.Find("[data-testid='cmp-score-0']").GetAttribute("data-light"));
        Assert.Equal("None", cut.Find("[data-testid='cmp-score-1']").GetAttribute("data-light"));
    }

    [Fact]
    public void WithoutAFileCoverNoScoreIsComputed()
    {
        Thumbnails.GetCoverAsync(File, Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(new PageImageResult(null, null, null, "missing"));
        var cut = Cut();

        cut.WaitForAssertion(() => Assert.Contains("Keine Übereinstimmung", cut.Find("[data-testid='cmp-summary']").TextContent), TimeSpan.FromSeconds(10));
        Assert.Empty(cut.FindAll("[data-testid='cmp-best']"));
    }
}

public sealed class CoverCompareIntegrationTests : DialogTestBase
{
    [Fact]
    public async Task MatchSelectionDialogTogglesTheCoverComparisonAndKeysMoveTheSelection()
    {
        CoverChoiceMemory.Clear();
        Thumbnails.GetCoverAsync("/x/Batman 001.cbz", Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(new PageImageResult([10], "image/jpeg", null, null));
        ImageCache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => new ImageFetchResult(ci.Arg<string>(), [12], "image/jpeg", null, null, false));
        var first = new IssueResult(new Score(3, "u", 0, "ahash", 0), Series("1", "Early", 2016, 5), Issue("i1", "1", 1999, 1));
        var second = new IssueResult(new Score(3, "u", 0, "ahash", 0), Series("2", "Late", 2016, 5), Issue("i2", "1", 2020, 1));
        var task = RealLauncher.ShowMatchSelectionAsync(new MatchSelectionRequest("/x/Batman 001.cbz", [first, second]));
        WaitUntil(() => Assert.True(Has("match-table")));

        Assert.False(Has("match-compare"));
        El("match-compare-toggle").Click();
        WaitFor("match-compare");
        WaitUntil(() => Assert.Contains("97", El("cmp-score-0").TextContent)); // distance 2 -> 97 %

        El("cover-compare").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        WaitUntil(() => Assert.Contains("background", All("match-row")[1].GetAttribute("style")));
        El("cover-compare").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Same(second, await task);
    }

    [Fact]
    public async Task IssueSelectionDialogEmbedsTheCoverComparisonForTheFileAndKeysMoveTheSelection()
    {
        CoverChoiceMemory.Clear();
        Thumbnails.GetCoverAsync("/x/Batman 001.cbz", Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(new PageImageResult([10], "image/jpeg", null, null));
        ImageCache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => new ImageFetchResult(ci.Arg<string>(), [12], "image/jpeg", null, null, false));
        Source.FetchIssuesInSeriesAsync("s1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ComicBaeqqer.Core.Metadata.GenericMetadata>>([Issue("i1", "1"), Issue("i2", "2")]));
        var task = RealLauncher.ShowIssueSelectionAsync(new IssueSelectionRequest("comicvine", Series("s1", "Batman", 2016, 5), "1", "/x/Batman 001.cbz"));
        WaitUntil(() => Assert.Equal(2, All("issue-row").Count));
        WaitUntil(() => Assert.Contains("background", All("issue-row")[0].GetAttribute("style")));

        Assert.False(Has("issue-compare"));
        El("issue-compare-toggle").Click();
        WaitFor("issue-compare");
        WaitUntil(() => Assert.Contains("97", El("cmp-score-0").TextContent)); // distance 2 -> 97 %

        El("cover-compare").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        WaitUntil(() => Assert.Contains("background", All("issue-row")[1].GetAttribute("style")));
        El("cover-compare").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(new IssueSelectionResult("i2", "2"), await task);
    }

    [Fact]
    public async Task IssueSelectionDialogWithoutAFileHasNoComparison()
    {
        Source.FetchIssuesInSeriesAsync("s1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ComicBaeqqer.Core.Metadata.GenericMetadata>>([Issue("i1", "1")]));
        var task = RealLauncher.ShowIssueSelectionAsync(new IssueSelectionRequest("comicvine", Series("s1", "Batman", 2016, 5), "1"));
        WaitUntil(() => Assert.Single(All("issue-row")));

        Assert.False(Has("issue-compare-toggle"));
        El("issue-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public void ChoiceMemoryCanBeSeededAndSnapshottedOldestFirst()
    {
        CoverChoiceMemory.Clear();
        try
        {
            CoverChoiceMemory.Remember("/a.cbz", "new", 1);
            CoverChoiceMemory.Seed([new ComicBaeqqer.Tagging.Settings.CoverChoiceEntry { Key = CoverCompareLogic.ChoiceKey("/b.cbz", "old"), Index = 3 }]);
            CoverChoiceMemory.Seed([new ComicBaeqqer.Tagging.Settings.CoverChoiceEntry { Key = CoverCompareLogic.ChoiceKey("/a.cbz", "new"), Index = 9 }]); // memory wins

            Assert.Equal(3, CoverChoiceMemory.Recall("/b.cbz", "old"));
            Assert.Equal(1, CoverChoiceMemory.Recall("/a.cbz", "new"));
            var snapshot = CoverChoiceMemory.Snapshot();
            Assert.Equal([CoverCompareLogic.ChoiceKey("/b.cbz", "old"), CoverCompareLogic.ChoiceKey("/a.cbz", "new")], snapshot.Select(e => e.Key));
        }
        finally
        {
            CoverChoiceMemory.Clear();
        }
    }

    [Fact]
    public void ChoiceMemoryDropsTheOldestBeyondTheCap()
    {
        CoverChoiceMemory.Clear();
        try
        {
            for (var i = 0; i < ComicBaeqqer.Tagging.Settings.CoverCompareSettings.MaxChoices + 5; i++)
            {
                CoverChoiceMemory.Remember("/f.cbz", "c" + i, 1);
            }

            Assert.Equal(ComicBaeqqer.Tagging.Settings.CoverCompareSettings.MaxChoices, CoverChoiceMemory.Snapshot().Count);
            Assert.Null(CoverChoiceMemory.Recall("/f.cbz", "c0"));
            Assert.NotNull(CoverChoiceMemory.Recall("/f.cbz", "c504"));
        }
        finally
        {
            CoverChoiceMemory.Clear();
        }
    }
}
