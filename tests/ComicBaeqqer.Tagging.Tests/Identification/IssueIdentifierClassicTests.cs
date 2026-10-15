#pragma warning disable xUnit1051 // matchers and fakes do not need the test cancellation token
#pragma warning disable CS0618 // SKCanvas.DrawBitmap overload is fine in tests
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Tagging.Tests.Identification;

// Module tagging-identify, part 2: classic identification path (spec 06 §3, §4.2; bugs ID-B1..B16, SRC-27).
public sealed class IssueIdentifierClassicTests
{
    private static readonly byte[] CoverA = IdentifierFixture.Png(1);
    private static readonly byte[] CoverB = IdentifierFixture.Png(2);
    private static readonly byte[] CoverC = IdentifierFixture.Png(3);

    private static SeriesSearchRequest AnyRequest => Arg.Any<SeriesSearchRequest>();

    [Fact]
    public async Task SingleCandidateWithMatchingCoverIsAGoodMatch()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA, CoverB, CoverC), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
        Assert.Equal(OperationStatus.Success, r.Status);
        var c = Assert.Single(r.Candidates);
        Assert.Equal(0, c.Distance);
        Assert.Equal("i1", c.Metadata.IssueId);
        Assert.Contains(r.Log, l => l.StartsWith("Found 1 series that have an issue #1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchUsesTheSettingsAndNormalisedIssueNumber()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries();
        var options = new IdentifierOptions { SeriesMatchSearchThreshold = 77, YearTolerance = 3 };

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("Batman", "001"), options: options);

        Assert.Equal(IdentificationOutcome.NoMatches, r.Outcome);
        Assert.Equal(OperationStatus.NoMatch, r.Status);
        await f.Source.Received(1).SearchSeriesAsync(Arg.Is<SeriesSearchRequest>(q => q.SeriesName == "Batman" && q.SeriesMatchThreshold == 77), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SeriesFilterRunsBeforeTheIssueFetch()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"), IdentifierFixture.Series("11", "Batman Beyond", 1999), IdentifierFixture.Series("12", "Batman", 2020));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));

        await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        await f.Source.Received(1).FetchIssuesBySeriesAndNumberAsync(
            Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "10" })), "1", 2011, 1, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NotEnoughInfoIsReportedWithoutSearching()
    {
        var f = new IdentifierFixture();

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), new GenericMetadata { Series = "Batman" });

        Assert.Equal(OperationStatus.NoMatch, r.Status);
        Assert.Equal("not-enough-info", r.Detail?.Code);
        Assert.Contains(r.Log, l => l == "Not enough info for a search!");
        await f.Source.DidNotReceiveWithAnyArgs().SearchSeriesAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task NotAComicArchiveFailsWithReadFailed()
    {
        var f = new IdentifierFixture();
        var archive = IdentifierFixture.Archive(CoverA);
        archive.SeemsToBeAComicArchive().Returns(false);

        var r = await f.RunAsync(archive, IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.Failed, r.Outcome);
        Assert.Equal(OperationStatus.ReadFailed, r.Status);
    }

    [Fact]
    public async Task RateLimitDuringSeriesSearchIsRateLimitedNotNoMatch_IdB4()
    {
        var f = new IdentifierFixture();
        f.Source.SearchSeriesAsync(AnyRequest, Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.RateLimit, "slow down"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.Failed, r.Outcome);
        Assert.Equal(OperationStatus.RateLimited, r.Status);
        Assert.Contains("slow down", r.Message);
    }

    [Fact]
    public async Task NetworkErrorDuringIssueFetchIsFetchFailed_IdB4()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.Source.FetchIssuesBySeriesAndNumberAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "offline"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(OperationStatus.FetchFailed, r.Status);
        Assert.Equal(IdentificationOutcome.Failed, r.Outcome);
    }

    [Fact]
    public async Task CancellationIsNeverSwallowed_IdB3()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));
        f.Images.Files["u/a"] = CoverA;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local(), ct: cts.Token));
    }

    [Fact]
    public async Task CancellationDuringCoverDownloadPropagates_IdB3()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));
        using var cts = new CancellationTokenSource();
        var images = Substitute.For<ComicBaeqqer.Online.Images.IImageCache>();
        images.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<Task<ComicBaeqqer.Online.Images.ImageFetchResult>>(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var identifier = new IssueIdentifier(new MetadataSourceRegistry([f.Source]), images, new ImageHasher(), Microsoft.Extensions.Logging.Abstractions.NullLogger<IssueIdentifier>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            identifier.IdentifyAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local(), new IdentificationHints(), new IdentifierOptions(), null, null, cts.Token));
    }

    [Fact]
    public async Task OneBrokenCoverDoesNotDiscardTheOtherCandidates_IdB2_Src27()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/good"] = CoverA;
        f.Images.Files["u/html"] = [1, 2, 3]; // not an image
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"), IdentifierFixture.Series("11", "Batman", 2010));
        f.ReturnsCandidates(f.Issue("10", "1", "broken", "u/missing"), f.Issue("11", "1", "html", "u/html"), f.Issue("10", "1", "good", "u/good"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
        Assert.Equal("good", r.Candidates[0].Metadata.IssueId);
    }

    [Fact]
    public async Task FailingImageCacheForOneCandidateIsIsolated_Src27()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/good"] = CoverA;
        f.Images.Throwing.Add("u/boom");
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "boom", "u/boom"), f.Issue("10", "1", "good", "u/good"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal("good", r.Candidates[0].Metadata.IssueId);
        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
    }

    [Fact]
    public async Task CorruptLocalCoverIsSkippedInsteadOfThrowing_IdB1_IdB5()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));
        var corrupt = CoverA[..(CoverA.Length / 2)];

        var r = await f.RunAsync(IdentifierFixture.Archive(corrupt, [0, 1, 2]), IdentifierFixture.Local());

        // Nothing comparable: the candidate stays, but it can never be a "good" match (no bogus hash 0 match).
        Assert.Equal(IdentificationOutcome.SingleBadCoverScore, r.Outcome);
        Assert.Equal(OperationStatus.LowConfidence, r.Status);
        Assert.Equal(100, r.Candidates[0].Distance);
    }

    [Fact]
    public async Task ZeroByteLocalPageIsSkipped()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));

        var r = await f.RunAsync(IdentifierFixture.Archive([]), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleBadCoverScore, r.Outcome);
    }

    [Fact]
    public async Task WeakFirstRoundIsRescuedByAlternateCover()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/other"] = CoverB;
        f.Images.Files["u/alt"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        var issue = f.Issue("10", "1", "i1", "u/other");
        issue.AlternateImages.Add(new ImageHash(0, "", "u/alt"));
        f.ReturnsCandidates(issue);

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
        Assert.Contains(r.Log, l => l.Contains("Very weak scores", StringComparison.Ordinal));
        Assert.Contains(r.Log, l => l.Contains("secondary/alternate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BrokenAlternateCoverIsSkippedNotFatal_IdB2()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/other"] = CoverB;
        f.Images.Files["u/alt2"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        var issue = f.Issue("10", "1", "i1", "u/other");
        issue.AlternateImages.Add(new ImageHash(0, "", "u/404"));
        issue.AlternateImages.Add(new ImageHash(0, "", "u/alt2"));
        f.ReturnsCandidates(issue);

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
    }

    [Fact]
    public async Task ExtraPagesAreComparedWithoutPageList_IdB11()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/other"] = CoverB;
        f.Images.Files["u/alt"] = CoverC;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        var issue = f.Issue("10", "1", "i1", "u/other");
        issue.AlternateImages.Add(new ImageHash(0, "", "u/alt"));
        f.ReturnsCandidates(issue);

        // Local cover is A, page 1 equals the online alternate cover C: only found if page 1 is really read.
        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA, CoverC), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
    }

    [Fact]
    public async Task HashKindFollowsTheCandidatePerRun_IdB6()
    {
        var f = new IdentifierFixture();
        var hasher = new ImageHasher();
        var hashes = hasher.ComputeHashes(CoverA)!;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));

        var phash = f.Issue("10", "1", "p", null);
        phash.CoverImage = new ImageHash(hashes.PHash, "phash", "u/p");
        f.ReturnsCandidates(phash);
        var first = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        var ahash = f.Issue("10", "1", "a", null);
        ahash.CoverImage = new ImageHash(hashes.AHash, "ahash", "u/a");
        f.ReturnsCandidates(ahash);
        var second = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(0, first.Candidates[0].Distance);
        Assert.Equal(0, second.Candidates[0].Distance);
        Assert.Empty(f.Images.Requests);
    }

    [Fact]
    public async Task CallersMetadataIsNeverMutated_IdB13()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries();
        var local = IdentifierFixture.Local("100 Bullets", "");
        local.Volume = 1;
        var before = local.Clone();
        var hints = new IdentificationHints { UseYear = false, AssumeIssueOne = true, IgnoreLeadingNumbers = true, SeriesFromFilename = true };

        await f.RunAsync(IdentifierFixture.Archive(CoverA), local, hints);

        Assert.Equal(before.Series, local.Series);
        Assert.Equal(before.Year, local.Year);
        Assert.Equal(before.Issue, local.Issue);
        await f.Source.Received(1).SearchSeriesAsync(Arg.Is<SeriesSearchRequest>(q => q.SeriesName == "Bullets"), Arg.Any<IProgress<SearchProgress>?>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HintsOverrideSeriesAndAssumeIssueOne_IdB14()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Spider-Man"));
        f.ReturnsCandidates();
        var hints = new IdentificationHints { SeriesOverride = "  Spider-Man ", AssumeIssueOne = true };

        await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("Wrong", ""), hints);

        await f.Source.Received(1).FetchIssuesBySeriesAndNumberAsync(Arg.Any<IReadOnlyList<string>>(), "1", 2011, 1, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EmptyIssueFallsBackToTheVolumeWithoutAssumeIssueOne()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates();
        var local = IdentifierFixture.Local("Batman", "");
        local.Volume = 3;

        await f.RunAsync(IdentifierFixture.Archive(CoverA), local);

        await f.Source.Received(1).FetchIssuesBySeriesAndNumberAsync(Arg.Any<IReadOnlyList<string>>(), "3", 2011, 1, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task YearIsOmittedWhenHintSaysSo()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman", 2040));
        f.ReturnsCandidates();

        await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local(), new IdentificationHints { UseYear = false });

        await f.Source.Received(1).FetchIssuesBySeriesAndNumberAsync(Arg.Any<IReadOnlyList<string>>(), "1", null, 1, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SeveralGoodCandidatesReturnTheParedListAndMultipleMatches_IdB9()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"), IdentifierFixture.Series("11", "Batman", 2010));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"), f.Issue("11", "1", "i2", "u/a"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.MultipleGoodMatches, r.Outcome);
        Assert.Equal(OperationStatus.MultipleMatches, r.Status);
        Assert.Equal(["i1", "i2"], r.Candidates.Select(c => c.Metadata.IssueId));
    }

    [Fact]
    public async Task CandidateOfAnUnrequestedSeriesIsIgnored()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("99", "1", "stray", "u/a"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.NoMatches, r.Outcome);
    }

    [Fact]
    public async Task ProgressReportsCandidatesAndCoverUrl()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));
        var reports = new List<IdentifyProgress>();

        await f.Identifier.IdentifyAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local(), new IdentificationHints(), new IdentifierOptions(), new InlineProgressForTests<IdentifyProgress>(reports.Add), null, CancellationToken.None);

        Assert.Contains(reports, p => p.CandidateCoverUrl == "u/a");
        Assert.Contains(reports, p => p.LogLine is not null && p.LogLine.Contains("Examining covers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DoublePageCoverUsesTheRightHalf()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"));
        f.ReturnsCandidates(f.Issue("10", "1", "i1", "u/a"));

        // Landscape spread: left half = other page, right half = the cover.
        using var left = SkiaSharp.SKBitmap.Decode(CoverB);
        using var right = SkiaSharp.SKBitmap.Decode(CoverA);
        using var spread = new SkiaSharp.SKBitmap(left.Width + right.Width, right.Height);
        using (var canvas = new SkiaSharp.SKCanvas(spread))
        {
            canvas.DrawBitmap(left, 0, 0);
            canvas.DrawBitmap(right, left.Width, 0);
        }

        using var img = SkiaSharp.SKImage.FromBitmap(spread);
        var bytes = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();
        Assert.True(spread.Width < spread.Height * 2); // sanity: 128x96 is landscape

        var r = await f.RunAsync(IdentifierFixture.Archive(bytes), IdentifierFixture.Local());

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
        Assert.Equal("double page", r.Candidates[0].Score.LocalHashName);
    }

    [Fact]
    public async Task UnknownSourceFails()
    {
        var f = new IdentifierFixture();

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local(), options: new IdentifierOptions { SourceId = "nope" });

        Assert.Equal(IdentificationOutcome.Failed, r.Outcome);
        Assert.Equal(OperationStatus.FetchFailed, r.Status);
    }

    [Fact]
    public async Task TpbFilterIsAppliedToTheFinalList()
    {
        var f = new IdentifierFixture();
        f.Images.Files["u/a"] = CoverA;
        f.ReturnsSeries(IdentifierFixture.Series("10", "Batman"), IdentifierFixture.Series("11", "Batman", 2010));
        var tpb = f.Issue("10", "1", "tpb", "u/a");
        tpb.Title = "Batman TPB";
        f.ReturnsCandidates(tpb, f.Issue("11", "1", "single", "u/a"));
        var local = IdentifierFixture.Local();
        local.IssueCount = 12;

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), local, options: new IdentifierOptions { TpbDetection = true });

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
        Assert.Equal("single", r.Candidates[0].Metadata.IssueId);
    }

    private sealed class InlineProgressForTests<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
