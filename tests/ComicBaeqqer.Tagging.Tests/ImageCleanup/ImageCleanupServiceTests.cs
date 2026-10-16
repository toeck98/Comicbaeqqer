#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.IO.Compression;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.ImageCleanup;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.ImageCleanup;

// Plan 07 7.10: candidate detection and the safeguarded automatic removal, with generated images and real archives.
public sealed class ImageCleanupServiceTests
{
    private static readonly byte[] Ad = CleanupRig.Image(900);

    private static DetectionOptions Opts => new() { TinyFileBytes = 0 };

    private static List<byte[]> Story(int count, int seedBase) => [.. Enumerable.Range(0, count).Select(i => CleanupRig.Image(seedBase + i))];

    /// <summary>Builds comics whose last page is the same advertisement (in different sizes), story pages are unique.</summary>
    private static List<string> ComicsWithAd(CleanupRig rig, int comics, int storyPages = 4, string prefix = "c")
    {
        var paths = new List<string>();
        for (var c = 0; c < comics; c++)
        {
            List<byte[]> pages = [.. Story(storyPages, 10 + (c * 20)), c % 2 == 0 ? Ad : CleanupRig.Image(900, 120, 180)];
            paths.Add(rig.Zip($"{prefix}{c}.cbz", pages));
        }

        return paths;
    }

    // ---- fingerprints ----

