#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;

namespace ComicBaeqqer.Tagging.Tests.Sorting;

// Plan 14 14.3 with the real services: the library step and the sorting step after auto-tag in the order of the job
// (library first, sorting catches the rest) under one job id, and one undo (sorting, then library) for everything.
public sealed class FolderSortChainTests
{
    private static BatchResult Tagged(params string[] paths) =>
        new() { Kind = BatchKind.AutoTag, Files = [.. paths.Select(p => FileResult.Ok(p, "Tagged."))], Outcome = BatchOutcome.Succeeded };

    [Fact]
    public async Task LibraryFirst_TheLeftoverFilesAreSortedInTheDownloadFolder()
    {
        using var rig = new SortRig();
        var ready = rig.Tagged("new/a.cbz", "Saga", "1");
        var notReady = rig.Tagged("new/b.cbz", "Hulk", number: null); // no issue: not ready for the library, enough for sorting
        var conflict = rig.Tagged("c.cbz", "Saga", "2");
        rig.Filing.PlainInLib("Comics/Saga/Saga #002.cbz", "other");
        var job = Guid.NewGuid();

        var filing = await rig.Filing.Service.FileAfterTaggingAsync(Tagged(ready, notReady, conflict), rig.Filing.Context(), job, CancellationToken.None);
        var sorting = await rig.Service.SortAfterTaggingAsync(filing.Result, rig.Filing.Context(), job, CancellationToken.None, filing.FiledPaths);

        Assert.Equal(1, filing.Filed);
        Assert.Equal([rig.InLib("Comics/Saga/Saga #001.cbz")], filing.FiledPaths);
        Assert.Equal(2, sorting.Sorted);
        Assert.Equal(0, sorting.NotSorted);
        Assert.Equal([rig.InLib("Comics/Saga/Saga #001.cbz"), rig.InDown("Hulk/b.cbz"), rig.InDown("Saga/c.cbz")], sorting.Result.Files.Select(f => f.NewPath));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.True(File.Exists(rig.InDown("Hulk/b.cbz")));
        Assert.True(File.Exists(rig.InDown("Saga/c.cbz")));
        Assert.Equal("other", await File.ReadAllTextAsync(rig.InLib("Comics/Saga/Saga #002.cbz")));
        Assert.Equal(job, sorting.JobId);
        var entries = await rig.EntriesAsync(job);
        Assert.Single(entries, e => e.Action == ChangeAction.MoveToLibrary);
        Assert.Equal(2, entries.Count(e => e.Action == ChangeAction.SortIntoFolder));
    }

    [Fact]
    public async Task OnlySorting_EveryTaggedFileIsSorted()
    {
        using var rig = new SortRig();
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var b = rig.Tagged("b.cbz", "Hulk", "1");

        var sorting = await rig.Service.SortAfterTaggingAsync(Tagged(a, b), rig.Filing.Context(), Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(2, sorting.Sorted);
        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
        Assert.True(File.Exists(rig.InDown("Hulk/b.cbz")));
        Assert.Empty(Directory.EnumerateFiles(rig.Lib, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EverythingFiled_NothingIsLeftToSort()
    {
        using var rig = new SortRig();
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var job = Guid.NewGuid();

        var filing = await rig.Filing.Service.FileAfterTaggingAsync(Tagged(a), rig.Filing.Context(), job, CancellationToken.None);
        var sorting = await rig.Service.SortAfterTaggingAsync(filing.Result, rig.Filing.Context(), job, CancellationToken.None, filing.FiledPaths);

        Assert.Equal(0, sorting.Sorted + sorting.AlreadySorted + sorting.NotSorted);
        Assert.Same(filing.Result, sorting.Result);
        Assert.DoesNotContain(await rig.EntriesAsync(job), e => e.Action == ChangeAction.SortIntoFolder);
    }

    [Fact]
    public async Task OneUndoForBothSteps_SortingThenLibraryPutsEverythingBack()
    {
        using var rig = new SortRig();
        var ready = rig.Tagged("new/a.cbz", "Saga", "1");
        var notReady = rig.Tagged("new/b.cbz", "Hulk", number: null);
        var job = Guid.NewGuid();
        var filing = await rig.Filing.Service.FileAfterTaggingAsync(Tagged(ready, notReady), rig.Filing.Context(), job, CancellationToken.None);
        await rig.Service.SortAfterTaggingAsync(filing.Result, rig.Filing.Context(), job, CancellationToken.None, filing.FiledPaths);
        Assert.True(await rig.Service.HasSortMovesAsync(job, CancellationToken.None));

        var undoSort = await rig.Service.UndoAsync(job, CancellationToken.None);
        var undoFiling = await rig.Filing.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(1, undoSort.Count(OperationStatus.Success));
        Assert.Equal(1, undoFiling.Count(OperationStatus.Success));
        Assert.True(File.Exists(ready));
        Assert.True(File.Exists(notReady));
        Assert.False(Directory.Exists(rig.InDown("Hulk")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.False(await rig.Service.HasSortMovesAsync(job, CancellationToken.None));
    }
}
