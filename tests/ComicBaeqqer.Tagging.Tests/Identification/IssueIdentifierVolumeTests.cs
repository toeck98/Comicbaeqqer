#pragma warning disable xUnit1051 // matchers and fakes do not need the test cancellation token
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Identification;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Tagging.Tests.Identification;

// Module tagging-identify, part 2: volume restricted identification (docs/plans/05-autotag-volume-id.md).
public sealed class IssueIdentifierVolumeTests
{
    private static readonly byte[] CoverA = IdentifierFixture.Png(1);
    private static readonly byte[] CoverB = IdentifierFixture.Png(2);

    private static ComicSeries XMen => IdentifierFixture.Series("4605", "X-Men", 1991, 280);

    private static void ReturnsVolume(IdentifierFixture f, ComicSeries series) =>
        f.Source.FetchSeriesAsync(series.Id, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<ComicSeries?>(series));

    private static void ReturnsList(IdentifierFixture f, string volumeId, params GenericMetadata[] issues) =>
        f.Source.FetchIssuesInSeriesAsync(volumeId, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<GenericMetadata>>(issues));

    private static Task<IdentificationResult> RunAsync(IdentifierFixture f, GenericMetadata local, IdentifierOptions? options = null, IdentificationHints? hints = null, params string[] volumes) =>
        f.Identifier.IdentifyInVolumesAsync(IdentifierFixture.Archive(CoverA, CoverB), local, volumes.Length == 0 ? ["4605"] : volumes, hints ?? new IdentificationHints(), options ?? new IdentifierOptions(), null, null, CancellationToken.None);

    [Fact]
    public async Task UniqueNumberWithMatchingCoverIsSuccess()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/1"] = CoverA;
        f.Images.Files["u/2"] = CoverB;
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"), f.Issue("4605", "2", "i2", "u/2"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "1"));

        Assert.Equal(IdentificationOutcome.SingleGoodMatch, r.Outcome);
        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.Equal("i1", Assert.Single(r.Candidates).Metadata.IssueId);
        Assert.Equal(0, r.Candidates[0].Distance);
        await f.Source.DidNotReceiveWithAnyArgs().SearchSeriesAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task MismatchingCoverIsLowConfidence()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/1"] = CoverB;
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"));

        // Single page archive: no extra page can rescue the mismatch in round 2.
        var r = await f.Identifier.IdentifyInVolumesAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"), ["4605"], new IdentificationHints(), new IdentifierOptions(), null, null, CancellationToken.None);

