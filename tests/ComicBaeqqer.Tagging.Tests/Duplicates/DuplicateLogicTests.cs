using System.Numerics;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Tagging.Tests.Duplicates;

// Pure logic: BK tree, union-find grouping, recommendation, differences, keys.
public sealed class DuplicateLogicTests
{
    private static DuplicateMember Member(string name, int? pages = 20, int w = 1000, int h = 1500, long size = 10_000, double tags = 0.5, bool readOnly = false, bool issueId = false, int day = 1, string root = "Lib", string folder = "") =>
        new()
        {
            Location = new FileLocation(root, folder.Length == 0 ? name : folder + "/" + name),
            FullPath = "/" + root + "/" + folder + "/" + name,
            Format = ArchiveFormat.Zip,
            FormatName = "CBZ",
            SizeBytes = size,
            PageCount = pages,
            Width = w,
            Height = h,
            TagCompleteness = tags,
            HasIssueId = issueId,
            ReadOnly = readOnly,
            ModifiedUtc = new DateTimeOffset(2024, 1, day, 0, 0, 0, TimeSpan.Zero),
        };

    // ---- BK tree ----

    [Fact]
    public void BkTreeMatchesBruteForceForRandomHashes()
    {
        var random = new Random(42);
        var keys = Enumerable.Range(0, 400).Select(_ => (ulong)random.NextInt64() ^ ((ulong)random.NextInt64() << 1)).ToList();
        // plant near neighbours
        for (var i = 0; i < 50; i++)
        {
            keys.Add(keys[i] ^ (1UL << random.Next(64)) ^ (1UL << random.Next(64)));
        }

        var tree = new BkTree<int>();
        for (var i = 0; i < keys.Count; i++)
        {
            tree.Add(keys[i], i);
        }

        Assert.Equal(keys.Count, tree.Count);
        foreach (var radius in new[] { 0, 1, 3, 8 })
        {
            for (var q = 0; q < 60; q++)
            {
                var expected = Enumerable.Range(0, keys.Count).Where(i => BitOperations.PopCount(keys[i] ^ keys[q]) <= radius).Order().ToList();
                var actual = tree.Query(keys[q], radius).Select(r => r.Value).Order().ToList();
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void BkTreeHandlesEmptyTreeDuplicatesAndNegativeRadius()
    {
        var tree = new BkTree<string>();
        Assert.Empty(tree.Query(5, 3));
        tree.Add(5, "a");
        tree.Add(5, "b");
        Assert.Equal(["a", "b"], tree.Query(5, 0).Select(r => r.Value).Order());
        Assert.Empty(tree.Query(5, -1));
        Assert.Equal(0, tree.Query(5, 0).First().Distance);
    }

    // ---- grouper ----

    [Fact]
    public void GrouperJoinsTransitivelyAndKeepsWeakestLinkAndAllLevels()
    {
        var grouper = new DuplicateGrouper(6);
        grouper.Link(0, 1, DuplicateLevel.IdenticalFile, 1.0);
        grouper.Link(1, 2, DuplicateLevel.SameIssue, 0.7);
        grouper.Link(4, 5, DuplicateLevel.SamePages, 0.99);

        var groups = grouper.Build();

        Assert.Equal(2, groups.Count);
        Assert.Equal([0, 1, 2], groups[0].Members);
        Assert.Equal(DuplicateLevel.IdenticalFile | DuplicateLevel.SameIssue, groups[0].Levels);
        Assert.Equal(0.7, groups[0].Confidence);
        Assert.Equal([4, 5], groups[1].Members);
        Assert.Equal(0.99, groups[1].Confidence);
    }

    [Fact]
    public void GrouperIgnoresSelfLinksAndSingletonsAndLaterEvidenceAddsLevelsOnly()
    {
        var grouper = new DuplicateGrouper(3);
        grouper.Link(1, 1, DuplicateLevel.IdenticalFile, 1);
        grouper.Link(0, 1, DuplicateLevel.SameCover, 0.6);
        grouper.Link(0, 1, DuplicateLevel.IdenticalFile, 1.0);

        var group = Assert.Single(grouper.Build());

        Assert.Equal([0, 1], group.Members);
        Assert.Equal(DuplicateLevel.SameCover | DuplicateLevel.IdenticalFile, group.Levels);
        Assert.Equal(0.6, group.Confidence);
    }

    // ---- recommendation ----

    [Fact]
    public void MorePagesAndHigherResolutionBeatEverythingByDefault()
    {
        var better = Member("better.cbz", pages: 24, w: 2000, h: 3000);
        var worse = Member("worse.cbz", pages: 20, w: 1000, h: 1500);

        var result = DuplicateRecommender.Recommend([worse, better], new DuplicateWeights());

        Assert.False(result[0].Recommended);
        Assert.True(result[1].Recommended);
        Assert.Contains(DuplicateReason.MorePages, result[1].Reasons);
        Assert.Contains(DuplicateReason.HigherResolution, result[1].Reasons);
        Assert.Empty(result[0].Reasons);
        Assert.True(result[1].Score > result[0].Score);
    }

    [Fact]
    public void WritableFormatAndTagQualityDecideWhenPagesAreEqual()
    {
        var cbr = Member("a.cbr", readOnly: true, tags: 0.9);
        var cbz = Member("b.cbz", readOnly: false, tags: 0.9);

        var result = DuplicateRecommender.Recommend([cbr, cbz], new DuplicateWeights());

        Assert.True(result[1].Recommended);
        Assert.Equal([DuplicateReason.WritableFormat], result[1].Reasons);
    }

    [Fact]
    public void WeightsAreConfigurable()
    {
        var tagged = Member("tagged.cbz", pages: 20, tags: 1.0);
        var more = Member("more.cbz", pages: 22, tags: 0.1);

        var pagesFirst = DuplicateRecommender.Recommend([tagged, more], new DuplicateWeights { Pages = 10, TagQuality = 1 });
        var tagsFirst = DuplicateRecommender.Recommend([tagged, more], new DuplicateWeights { Pages = 0, TagQuality = 10 });

        Assert.True(pagesFirst[1].Recommended);
        Assert.True(tagsFirst[0].Recommended);
        Assert.Contains(DuplicateReason.BetterTags, tagsFirst[0].Reasons);
        Assert.DoesNotContain(DuplicateReason.MorePages, tagsFirst[0].Reasons);
    }

    [Fact]
    public void ExactlyOneMemberIsRecommendedEvenOnTiesAndTheChoiceIsDeterministic()
    {
        var a = Member("a.cbz");
        var b = Member("b.cbz");

        var first = DuplicateRecommender.Recommend([a, b], new DuplicateWeights());
        var second = DuplicateRecommender.Recommend([b, a], new DuplicateWeights());

        Assert.Single(first, m => m.Recommended);
        Assert.Equal(first.Single(m => m.Recommended).FullPath, second.Single(m => m.Recommended).FullPath);
        Assert.All(first, m => Assert.Empty(m.Reasons)); // nothing is strictly better
    }

    [Fact]
    public void RecommendWorksWithoutPageCountsOrResolutionAndHandlesEmptyInput()
    {
        var a = Member("a.cbz", pages: null, w: 0, h: 0);
        var b = Member("b.cbz", pages: null, w: 0, h: 0, size: 20_000);

        var result = DuplicateRecommender.Recommend([a, b], new DuplicateWeights());

        Assert.True(result[1].Recommended);
        Assert.Contains(DuplicateReason.LargerFile, result[1].Reasons);
        Assert.Empty(DuplicateRecommender.Recommend([], new DuplicateWeights()));
    }

    [Fact]
    public void NewerFileWinsOnlyWhenDatesDiffer()
    {
        var old = Member("a.cbz", day: 1);
        var recent = Member("b.cbz", day: 20);

        var result = DuplicateRecommender.Recommend([old, recent], new DuplicateWeights());

        Assert.True(result[1].Recommended);
        Assert.Contains(DuplicateReason.Newer, result[1].Reasons);
    }

    // ---- differences ----

    [Fact]
    public void DifferencesListOnlyFieldsThatDiffer()
    {
        var a = Member("a.cbz", pages: 20, w: 1000, h: 1500, folder: "x");
        var b = Member("a.cbz", pages: 22, w: 1000, h: 1500, folder: "y");

        var differences = DuplicateRecommender.Differences([a, b]);

        Assert.Contains(DuplicateField.Pages, differences);
        Assert.Contains(DuplicateField.Folder, differences);
        Assert.DoesNotContain(DuplicateField.Name, differences);
        Assert.DoesNotContain(DuplicateField.Resolution, differences);
        Assert.DoesNotContain(DuplicateField.Format, differences);
        Assert.Empty(DuplicateRecommender.Differences([a]));
    }

    [Fact]
    public void DifferencesCompareNamesAndFoldersCaseInsensitivelyAndTagQualityInWholePercent()
    {
        var a = Member("A.CBZ", tags: 0.501, folder: "Dir");
        var b = Member("a.cbz", tags: 0.502, folder: "dir");

        var differences = DuplicateRecommender.Differences([a, b]);

        Assert.DoesNotContain(DuplicateField.Name, differences);
        Assert.DoesNotContain(DuplicateField.Folder, differences);
        Assert.DoesNotContain(DuplicateField.TagQuality, differences);
    }

    // ---- tag completeness and issue key ----

    [Fact]
    public void TagCompletenessCountsFilledFieldsAndIsZeroWithoutTags()
    {
        var empty = new IndexEntry { Location = new FileLocation("Lib", "a.cbz"), Version = new FileVersion(1, DateTime.UtcNow), HasTags = false, Series = "ignored" };
        var some = empty with { HasTags = true, Series = "Saga", Issue = "1", Year = 2012 };
        var full = some with { Title = "T", Volume = 1, Month = 3, Publisher = "Image", Language = "en", Genres = ["x"], Credits = [new ComicBaeqqer.Core.Filtering.FilterCredit("Writer", "Y")], Characters = ["c"], AgeRating = "Teen", SourceIssueId = "4000-1" };

        Assert.Equal(0, DuplicateRecommender.TagCompleteness(empty));
        Assert.Equal(3 / 13.0, DuplicateRecommender.TagCompleteness(some), 6);
        Assert.Equal(1.0, DuplicateRecommender.TagCompleteness(full), 6);
    }

    [Theory]
    [InlineData("Saga", "1", 2012, true)]
    [InlineData("", "1", 2012, false)]
    [InlineData("Saga", "", 2012, false)]
    [InlineData("Saga", "1", null, false)]
    public void IssueKeyNeedsSeriesNumberAndYear(string series, string issue, int? year, bool hasKey)
    {
        var entry = new IndexEntry { Location = new FileLocation("Lib", "a.cbz"), Version = new FileVersion(1, DateTime.UtcNow), Series = series, Issue = issue, Year = year };

        Assert.Equal(hasKey, DuplicateRecommender.IssueKey(entry) is not null);
    }

    [Fact]
    public void IssueKeyIgnoresCaseAccentsAndLeadingZeros()
    {
        IndexEntry Entry(string series, string issue) => new() { Location = new FileLocation("Lib", "a.cbz"), Version = new FileVersion(1, DateTime.UtcNow), Series = series, Issue = issue, Year = 2000 };

        Assert.Equal(DuplicateRecommender.IssueKey(Entry("Café Comics", "007")), DuplicateRecommender.IssueKey(Entry("CAFE comics", "7")));
        Assert.NotEqual(DuplicateRecommender.IssueKey(Entry("Saga", "1")), DuplicateRecommender.IssueKey(Entry("Saga", "2")));
    }

    // ---- keys ----

    [Fact]
    public void PairKeysAreOrderIndependentAndCaseFoldedOnWindows()
    {
        var a = new FileLocation("Lib", "A/x.cbz");
        var b = new FileLocation("lib", "b/y.cbz");

        Assert.Equal(DuplicateIgnoreKeys.PairKey(a, b), DuplicateIgnoreKeys.PairKey(b, a));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(DuplicateIgnoreKeys.FileKey(a), DuplicateIgnoreKeys.FileKey(new FileLocation("LIB", "a/X.CBZ")));
        }
    }

    [Fact]
    public void GroupKeyIsStableForTheSameMembersInAnyOrder()
    {
        var a = Member("a.cbz");
        var b = Member("b.cbz");

        Assert.Equal(DuplicateFinder.GroupKey([a, b]), DuplicateFinder.GroupKey([b, a]));
        Assert.NotEqual(DuplicateFinder.GroupKey([a, b]), DuplicateFinder.GroupKey([a]));
    }

    [Theory]
    [InlineData(0, 0.95)]
    [InlineData(4, 0.75)]
    [InlineData(20, 0.5)]
    public void CoverConfidenceFallsWithDistanceButNeverBelowHalf(int distance, double expected) =>
        Assert.Equal(expected, DuplicateFinder.CoverConfidence(distance), 6);
}