    [Fact]
    public async Task FingerprintsAreComputedStoredAndReused()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1), CleanupRig.Image(2, 100, 400), [1, 2, 3]]);

        var first = await rig.Service.GetFingerprintsAsync(path, CancellationToken.None);

        Assert.Equal(3, first.Count);
        Assert.Equal((200, 300), (first[0].Width, first[0].Height));
        Assert.Equal((100, 400), (first[1].Width, first[1].Height));
        Assert.True(first[0].Hashes.HasPerceptual);
        Assert.False(first[2].Hashes.HasPerceptual); // undecodable: byte hash only
        Assert.Equal(3, first[2].SizeBytes);
        Assert.Equal(64, first[0].Hashes.ByteHash.Length);

        // stored for the archive version: a second call returns the stored rows
        var stored = await rig.Fingerprints.GetAsync(path, ComicBaeqqer.Core.FileSystem.FileVersion.Of(path)!, CancellationToken.None);
        Assert.Equal(first, stored);
        Assert.Equal(first, await rig.Service.GetFingerprintsAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task ChangedArchiveIsFingerprintedAgain()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1), CleanupRig.Image(2)]);
        Assert.Equal(2, (await rig.Service.GetFingerprintsAsync(path, CancellationToken.None)).Count);

        rig.Zip("a.cbz", [CleanupRig.Image(1), CleanupRig.Image(2), CleanupRig.Image(3)]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        Assert.Equal(3, (await rig.Service.GetFingerprintsAsync(path, CancellationToken.None)).Count);
    }

    [Fact]
    public void EnumerateArchivesFindsComicFilesRecursively()
    {
        using var rig = new CleanupRig();
        rig.Zip("b.cbz", [CleanupRig.Image(1)]);
        rig.Zip("a.CBR", [CleanupRig.Image(1)]);
        File.WriteAllText(rig.Rig.P("notes.txt"), "x");
        Directory.CreateDirectory(rig.Rig.P("sub"));
        File.Copy(rig.Rig.P("b.cbz"), rig.Rig.P("sub/c.zip"));

        var flat = rig.Service.EnumerateArchives(rig.Rig.Harness.Root, false);
        var deep = rig.Service.EnumerateArchives(rig.Rig.Harness.Root, true);

        Assert.Equal(["a.CBR", "b.cbz"], flat.Select(Path.GetFileName));
        Assert.Equal(3, deep.Count);
    }

    // ---- detection ----

    [Fact]
    public async Task FrequentImageAtTheSamePositionBecomesACandidate()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 4);

        var result = await rig.Service.DetectCandidatesAsync(paths, Opts, null, CancellationToken.None);

        Assert.Equal(4, result.FilesScanned);
        Assert.Empty(result.FilesFailed);
        Assert.Equal(1, result.CandidatesAdded);
        var candidate = Assert.Single(await rig.Lists.ListQueueAsync(false, CancellationToken.None));
        Assert.Equal(4, candidate.ArchiveCount);
        Assert.True(candidate.Reasons.HasFlag(CandidateReason.Frequency));
        Assert.Equal([new ImagePosition("L1", 4)], candidate.Positions);
        Assert.Equal(4, candidate.ExamplePaths.Count);
        Assert.All(candidate.ExamplePageIndices, i => Assert.Equal(4, i));
        Assert.NotNull(candidate.Thumbnail);
        Assert.Equal(1, await rig.Lists.CountOpenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task BelowTheMinimumFrequencyNothingIsProposed()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 2);

        var result = await rig.Service.DetectCandidatesAsync(paths, new DetectionOptions { IncludeAnomalies = false }, null, CancellationToken.None);

        Assert.Equal(0, result.CandidatesAdded);
        Assert.Empty(await rig.Lists.ListQueueAsync(true, CancellationToken.None));
    }

    [Fact]
    public async Task MinimumFrequencyIsConfigurable()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 2);

        var result = await rig.Service.DetectCandidatesAsync(paths, new DetectionOptions { MinArchives = 2, IncludeAnomalies = false }, null, CancellationToken.None);

        Assert.Equal(1, result.CandidatesAdded);
        Assert.Equal(2, Assert.Single(await rig.Lists.ListQueueAsync(true, CancellationToken.None)).ArchiveCount);
    }

    [Fact]
    public async Task RatedImagesAreNotProposedAgain()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 4);
        await rig.Black(Ad);

        var viaBlack = await rig.Service.DetectCandidatesAsync(paths, Opts, null, CancellationToken.None);
        Assert.Equal(0, viaBlack.CandidatesAdded);
        Assert.Equal(1, viaBlack.SkippedAsRated);

        using var rig2 = new CleanupRig();
        var paths2 = ComicsWithAd(rig2, 4);
        await rig2.White(Ad);
        var viaWhite = await rig2.Service.DetectCandidatesAsync(paths2, Opts, null, CancellationToken.None);
        Assert.Equal(0, viaWhite.CandidatesAdded);
        Assert.Empty(await rig2.Lists.ListQueueAsync(true, CancellationToken.None));
    }

    [Fact]
    public async Task RerunningDetectionMergesIntoTheSameQueueEntry()
    {
        using var rig = new CleanupRig();
        var first = ComicsWithAd(rig, 3);
        await rig.Service.DetectCandidatesAsync(first, new DetectionOptions { IncludeAnomalies = false }, null, CancellationToken.None);
        var more = ComicsWithAd(rig, 5, prefix: "d");
        await rig.Service.DetectCandidatesAsync(more, new DetectionOptions { IncludeAnomalies = false }, null, CancellationToken.None);

        var candidate = Assert.Single(await rig.Lists.ListQueueAsync(true, CancellationToken.None));
        Assert.Equal(5, candidate.ArchiveCount);
        Assert.Equal(8, candidate.ExamplePaths.Count);
    }

    [Fact]
    public async Task SuspiciousFileNamesAndTinyFilesAreAnomalies()
    {
        using var rig = new CleanupRig();
        var pages = Story(5, 40);
        var path = rig.Zip("a.cbz", pages, pageNames: ["001.png", "002.png", "003.png", "004.png", "zzz_scanned_by_x.png"]);
        var tiny = rig.Zip("b.cbz", [.. Story(4, 70), CleanupRig.Image(5, 8, 8)]);

        var result = await rig.Service.DetectCandidatesAsync([path, tiny], new DetectionOptions { TinyFileBytes = 300 }, null, CancellationToken.None);

        var queue = await rig.Lists.ListQueueAsync(true, CancellationToken.None);
        Assert.True(result.CandidatesAdded >= 2);
        Assert.Contains(queue, c => c.Reasons.HasFlag(CandidateReason.FileName) && c.ExamplePaths.Contains(path));
        Assert.Contains(queue, c => c.Reasons.HasFlag(CandidateReason.TinyFile) && c.ExamplePaths.Contains(tiny));
        Assert.DoesNotContain(queue, c => c.Reasons == CandidateReason.None);
    }

    [Theory]
    [InlineData("zzz-last.png", true)]
    [InlineData("credits.png", true)]
    [InlineData("page_ad.png", true)]
    [InlineData("ad01.png", true)]
    [InlineData("scan.png", true)]
    [InlineData("Ripped by X.png", true)]
    [InlineData("002.png", false)]
    [InlineData("head.png", false)]
    [InlineData("cadre.png", false)]
    [InlineData("loading.png", false)]
    public async Task FileNamePatterns(string name, bool suspicious)
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", Story(5, 40), pageNames: ["001.png", "002.png", "003.png", "004.png", name]);

        await rig.Service.DetectCandidatesAsync([path], new DetectionOptions { TinyFileBytes = 0 }, null, CancellationToken.None);

        var queue = await rig.Lists.ListQueueAsync(true, CancellationToken.None);
        Assert.Equal(suspicious, queue.Any(c => c.Reasons.HasFlag(CandidateReason.FileName)));
    }

    [Fact]
    public async Task AdvertisementPageTypeIsAnAnomaly()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", Story(5, 40), CleanupRig.Info("FrontCover", "", "", "", "Advertisment"));

        await rig.Service.DetectCandidatesAsync([path], new DetectionOptions { TinyFileBytes = 0 }, null, CancellationToken.None);

        var candidate = Assert.Single(await rig.Lists.ListQueueAsync(true, CancellationToken.None));
        Assert.Equal(CandidateReason.AdvertisementType, candidate.Reasons);
        Assert.Equal([4], candidate.ExamplePageIndices);
    }

    [Fact]
    public async Task OddAspectRatioAtTheEndIsAnAnomalyButNotInTheMiddle()
    {
        using var rig = new CleanupRig();
        List<byte[]> endOdd = [.. Story(4, 40), CleanupRig.Image(3, 600, 100)];
        List<byte[]> middleOdd = [CleanupRig.Image(50), CleanupRig.Image(51), CleanupRig.Image(52, 600, 100), CleanupRig.Image(53), CleanupRig.Image(54), CleanupRig.Image(55)];
        var a = rig.Zip("a.cbz", endOdd);
        var b = rig.Zip("b.cbz", middleOdd);

        await rig.Service.DetectCandidatesAsync([a, b], new DetectionOptions { TinyFileBytes = 0 }, null, CancellationToken.None);

        var queue = await rig.Lists.ListQueueAsync(true, CancellationToken.None);
        var candidate = Assert.Single(queue);
        Assert.Equal(CandidateReason.AspectAnomaly, candidate.Reasons);
        Assert.Equal([a], candidate.ExamplePaths);
    }

    [Fact]
    public async Task AnomalyDetectionCanBeSwitchedOff()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", Story(5, 40), CleanupRig.Info("FrontCover", "", "", "", "Advertisment"));

        var result = await rig.Service.DetectCandidatesAsync([path], new DetectionOptions { IncludeAnomalies = false, TinyFileBytes = 0 }, null, CancellationToken.None);

        Assert.Equal(0, result.CandidatesAdded);
    }

    [Fact]
    public async Task AFailingFileDoesNotStopTheJob()
    {
        using var rig = new CleanupRig();
        var good = ComicsWithAd(rig, 3);
        var broken = rig.Rig.P("broken.cbz");
        File.WriteAllText(broken, "this is not an archive");
        var missing = rig.Rig.P("missing.cbz");

        var result = await rig.Service.DetectCandidatesAsync([.. good, broken, missing], new DetectionOptions { IncludeAnomalies = false }, null, CancellationToken.None);

        Assert.Equal(3, result.FilesScanned);
        Assert.Equal(2, result.FilesFailed.Count);
        Assert.All(result.FilesFailed, f => Assert.Equal(OperationStatus.ReadFailed, f.Status));
        Assert.Contains(result.FilesFailed, f => f.Message!.Contains("broken.cbz", StringComparison.Ordinal));
        Assert.Equal(1, result.CandidatesAdded);
    }

    [Fact]
    public async Task DetectionIsCancellableAndReportsProgress()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 4);
        var reports = new List<CleanupProgress>();
        var ok = await rig.Service.DetectCandidatesAsync(paths, new DetectionOptions { MaxParallelism = 1, TinyFileBytes = 0 }, new Progress<CleanupProgress>(reports.Add), CancellationToken.None);
        await Task.Delay(100);
        Assert.False(ok.Cancelled);
        Assert.Equal(4, reports.Count);
        Assert.All(reports, r => Assert.Equal(4, r.Total));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var cancelled = await rig.Service.DetectCandidatesAsync(paths, Opts, null, cts.Token);
        Assert.True(cancelled.Cancelled);
        Assert.Equal(0, cancelled.CandidatesAdded);
    }

    [Fact]
    public async Task DetectionUsesTheStoredFingerprints()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 3);
        await rig.Service.DetectCandidatesAsync(paths, new DetectionOptions { IncludeAnomalies = false }, null, CancellationToken.None);
        Assert.Equal(3, await rig.Fingerprints.CountArchivesAsync(CancellationToken.None));
    }

    [Fact]
    public void ThumbnailsAreSmallPngs()
    {
        using var rig = new CleanupRig();
        var thumbnail = rig.Service.CreateThumbnail(CleanupRig.Image(1, 800, 1200))!;
        using var bitmap = SkiaSharp.SKBitmap.Decode(thumbnail);
        Assert.Equal(160, bitmap.Height);
        Assert.Equal(107, bitmap.Width);
        Assert.Null(rig.Service.CreateThumbnail([1, 2, 3]));
    }

    // ---- cleanup ----

    [Fact]
    public async Task BlacklistedPagesAreRemovedWithTrashAndLogAndPageList()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad], CleanupRig.Info("FrontCover", "", "", "", "", "Advertisment"));
        await rig.Black(Ad);

        var result = await rig.Service.CleanupAsync([path], new CleanupOptions(), null, CancellationToken.None);

        var file = Assert.Single(result.Files);
        Assert.Equal(CleanupOutcome.Removed, file.Outcome);
        Assert.Equal(5, Assert.Single(file.Matches).Index);
        Assert.Equal(1, result.PageCount);
        Assert.Equal(["001.png", "002.png", "003.png", "004.png", "005.png"], CleanupRig.Names(path));
        using (var archive = rig.Factory.Open(path))
        {
            var tags = await archive.ReadTagsAsync("cr", CancellationToken.None);
            Assert.Equal(5, tags.Metadata.Pages.Count);
            Assert.Equal(5, tags.Metadata.PageCount);
            Assert.Equal([0, 1, 2, 3, 4], tags.Metadata.Pages.Select(p => p.ArchiveIndex));
            Assert.Equal(["FrontCover", "", "", "", ""], tags.Metadata.Pages.Select(p => p.Type));
            Assert.DoesNotContain(tags.Metadata.Pages, p => p.Type.StartsWith("Advertis", StringComparison.Ordinal));
        }

        var entry = Assert.Single(await rig.Rig.Log.QueryAsync(new ChangeLogQuery(), CancellationToken.None));
        Assert.Equal(ChangeAction.RemoveImages, entry.Action);
        Assert.Equal(result.JobId, entry.JobId);
        var trash = Assert.Single(await rig.Rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None), b => b.Kind == ChangeBlobKind.TrashImage);
        Assert.Equal(Ad, await rig.Rig.Log.ReadBlobAsync(trash.Id, CancellationToken.None));
        Assert.Equal(0, await rig.Fingerprints.CountArchivesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task NearIdenticalCopiesAreRemovedToo()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(4, 10), CleanupRig.Image(900, 120, 180)]);
        await rig.Black(Ad);

        var file = (await rig.Service.CleanupAsync([path], new CleanupOptions(), null, CancellationToken.None)).Files.Single();

        Assert.Equal(CleanupOutcome.Removed, file.Outcome);
        Assert.Equal(4, CleanupRig.Names(path).Count);
    }

    [Fact]
    public async Task OtherStoryPagesAreNotMistakenForTheAdvertisement()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(30, 100), Ad]);
        await rig.Black(Ad);

        var file = (await rig.Service.CleanupAsync([path], new CleanupOptions(), null, CancellationToken.None)).Files.Single();

        Assert.Equal([30], file.Matches.Select(m => m.Index));
    }

    [Fact]
    public async Task WhitelistWinsOverBlacklist()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(4, 10), Ad]);
        var before = File.ReadAllBytes(path);
        await rig.Black(Ad);
        await rig.White(Ad);

        var file = (await rig.Service.CleanupAsync([path], new CleanupOptions(), null, CancellationToken.None)).Files.Single();

        Assert.Equal(CleanupOutcome.NoMatch, file.Outcome);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task TheFrontCoverIsNeverRemoved()
    {
        using var rig = new CleanupRig();
        var byPosition = rig.Zip("a.cbz", [Ad, .. Story(4, 10)]);
        var byType = rig.Zip("b.cbz", [.. Story(2, 50), Ad, .. Story(3, 60)], CleanupRig.Info("", "", "FrontCover", "", "", ""));
        var beforeA = File.ReadAllBytes(byPosition);
        var beforeB = File.ReadAllBytes(byType);
        await rig.Black(Ad);

        var result = await rig.Service.CleanupAsync([byPosition, byType], new CleanupOptions(), null, CancellationToken.None);

        Assert.All(result.Files, f => Assert.Equal(CleanupOutcome.CoverProtected, f.Outcome));
        Assert.Equal(beforeA, File.ReadAllBytes(byPosition));
        Assert.Equal(beforeB, File.ReadAllBytes(byType));
        Assert.Empty(await rig.Rig.Log.QueryAsync(new ChangeLogQuery(), CancellationToken.None));
    }

    [Fact]
    public async Task TheMinimumPageCountIsKept()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [CleanupRig.Image(1), CleanupRig.Image(2), Ad]);
        var before = File.ReadAllBytes(path);
        await rig.Black(Ad);

        var tooFew = await rig.Service.CleanupFileAsync(path, new CleanupOptions(), CancellationToken.None);
        Assert.Equal(CleanupOutcome.TooFewPages, tooFew.Outcome);
        Assert.Contains("minimum 3", tooFew.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));

        rig.Rig.AppSettings.History.MinPagesAfterPageEdit = 2;
        var relaxed = await rig.Service.CleanupFileAsync(path, new CleanupOptions { MinimumPages = 2 }, CancellationToken.None);
        Assert.Equal(CleanupOutcome.Removed, relaxed.Outcome);
        Assert.Equal(2, CleanupRig.Names(path).Count);
    }

    [Fact]
    public async Task DryRunChangesNothing()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad]);
        var before = File.ReadAllBytes(path);
        await rig.Black(Ad);

        var result = await rig.Service.CleanupAsync([path], new CleanupOptions { DryRun = true }, null, CancellationToken.None);

        Assert.Equal(CleanupOutcome.WouldRemove, Assert.Single(result.Files).Outcome);
        Assert.Equal(1, result.PageCount);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(await rig.Rig.Log.QueryAsync(new ChangeLogQuery(), CancellationToken.None));
    }

    [Fact]
    public async Task WithoutAutoRemovalMatchesAreOnlyMarked()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad]);
        var before = File.ReadAllBytes(path);
        await rig.Black(Ad);

        var file = await rig.Service.CleanupFileAsync(path, new CleanupOptions { AutoRemove = false }, CancellationToken.None);

        Assert.Equal(CleanupOutcome.Marked, file.Outcome);
        Assert.Single(file.Matches);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ReadOnlyShareIsReportedAndLeftAlone()
    {
        using var rig = new CleanupRig(readOnlyRoot: true);
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad]);
        var before = File.ReadAllBytes(path);
        await rig.Black(Ad);

        var file = await rig.Service.CleanupFileAsync(path, new CleanupOptions(), CancellationToken.None);

        Assert.Equal(CleanupOutcome.ReadOnly, file.Outcome);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ErrorsAreIsolatedPerFile()
    {
        using var rig = new CleanupRig();
        var good = rig.Zip("a.cbz", [.. Story(5, 10), Ad]);
        var broken = rig.Rig.P("broken.cbz");
        File.WriteAllText(broken, "garbage");
        await rig.Black(Ad);

        var result = await rig.Service.CleanupAsync([broken, rig.Rig.P("missing.cbz"), good], new CleanupOptions(), null, CancellationToken.None);

        Assert.Equal(CleanupOutcome.Failed, result.Files[0].Outcome);
        Assert.Equal(CleanupOutcome.Failed, result.Files[1].Outcome);
        Assert.Equal(CleanupOutcome.Removed, result.Files[2].Outcome);
        Assert.Contains("broken.cbz", result.Files[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyBlacklistDoesNothing()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad]);
        var result = await rig.Service.CleanupAsync([path], new CleanupOptions(), null, CancellationToken.None);
        Assert.Equal(CleanupOutcome.NoMatch, Assert.Single(result.Files).Outcome);
    }

    [Fact]
    public async Task CancelledJobMarksTheRemainingFiles()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 3);
        await rig.Black(Ad);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await rig.Service.CleanupAsync(paths, new CleanupOptions(), null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.All(result.Files, f => Assert.Equal(CleanupOutcome.Cancelled, f.Outcome));
        Assert.All(paths, p => Assert.Equal(5, CleanupRig.Names(p).Count));
    }

    [Fact]
    public async Task OneJobIdCoversAllRemovalsAndProgressIsReported()
    {
        using var rig = new CleanupRig();
        var paths = ComicsWithAd(rig, 3);
        await rig.Black(Ad);
        var reports = new List<CleanupProgress>();

        var result = await rig.Service.CleanupAsync(paths, new CleanupOptions(), new Progress<CleanupProgress>(reports.Add), CancellationToken.None);
        await Task.Delay(100);

        Assert.Equal(3, result.Count(CleanupOutcome.Removed));
        var entries = await rig.Rig.Log.QueryAsync(new ChangeLogQuery(), CancellationToken.None);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Equal(result.JobId, e.JobId));
        Assert.Contains(reports, r => r.Done == 3 && r.Total == 3);
    }

    [Fact]
    public async Task ChangedArchiveBetweenFingerprintingAndRemovalIsNotTouched()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad]);
        await rig.Black(Ad);
        await rig.Service.GetFingerprintsAsync(path, CancellationToken.None);

        // the file is replaced by another comic with the same last write time but different length -> fingerprints are stale and recomputed
        var other = rig.Zip("tmp.cbz", [.. Story(6, 200), CleanupRig.Image(77)]);
        File.Move(other, path, true);

        var file = await rig.Service.CleanupFileAsync(path, new CleanupOptions(), CancellationToken.None);

        Assert.Equal(CleanupOutcome.NoMatch, file.Outcome);
        Assert.Equal(7, CleanupRig.Names(path).Count);
    }

    // ---- CBR conversion question ----

    private static (IComicArchiveFactory Factory, IComicArchive Cbr) FakeCbr(CleanupRig rig, string cbrPath, IReadOnlyList<byte[]> pages)
    {
        var archive = Substitute.For<IComicArchive>();
        archive.Path.Returns(cbrPath);
        archive.Version.Returns(new ComicBaeqqer.Core.FileSystem.FileVersion(5, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        archive.GetCapabilities().Returns(new ArchiveCapabilities(true, false, true, false, null, "RAR archives cannot be written"));
        archive.PageCount.Returns(pages.Count);
        archive.GetPageNames().Returns([.. pages.Select((_, i) => $"{i + 1:000}.png")]);
        archive.GetPresentFormats().Returns([]);
        archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(ci => Task.FromResult(new PageReadResult(ci.Arg<int>(), "x", pages[ci.Arg<int>()], "image/png", null)));
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(Arg.Any<string>()).Returns(ci => ci.Arg<string>() == cbrPath ? archive : rig.Factory.Open(ci.Arg<string>()));
        return (factory, archive);
    }

    [Fact]
    public async Task CbrIsOnlyReportedUntilTheConversionWasConfirmed()
    {
        using var rig = new CleanupRig();
        var cbr = rig.Rig.P("a.cbr");
        var (factory, _) = FakeCbr(rig, cbr, [.. Story(5, 10), Ad]);
        var converter = Substitute.For<IArchiveConverter>();
        var service = new ImageCleanupService(factory, rig.Hasher, rig.Fingerprints, rig.Lists, rig.PageOps, converter, rig.Rig.Harness.Policy);
        await rig.Black(Ad);

        var file = await service.CleanupFileAsync(cbr, new CleanupOptions(), CancellationToken.None);

        Assert.Equal(CleanupOutcome.NeedsConversion, file.Outcome);
        Assert.Single(file.Matches);
        await converter.DidNotReceiveWithAnyArgs().ConvertAsync(default!, default!, default);
    }

    [Fact]
    public async Task ConfirmedConversionConvertsFirstAndCleansTheCopy()
    {
        using var rig = new CleanupRig();
        var cbr = rig.Rig.P("a.cbr");
        List<byte[]> pages = [.. Story(5, 10), Ad];
        var (factory, _) = FakeCbr(rig, cbr, pages);
        var converted = rig.Zip("a.cbz", pages);
        var converter = Substitute.For<IArchiveConverter>();
        converter.ConvertAsync(cbr, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
            .Returns(new FileResult(cbr, OperationStatus.Success) { NewPath = converted });
        var pageOps = new PageOperationService(factory, rig.Rig.Log, rig.Rig.Settings);
        var service = new ImageCleanupService(factory, rig.Hasher, rig.Fingerprints, rig.Lists, pageOps, converter, rig.Rig.Harness.Policy);
        await rig.Black(Ad);

        var dry = await service.CleanupFileAsync(cbr, new CleanupOptions { AllowConversion = true, DryRun = true }, CancellationToken.None);
        Assert.Equal(CleanupOutcome.WouldRemove, dry.Outcome);
        await converter.DidNotReceiveWithAnyArgs().ConvertAsync(default!, default!, default);

        var file = await service.CleanupFileAsync(cbr, new CleanupOptions { AllowConversion = true }, CancellationToken.None);

        Assert.Equal(CleanupOutcome.Removed, file.Outcome);
        Assert.Equal(converted, file.Path);
        Assert.Contains(cbr, file.Message, StringComparison.Ordinal);
        Assert.Equal(5, CleanupRig.Names(converted).Count);
        await converter.Received(1).ConvertAsync(cbr, Arg.Is<ArchiveConversionOptions>(o => !o.DeleteOriginal), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailedConversionLeavesEverythingAlone()
    {
        using var rig = new CleanupRig();
        var cbr = rig.Rig.P("a.cbr");
        var (factory, _) = FakeCbr(rig, cbr, [.. Story(5, 10), Ad]);
        var converter = Substitute.For<IArchiveConverter>();
        converter.ConvertAsync(cbr, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
            .Returns(FileResult.Fail(cbr, OperationStatus.WriteFailed, "disk full"));
        var service = new ImageCleanupService(factory, rig.Hasher, rig.Fingerprints, rig.Lists, rig.PageOps, converter, rig.Rig.Harness.Policy);
        await rig.Black(Ad);

        var file = await service.CleanupFileAsync(cbr, new CleanupOptions { AllowConversion = true }, CancellationToken.None);

        Assert.Equal(CleanupOutcome.Failed, file.Outcome);
        Assert.Contains("disk full", file.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ZipEntriesOfOtherKindsAreNotTouched()
    {
        using var rig = new CleanupRig();
        var path = rig.Zip("a.cbz", [.. Story(5, 10), Ad], CleanupRig.Info("FrontCover", "", "", "", "", ""));
        await rig.Black(Ad);

        await rig.Service.CleanupAsync([path], new CleanupOptions(), null, CancellationToken.None);

        using var zip = ZipFile.OpenRead(path);
        Assert.NotNull(zip.GetEntry("ComicInfo.xml"));
    }
}
