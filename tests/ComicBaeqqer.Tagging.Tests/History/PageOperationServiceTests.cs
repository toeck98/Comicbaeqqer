#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.IO.Compression;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Tests.Services;

namespace ComicBaeqqer.Tagging.Tests.ChangeLogging;

// Plan 07 7.2: page operations are logged, removed/replaced images go to the trash, rejected operations leave no entry.
public sealed class PageOperationServiceTests
{
    private static PageOperationService Create(HistoryRig rig) => new(rig.Harness.Factory, rig.Log, rig.Settings);

    private static Task<IReadOnlyList<ChangeLogEntry>> AllAsync(HistoryRig rig) =>
        rig.Log.QueryAsync(new ChangeLogQuery { OldestFirst = true }, CancellationToken.None);

    private static List<string> Names(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        return [.. z.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".png", StringComparison.Ordinal)).Order()];
    }

    [Fact]
    public async Task RemoveLogsTheEntryAndPutsTheImagesIntoTheTrash()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("b.cbz", 5, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "1")));
        var removed = rig.RawEntry(path, "002.png")!;
        var removed4 = rig.RawEntry(path, "004.png")!;

        var result = await Create(rig).RemovePagesAsync(path, [3, 1], CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(["001.png", "002.png", "003.png"], Names(path));
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.RemoveImages, entry.Action);
        Assert.Equal(ChangeState.Done, entry.State);
        var fields = await rig.Log.GetFieldsAsync(entry.Id, CancellationToken.None);
        Assert.Contains(new ChangeFieldValue("PageCount", "5", "3"), fields);
        var blobs = await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None);
        var trash = blobs.Where(b => b.Kind == ChangeBlobKind.TrashImage).OrderBy(b => b.Name).ToList();
        Assert.Equal(["002.png", "004.png"], trash.Select(b => b.Name));
        Assert.All(trash, b => Assert.Equal(HistoryArea.Trash, b.Area));
        Assert.Equal(removed, await rig.Log.ReadBlobAsync(trash[0].Id, CancellationToken.None));
        Assert.Equal(removed4, await rig.Log.ReadBlobAsync(trash[1].Id, CancellationToken.None));
        Assert.Contains(blobs, b => b.Kind == ChangeBlobKind.OriginalTags);
    }

    [Fact]
    public async Task RejectedOperationLeavesNoLogEntryAndNoTrash()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("a.cbz", 3, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "1")));
        var before = File.ReadAllBytes(path);

        var result = await Create(rig).RemovePagesAsync(path, [1], CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("rejected", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(await AllAsync(rig));
        Assert.Equal(0, (await rig.Log.GetUsageAsync(CancellationToken.None)).EntryCount);
    }

    [Fact]
    public async Task MinimumPagesComesFromTheSettings()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MinPagesAfterPageEdit = 2;
        var path = rig.Harness.BuildZip("a.cbz", 3);
        var result = await Create(rig).RemovePagesAsync(path, [2], CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
    }

    [Fact]
    public async Task ReplaceKeepsTheOldImageInTheTrash()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("a.cbz", 4);
        var old = rig.RawEntry(path, "002.png")!;
        var data = TaggingHarness.Png(300, 200);

        var result = await Create(rig).ReplacePageAsync(path, 1, data, "x.png", CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(data, rig.RawEntry(path, "002.png"));
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.ReplaceImage, entry.Action);
        var blob = Assert.Single(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None), b => b.Kind == ChangeBlobKind.TrashImage);
        Assert.Equal(old, await rig.Log.ReadBlobAsync(blob.Id, CancellationToken.None));
    }

    [Fact]
    public async Task AddAndMoveAreLoggedWithoutTrash()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("a.cbz", 4);
        var service = Create(rig);

        Assert.Equal(OperationStatus.Success, (await service.AddPageAsync(path, TaggingHarness.Png(10, 10), "n.png", 4, CancellationToken.None)).Status);
        Assert.Equal(OperationStatus.Success, (await service.MovePageAsync(path, 0, 4, CancellationToken.None)).Status);

        var entries = await AllAsync(rig);
        Assert.Equal([ChangeAction.AddImage, ChangeAction.MoveImage], entries.Select(e => e.Action));
        foreach (var entry in entries)
        {
            Assert.DoesNotContain(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None), b => b.Kind == ChangeBlobKind.TrashImage);
        }

        Assert.Equal(5, Names(path).Count);
    }

    [Fact]
    public async Task DisabledTrashStillRemovesTheImages()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.KeepTrash = false;
        var path = rig.Harness.BuildZip("a.cbz", 5, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "1")));

        var result = await Create(rig).RemovePagesAsync(path, [3], CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        var entry = Assert.Single(await AllAsync(rig));
        Assert.DoesNotContain(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None), b => b.Kind == ChangeBlobKind.TrashImage);
    }

    [Fact]
    public async Task ReadOnlyArchiveIsReportedAndNotLogged()
    {
        using var rig = new HistoryRig(readOnlyRoot: true);
        var path = rig.Harness.BuildZip("a.cbz", 5);
        var result = await Create(rig).RemovePagesAsync(path, [3], CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        Assert.Empty(await AllAsync(rig));
    }

    [Fact]
    public async Task FailedWriteMarksTheEntryAsNotExecuted()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("a.cbz", 5);
        using var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = await Create(rig).RemovePagesAsync(path, [3], CancellationToken.None);

        Assert.NotEqual(OperationStatus.Success, result.Status);
        foreach (var entry in await AllAsync(rig))
        {
            Assert.Equal(ChangeState.NotExecuted, entry.State);
        }
    }
}
