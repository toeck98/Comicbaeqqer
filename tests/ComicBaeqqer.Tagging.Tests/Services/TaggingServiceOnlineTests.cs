#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

/// <summary>Harness + fake source/identifier/quick-tag and the real MetadataPreparer.</summary>
internal sealed class OnlineRig : IDisposable
{
    public OnlineRig(bool readOnlyRoot = false)
    {
        Harness = new TaggingHarness(readOnlyRoot);
        Source = Substitute.For<IMetadataSource>();
        Source.Id.Returns("comicvine");
        Source.Name.Returns("Comic Vine");
        Source.AttributionHtml.Returns("<a>Data provided by Comic Vine</a>");
        Registry = Substitute.For<IMetadataSourceRegistry>();
        Registry.Find(Arg.Any<string>()).Returns((IMetadataSource?)null);
        Registry.Find("comicvine").Returns(Source);
        Identifier = Substitute.For<IIssueIdentifier>();
        QuickTag = Substitute.For<IQuickTagService>();
        var preparer = new MetadataPreparer(Substitute.For<IPublisherRegistry>(), Registry, new FixedTimeProvider(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero))) { Version = "9.9" };
        Service = new TaggingService(Harness.Factory, Harness.Parser, Registry, Identifier, QuickTag, preparer, Harness.Converter, Harness.Events, Harness.Policy, NullLogger<TaggingService>.Instance);
    }

    public TaggingHarness Harness { get; }

    public IMetadataSource Source { get; }

    public IMetadataSourceRegistry Registry { get; }

    public IIssueIdentifier Identifier { get; }

    public IQuickTagService QuickTag { get; }

    public TaggingService Service { get; }

    public TaggingContext Context(AppSettings? settings = null) => Harness.Context(settings);

    public static GenericMetadata Online(string series = "Saga", string issue = "1", string id = "1001", string? title = "Chapter One") =>
        new() { Series = series, Issue = issue, IssueId = id, Title = title, DataOrigin = new MetadataOrigin("comicvine", "Comic Vine") };

    public void SourceReturns(GenericMetadata metadata) =>
        Source.FetchIssueAsync(metadata.IssueId!, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(metadata);

    public static IssueResult Candidate(string id, string series = "Saga", string issue = "1") =>
        new(new Score(5, "", 0, "", 0), new ComicSeries { Id = "55", Name = series }, new GenericMetadata { IssueId = id, Series = series, Issue = issue });

    public void IdentifierReturns(IdentificationOutcome outcome, OperationStatus status = OperationStatus.Success, params IssueResult[] candidates) =>
        Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<IdentificationHints>(), Arg.Any<IdentifierOptions>(),
                Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentificationResult { Outcome = outcome, Status = status, Candidates = candidates, Log = ["identify log"] });

    public IdentifierOptions LastIdentifierOptions() =>
        (IdentifierOptions)Identifier.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IIssueIdentifier.IdentifyAsync)).GetArguments()[3]!;

    public string Tagged(string name = "a.cbz", string series = "Local", string? number = "7") =>
        Harness.BuildZip(name, 2, ("ComicInfo.xml", TaggingHarness.Xml(series, null, number)));

    public void Dispose() => Harness.Dispose();
}

// TaggingService part 2: FetchAndMerge, ApplyMatch, AutoTagFile (spec 06 §4-5, spec 09 §7/§9, plan 05; SRC-01/02, KI-REQ-01/03/04,
// CLI-8, GD-13..GD-27).
public sealed class TaggingServiceOnlineTests
{
    private static readonly ApplyMatchOptions NoOptions = new();

    // ---- FetchAndMerge -----------------------------------------------------------------------------------------

