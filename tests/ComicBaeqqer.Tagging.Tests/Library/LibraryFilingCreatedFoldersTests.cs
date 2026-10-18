#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Library;

// Plan 12 12.3: folders the filing creates in the library are logged and removed again by the undo once they are empty;
// folders that existed before, configured folders and share roots always stay.
public sealed class LibraryFilingCreatedFoldersTests
{
    private static readonly LibraryFilingOptions SeriesFolder = new() { Mode = FilingMode.Files, CreateSeriesFolder = true, SeriesFolderTemplate = "{series}" };

    private static FilingRig Rig(bool rootTarget = false)
    {
        var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        if (rootTarget)
        {
            rig.Settings.Library.Targets = [new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "" }];
        }

        return rig;
    }

    private static FilingRunOptions Run(FilingRig rig, Guid job) => new() { Context = rig.Context(), JobId = job };

    private static async Task<Guid> FileAsync(FilingRig rig, IReadOnlyList<string> paths, LibraryFilingOptions options)
    {
        var job = Guid.NewGuid();
        var preview = await rig.Service.PreviewAsync(paths, rig.Request(options: options), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, Run(rig, job), null, CancellationToken.None);
        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        return job;
    }

    private static string SagaFolder(FilingRig rig)
    {
        rig.Tagged("Saga/Saga 1.cbz", "Saga", "1");
        rig.Tagged("Saga/Saga 2.cbz", "Saga", "2");
        rig.Plain("Saga/extras/note.txt", "note");
        return Path.Combine(rig.Down, "Saga");
    }

    [Fact]
    public async Task Undo_RemovesTheSeriesFolderTheFilingCreated()
    {
        using var rig = Rig();
        var path = rig.Tagged("new/a.cbz", "Saga", "1");
        var job = await FileAsync(rig, [path], SeriesFolder);
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.Contains(await rig.EntriesAsync(job), LibraryFilingService.IsCreatedFolderEntry);

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(path));
        Assert.False(Directory.Exists(rig.InLib("Comics/Saga")));
        Assert.True(Directory.Exists(rig.Lib));
        Assert.All((await rig.EntriesAsync(job)).Where(LibraryFilingService.IsCreatedFolderEntry), e => Assert.NotNull(e.RevertedUtc));
    }

    [Fact]
    public async Task Undo_KeepsAFolderThatExistedBeforeEvenWhenItIsEmpty()
    {
        using var rig = Rig();
        Directory.CreateDirectory(rig.InLib("Comics/Saga"));
        var path = rig.Tagged("new/a.cbz", "Saga", "1");
        var job = await FileAsync(rig, [path], SeriesFolder);
        Assert.DoesNotContain(await rig.EntriesAsync(job), LibraryFilingService.IsCreatedFolderEntry);

        await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.True(File.Exists(path));
        Assert.True(Directory.Exists(rig.InLib("Comics/Saga")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(rig.InLib("Comics/Saga")));
    }

    [Fact]
    public async Task Undo_IntoTheRootRemovesTheSeriesFolderButNeverTheRoot()
    {
        using var rig = Rig(rootTarget: true);
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var job = await FileAsync(rig, [path], SeriesFolder);
        Assert.True(File.Exists(rig.InLib("Saga/Saga #001.cbz")));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.False(Directory.Exists(rig.InLib("Saga")));
        Assert.True(Directory.Exists(rig.Lib));
    }

    [Fact]
    public async Task Undo_KeepsACreatedFolderThatGotOtherContentMeanwhile()
    {
        using var rig = Rig();
        var path = rig.Tagged("new/a.cbz", "Saga", "1");
        var job = await FileAsync(rig, [path], SeriesFolder);
        await File.WriteAllTextAsync(rig.InLib("Comics/Saga/mine.txt"), "added later");

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/mine.txt")));
    }

    [Fact]
    public async Task Undo_OfAWholeFolderCopyRemovesTheCopiedFolderTree()
    {
        using var rig = Rig(rootTarget: true);
        var folder = SagaFolder(rig);
        var job = await FileAsync(rig, [folder], new LibraryFilingOptions { Mode = FilingMode.WholeFolder, FolderTransfer = FolderTransfer.Copy });
        Assert.True(File.Exists(rig.InLib("Saga/extras/note.txt")));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.All(undo.Files, f => Assert.Equal("copy-removed", f.Detail));
        Assert.False(Directory.Exists(rig.InLib("Saga")));
        Assert.True(Directory.Exists(rig.Lib));
        Assert.True(File.Exists(Path.Combine(folder, "extras", "note.txt")));
    }

    [Fact]
    public async Task Undo_OfAWholeFolderMoveRemovesTheTargetFolder()
    {
        using var rig = Rig();
        var folder = SagaFolder(rig);
        var job = await FileAsync(rig, [folder], new LibraryFilingOptions { Mode = FilingMode.WholeFolder, FolderTransfer = FolderTransfer.Move });
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.All(undo.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.True(File.Exists(Path.Combine(folder, "extras", "note.txt")));
        Assert.False(Directory.Exists(rig.InLib("Comics/Saga")));
    }

    [Fact]
    public async Task DryRun_LogsNoFolders()
    {
        using var rig = Rig();
        var path = rig.Tagged("new/a.cbz", "Saga", "1");
        var job = Guid.NewGuid();
        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: SeriesFolder), CancellationToken.None);

        await rig.Service.RunAsync(preview, new FilingRunOptions { Context = rig.Context() with { DryRun = true }, JobId = job }, null, CancellationToken.None);

        Assert.DoesNotContain(await rig.EntriesAsync(job), LibraryFilingService.IsCreatedFolderEntry);
        Assert.False(Directory.Exists(rig.InLib("Comics/Saga")));
    }
}
