#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.Tests.ImageCleanup;

namespace ComicBaeqqer.Tagging.Tests.Duplicates;

// Plan 07 7.11: the four detection levels with real archives and generated images.
public sealed class DuplicateFinderTests
{
    private static DuplicateOptions Levels(DuplicateLevel levels, int coverDistance = 4) => new() { Levels = levels, CoverDistance = coverDistance };

    [Fact]
    public async Task Level1_IdenticalFilesFormOneGroupWithFullConfidence()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(3, 10));
        var b = Path.Combine(Path.GetDirectoryName(a)!, "copy of a.cbz");
        File.Copy(a, b);
        var other = rig.Zip("other.cbz", DuplicateRig.Pages(3, 500));

        var result = await rig.FindAsync([a, b, other], Levels(DuplicateLevel.IdenticalFile));

        var group = Assert.Single(result.Groups);
        Assert.Equal(DuplicateLevel.IdenticalFile, group.Levels);
        Assert.Equal(1.0, group.Confidence);
        Assert.Equal(new[] { a, b }.Order(), group.Members.Select(m => m.FullPath).Order());
        Assert.False(result.Cancelled);
        Assert.Equal(3, result.FilesExamined);
    }

    [Fact]
    public async Task Level1_SameSizeButDifferentContentIsNotAGroup()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", [[1, 2, 3, 4]]);
        var b = rig.Zip("b.cbz", [[1, 2, 3, 5]]);

        var result = await rig.FindAsync([a, b], Levels(DuplicateLevel.IdenticalFile));

        Assert.Empty(result.Groups);
    }

    [Fact]
    public async Task Level2_SamePagesInAnotherContainerAreFoundEvenWithOtherNamesAndExtraEntries()
    {
        using var rig = new DuplicateRig();
        var pages = DuplicateRig.Pages(4, 20);
        var a = rig.Zip("a.cbz", pages);
        var b = rig.Zip("b scan.cbz", pages, comicInfo: "<ComicInfo><Series>X</Series></ComicInfo>", pageNames: ["p1.png", "p2.png", "p3.png", "p4.png"]);

        var result = await rig.FindAsync([a, b], Levels(DuplicateLevel.IdenticalFile | DuplicateLevel.SamePages));

        var group = Assert.Single(result.Groups);
        Assert.Equal(DuplicateLevel.SamePages, group.Levels);
        Assert.Equal(0.99, group.Confidence);
        Assert.Equal(2, group.Members.Count);
    }

    [Fact]
    public async Task Level2_DifferentPageOrderOrContentIsNoDuplicate()
    {
        using var rig = new DuplicateRig();
        var pages = DuplicateRig.Pages(3, 30);
        var a = rig.Zip("a.cbz", pages);
        var reordered = rig.Zip("b.cbz", [pages[1], pages[0], pages[2]]);
        var different = rig.Zip("c.cbz", [pages[0], pages[1], CleanupRig.Image(999)]);

        var result = await rig.FindAsync([a, reordered, different], Levels(DuplicateLevel.SamePages));

        Assert.Empty(result.Groups);
    }

    [Fact]
    public async Task Level3_SameComicVineIdGroupsDifferentScans()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(3, 40));
        var b = rig.Zip("b.cbz", DuplicateRig.Pages(5, 80));
        var c = rig.Zip("c.cbz", DuplicateRig.Pages(2, 120));
        rig.Index.Register(a, "Saga", "1", 2012, issueId: "4000-1");
        rig.Index.Register(b, null, null, null, issueId: "4000-1");
        rig.Index.Register(c, "Saga", "2", 2012, issueId: "4000-2");

        var result = await rig.FindAsync([a, b, c], Levels(DuplicateLevel.SameIssue));

        var group = Assert.Single(result.Groups);
        Assert.Equal(0.9, group.Confidence);
        Assert.Equal(new[] { a, b }.Order(), group.Members.Select(m => m.FullPath).Order());
    }

    [Fact]
    public async Task Level3_SeriesNumberYearMatchesNormalisedAndNeedsAllThreeParts()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 40));
        var b = rig.Zip("b.cbz", DuplicateRig.Pages(2, 60));
        var noYear = rig.Zip("c.cbz", DuplicateRig.Pages(2, 80));
        var otherYear = rig.Zip("d.cbz", DuplicateRig.Pages(2, 100));
        rig.Index.Register(a, "The Amazing Spider-Man", "001", 1963);
        rig.Index.Register(b, "the amazing spider-man", "1", 1963);
        rig.Index.Register(noYear, "The Amazing Spider-Man", "1", null);
        rig.Index.Register(otherYear, "The Amazing Spider-Man", "1", 1999);

        var result = await rig.FindAsync([a, b, noYear, otherYear], Levels(DuplicateLevel.SameIssue));

        var group = Assert.Single(result.Groups);
        Assert.Equal(0.7, group.Confidence);
        Assert.Equal(new[] { a, b }.Order(), group.Members.Select(m => m.FullPath).Order());
    }

    [Fact]
    public async Task Level3_DifferentExplicitIdsAreNotJoinedBySeriesKey()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 40));
        var b = rig.Zip("b.cbz", DuplicateRig.Pages(2, 60));
        rig.Index.Register(a, "Saga", "1", 2012, issueId: "4000-1");
        rig.Index.Register(b, "Saga", "1", 2012, issueId: "4000-9"); // variant cover edition

        var result = await rig.FindAsync([a, b], Levels(DuplicateLevel.SameIssue));

        Assert.Empty(result.Groups);
    }

    [Fact]
    public async Task Level4_SameCoverInOtherResolutionIsFoundOnlyWhenEnabled()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", [CleanupRig.Image(7, 200, 300), .. DuplicateRig.Pages(2, 300)]);
        var b = rig.Zip("b.cbz", [CleanupRig.Image(7, 400, 600), .. DuplicateRig.Pages(3, 700)]);
        var c = rig.Zip("c.cbz", [CleanupRig.Image(8, 200, 300), .. DuplicateRig.Pages(2, 900)]);

        var without = await rig.FindAsync([a, b, c]);
        var with = await rig.FindAsync([a, b, c], Levels(DuplicateLevel.SameCover));

        Assert.Empty(without.Groups);
        var group = Assert.Single(with.Groups);
        Assert.Equal(DuplicateLevel.SameCover, group.Levels);
        Assert.InRange(group.Confidence, 0.5, 0.95);
        Assert.Equal(new[] { a, b }.Order(), group.Members.Select(m => m.FullPath).Order());
    }

    [Fact]
    public async Task Level4_ThresholdZeroDemandsIdenticalHashes()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", [CleanupRig.Image(7, 200, 300)]);
        var b = rig.Zip("b.cbz", [CleanupRig.Image(7, 200, 300)]);
        var c = rig.Zip("c.cbz", [CleanupRig.Image(11, 200, 300)]);

        var result = await rig.FindAsync([a, b, c], Levels(DuplicateLevel.SameCover, 0));

        var group = Assert.Single(result.Groups);
        Assert.Equal(DuplicateFinder.CoverConfidence(0), group.Confidence);
    }

    [Fact]
    public async Task GroupsChainAcrossLevelsAndKeepTheWeakestLink()
    {
        using var rig = new DuplicateRig();
        var pages = DuplicateRig.Pages(3, 50);
        var a = rig.Zip("a.cbz", pages);
        var b = rig.Zip("b.cbz", pages, comicInfo: "<ComicInfo/>");
        var c = rig.Zip("c.cbz", DuplicateRig.Pages(4, 150));
        rig.Index.Register(b, "Saga", "3", 2013);
        rig.Index.Register(c, "Saga", "3", 2013);

        var result = await rig.FindAsync([a, b, c], Levels(DuplicateLevel.SamePages | DuplicateLevel.SameIssue));

        var group = Assert.Single(result.Groups);
        Assert.Equal(3, group.Members.Count);
        Assert.Equal(DuplicateLevel.SamePages | DuplicateLevel.SameIssue, group.Levels);
        Assert.Equal(0.7, group.Confidence);
    }

    [Fact]
    public async Task IgnoredPairsAreNotShownAgainUnlessRequested()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 40));
        var b = Path.Combine(Path.GetDirectoryName(a)!, "b.cbz");
        File.Copy(a, b);
        await rig.Finder.MarkNotDuplicateAsync([a, b], "tester", CancellationToken.None);

        var hidden = await rig.FindAsync([a, b]);
        var shown = await rig.FindAsync([a, b], new DuplicateOptions { IncludeIgnored = true });

        Assert.Empty(hidden.Groups);
        Assert.Single(shown.Groups);
    }

    [Fact]
    public async Task MembersCarryTheSideBySideDataAndDifferencesAreMarked()
    {
        using var rig = new DuplicateRig();
        var small = rig.Zip("small.cbz", [CleanupRig.Image(1, 200, 300), .. DuplicateRig.Pages(2, 2)]);
        var big = rig.Zip("big.cbz", [CleanupRig.Image(1, 200, 300), .. DuplicateRig.Pages(2, 2), CleanupRig.Image(77, 400, 600)]);
        rig.Index.Register(small, "Saga", "1", 2012, issueId: "4000-1");
        rig.Index.Register(big, "Saga", "1", 2012, issueId: "4000-1");

        var result = await rig.FindAsync([small, big], Levels(DuplicateLevel.SameIssue));

        var group = Assert.Single(result.Groups);
        var s = group.Members.Single(m => m.FullPath == small);
        var b = group.Members.Single(m => m.FullPath == big);
        Assert.Equal(3, s.PageCount);
        Assert.Equal(4, b.PageCount);
        Assert.Equal((200, 300), (s.Width, s.Height));
        Assert.Equal(ComicBaeqqer.Core.Archives.ArchiveFormat.Zip, s.Format);
        Assert.True(b.SizeBytes > s.SizeBytes);
        Assert.Contains(DuplicateField.Pages, group.Differences);
        Assert.Contains(DuplicateField.Size, group.Differences);
        Assert.Contains(DuplicateField.Name, group.Differences);
        Assert.DoesNotContain(DuplicateField.Format, group.Differences);
        Assert.True(b.Recommended);
        Assert.Contains(DuplicateReason.MorePages, b.Reasons);
        Assert.Single(group.Members, m => m.Recommended);
    }

    [Fact]
    public async Task ProgressiveResultsAreReportedAndCancellationKeepsWhatWasFound()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 40));
        var b = Path.Combine(Path.GetDirectoryName(a)!, "b.cbz");
        File.Copy(a, b);
        var reports = new List<DuplicateProgress>();
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            reports.Add(p);
            if (p.Phase == "IdenticalFile" && p.Groups is { Count: > 0 })
            {
                cts.Cancel(); // cancel right after the first level delivered its groups
            }
        });

        var result = await rig.FindAsync([a, b], Levels(DuplicateLevel.IdenticalFile | DuplicateLevel.SamePages | DuplicateLevel.SameCover), progress, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Single(result.Groups);
        Assert.Contains(reports, r => r.Phase == "IdenticalFile" && r.Groups is { Count: 1 });
        Assert.DoesNotContain(reports, r => r.Phase == "Done");
    }

    [Fact]
    public async Task UnreadablePathsAreReportedPerFileAndDoNotStopTheSearch()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 40));
        var b = Path.Combine(Path.GetDirectoryName(a)!, "b.cbz");
        File.Copy(a, b);
        var missing = Path.Combine(Path.GetDirectoryName(a)!, "missing.cbz");
        var outside = Path.Combine(Path.GetTempPath(), "cbq-outside-" + Guid.NewGuid().ToString("N") + ".cbz");

        var result = await rig.FindAsync([a, b, missing, outside]);

        Assert.Single(result.Groups);
        Assert.Equal(2, result.Failures.Count);
        Assert.Contains(result.Failures, f => f.Path == missing && f.Message!.Contains(missing, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CorruptArchivesStillTakePartInTheByteComparison()
    {
        using var rig = new DuplicateRig();
        var a = Path.Combine(rig.Cleanup.Rig.Harness.Root, "bad1.cbz");
        var b = Path.Combine(rig.Cleanup.Rig.Harness.Root, "bad2.cbz");
        File.WriteAllBytes(a, [1, 2, 3, 4, 5, 6]);
        File.WriteAllBytes(b, [1, 2, 3, 4, 5, 6]);

        var result = await rig.FindAsync([a, b], Levels(DuplicateLevel.IdenticalFile));

        Assert.Single(result.Groups);
    }

    [Fact]
    public void EnumerateFilesFindsComicArchivesRecursively()
    {
        using var rig = new DuplicateRig();
        var root = rig.Cleanup.Rig.Harness.Root;
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllBytes(Path.Combine(root, "x.cbz"), [1]);
        File.WriteAllBytes(Path.Combine(root, "sub", "y.CBR"), [1]);
        File.WriteAllBytes(Path.Combine(root, "sub", "z.txt"), [1]);

        var all = rig.Finder.EnumerateFiles([root]);
        var flat = rig.Finder.EnumerateFiles([root], recursive: false);

        Assert.Equal(2, all.Count);
        Assert.Single(flat);
    }

    private sealed class SyncProgress(Action<DuplicateProgress> handler) : IProgress<DuplicateProgress>
    {
        public void Report(DuplicateProgress value) => handler(value);
    }
}
