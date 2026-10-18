#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Sorting;

namespace ComicBaeqqer.Tagging.Tests.Sorting;

// Plan 14 review (package R12): edge cases of the sorting into folders.
public sealed class FolderSortReviewTests
{
    private static FolderSortRow Row(FolderSortPlan plan, string path) => plan.Rows.Single(r => r.Source == path);

    [Theory]
    [InlineData("..")]
    [InlineData("../../evil")]
    [InlineData("..\\..\\evil")]
    [InlineData(" . ")]
    public async Task TagValuesNeverLeadOutOfTheBaseFolder(string series)
    {
        using var rig = new SortRig();
        var path = rig.Tagged("x/a.cbz", series);

        var plan = await rig.PreviewAsync(rig.Request(path));
        var run = await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);

        var row = Row(plan, path);
        if (row.Target is not null)
        {
            Assert.StartsWith(rig.Down + Path.DirectorySeparatorChar, row.Target, StringComparison.OrdinalIgnoreCase);
        }

        Assert.All(run.Batch.Files.Where(f => f.NewPath is not null), f => Assert.StartsWith(rig.Down, f.NewPath!, StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(Path.Combine(rig.Filing.Base, "evil")));
    }

    [Fact]
    public async Task CancelledRun_ReturnsTheResultInsteadOfThrowing()
    {
        using var rig = new SortRig();
        var first = rig.Tagged("x/a.cbz", "Saga");
        var second = rig.Tagged("y/b.cbz", "Hulk", "2");
        var plan = await rig.PreviewAsync(rig.Request(first, second));
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.Completed is not null) { cts.Cancel(); } });

        var run = await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), progress, cts.Token);

        Assert.Equal(BatchOutcome.Cancelled, run.Batch.Outcome);
        Assert.Equal(1, run.Moved);
        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
        Assert.True(File.Exists(second));
        Assert.False(Directory.Exists(rig.InDown("x"))); // the folder the moved file left is still removed
    }

    [Fact]
    public async Task CancelledLibraryFiling_ReturnsTheResultInsteadOfThrowing()
    {
        using var rig = new SortRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var first = rig.Tagged("x/a.cbz", "Saga");
        var second = rig.Tagged("y/b.cbz", "Hulk", "2");
        var options = new ComicBaeqqer.Tagging.Library.LibraryFilingOptions { Mode = ComicBaeqqer.Tagging.Library.FilingMode.Files, CreateSeriesFolder = true, SeriesFolderTemplate = "{series}" };
        var preview = await rig.Filing.Service.PreviewAsync([first, second], rig.Filing.Request(options: options), CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.Completed is not null) { cts.Cancel(); } });

        var run = await rig.Filing.Service.RunAsync(preview, new ComicBaeqqer.Tagging.Library.FilingRunOptions { Context = rig.Filing.Context(), JobId = Guid.NewGuid() }, progress, cts.Token);

        Assert.Equal(BatchOutcome.Cancelled, run.Batch.Outcome);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.False(Directory.Exists(rig.InDown("x")));
    }

    [Fact]
    public async Task TwoRunsThenUndoOfTheFirst_KeepsTheFolderOfTheSecond()
    {
        using var rig = new SortRig();
        var a = rig.Tagged("x/a.cbz", "Saga");
        var b = rig.Tagged("y/b.cbz", "Saga", "2");
        var first = Guid.NewGuid();
        await rig.SortAsync(rig.Request(a), first);
        await rig.SortAsync(rig.Request(b), Guid.NewGuid());

        var undo = await rig.Service.UndoAsync(first, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(rig.InDown("Saga/b.cbz")));
    }

    [Fact]
    public async Task OwnFolderBase_ForAFileInTheShareRoot()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path) with { BaseFolder = FolderSortBase.OwnFolder });

        Assert.Equal(1, run.Moved);
        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
        Assert.True(Directory.Exists(rig.Down));
    }

    [Fact]
    public async Task CustomBaseOutsideTheShares_IsRejected()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");
        var outside = Path.Combine(rig.Filing.Base, "outside");
        Directory.CreateDirectory(outside);

        var plan = await rig.PreviewAsync(rig.Request(path) with { BaseFolder = FolderSortBase.Custom, CustomBaseFolder = outside });

        Assert.Equal(FolderSortStatus.Error, Row(plan, path).Status);
    }

    [Fact]
    public async Task DownloadFolderSubfolderWithTheSeriesName_IsAlreadySortedEvenWhenNested()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("Saga/sub/a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path));

        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
        Assert.False(Directory.Exists(rig.InDown("Saga/sub")));
        Assert.True(Directory.Exists(rig.InDown("Saga")));
        Assert.Equal(1, run.Moved);
    }

    private sealed class SyncProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }
}
