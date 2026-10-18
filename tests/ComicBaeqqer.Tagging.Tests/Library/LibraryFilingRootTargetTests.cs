#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Library;

// Plan 12 (package W1): the root of a share is a valid target folder for filing files and whole folders (move and copy);
// undo moves everything back and never removes the root itself.
public sealed class LibraryFilingRootTargetTests
{
    private static FilingRig RootRig(FakeFilingIo? io = null)
    {
        var rig = new FilingRig(io);
        rig.Settings.Library.Targets =
        [
            new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "" },
            new LibraryTargetSetting { Category = "manga", Root = "Lib", Path = "Manga" },
        ];
        return rig;
    }

    private static LibraryFilingOptions Whole(FolderTransfer transfer = FolderTransfer.Move) =>
        new() { Mode = FilingMode.WholeFolder, FolderTransfer = transfer };

    private static FilingRunOptions Run(FilingRig rig, Guid? job = null) => new() { Context = rig.Context(), JobId = job };

    private static string SagaFolder(FilingRig rig)
    {
        rig.Tagged("Saga/Saga 1.cbz", "Saga", "1");
        rig.Tagged("Saga/Saga 2.cbz", "Saga", "2");
        rig.Plain("Saga/cover.jpg", "cover");
        rig.Plain("Saga/extras/note.txt", "note");
        return Path.Combine(rig.Down, "Saga");
    }

    [Fact]
    public async Task Preview_RootTargetHasNoErrorAndRunFilesBelowTheRoot()
    {
        using var rig = RootRig();
        var path = rig.Tagged("new/saga1.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var row = Assert.Single(preview.Rows);
        Assert.Null(row.Error);
        Assert.True(row.Ready);
        Assert.True(row.Selected);
        Assert.True(row.CanRun);
        Assert.Equal(rig.InLib("Saga/Saga #001.cbz"), row.Target);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, run.Batch.Outcome);
        Assert.True(File.Exists(rig.InLib("Saga/Saga #001.cbz")));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Run_FileWithoutFolderPartLandsDirectlyInTheRoot()
    {
        using var rig = RootRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var options = new LibraryFilingOptions { Mode = FilingMode.Files, CreateSeriesFolder = false };

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: options), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(rig.InLib("Saga #001.cbz"), preview.Rows[0].Target);
        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.True(File.Exists(rig.InLib("Saga #001.cbz")));
    }

    [Fact]
    public async Task Run_SeriesFolderIsCreatedDirectlyInTheRoot()
    {
        using var rig = RootRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var options = new LibraryFilingOptions { Mode = FilingMode.Files, CreateSeriesFolder = true, SeriesFolderTemplate = "{series}" };

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: options), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Null(preview.Rows[0].Error);
        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.True(File.Exists(rig.InLib("Saga/Saga #001.cbz")));
    }

    [Fact]
    public async Task Run_CrossVolumeCopyIntoTheRootWorks()
    {
        var io = new FakeFilingIo { SameVolume = false };
        using var rig = RootRig(io);
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var options = new LibraryFilingOptions { Mode = FilingMode.Files, CreateSeriesFolder = false };

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: options), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.Equal(1, io.Copies);
        Assert.True(File.Exists(rig.InLib("Saga #001.cbz")));
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(rig.Lib, ".*.tmp"));
    }

    [Fact]
    public async Task Undo_MovesTheFileBackAndLeavesTheRootStanding()
    {
        using var rig = RootRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var options = new LibraryFilingOptions { Mode = FilingMode.Files, CreateSeriesFolder = false };
        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: options), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);
        Assert.True(File.Exists(rig.InLib("Saga #001.cbz")));

        var undo = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(rig.InLib("Saga #001.cbz")));
        Assert.True(Directory.Exists(rig.Lib));
        Assert.True(Directory.Exists(rig.Down));
    }

    [Fact]
    public async Task FromTheDownloadRootIntoTheLibraryRootAndBack()
    {
        // Both ends are share roots: the empty-folder cleanup must stop at the download root, undo puts the file back into it.
        using var rig = RootRig();
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, run.Batch.Outcome);
        Assert.True(Directory.Exists(rig.Down));
        Assert.DoesNotContain(rig.Down, run.RemovedFolders);

        var undo = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(path));
        Assert.True(Directory.Exists(rig.Lib));
    }

    [Fact]
    public async Task WholeFolder_MoveIntoTheRootAndUndo()
    {
        using var rig = RootRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var plan = Assert.Single(preview.FolderPlans);
        Assert.Null(plan.Error);
        Assert.Equal(rig.InLib("Saga"), plan.Target);
        var job = Guid.NewGuid();

        var run = await rig.Service.RunAsync(preview, Run(rig, job), null, CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.True(File.Exists(rig.InLib("Saga/Saga 1.cbz")));
        Assert.True(File.Exists(rig.InLib("Saga/extras/note.txt")));
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(rig.Down));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.All(undo.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
        Assert.True(File.Exists(Path.Combine(folder, "extras", "note.txt")));
        Assert.False(File.Exists(rig.InLib("Saga/Saga 1.cbz")));
        Assert.True(Directory.Exists(rig.Lib));
    }

    [Fact]
    public async Task WholeFolder_CopyIntoTheRootAndUndo()
    {
        using var rig = RootRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);
        Assert.Null(Assert.Single(preview.FolderPlans).Error);
        var job = Guid.NewGuid();

        var run = await rig.Service.RunAsync(preview, Run(rig, job), null, CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.True(File.Exists(rig.InLib("Saga/Saga 1.cbz")));
        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
        Assert.False(run.Folders[0].SourceRemoved);

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.All(undo.Files, f => Assert.Equal("copy-removed", f.Detail));
        Assert.False(File.Exists(rig.InLib("Saga/Saga 1.cbz")));
        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
        Assert.True(Directory.Exists(rig.Lib));
    }

    [Fact]
    public async Task ReadOnlyRootTargetIsStillRefused()
    {
        using var rig = new FilingRig(readOnlyLibrary: true);
        rig.Settings.Library.Targets = [new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "" }];
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.False(preview.Rows[0].CanRun);
        Assert.Contains("read-only", preview.Rows[0].Error, StringComparison.Ordinal);
    }
}
