using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Web.Components.Projects;
using ComicBaeqqer.Web.Services.Projects;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class ReaderCompatibilityTests
{
    private static IndexEntry Entry(string path, string? series = "Batman", int? volume = 2011, int? year = 2011, int? count = 52, bool tags = true, int kinds = IndexTagKinds.ComicInfo, string? error = null) => new()
    {
        Location = new FileLocation("Comics", path),
        Version = new FileVersion(1000, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        HasTags = tags,
        TagKinds = kinds,
        Series = series,
        Volume = volume,
        Year = year,
        IssueCount = count,
        ReadError = error,
        Issue = "1",
    };

    private static IReadOnlyList<string> Hits(CompatibilityReport report, string rule) =>
        [.. report.Results.Single(r => r.Rule.Id == rule).Hits.Select(h => h.Location.RelativePath)];

    [Fact]
    public void EveryRuleHasGermanNameAndExplanation()
    {
        Assert.Equal(7, ReaderCompatibility.Rules.Count);
        Assert.All(ReaderCompatibility.Rules, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Name));
            Assert.True(r.Explanation.Length > 20);
        });
        Assert.Equal(ReaderCompatibility.Rules.Count, ReaderCompatibility.Rules.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void CompleteFilesHaveNoFindings()
    {
        var report = ReaderCompatibility.Evaluate([Entry("A/1.cbz"), Entry("A/2.cbz")]);
        Assert.Equal(2, report.Checked);
        Assert.All(report.Results, r => Assert.Empty(r.Hits));
    }

    [Fact]
    public void MissingComicInfoIsOnlyReportedByItsOwnRule()
    {
        var report = ReaderCompatibility.Evaluate([Entry("A/1.cbz", series: null, volume: null, year: null, count: null, tags: false, kinds: 0)]);
        Assert.Equal(["A/1.cbz"], Hits(report, ReaderCompatibility.NoComicInfo));
        Assert.Empty(Hits(report, ReaderCompatibility.NoSeries));
        Assert.Empty(Hits(report, ReaderCompatibility.NoCount));
    }

    [Fact]
    public void CblOnlyTagsCountAsMissingComicInfoButUnknownKindsDoNot()
    {
        var report = ReaderCompatibility.Evaluate([
            Entry("A/cbl.cbz", kinds: IndexTagKinds.ComicBookLover),
            Entry("A/unknown.cbz", kinds: 0)]);
        Assert.Equal(["A/cbl.cbz"], Hits(report, ReaderCompatibility.NoComicInfo));
    }

    [Fact]
    public void UnreadableFilesAreSkipped()
    {
        var report = ReaderCompatibility.Evaluate([Entry("A/bad.cbz", tags: false, kinds: 0, error: "boom")]);
        Assert.Equal(0, report.Checked);
        Assert.All(report.Results, r => Assert.Empty(r.Hits));
    }

    [Fact]
    public void CountSetRuleFlagsMissingAndZeroCount()
    {
        var report = ReaderCompatibility.Evaluate([Entry("A/1.cbz", count: null), Entry("A/2.cbz", count: 0), Entry("A/3.cbz", count: 12)]);
        Assert.Equal(["A/1.cbz", "A/2.cbz"], Hits(report, ReaderCompatibility.NoCount));
    }

    [Fact]
    public void SeriesVolumeAndYearRulesFlagMissingValues()
    {
        var report = ReaderCompatibility.Evaluate([Entry("A/1.cbz", series: " "), Entry("A/2.cbz", volume: null), Entry("A/3.cbz", year: null)]);
        Assert.Equal(["A/1.cbz"], Hits(report, ReaderCompatibility.NoSeries));
        Assert.Equal(["A/2.cbz"], Hits(report, ReaderCompatibility.NoVolume));
        Assert.Equal(["A/3.cbz"], Hits(report, ReaderCompatibility.NoYear));
    }

    [Fact]
    public void SeriesSpellingRuleFlagsGroupsWithDifferentSpellingInOneFolder()
    {
        var report = ReaderCompatibility.Evaluate([
            Entry("A/1.cbz", series: "Spider-Man"),
            Entry("A/2.cbz", series: "spider-man"),
            Entry("A/3.cbz", series: "Other"),
            Entry("B/4.cbz", series: "Spider-Man"),
            Entry("B/5.cbz", series: "Spider-Man")]);
        Assert.Equal(["A/1.cbz", "A/2.cbz"], Hits(report, ReaderCompatibility.SeriesSpelling));
    }

    [Fact]
    public void SeriesInDifferentFoldersAreNotCompared()
    {
        var report = ReaderCompatibility.Evaluate([Entry("A/1.cbz", series: "Spider-Man"), Entry("B/1.cbz", series: "spider-man")]);
        Assert.Empty(Hits(report, ReaderCompatibility.SeriesSpelling));
    }

    [Fact]
    public void VolumeMixedRuleFlagsDifferentOrPartlyMissingVolumes()
    {
        var report = ReaderCompatibility.Evaluate([
            Entry("A/1.cbz", volume: 2011),
            Entry("A/2.cbz", volume: 2016),
            Entry("B/1.cbz", volume: 2011),
            Entry("B/2.cbz", volume: null),
            Entry("C/1.cbz", volume: 1),
            Entry("C/2.cbz", volume: 1)]);
        Assert.Equal(["A/1.cbz", "A/2.cbz", "B/1.cbz", "B/2.cbz"], Hits(report, ReaderCompatibility.VolumeMixed).Order().ToList());
    }
}