    [Fact]
    public async Task FetchAndMergeMergesIntoACopy()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        var current = new GenericMetadata { Series = "Typed", Publisher = "Mine" };
        var result = await rig.Service.FetchAndMergeAsync(current, new OnlineMatchRef("comicvine", "1001"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("Saga", result.Metadata!.Series);
        Assert.Equal("Mine", result.Metadata.Publisher);
        Assert.Contains("[Issue ID 1001]", result.Metadata.Notes, StringComparison.Ordinal);
        Assert.Equal("<a>Data provided by Comic Vine</a>", result.AttributionHtml);
        Assert.Equal("Typed", current.Series);
        Assert.Null(current.Notes);
    }

    [Fact]
    public async Task FetchAndMergeUserEditsAreLast()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        var edits = new MetadataPatch { Values = new GenericMetadata { Series = "Mine" } };
        edits.FieldsToSet.Add(MetadataField.Series);
        var result = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { UserEdits = edits }, CancellationToken.None);
        Assert.Equal("Mine", result.Metadata!.Series);
    }

    [Fact]
    public async Task FetchAndMergeUsesSeriesAndNumberWithoutIssueId()
    {
        using var rig = new OnlineRig();
        rig.Source.FetchIssueBySeriesAndNumberAsync("55", "3", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(OnlineRig.Online(issue: "3", id: "3003"));
        var result = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", null, "55", "3"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("3", result.Metadata!.Issue);
    }

    [Fact]
    public async Task FetchAndMergeFailureReturnsNoMetadata_SRC02()
    {
        using var rig = new OnlineRig();
        rig.Source.FetchIssueAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns<GenericMetadata?>(_ => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "down"));
        var result = await rig.Service.FetchAndMergeAsync(new GenericMetadata { Series = "X" }, new OnlineMatchRef("comicvine", "1"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, result.Status);
        Assert.Null(result.Metadata);
        Assert.NotNull(result.Message);
    }

    [Fact]
    public async Task FetchAndMergeRateLimitIsReported()
    {
        using var rig = new OnlineRig();
        rig.Source.FetchIssueAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns<GenericMetadata?>(_ => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.RateLimit, "slow down"));
        var result = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.RateLimited, result.Status);
        Assert.Null(result.Metadata);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty")]
    public async Task FetchAndMergeNoDataIsFetchFailed(string kind)
    {
        using var rig = new OnlineRig();
        rig.Source.FetchIssueAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(kind == "null" ? null : new GenericMetadata());
        var result = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, result.Status);
        Assert.Null(result.Metadata);
    }

    [Fact]
    public async Task FetchAndMergeUnknownSourceOrEmptyRefIsFetchFailed()
    {
        using var rig = new OnlineRig();
        var unknown = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("nope", "1"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, unknown.Status);
        Assert.Contains("nope", unknown.Message, StringComparison.Ordinal);
        var empty = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", null), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, empty.Status);
    }

    [Fact]
    public async Task FetchAndMergeCancellationPropagates()
    {
        using var rig = new OnlineRig();
        using var cts = new CancellationTokenSource();
        rig.Source.FetchIssueAsync("1", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns<GenericMetadata?>(_ => throw new OperationCanceledException(cts.Token));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1"), rig.Context(), NoOptions, cts.Token));
    }

    // ---- ApplyMatch --------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApplyMatchWritesMergedMetadata()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        var path = rig.Tagged(series: "Local", number: "7");
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("comicvine", result.SourceId);
        Assert.Equal("1001", result.IssueId);
        Assert.Equal(["cr"], result.FormatsWritten);
        var xml = rig.Harness.ReadEntry(path, "ComicInfo.xml");
        Assert.Contains("<Series>Saga</Series>", xml, StringComparison.Ordinal);
        Assert.Contains("<Title>Chapter One</Title>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyMatchFetchFailureWritesNothing_SRC02_CLI8()
    {
        using var rig = new OnlineRig();
        rig.Source.FetchIssueAsync("1001", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns<GenericMetadata?>(_ => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Timeout, "timed out"));
        var path = rig.Tagged();
        var before = File.ReadAllBytes(path);
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { ClearExisting = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, result.Status);
        Assert.Equal(before, File.ReadAllBytes(path)); // not even with "clear existing" (ID-B12)
        Assert.Contains(path, result.Message, StringComparison.Ordinal);
        Assert.Empty(result.FormatsWritten);
    }

    [Fact]
    public async Task ApplyMatchClearExistingDropsOldValuesOnlyOnSuccess()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online(title: null));
        var path = rig.Harness.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("Local", "Old title", "7")));
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { ClearExisting = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        var xml = rig.Harness.ReadEntry(path, "ComicInfo.xml");
        Assert.DoesNotContain("Old title", xml, StringComparison.Ordinal);
        Assert.Contains("<Series>Saga</Series>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyMatchReadOnlyIsSkipped()
    {
        using var rig = new OnlineRig(readOnlyRoot: true);
        rig.SourceReturns(OnlineRig.Online());
        var path = rig.Tagged();
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        await rig.Source.DidNotReceiveWithAnyArgs().FetchIssueAsync(default!, default!, default);
    }

    [Fact]
    public async Task ApplyMatchDryRunDoesNotWrite()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        var path = rig.Tagged();
        var before = File.ReadAllBytes(path);
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context() with { DryRun = true }, NoOptions, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ApplyMatchUnreadableTagsAreNotOverwrittenWithoutClear()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        var path = rig.Harness.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"));
        var before = File.ReadAllBytes(path);
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Equal(before, File.ReadAllBytes(path));

        var cleared = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { ClearExisting = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, cleared.Status);
    }

    [Fact]
    public async Task ApplyMatchNotAComicIsReadFailed()
    {
        using var rig = new OnlineRig();
        var path = rig.Harness.P("x.cbz");
        File.WriteAllText(path, "not a zip");
        var result = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), NoOptions, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
    }

    [Fact]
    public async Task ApplyMatchCancelledTokenGivesCancelledResult()
    {
        using var rig = new OnlineRig();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var result = await rig.Service.ApplyMatchAsync(rig.Tagged(), new OnlineMatchRef("comicvine", "1001"), rig.Context(), NoOptions, cts.Token);
        Assert.Equal(OperationStatus.Cancelled, result.Status);
    }

    // ---- AutoTagFile -------------------------------------------------------------------------------------------

    private static AutoTagOptions Auto(Action<AutoTagOptions>? _ = null) => new() { UseStoredIssueId = false };

    [Fact]
    public async Task AutoTagSingleGoodMatchWritesAndReportsSuccess()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(MatchStatus.GoodMatch, result.MatchStatus);
        Assert.Equal("1001", result.IssueId);
        Assert.Equal(["cr"], result.FormatsWritten);
        Assert.Contains("identify log", result.Log);
        Assert.Contains("<Series>Saga</Series>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoTagLowConfidenceIsNotWrittenUnlessAllowed_ID_B15()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        rig.IdentifierReturns(IdentificationOutcome.SingleBadCoverScore, OperationStatus.LowConfidence, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        var before = File.ReadAllBytes(path);
        var review = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.LowConfidence, review.Status);
        Assert.Equal(MatchStatus.LowConfidenceMatch, review.MatchStatus);
        Assert.Single(review.Candidates);
        Assert.Equal(before, File.ReadAllBytes(path));

        var saved = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { SaveOnLowConfidence = true }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, saved.Status);
        Assert.Equal(MatchStatus.LowConfidenceMatch, saved.MatchStatus); // fixed: not None
    }

    [Theory]
    [InlineData(IdentificationOutcome.MultipleBadCoverScores, OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch)]
    [InlineData(IdentificationOutcome.MultipleGoodMatches, OperationStatus.MultipleMatches, MatchStatus.MultipleMatch)]
    [InlineData(IdentificationOutcome.NoMatches, OperationStatus.NoMatch, MatchStatus.NoMatch)]
    public async Task AutoTagReviewOutcomesWriteNothing(IdentificationOutcome outcome, OperationStatus status, MatchStatus match)
    {
        using var rig = new OnlineRig();
        rig.IdentifierReturns(outcome, OperationStatus.Success, OnlineRig.Candidate("1"), OnlineRig.Candidate("2"));
        var path = rig.Tagged();
        var before = File.ReadAllBytes(path);
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { SaveOnLowConfidence = true }, null, CancellationToken.None);
        Assert.Equal(status, result.Status);
        Assert.Equal(match, result.MatchStatus);
        Assert.Equal(2, result.Candidates.Count);
        Assert.Equal(before, File.ReadAllBytes(path));
        await rig.Source.DidNotReceiveWithAnyArgs().FetchIssueAsync(default!, default!, default);
    }

    [Theory]
    [InlineData(OperationStatus.RateLimited, OperationStatus.RateLimited)]
    [InlineData(OperationStatus.FetchFailed, OperationStatus.FetchFailed)]
    [InlineData(OperationStatus.Success, OperationStatus.FetchFailed)]
    public async Task AutoTagIdentifierFailureGetsAnExplicitStatus_KIREQ04(OperationStatus identifierStatus, OperationStatus expected)
    {
        using var rig = new OnlineRig();
        rig.IdentifierReturns(IdentificationOutcome.Failed, identifierStatus);
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task AutoTagFetchFailureAfterIdentificationWritesNothing_SRC02()
    {
        using var rig = new OnlineRig();
        rig.Source.FetchIssueAsync("1001", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns<GenericMetadata?>(_ => throw new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "boom"));
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        var before = File.ReadAllBytes(path);
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { ClearExistingTags = true }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, result.Status);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task AutoTagReadOnlyFileIsSkippedAndReported_GD15()
    {
        using var rig = new OnlineRig(readOnlyRoot: true);
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        await rig.Identifier.DidNotReceiveWithAnyArgs().IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagReadFailureIsReported_GD14()
    {
        using var rig = new OnlineRig();
        var path = rig.Harness.P("broken.cbz");
        File.WriteAllText(path, "garbage");
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains(path, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoTagUnreadableTagsAbortWithoutClearButNotWithClear()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Harness.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"));
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        var cleared = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { ClearExistingTags = true, UseFilename = FilenameUse.Never }, null, CancellationToken.None);
        // No searchable metadata at all: a clear NoMatch, never a crash.
        Assert.Equal(OperationStatus.NoMatch, cleared.Status);
    }

    [Fact]
    public async Task AutoTagSkipExistingTags()
    {
        using var rig = new OnlineRig();
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { SkipExistingTags = true }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("existing-tags", result.Detail);
    }

    [Fact]
    public async Task AutoTagFixedIssueIdSkipsIdentification()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online(id: "777"));
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { IssueId = "777" }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("777", result.IssueId);
        await rig.Identifier.DidNotReceiveWithAnyArgs().IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagStoredIssueIdIsReused_233()
    {
        using var rig = new OnlineRig();
        rig.Source.FindIssueId(Arg.Any<GenericMetadata>()).Returns("555");
        rig.SourceReturns(OnlineRig.Online(id: "555"));
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), new AutoTagOptions(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("555", result.IssueId);
        await rig.Identifier.DidNotReceiveWithAnyArgs().IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagStoredIssueIdIsIgnoredWhenDisabledOrForFixedVolumes()
    {
        using var rig = new OnlineRig();
        rig.Source.FindIssueId(Arg.Any<GenericMetadata>()).Returns("555");
        rig.IdentifierReturns(IdentificationOutcome.NoMatches);
        await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), new AutoTagOptions { UseStoredIssueId = false }, null, CancellationToken.None);
        await rig.Service.AutoTagFileAsync(rig.Tagged("b.cbz"), rig.Context(), new AutoTagOptions { Scope = IdentificationScope.FixedVolumes, VolumeIds = ["4605"] }, null, CancellationToken.None);
        await rig.Identifier.ReceivedWithAnyArgs(2).IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagSearchTermsAreACopy_SRC01()
    {
        using var rig = new OnlineRig();
        GenericMetadata? seen = null;
        IdentificationHints? seenHints = null;
        rig.Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Do<GenericMetadata>(m => seen = m), Arg.Do<IdentificationHints>(h => seenHints = h), Arg.Any<IdentifierOptions>(),
                Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentificationResult { Outcome = IdentificationOutcome.NoMatches, Status = OperationStatus.NoMatch });
        var hints = new IdentificationHints { UseYear = false, AssumeIssueOne = true, SeriesOverride = "Override", IgnoreLeadingNumbers = true };
        var path = rig.Tagged(series: "100 Bullets");
        await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { Hints = hints }, null, CancellationToken.None);
        Assert.NotNull(seen);
        Assert.Equal("100 Bullets", seen.Series); // hints are passed separately, the terms are not pre-mangled
        Assert.Equal("Override", seenHints!.SeriesOverride);
        Assert.False(seenHints.UseYear);
        Assert.Contains("<Series>100 Bullets</Series>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoTagMarksSeriesFromFilename_GD25()
    {
        using var rig = new OnlineRig();
        rig.Harness.Parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>())
            .Returns(new GenericMetadata { Series = "01 Batman", Issue = "3" });
        IdentificationHints? seenHints = null;
        rig.Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Do<IdentificationHints>(h => seenHints = h), Arg.Any<IdentifierOptions>(),
                Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentificationResult { Outcome = IdentificationOutcome.NoMatches, Status = OperationStatus.NoMatch });
        var path = rig.Harness.BuildZip("01 Batman 003.cbz");
        await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.True(seenHints!.SeriesFromFilename);

        var path2 = rig.Tagged("tagged.cbz");
        await rig.Service.AutoTagFileAsync(path2, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.False(seenHints.SeriesFromFilename);
    }

    [Fact]
    public async Task AutoTagNoSearchableMetadataIsNoMatch()
    {
        using var rig = new OnlineRig();
        rig.Harness.Parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>()).Returns(new GenericMetadata());
        var result = await rig.Service.AutoTagFileAsync(rig.Harness.BuildZip("x.cbz"), rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.NoMatch, result.Status);
        Assert.Equal(MatchStatus.NoMatch, result.MatchStatus);
        await rig.Identifier.DidNotReceiveWithAnyArgs().IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagFixedVolumesUsesFolderAssignmentThenGlobalThenAuto()
    {
        using var rig = new OnlineRig();
        rig.IdentifierReturns(IdentificationOutcome.NoMatches);
        var sub = Path.Combine(rig.Harness.Root, "Saga");
        Directory.CreateDirectory(sub);
        var inSub = Path.Combine(sub, "a.cbz");
        File.Copy(rig.Tagged("seed.cbz"), inSub);
        var atRoot = rig.Tagged("b.cbz");
        var loc = rig.Harness.Policy.ToLocation(sub)!;
        var folderKey = loc.RootName.ToUpperInvariant() + ":/" + (OperatingSystem.IsWindows() ? loc.RelativePath.ToUpperInvariant() : loc.RelativePath);
        var options = new AutoTagOptions
        {
            Scope = IdentificationScope.FixedVolumes,
            VolumeIds = ["1"],
            FolderVolumeIds = new Dictionary<string, IReadOnlyList<string>> { [folderKey] = ["10", "11"] },
        };
        await rig.Service.AutoTagFileAsync(inSub, rig.Context(), options, null, CancellationToken.None);
        var first = rig.LastIdentifierOptions();
        Assert.Equal(IdentificationScope.FixedVolumes, first.Scope);
        Assert.Equal(["10", "11"], first.VolumeIds);

        rig.Identifier.ClearReceivedCalls();
        await rig.Service.AutoTagFileAsync(atRoot, rig.Context(), options, null, CancellationToken.None);
        Assert.Equal(["1"], rig.LastIdentifierOptions().VolumeIds);

        rig.Identifier.ClearReceivedCalls();
        await rig.Service.AutoTagFileAsync(atRoot, rig.Context(), options with { VolumeIds = [], FolderVolumeIds = new Dictionary<string, IReadOnlyList<string>>() }, null, CancellationToken.None);
        var auto = rig.LastIdentifierOptions();
        Assert.Equal(IdentificationScope.Auto, auto.Scope);
        Assert.Empty(auto.VolumeIds);
    }

    [Fact]
    public async Task AutoTagFromExistingTagsIsPassedToTheIdentifier()
    {
        using var rig = new OnlineRig();
        rig.IdentifierReturns(IdentificationOutcome.NoMatches);
        await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { Scope = IdentificationScope.FromExistingTags, RequireCoverConfirmation = false, CompareAllCoversWhenNoNumber = true }, null, CancellationToken.None);
        var o = rig.LastIdentifierOptions();
        Assert.Equal(IdentificationScope.FromExistingTags, o.Scope);
        Assert.False(o.RequireCoverConfirmation);
        Assert.True(o.CompareAllCoversWhenNoNumber);
        Assert.Equal("comicvine", o.SourceId);
    }

    [Fact]
    public async Task AutoTagThresholdOverrideAndRefreshAreForwarded()
    {
        using var rig = new OnlineRig();
        rig.IdentifierReturns(IdentificationOutcome.NoMatches);
        await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { SeriesMatchIdentifyThreshold = 77, RefreshCache = true }, null, CancellationToken.None);
        var o = rig.LastIdentifierOptions();
        Assert.Equal(77, o.SeriesMatchIdentifyThreshold);
        Assert.True(o.RefreshCache);
    }

    [Fact]
    public async Task AutoTagQuickTagMatchSkipsIdentifier()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online(id: "9"));
        rig.QuickTag.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<QuickTagSettings>(), "comicvine", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new QuickTagOutcome { Status = QuickTagStatus.Matched, MatchedIssueId = "9" });
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { UseQuickTag = true }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("9", result.IssueId);
        await rig.Identifier.DidNotReceiveWithAnyArgs().IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagQuickTagNeedsSelectionIsMultipleMatches()
    {
        using var rig = new OnlineRig();
        var candidate = new QuickTagCandidate("comicvine", "1", [], 3, 80, false, true, null);
        rig.QuickTag.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<QuickTagSettings>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new QuickTagOutcome { Status = QuickTagStatus.NeedsSelection, Candidates = [candidate] });
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { UseQuickTag = true }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.MultipleMatches, result.Status);
        Assert.Single(result.QuickTagCandidates);
    }

    [Fact]
    public async Task AutoTagQuickTagFailureFallsBackToIdentifier()
    {
        using var rig = new OnlineRig();
        rig.IdentifierReturns(IdentificationOutcome.NoMatches);
        rig.QuickTag.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<QuickTagSettings>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<QuickTagOutcome>(_ => throw new InvalidOperationException("hash server down"));
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto() with { UseQuickTag = true }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.NoMatch, result.Status);
        await rig.Identifier.ReceivedWithAnyArgs(1).IdentifyAsync(default!, default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task AutoTagIdentifierExceptionIsIsolated_KIREQ03()
    {
        using var rig = new OnlineRig();
        rig.Identifier.IdentifyAsync(Arg.Any<IComicArchive>(), Arg.Any<GenericMetadata>(), Arg.Any<IdentificationHints>(), Arg.Any<IdentifierOptions>(),
                Arg.Any<IProgress<IdentifyProgress>?>(), Arg.Any<IProgress<RateLimitWait>?>(), Arg.Any<CancellationToken>())
            .Returns<IdentificationResult>(_ => throw new InvalidOperationException("kaboom"));
        var path = rig.Tagged();
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, result.Status);
        Assert.Contains(path, result.Message, StringComparison.Ordinal);
        Assert.Contains("kaboom", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoTagCancellationThrows()
    {
        using var rig = new OnlineRig();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto(), null, cts.Token));
    }

    [Fact]
    public async Task AutoTagDryRunDoesNotWrite()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        var before = File.ReadAllBytes(path);
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context() with { DryRun = true }, Auto(), null, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task AutoTagReportsProgressAndLog()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var lines = new List<AutoTagFileProgress>();
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(), Auto(), new Progress<AutoTagFileProgress>(lines.Add), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains("Save complete", result.Log);
    }

    [Fact]
    public async Task AutoTagMissingSourceIsFetchFailed()
    {
        using var rig = new OnlineRig();
        var settings = new AppSettings();
        settings.Sources.Source = "gone";
        var result = await rig.Service.AutoTagFileAsync(rig.Tagged(), rig.Context(settings), Auto(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.FetchFailed, result.Status);
        Assert.Contains("gone", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoTagWritesAllWriteFormatsAndUserEditsLast()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(OnlineRig.Online());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var edits = new MetadataPatch { Values = new GenericMetadata { Title = "My title" } };
        edits.FieldsToSet.Add(MetadataField.Title);
        var path = rig.Tagged();
        var context = rig.Harness.Context(null, "cr", "cbi");
        var result = await rig.Service.AutoTagFileAsync(path, context, Auto() with { UserEdits = edits }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(["cr", "cbi"], result.FormatsWritten);
        Assert.Contains("<Title>My title</Title>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
        Assert.Contains("<Title>My title</Title>", rig.Harness.ReadEntry(path, "cbi.xml"), StringComparison.Ordinal);
    }

    // ---- pure mapping ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(IdentificationOutcome.SingleGoodMatch, false, OperationStatus.Success, MatchStatus.GoodMatch, true)]
    [InlineData(IdentificationOutcome.SingleBadCoverScore, false, OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch, false)]
    [InlineData(IdentificationOutcome.SingleBadCoverScore, true, OperationStatus.Success, MatchStatus.LowConfidenceMatch, true)]
    [InlineData(IdentificationOutcome.MultipleBadCoverScores, true, OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch, false)]
    [InlineData(IdentificationOutcome.MultipleGoodMatches, true, OperationStatus.MultipleMatches, MatchStatus.MultipleMatch, false)]
    [InlineData(IdentificationOutcome.NoMatches, false, OperationStatus.NoMatch, MatchStatus.NoMatch, false)]
    public void MappingTableSpec06_4_2(IdentificationOutcome outcome, bool saveLow, OperationStatus status, MatchStatus match, bool apply)
    {
        var (s, m, a) = TaggingService.MapIdentification(new IdentificationResult { Outcome = outcome, Status = OperationStatus.Success }, saveLow);
        Assert.Equal(status, s);
        Assert.Equal(match, m);
        Assert.Equal(apply, a);
    }
}