        Assert.Equal(IdentificationOutcome.SingleBadCoverScore, r.Outcome);
        Assert.Equal(OperationStatus.LowConfidence, r.Status);
        Assert.Equal("i1", r.Candidates[0].Metadata.IssueId);
    }

    [Fact]
    public async Task NumberIsEnoughWhenCoverConfirmationIsOff()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/1"] = CoverB; // wrong cover, must not matter
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "1"), new IdentifierOptions { RequireCoverConfirmation = false });

        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.Equal("i1", r.Candidates[0].Metadata.IssueId);
        Assert.Empty(f.Images.Requests);
    }

    [Theory]
    [InlineData("001", "1")]
    [InlineData("1.0", "1")]
    [InlineData("1", "001")]
    [InlineData("1.MU", "1.MU")]
    [InlineData("1MU", "1.MU")]
    [InlineData("5AU", "5AU")]
    [InlineData("½", "½")]
    [InlineData("0.5", "½")]
    public async Task IssueNumbersAreNormalised(string local, string online)
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        ReturnsList(f, "4605", f.Issue("4605", online, "hit", "u/1"), f.Issue("4605", "99", "other", "u/2"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", local), new IdentifierOptions { RequireCoverConfirmation = false });

        Assert.Equal("hit", Assert.Single(r.Candidates).Metadata.IssueId);
    }

    [Fact]
    public async Task DuplicateNumberIsDecidedByTheCover()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/a"] = CoverA;
        f.Images.Files["u/b"] = CoverB;
        ReturnsList(f, "4605", f.Issue("4605", "0", "zero-b", "u/b"), f.Issue("4605", "0", "zero-a", "u/a"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "0"));

        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.Equal("zero-a", Assert.Single(r.Candidates).Metadata.IssueId);
    }

    [Fact]
    public async Task DuplicateNumberWithEqualCoversIsMultipleMatches()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/a"] = CoverA;
        ReturnsList(f, "4605", f.Issue("4605", "0", "z1", "u/a"), f.Issue("4605", "0", "z2", "u/a"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "0"));

        Assert.Equal(IdentificationOutcome.MultipleGoodMatches, r.Outcome);
        Assert.Equal(OperationStatus.MultipleMatches, r.Status);
        Assert.Equal(2, r.Candidates.Count);
    }

    [Fact]
    public async Task DuplicateNumberIsNotDecidedByNumberAloneWhenConfirmationIsOff()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/a"] = CoverA;
        f.Images.Files["u/b"] = CoverB;
        ReturnsList(f, "4605", f.Issue("4605", "0", "z1", "u/b"), f.Issue("4605", "0", "z2", "u/a"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "0"), new IdentifierOptions { RequireCoverConfirmation = false });

        Assert.Equal("z2", Assert.Single(r.Candidates).Metadata.IssueId);
    }

    [Fact]
    public async Task MissingNumberIsReloadedExactlyOnce()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/13"] = CoverA;
        var stale = new[] { f.Issue("4605", "12", "i12", "u/12") };
        var fresh = new[] { f.Issue("4605", "12", "i12", "u/12"), f.Issue("4605", "13", "i13", "u/13") };
        f.Source.FetchIssuesInSeriesAsync("4605", Arg.Is<MetadataRequestOptions>(o => !o.RefreshCache), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<GenericMetadata>>(stale));
        f.Source.FetchIssuesInSeriesAsync("4605", Arg.Is<MetadataRequestOptions>(o => o.RefreshCache), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<GenericMetadata>>(fresh));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "13"));

        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.Equal("i13", r.Candidates[0].Metadata.IssueId);
        Assert.True(r.Detail!.Reloaded);
        await f.Source.Received(2).FetchIssuesInSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
        await f.Source.Received(1).FetchIssuesInSeriesAsync("4605", Arg.Is<MetadataRequestOptions>(o => o.RefreshCache), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NonExistingNumberIsNoMatchWithClearMessageAfterOneReload()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        ReturnsList(f, "4605", f.Issue("4605", "12", "i12", "u/12"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "13"));

        Assert.Equal(IdentificationOutcome.NoMatches, r.Outcome);
        Assert.Equal(OperationStatus.NoMatch, r.Status);
        Assert.Equal("Issue #13 not found in X-Men (1991) (4050-4605, 280 issues)", r.Message);
        Assert.Equal("issue-not-in-volume", r.Detail!.Code);
        Assert.Equal("13", r.Detail.IssueNumber);
        var v = Assert.Single(r.Detail.Volumes);
        Assert.Equal(("4605", "X-Men", 1991, 280), (v.Id, v.Name, v.StartYear, v.IssueCount));
        await f.Source.Received(2).FetchIssuesInSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoReloadWhenTheCacheIsAlreadyBypassed()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        ReturnsList(f, "4605");

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "13"), new IdentifierOptions { RefreshCache = true });

        Assert.Equal(OperationStatus.NoMatch, r.Status);
        await f.Source.Received(1).FetchIssuesInSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SeveralVolumesUseExactlyOneRequest()
    {
        var f = new IdentifierFixture();
        var annual = IdentifierFixture.Series("5000", "X-Men Annual", 1991, 10);
        ReturnsVolume(f, XMen);
        ReturnsVolume(f, annual);
        f.Images.Files["u/main"] = CoverB;
        f.Images.Files["u/annual"] = CoverA;
        f.ReturnsCandidates(f.Issue("4605", "1", "main", "u/main"), f.Issue("5000", "1", "annual", "u/annual"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "1"), volumes: ["4050-4605", "5000"]);

        Assert.Equal("annual", Assert.Single(r.Candidates).Metadata.IssueId);
        Assert.Equal("X-Men Annual", r.Candidates[0].Series.Name);
        await f.Source.Received(1).FetchIssuesBySeriesAndNumberAsync(
            Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "4605", "5000" })), "1", null, Arg.Any<int>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>());
        await f.Source.DidNotReceiveWithAnyArgs().FetchIssuesInSeriesAsync(default!, default!, default);
    }

    [Fact]
    public async Task SeveralVolumesWithoutHitReportAllVolumes()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        ReturnsVolume(f, IdentifierFixture.Series("5000", "X-Men Annual", 1991, 10));
        f.ReturnsCandidates();

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "13"), volumes: ["4605", "5000"]);

        Assert.Equal(OperationStatus.NoMatch, r.Status);
        Assert.Equal("Issue #13 not found in X-Men (1991) (4050-4605, 280 issues); Issue #13 not found in X-Men Annual (1991) (4050-5000, 10 issues)", r.Message);
        Assert.Equal(2, r.Detail!.Volumes.Count);
    }

    [Fact]
    public async Task UnknownVolumeIsReportedNotAsMissingIssue()
    {
        var f = new IdentifierFixture();
        f.Source.FetchSeriesAsync("46050", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<ComicSeries?>(null));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "1"), volumes: ["46050"]);

        Assert.Equal(OperationStatus.NoMatch, r.Status);
        Assert.Equal("volume-not-found", r.Detail!.Code);
        Assert.Contains("Volume 4050-46050 not found", r.Message);
        await f.Source.DidNotReceiveWithAnyArgs().FetchIssuesInSeriesAsync(default!, default!, default);
    }

    [Fact]
    public async Task NoIssueNumberIsNoMatchByDefault()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", ""));

        Assert.Equal(OperationStatus.NoMatch, r.Status);
        Assert.Equal("no-issue-number", r.Detail!.Code);
        Assert.Contains("No issue number", r.Message);
        await f.Source.DidNotReceiveWithAnyArgs().FetchIssuesInSeriesAsync(default!, default!, default);
    }

    [Fact]
    public async Task NoIssueNumberComparesAllCoversWhenEnabled()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/1"] = CoverB;
        f.Images.Files["u/2"] = CoverA;
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"), f.Issue("4605", "2", "i2", "u/2"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", ""), new IdentifierOptions { CompareAllCoversWhenNoNumber = true });

        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.Equal("i2", Assert.Single(r.Candidates).Metadata.IssueId);
        Assert.Equal(2, f.Images.Requests.Distinct().Count());
    }

    [Fact]
    public async Task AssumeIssueOneHintIsUsedInTheVolume()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", ""), new IdentifierOptions { RequireCoverConfirmation = false }, new IdentificationHints { AssumeIssueOne = true });

        Assert.Equal("i1", Assert.Single(r.Candidates).Metadata.IssueId);
    }

    [Fact]
    public async Task RateLimitIsReportedNotNotFound()
    {
        var f = new IdentifierFixture();
        f.Source.FetchSeriesAsync(Arg.Any<string>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.RateLimit, "limit"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "1"));

        Assert.Equal(IdentificationOutcome.Failed, r.Outcome);
        Assert.Equal(OperationStatus.RateLimited, r.Status);
    }

    [Fact]
    public async Task NetworkErrorIsFetchFailed()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Source.FetchIssuesInSeriesAsync(Arg.Any<string>(), Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "offline"));

        var r = await RunAsync(f, IdentifierFixture.Local("X-Men", "1"));

        Assert.Equal(OperationStatus.FetchFailed, r.Status);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Identifier.IdentifyInVolumesAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"), ["4605"], new IdentificationHints(), new IdentifierOptions(), null, null, cts.Token));
    }

    [Fact]
    public async Task EmptyVolumeListIsNoMatch()
    {
        var f = new IdentifierFixture();

        var r = await f.Identifier.IdentifyInVolumesAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"), [" "], new IdentificationHints(), new IdentifierOptions(), null, null, CancellationToken.None);

        Assert.Equal(IdentificationOutcome.Failed, r.Outcome);
        Assert.Equal("no-volume", r.Detail!.Code);
    }

    [Fact]
    public async Task VolumeScopeIgnoresSeriesNameAndYear()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        f.Images.Files["u/1"] = CoverA;
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1", 1991));

        var r = await RunAsync(f, IdentifierFixture.Local("Totally different name", "1", 2020));

        Assert.Equal(OperationStatus.Success, r.Status);
    }

    // ---- dispatch by IdentifierOptions.Scope ----

    [Fact]
    public async Task FixedVolumesScopeDispatchesToTheVolumePath()
    {
        var f = new IdentifierFixture();
        ReturnsVolume(f, XMen);
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"),
            options: new IdentifierOptions { Scope = IdentificationScope.FixedVolumes, VolumeIds = ["4605"], RequireCoverConfirmation = false });

        Assert.Equal(OperationStatus.Success, r.Status);
        await f.Source.DidNotReceiveWithAnyArgs().SearchSeriesAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task FromExistingTagsUsesTheFilesOwnVolume()
    {
        var f = new IdentifierFixture();
        f.Source.FindSeriesId(Arg.Any<GenericMetadata>()).Returns("4605");
        ReturnsVolume(f, XMen);
        ReturnsList(f, "4605", f.Issue("4605", "1", "i1", "u/1"));

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"),
            options: new IdentifierOptions { Scope = IdentificationScope.FromExistingTags, RequireCoverConfirmation = false });

        Assert.Equal("i1", r.Candidates[0].Metadata.IssueId);
        await f.Source.DidNotReceiveWithAnyArgs().SearchSeriesAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task FromExistingTagsWithoutIdFallsBackToAuto()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries();

        var r = await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"),
            options: new IdentifierOptions { Scope = IdentificationScope.FromExistingTags });

        Assert.Equal(IdentificationOutcome.NoMatches, r.Outcome);
        await f.Source.ReceivedWithAnyArgs(1).SearchSeriesAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task FixedVolumesWithoutIdsFallsBackToAuto()
    {
        var f = new IdentifierFixture();
        f.ReturnsSeries();

        await f.RunAsync(IdentifierFixture.Archive(CoverA), IdentifierFixture.Local("X-Men", "1"),
            options: new IdentifierOptions { Scope = IdentificationScope.FixedVolumes });

        await f.Source.ReceivedWithAnyArgs(1).SearchSeriesAsync(default!, default, default!, default);
    }
}
