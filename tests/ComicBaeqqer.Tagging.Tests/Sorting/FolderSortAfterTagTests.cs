#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Sorting;

namespace ComicBaeqqer.Tagging.Tests.Sorting;

// Plan 14 14.3 (service part): the automatic sorting after auto-tag asks nothing, skips conflicts, never uses merely similar
// folders, skips files filed into the library and produces the summary line.
public sealed class FolderSortAfterTagTests
{
    private static BatchResult Tagged(params FileResult[] files) =>
        new() { Kind = BatchKind.AutoTag, Files = files, Outcome = BatchOutcome.Succeeded };

    private static FileResult Ok(string path) => FileResult.Ok(path, "Tagged.");

    [Fact]
    public async Task SortsTheTaggedFilesUnderTheGivenJob()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("new/a.cbz", "Saga");
        var job = Guid.NewGuid();

        var result = await rig.Service.SortAfterTaggingAsync(Tagged(Ok(path)), rig.Filing.Context(), job, CancellationToken.None);

        Assert.Equal(1, result.Sorted);
        Assert.Equal(job, result.JobId);
        var file = Assert.Single(result.Result.Files);
        Assert.Equal(rig.InDown("Saga/a.cbz"), file.NewPath);
        Assert.Equal(path, file.Path);
        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
        Assert.Contains(await rig.EntriesAsync(job), e => e.Action == ChangeAction.SortIntoFolder);
        Assert.Equal("In Ordner einsortiert: 1, schon einsortiert: 0, nicht einsortiert: 0", result.Summary);
    }

    [Fact]
    public async Task UsesTheCurrentPathAfterARename()
    {
        using var rig = new SortRig();
        var renamed = rig.Tagged("Saga #001.cbz", "Saga");
        var tagged = Ok(rig.InDown("old.cbz")) with { NewPath = renamed };

        var result = await rig.Service.SortAfterTaggingAsync(Tagged(tagged), rig.Filing.Context(), null, CancellationToken.None);

        Assert.Equal(1, result.Sorted);
        Assert.Equal(rig.InDown("Saga/Saga #001.cbz"), Assert.Single(result.Result.Files).NewPath);
    }

    [Fact]
    public async Task SkipsFilesFiledIntoTheLibraryAndFailedOnes()
    {
        using var rig = new SortRig();
        var filed = rig.TaggedInLib("Comics/Saga/Saga #001.cbz", "Saga");
        var failed = rig.Tagged("failed.cbz", "Hulk");
        var tagged = Tagged(Ok(rig.InDown("a.cbz")) with { NewPath = filed }, FileResult.Fail(failed, OperationStatus.NoMatch, "no match"));

        var result = await rig.Service.SortAfterTaggingAsync(tagged, rig.Filing.Context(), Guid.NewGuid(), CancellationToken.None, [filed]);

        Assert.Equal(0, result.Sorted + result.AlreadySorted + result.NotSorted);
        Assert.Null(result.JobId);
        Assert.True(File.Exists(filed));
        Assert.True(File.Exists(failed));
        Assert.Equal(tagged.Files, result.Result.Files);
    }

    [Fact]
    public async Task NoQuestions_ConflictsSkippedSimilarNotUsedMissingDataStays()
    {
        using var rig = new SortRig();
        Directory.CreateDirectory(rig.InDown("The Hulk (2008)"));
        rig.Filing.Plain("Saga/c.cbz", "existing");
        var sorted = rig.Tagged("Saga/b.cbz", "Saga");
        var conflict = rig.Tagged("new/c.cbz", "Saga");
        var similar = rig.Tagged("h.cbz", "Hulk");
        var missing = rig.Tagged("d.cbz", "");

        var result = await rig.Service.SortAfterTaggingAsync(Tagged(Ok(sorted), Ok(conflict), Ok(similar), Ok(missing)), rig.Filing.Context(), Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(1, result.Sorted);
        Assert.Equal(1, result.AlreadySorted);
        Assert.Equal(2, result.NotSorted);
        Assert.True(File.Exists(rig.InDown("Hulk/h.cbz")));
        Assert.Empty(Directory.EnumerateFiles(rig.InDown("The Hulk (2008)")));
        Assert.True(File.Exists(conflict));
        Assert.Equal("existing", await File.ReadAllTextAsync(rig.InDown("Saga/c.cbz")));
        Assert.True(File.Exists(missing));
        Assert.Equal("In Ordner einsortiert: 1, schon einsortiert: 1, nicht einsortiert: 2 (c.cbz: Ziel existiert, d.cbz: fehlende Angaben: Serie)", result.Summary);
        Assert.Contains(result.Result.Files.Single(f => f.Path == conflict).Warnings, w => w.StartsWith("Not sorted into a folder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SummaryListsAtMostFiveReasons()
    {
        using var rig = new SortRig();
        var files = Enumerable.Range(1, 7).Select(i => Ok(rig.Tagged($"m{i}.cbz", ""))).ToArray();

        var result = await rig.Service.SortAfterTaggingAsync(Tagged(files), rig.Filing.Context(), null, CancellationToken.None);

        Assert.Equal(7, result.NotSorted);
        Assert.Equal(
            "In Ordner einsortiert: 0, schon einsortiert: 0, nicht einsortiert: 7 (m1.cbz: fehlende Angaben: Serie, m2.cbz: fehlende Angaben: Serie, m3.cbz: fehlende Angaben: Serie, m4.cbz: fehlende Angaben: Serie, m5.cbz: fehlende Angaben: Serie, …)",
            result.Summary);
    }

    [Fact]
    public async Task OneUndoForTheJob()
    {
        using var rig = new SortRig();
        var a = rig.Tagged("x/a.cbz", "Saga");
        var b = rig.Tagged("b.cbz", "Hulk");
        var job = Guid.NewGuid();
        await rig.Service.SortAfterTaggingAsync(Tagged(Ok(a), Ok(b)), rig.Filing.Context(), job, CancellationToken.None);

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(2, undo.Count(OperationStatus.Success));
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.False(Directory.Exists(rig.InDown("Saga")));
        Assert.False(Directory.Exists(rig.InDown("Hulk")));
    }
}
