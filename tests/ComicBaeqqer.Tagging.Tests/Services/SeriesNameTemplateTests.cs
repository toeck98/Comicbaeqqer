#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Volumes;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Plan 09 section 9.2: series name template on auto-tag / apply match.
public sealed class SeriesNameTemplateTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(" (DE)", "{series} (DE)")]
    [InlineData("{series} [{publisher}]", "{series} [{publisher}]")]
    public void NormalizeHandlesShortFormAndFullTemplates(string? input, string? expected) =>
        Assert.Equal(expected, SeriesNameTemplate.Normalize(input));

    [Fact]
    public void ValidateRejectsMissingSeriesSyntaxErrorsAndUnknownFields()
    {
        Assert.Null(SeriesNameTemplate.Validate(""));
        Assert.Null(SeriesNameTemplate.Validate(" (DE)"));
        Assert.Null(SeriesNameTemplate.Validate("{series} ({volume_start_year})"));
        Assert.NotNull(SeriesNameTemplate.Validate("[{publisher}]"));
        Assert.NotNull(SeriesNameTemplate.Validate("{series"));
        Assert.NotNull(SeriesNameTemplate.Validate("{series} {nonexistent_field}"));
    }

    [Fact]
    public void ApplyAppendsRendersVariablesAndKeepsUnrelatedNames()
    {
        var md = new GenericMetadata { Publisher = "Panini", Series = "Spider-Man" };
        Assert.Equal("Spider-Man (DE)", SeriesNameTemplate.Apply(" (DE)", "Spider-Man", md, null));
        Assert.Equal("Spider-Man [Panini]", SeriesNameTemplate.Apply("{series} [{publisher}]", "Spider-Man", md, null));
        Assert.Equal("Spider-Man (2011)", SeriesNameTemplate.Apply("{series} ({volume_start_year})", "Spider-Man", md, 2011));
        Assert.Equal("Spider-Man", SeriesNameTemplate.Apply("", "Spider-Man", md, null));
        Assert.Equal("Spider-Man", SeriesNameTemplate.Apply("{series}", "Spider-Man", md, null));
        Assert.Equal("Spider-Man", SeriesNameTemplate.Apply("[{publisher}]", "Spider-Man", md, null)); // invalid -> unchanged
        Assert.Null(SeriesNameTemplate.Apply(" (DE)", null, md, null));
    }

    [Fact]
    public void ApplyDoesNotAppendTwice()
    {
        var md = new GenericMetadata { Publisher = "Panini" };
        Assert.Equal("Spider-Man (DE)", SeriesNameTemplate.Apply(" (DE)", "Spider-Man (DE)", md, null));
        Assert.Equal("Spider-Man [Panini]", SeriesNameTemplate.Apply("{series} [{publisher}]", "Spider-Man [Panini]", md, null));
        Assert.Equal("Spider-Man (2011)", SeriesNameTemplate.Apply("{series} ({volume_start_year})", "Spider-Man (2011)", md, 2011));
    }

    [Fact]
    public void StripRemovesTheAdditionOnlyWhenTheShapeMatches()
    {
        Assert.Equal("Spider-Man", SeriesNameTemplate.Strip(" (DE)", "Spider-Man (DE)"));
        Assert.Null(SeriesNameTemplate.Strip(" (DE)", "Spider-Man"));
        Assert.Null(SeriesNameTemplate.Strip(" (DE)", "Spider-Man (EN)"));
        Assert.Equal("X-Men", SeriesNameTemplate.Strip("{series} [{publisher}]", "X-Men [Marvel Comics]"));
        Assert.Equal("X-Men", SeriesNameTemplate.Strip("{series} ({volume_start_year})", "X-Men (1991)"));
        Assert.Null(SeriesNameTemplate.Strip("", "X-Men (1991)"));
        Assert.Equal("Name (x)", SeriesNameTemplate.Strip(" (DE)", "Name (x) (DE)"));
    }

    [Fact]
    public void StripAnyTriesTheTemplatesInOrderAndIgnoresBlankOnes()
    {
        Assert.Equal("Saga", SeriesNameTemplate.StripAny(["", null, " (EN)", " (DE)"], "Saga (DE)"));
        Assert.Equal("Saga (FR)", SeriesNameTemplate.StripAny([" (DE)"], "Saga (FR)"));
        Assert.Equal("Saga", SeriesNameTemplate.StripAny(["{series}"], "Saga"));
    }

    [Fact]
    public void UsesStartYearDetectsTheVariable()
    {
        Assert.True(SeriesNameTemplate.UsesStartYear("{series} ({volume_start_year})"));
        Assert.False(SeriesNameTemplate.UsesStartYear(" (DE)"));
        Assert.False(SeriesNameTemplate.UsesStartYear(""));
    }

    // ---- service integration -------------------------------------------------------------------------------------

    private static AutoTagOptions Auto() => new() { UseStoredIssueId = false };

    private static GenericMetadata CvIssue() => new()
    {
        Series = "Saga", Issue = "1", IssueId = "1001", SeriesId = "55", Publisher = "Image", DataOrigin = new MetadataOrigin("comicvine", "Comic Vine"),
    };

    [Fact]
    public async Task AutoTagAppendsTheTemplateAndLogsNothingElse()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        var result = await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { SeriesNameTemplate = " (DE)" }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(" (DE)", result.SeriesNameTemplate);
        Assert.Contains("<Series>Saga (DE)</Series>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoTagWithoutTemplateLeavesTheName()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);
        Assert.Contains("<Series>Saga</Series>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsTemplateIsUsedAndTheOptionOverridesIt()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var settings = new AppSettings();
        settings.AutoTag.SeriesNameTemplate = "{series} [{publisher}]";
        var path = rig.Tagged("a.cbz");
        await rig.Service.AutoTagFileAsync(path, rig.Context(settings), Auto(), null, CancellationToken.None);
        Assert.Contains("<Series>Saga [Image]</Series>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);

        var other = rig.Tagged("b.cbz");
        await rig.Service.AutoTagFileAsync(other, rig.Context(settings), Auto() with { SeriesNameTemplate = "" }, null, CancellationToken.None);
        Assert.Contains("<Series>Saga</Series>", rig.Harness.ReadEntry(other, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondRunStripsTheAdditionBeforeSearchingAndDoesNotAppendTwice()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged();
        var options = Auto() with { SeriesNameTemplate = " (DE)" };
        await rig.Service.AutoTagFileAsync(path, rig.Context(), options, null, CancellationToken.None);
        rig.Identifier.ClearReceivedCalls();

        var second = await rig.Service.AutoTagFileAsync(path, rig.Context(), options, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, second.Status);
        var terms = (GenericMetadata)rig.Identifier.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IIssueIdentifier.IdentifyAsync)).GetArguments()[1]!;
        Assert.Equal("Saga", terms.Series);
        var xml = rig.Harness.ReadEntry(path, "ComicInfo.xml");
        Assert.Contains("<Series>Saga (DE)</Series>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("(DE) (DE)", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RememberedTemplateIsStrippedEvenWhenTheCurrentTemplateIsEmpty()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged("c.cbz", "Saga (DE)");
        await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto() with { SeriesNameTemplate = "", SeriesNameStripTemplates = [" (DE)"] }, null, CancellationToken.None);
        var terms = (GenericMetadata)rig.Identifier.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IIssueIdentifier.IdentifyAsync)).GetArguments()[1]!;
        Assert.Equal("Saga", terms.Series);
    }

    [Theory]
    [InlineData("Saga (TPB)")]
    [InlineData("Saga (One-Shot)")]
    [InlineData("Saga (Annual)")]
    [InlineData("Saga (TPB) (Digital)")]
    [InlineData("Saga (Digital)")]
    public async Task FormatSuffixesOfTheLibraryFilingAreStrippedBeforeSearching(string seriesTag)
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var path = rig.Tagged("d.cbz", seriesTag);

        await rig.Service.AutoTagFileAsync(path, rig.Context(), Auto(), null, CancellationToken.None);

        var terms = (GenericMetadata)rig.Identifier.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IIssueIdentifier.IdentifyAsync)).GetArguments()[1]!;
        Assert.Equal("Saga", terms.Series);
    }

    [Fact]
    public async Task CustomFormatSuffixTextsAreStrippedBeforeSearchingToo()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var settings = new AppSettings();
        settings.Library.SuffixTpb = "[Sammelband]";
        var path = rig.Tagged("e.cbz", "Saga [Sammelband]");

        await rig.Service.AutoTagFileAsync(path, rig.Context(settings), Auto(), null, CancellationToken.None);

        var terms = (GenericMetadata)rig.Identifier.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IIssueIdentifier.IdentifyAsync)).GetArguments()[1]!;
        Assert.Equal("Saga", terms.Series);
    }

    [Fact]
    public async Task FolderTemplateOverridesTheOption()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));
        var sub = Path.Combine(rig.Harness.Root, "Deutsch");
        Directory.CreateDirectory(sub);
        var inSub = Path.Combine(sub, "a.cbz");
        File.Copy(rig.Tagged("seed.cbz"), inSub);
        var loc = rig.Harness.Policy.ToLocation(sub)!;
        var folderKey = loc.RootName.ToUpperInvariant() + ":/" + (OperatingSystem.IsWindows() ? loc.RelativePath.ToUpperInvariant() : loc.RelativePath);
        var options = Auto() with { SeriesNameTemplate = "", FolderSeriesNameTemplates = new Dictionary<string, string> { [folderKey] = " (DE)" } };
        await rig.Service.AutoTagFileAsync(inSub, rig.Context(), options, null, CancellationToken.None);
        Assert.Contains("<Series>Saga (DE)</Series>", rig.Harness.ReadEntry(inSub, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyMatchAndFetchAndMergeUseTheTemplate()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        var merged = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { SeriesNameTemplate = "{series} [{publisher}]" }, CancellationToken.None);
        Assert.Equal("Saga [Image]", merged.Metadata!.Series);

        var path = rig.Tagged();
        var applied = await rig.Service.ApplyMatchAsync(path, new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { SeriesNameTemplate = " (DE)" }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, applied.Status);
        Assert.Contains("<Series>Saga (DE)</Series>", rig.Harness.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartYearVariableFetchesTheSeries()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        rig.Source.FetchSeriesAsync("55", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new ComicSeries { Id = "55", Name = "Saga", StartYear = 2012 });
        var merged = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { SeriesNameTemplate = "{series} ({volume_start_year})" }, CancellationToken.None);
        Assert.Equal("Saga (2012)", merged.Metadata!.Series);
    }

    [Fact]
    public async Task UserEditedSeriesWinsOverTheTemplateAndInvalidTemplatesAreIgnored()
    {
        using var rig = new OnlineRig();
        rig.SourceReturns(CvIssue());
        var edits = new MetadataPatch { Values = new GenericMetadata { Series = "Mine" } };
        edits.FieldsToSet.Add(MetadataField.Series);
        var edited = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { SeriesNameTemplate = " (DE)", UserEdits = edits }, CancellationToken.None);
        Assert.Equal("Mine", edited.Metadata!.Series);

        var invalid = await rig.Service.FetchAndMergeAsync(new GenericMetadata(), new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions { SeriesNameTemplate = "{series" }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, invalid.Status);
        Assert.Equal("Saga", invalid.Metadata!.Series);
    }

    // ---- store ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task StoreRoundTripsOverwritesAndDeletes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbq-s1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var paths = new ComicBaeqqer.Core.Configuration.AppPaths(dir, dir);
            paths.EnsureCreated();
            var db = new AppDatabase(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppDatabase>.Instance);
            var store = new SeriesTemplateStore(db, TimeProvider.System);
            Assert.Null(await store.GetAsync(VolumeAssignmentScope.Folder, "Root:/Comics/DE", CancellationToken.None));
            await store.SetAsync(VolumeAssignmentScope.Folder, "Root:/Comics/DE", " (DE)", CancellationToken.None);
            await store.SetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString("D"), "{series} [{publisher}]", CancellationToken.None);
            Assert.Equal(" (DE)", await store.GetAsync(VolumeAssignmentScope.Folder, "root:/Comics/DE", CancellationToken.None));
            var many = await store.GetManyAsync(VolumeAssignmentScope.Folder, ["Root:/Comics/DE", "Root:/Other"], CancellationToken.None);
            Assert.Equal([" (DE)"], many.Values);
            Assert.Equal("{series} [{publisher}]", await store.GetAsync(VolumeAssignmentScope.Project, Guid.Empty.ToString("D"), CancellationToken.None));
            await store.SetAsync(VolumeAssignmentScope.Folder, "Root:/Comics/DE", " (GER)", CancellationToken.None);
            Assert.Equal(" (GER)", await store.GetAsync(VolumeAssignmentScope.Folder, "Root:/Comics/DE", CancellationToken.None));
            await store.SetAsync(VolumeAssignmentScope.Folder, "Root:/Comics/DE", "", CancellationToken.None);
            Assert.Null(await store.GetAsync(VolumeAssignmentScope.Folder, "Root:/Comics/DE", CancellationToken.None));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }
}