public sealed class QualityHistoryChartLogicTests
{
    private static QualityWeek Week(int day, int any, int total, int? noYear = null)
    {
        var counts = new Dictionary<string, int> { [QualitySnapshots.AnyProblem] = any };
        if (noYear is { } n)
        {
            counts["no-year"] = n;
        }

        return new QualityWeek(new DateOnly(2026, 1, day), counts, total);
    }

    [Fact]
    public void SeriesUsesAnyProblemByDefaultAndSkipsWeeksWithoutTheCheck()
    {
        var weeks = new[] { Week(5, 10, 100), Week(12, 8, 100, noYear: 3), Week(19, 4, 110, noYear: 1) };
        Assert.Equal([10, 8, 4], QualityHistoryChart.Series(weeks, null).Select(p => p.Count));
        Assert.Equal([3, 1], QualityHistoryChart.Series(weeks, "no-year").Select(p => p.Count));
    }
}

public sealed class QualityHistoryRecordingTests : IDisposable
{
    private readonly ProjectTestEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public async Task RecordSnapshotStoresEveryCheckTheTotalAndTheProblemFileCount()
    {
        var evaluator = NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Projects.ISmartProjectEvaluator>();
        evaluator.CountAsync(NSubstitute.Arg.Any<ComicBaeqqer.Core.Filtering.SmartProjectDefinition>(), null, NSubstitute.Arg.Any<CancellationToken>()).Returns(7);
        var snapshots = NSubstitute.Substitute.For<IQualitySnapshotStore>();
        var dashboard = new QualityDashboard(evaluator, NSubstitute.Substitute.For<IMetadataIndex>(), _env.Policy,
            NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Projects.IProjectStore>(), NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Projects.ISmartProjectService>(), snapshots);
        var now = new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);

        Assert.True(await dashboard.RecordSnapshotAsync(now, Xunit.TestContext.Current.CancellationToken));

        await snapshots.Received(1).RecordAsync(
            now,
            NSubstitute.Arg.Is<IReadOnlyDictionary<string, int>>(c => c.Count == ComicBaeqqer.Core.Filtering.FilterPresets.All.Count + 1 && c[QualitySnapshots.AnyProblem] == 7 && c["no-year"] == 7),
            7,
            NSubstitute.Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithoutSnapshotStoreNothingIsRecordedAndHistoryIsEmpty()
    {
        var dashboard = new QualityDashboard(NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Projects.ISmartProjectEvaluator>(), NSubstitute.Substitute.For<IMetadataIndex>(), _env.Policy,
            NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Projects.IProjectStore>(), NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Projects.ISmartProjectService>());
        Assert.False(await dashboard.RecordSnapshotAsync(DateTimeOffset.UtcNow, Xunit.TestContext.Current.CancellationToken));
        Assert.Empty(await dashboard.GetHistoryAsync(10, Xunit.TestContext.Current.CancellationToken));
    }
}
