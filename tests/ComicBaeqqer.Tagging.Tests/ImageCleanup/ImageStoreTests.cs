#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.ImageCleanup;

namespace ComicBaeqqer.Tagging.Tests.ImageCleanup;

// Plan 07 7.10: page fingerprints per archive version, black/white lists, review queue, import/export.
public sealed class ImageStoreTests
{
    private static ImageHashSet H(string id, ulong v = 1) => new(id, v, v, v);

    private static NewReviewCandidate Candidate(string id, int count, string path, params string[] labels) =>
        new(H(id), [1, 2], count, [.. labels.Select(l => new ImagePosition(l, count))], [path], [3], CandidateReason.Frequency);

    // ---- fingerprints ----

    [Fact]
    public async Task FingerprintsRoundTripForTheSameVersion()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1)]);
        var version = FileVersion.Of(path)!;
        var pages = new[]
        {
            new PageFingerprint(0, "001.png", 10, 20, 30, new ImageHashSet("aa", ulong.MaxValue, 0, 5)),
            new PageFingerprint(2, "003.png", 11, 0, 0, new ImageHashSet("bb", null, null, null)),
        };

        await rig.Fingerprints.SaveAsync(path, version, pages, CancellationToken.None);
        var loaded = await rig.Fingerprints.GetAsync(path, version, CancellationToken.None);

        Assert.Equal(pages, loaded);
        Assert.Equal(1, await rig.Fingerprints.CountArchivesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StaleVersionYieldsNothing()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1)]);
        var version = FileVersion.Of(path)!;
        await rig.Fingerprints.SaveAsync(path, version, [new PageFingerprint(0, "001.png", 1, 1, 1, H("x"))], CancellationToken.None);

        Assert.Null(await rig.Fingerprints.GetAsync(path, version with { Length = version.Length + 1 }, CancellationToken.None));
        Assert.Null(await rig.Fingerprints.GetAsync(path, version with { LastWriteUtc = version.LastWriteUtc.AddSeconds(1) }, CancellationToken.None));
        Assert.Null(await rig.Fingerprints.GetAsync(rig.Rig.P("other.cbz"), version, CancellationToken.None));
    }

    [Fact]
    public async Task SaveReplacesAndRemoveForgets()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1)]);
        var version = FileVersion.Of(path)!;
        await rig.Fingerprints.SaveAsync(path, version, [new PageFingerprint(0, "a", 1, 1, 1, H("x")), new PageFingerprint(1, "b", 1, 1, 1, H("y"))], CancellationToken.None);
        await rig.Fingerprints.SaveAsync(path, version, [new PageFingerprint(0, "a", 1, 1, 1, H("z"))], CancellationToken.None);

        Assert.Equal("z", Assert.Single((await rig.Fingerprints.GetAsync(path, version, CancellationToken.None))!).Hashes.ByteHash);

        await rig.Fingerprints.RemoveAsync(path, CancellationToken.None);
        Assert.Null(await rig.Fingerprints.GetAsync(path, version, CancellationToken.None));
        Assert.Equal(0, await rig.Fingerprints.CountArchivesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task PathsOutsideTheRootsAreIgnored()
    {
        using var rig = new CleanupRig();
        var outside = Path.Combine(Path.GetTempPath(), "not-in-a-root-" + Guid.NewGuid().ToString("N") + ".cbz");
        var version = new FileVersion(1, DateTime.UtcNow);
        await rig.Fingerprints.SaveAsync(outside, version, [new PageFingerprint(0, "a", 1, 1, 1, H("x"))], CancellationToken.None);
        Assert.Null(await rig.Fingerprints.GetAsync(outside, version, CancellationToken.None));
    }

    [Fact]
    public async Task MovedAndDeletedFilesAreFollowed()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1)]);
        var moved = rig.Rig.P("b.cbz");
        var version = FileVersion.Of(path)!;
        await rig.Fingerprints.SaveAsync(path, version, [new PageFingerprint(0, "a", 1, 1, 1, H("x"))], CancellationToken.None);

        await rig.Fingerprints.HandleEventAsync(new FileEvent(FileEventKind.Moved, path, moved));
        Assert.Null(await rig.Fingerprints.GetAsync(path, version, CancellationToken.None));
        Assert.NotNull(await rig.Fingerprints.GetAsync(moved, version, CancellationToken.None));

        await rig.Fingerprints.HandleEventAsync(new FileEvent(FileEventKind.Deleted, moved));
        Assert.Null(await rig.Fingerprints.GetAsync(moved, version, CancellationToken.None));
    }

    // ---- lists ----

    [Fact]
    public async Task AddingTheSameExactImageTwiceKeepsOneEntry()
    {
        using var rig = new CleanupRig();
        var first = await rig.Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(H("x"), 3, [9], "manual", "ad"), CancellationToken.None);
        var second = await rig.Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(H("X"), 6), CancellationToken.None);

        Assert.Equal(first.Id, second.Id);
        var entry = Assert.Single(await rig.Lists.ListAsync(ImageListKind.Blacklist, CancellationToken.None));
        Assert.Equal(3, entry.Threshold);
        Assert.Equal("ad", entry.Note);
        Assert.Equal([9], entry.Thumbnail);
        Assert.Empty(await rig.Lists.ListAsync(ImageListKind.Whitelist, CancellationToken.None));
    }

    [Fact]
    public async Task UpdateChangesThresholdAndNoteAndDeleteRemoves()
    {
        using var rig = new CleanupRig();
        var entry = await rig.Lists.AddAsync(ImageListKind.Whitelist, new NewImageListEntry(H("x")), CancellationToken.None);

        Assert.True(await rig.Lists.UpdateAsync(ImageListKind.Whitelist, entry.Id, 7, null, CancellationToken.None));
        Assert.True(await rig.Lists.UpdateAsync(ImageListKind.Whitelist, entry.Id, null, "note", CancellationToken.None));
        var changed = Assert.Single(await rig.Lists.ListAsync(ImageListKind.Whitelist, CancellationToken.None));
        Assert.Equal(7, changed.Threshold);
        Assert.Equal("note", changed.Note);
        Assert.False(await rig.Lists.UpdateAsync(ImageListKind.Whitelist, 999, 1, null, CancellationToken.None));

        Assert.True(await rig.Lists.DeleteAsync(ImageListKind.Whitelist, entry.Id, CancellationToken.None));
        Assert.False(await rig.Lists.DeleteAsync(ImageListKind.Whitelist, entry.Id, CancellationToken.None));
        Assert.Empty(await rig.Lists.ListAsync(ImageListKind.Whitelist, CancellationToken.None));
    }

    [Fact]
    public async Task MoveSwitchesTheListAndKeepsTheData()
    {
        using var rig = new CleanupRig();
        var entry = await rig.Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(H("x", 5), 2, [1], "review", "n"), CancellationToken.None);
        await rig.Lists.AddAsync(ImageListKind.Whitelist, new NewImageListEntry(H("x"), 9), CancellationToken.None); // same exact hash is replaced

        var moved = await rig.Lists.MoveAsync(ImageListKind.Blacklist, entry.Id, CancellationToken.None);

        Assert.NotNull(moved);
        Assert.Equal(ImageListKind.Whitelist, moved.Kind);
        Assert.Equal(2, moved.Threshold);
        Assert.Equal("n", moved.Note);
        Assert.Equal(5UL, moved.Hashes.PHash);
        Assert.Empty(await rig.Lists.ListAsync(ImageListKind.Blacklist, CancellationToken.None));
        Assert.Single(await rig.Lists.ListAsync(ImageListKind.Whitelist, CancellationToken.None));
        Assert.Null(await rig.Lists.MoveAsync(ImageListKind.Blacklist, entry.Id, CancellationToken.None));
    }

    [Fact]
    public async Task FindMatchUsesTheStoredThreshold()
    {
        using var rig = new CleanupRig();
        await rig.Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(new ImageHashSet("x", 0, 0, 0), 2), CancellationToken.None);

        Assert.NotNull(await rig.Lists.FindMatchAsync(ImageListKind.Blacklist, new ImageHashSet("y", 0b11, 0, 0), CancellationToken.None));
        Assert.Null(await rig.Lists.FindMatchAsync(ImageListKind.Blacklist, new ImageHashSet("y", 0b111, 0, 0), CancellationToken.None));
        Assert.Null(await rig.Lists.FindMatchAsync(ImageListKind.Whitelist, new ImageHashSet("x", 0, 0, 0), CancellationToken.None));
    }

    [Fact]
    public async Task HighBitHashesSurviveTheDatabase()
    {
        using var rig = new CleanupRig();
        var hashes = new ImageHashSet("x", ulong.MaxValue, 1UL << 63, 0x8000000000000001UL);
        await rig.Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(hashes), CancellationToken.None);
        Assert.Equal(hashes, Assert.Single(await rig.Lists.ListAsync(ImageListKind.Blacklist, CancellationToken.None)).Hashes);
    }

    // ---- review queue ----

    [Fact]
    public async Task QueueMergesNearCandidatesAndCountsOpenOnes()
    {
        using var rig = new CleanupRig();
        var first = await rig.Lists.UpsertCandidateAsync(Candidate("a", 3, "/x/1.cbz", "L1"), 2, CancellationToken.None);
        var merged = await rig.Lists.UpsertCandidateAsync(
            new NewReviewCandidate(new ImageHashSet("b", 1, 1, 1), null, 5, [new ImagePosition("L1", 5), new ImagePosition("F1", 1)], ["/x/2.cbz"], [7], CandidateReason.TinyFile),
            2,
            CancellationToken.None);

        Assert.Equal(first.Id, merged.Id);
        Assert.Equal(5, merged.ArchiveCount);
        Assert.Equal(CandidateReason.Frequency | CandidateReason.TinyFile, merged.Reasons);
        Assert.Equal([new ImagePosition("F1", 1), new ImagePosition("L1", 5)], merged.Positions);
        Assert.Equal(["/x/1.cbz", "/x/2.cbz"], merged.ExamplePaths);
        Assert.Equal([3, 7], merged.ExamplePageIndices);
        Assert.Equal([1, 2], merged.Thumbnail);

        await rig.Lists.UpsertCandidateAsync(new NewReviewCandidate(new ImageHashSet("far", 0xFFFF, 0xFFFF, 0xFFFF), null, 3, [], ["/y.cbz"], [0], CandidateReason.Frequency), 2, CancellationToken.None);
        Assert.Equal(2, await rig.Lists.CountOpenAsync(CancellationToken.None));
        Assert.Equal(2, (await rig.Lists.ListQueueAsync(false, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task MergingKeepsAtMostEightDistinctExamples()
    {
        using var rig = new CleanupRig();
        for (var i = 0; i < 12; i++)
        {
            await rig.Lists.UpsertCandidateAsync(Candidate("a", 12, $"/x/{i}.cbz", "L1"), 2, CancellationToken.None);
        }

        await rig.Lists.UpsertCandidateAsync(Candidate("a", 12, "/X/0.CBZ", "L1"), 2, CancellationToken.None);
        var candidate = Assert.Single(await rig.Lists.ListQueueAsync(true, CancellationToken.None));
        Assert.Equal(8, candidate.ExamplePaths.Count);
        Assert.Equal(8, candidate.ExamplePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task DecisionsMoveToTheListsOrPostpone()
    {
        using var rig = new CleanupRig();
        var black = await rig.Lists.UpsertCandidateAsync(Candidate("a", 3, "/a.cbz", "L1"), 0, CancellationToken.None);
        var white = await rig.Lists.UpsertCandidateAsync(new NewReviewCandidate(H("b", 0xF0F0), null, 3, [], ["/b.cbz"], [0], CandidateReason.Frequency), 0, CancellationToken.None);
        var later = await rig.Lists.UpsertCandidateAsync(new NewReviewCandidate(H("c", 0xF0F0F0), null, 3, [], ["/c.cbz"], [0], CandidateReason.Frequency), 0, CancellationToken.None);

        var blackEntry = await rig.Lists.DecideAsync(black.Id, ReviewDecision.NotPartOfComic, 4, "ad", CancellationToken.None);
        var whiteEntry = await rig.Lists.DecideAsync(white.Id, ReviewDecision.PartOfComic, 1, "", CancellationToken.None);
        Assert.Null(await rig.Lists.DecideAsync(later.Id, ReviewDecision.Later, 4, "", CancellationToken.None));
        Assert.Null(await rig.Lists.DecideAsync(12345, ReviewDecision.PartOfComic, 4, "", CancellationToken.None));

        Assert.Equal(ImageListKind.Blacklist, blackEntry!.Kind);
        Assert.Equal("review", blackEntry.Origin);
        Assert.Equal("ad", blackEntry.Note);
        Assert.Equal([1, 2], blackEntry.Thumbnail);
        Assert.Equal(ImageListKind.Whitelist, whiteEntry!.Kind);
        Assert.Equal(1, whiteEntry.Threshold);
        var queue = await rig.Lists.ListQueueAsync(true, CancellationToken.None);
        var left = Assert.Single(queue);
        Assert.Equal(ReviewState.Later, left.State);
        Assert.Equal(0, await rig.Lists.CountOpenAsync(CancellationToken.None));
        Assert.Empty(await rig.Lists.ListQueueAsync(false, CancellationToken.None));
        Assert.True(await rig.Lists.DeleteCandidateAsync(later.Id, CancellationToken.None));
        Assert.False(await rig.Lists.DeleteCandidateAsync(later.Id, CancellationToken.None));
    }

    // ---- import / export ----

    [Fact]
    public async Task ExportImportRoundTripSharesListsBetweenInstallations()
    {
        using var source = new CleanupRig();
        await source.Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(new ImageHashSet("aa", 1, 2, ulong.MaxValue), 3, [1, 2, 3], "review", "scan group"), CancellationToken.None);
        await source.Lists.AddAsync(ImageListKind.Whitelist, new NewImageListEntry(new ImageHashSet("bb", null, null, null), 0), CancellationToken.None);
        using var stream = new MemoryStream();
        await source.Lists.ExportAsync(stream, CancellationToken.None);

        using var target = new CleanupRig();
        stream.Position = 0;
        var result = await target.Lists.ImportAsync(stream, CancellationToken.None);
        stream.Position = 0;
        var again = await target.Lists.ImportAsync(stream, CancellationToken.None);

        Assert.Equal(new ImageListImportResult(2, 0), result);
        Assert.Equal(new ImageListImportResult(0, 2), again);
        var black = Assert.Single(await target.Lists.ListAsync(ImageListKind.Blacklist, CancellationToken.None));
        Assert.Equal(new ImageHashSet("aa", 1, 2, ulong.MaxValue), black.Hashes);
        Assert.Equal(3, black.Threshold);
        Assert.Equal([1, 2, 3], black.Thumbnail);
        Assert.Equal("scan group", black.Note);
        Assert.Equal("import", black.Origin);
        var white = Assert.Single(await target.Lists.ListAsync(ImageListKind.Whitelist, CancellationToken.None));
        Assert.False(white.Hashes.HasPerceptual);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"format\":\"other\",\"version\":1}")]
    [InlineData("{\"format\":\"comicbaeqqer-image-lists\",\"version\":99}")]
    [InlineData("null")]
    public async Task ImportRejectsForeignFiles(string content)
    {
        using var rig = new CleanupRig();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Lists.ImportAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task ImportToleratesDamagedEntries()
    {
        using var rig = new CleanupRig();
        const string json = """
            {"format":"comicbaeqqer-image-lists","version":1,
             "blacklist":[{"byteHash":"","threshold":1},{"byteHash":"ok","aHash":"zz","dHash":"01","pHash":"02","threshold":999,"thumbnail":"!!!"}],
             "whitelist":null}
            """;
        var result = await rig.Lists.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)), CancellationToken.None);

        Assert.Equal(new ImageListImportResult(1, 1), result);
        var entry = Assert.Single(await rig.Lists.ListAsync(ImageListKind.Blacklist, CancellationToken.None));
        Assert.False(entry.Hashes.HasPerceptual); // invalid hex: exact hash only
        Assert.Equal(32, entry.Threshold);
        Assert.Null(entry.Thumbnail);
    }
}
