using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.History;

/// <summary>Plan 15 H1: image back into the archive (4), whole-version restore after page operations (6), foreign archive comment (20).</summary>
public sealed class HistoryRestoreH1Tests : HistoryHostBase
{
    private IPageOperationService Pages => Factory.Services.GetRequiredService<IPageOperationService>();

    private static async Task<ChangeBlob> TrashOfAsync(IChangeLog log, HistoryRestoreService service, string path, ChangeAction action, CancellationToken ct)
    {
        var entries = await log.QueryAsync(new ChangeLogQuery { FilePath = path, Actions = [action], OldestFirst = true }, ct);
        return Assert.Single(await service.GetTrashAsync(entries[^1].Id, ct));
    }

    private async Task<byte[]> PageAsync(string path, int index)
    {
        using var archive = Archives.Open(path);
        return (await archive.ReadPageAsync(index, Ct)).Data!;
    }

    private async Task SetCommentAsync(string path, string? comment)
    {
        using var archive = Archives.Open(path);
        var result = await archive.WriteRawTagsAsync(ArchiveComment.FormatId, comment is null ? null : Encoding.UTF8.GetBytes(comment), new WriteTagsOptions(), Ct);
        Assert.Equal(OperationStatus.Success, result.Status);
    }

    private HistoryRestoreService ServiceWith(IPageOperationService pages) => new(
        Log, Archives, Factory.Services.GetRequiredService<IMetadataFormatRegistry>(), Factory.Services.GetRequiredService<IFileAccessPolicy>(), pages);

    // ------------------------------------------------------------------ (4) image back as a page

    [Fact]
    public async Task ARemovedImageComesBackAsAPageAtItsOldPositionAndIsLogged()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "p.cbz"), 5);
        Assert.Equal(OperationStatus.Success, (await Pages.RemovePagesAsync(path, [1], Ct)).Status);
        var trash = await TrashOfAsync(Log, Service, path, ChangeAction.RemoveImages, Ct);
        Assert.Equal("1", trash.FormatId);

        var result = await Service.RestoreTrashAsync(trash, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("trash-page", result.Detail);
        using (var archive = Archives.Open(path))
        {
            Assert.Equal(5, archive.PageCount);
        }

        Assert.Equal(TestArchives.Page(1), await PageAsync(path, 1));
        Assert.Equal(TestArchives.Page(2), await PageAsync(path, 2));
        Assert.False(Directory.Exists(Path.Combine(RootDirectory, "p (Papierkorb)")));
        Assert.Contains(await EntriesAsync(path), e => e is { Action: ChangeAction.AddImage, State: ChangeState.Done });
    }

    [Fact]
    public async Task TheOldPositionIsClampedWhenTheArchiveGotShorterMeanwhile()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "short.cbz"), 6);
        Assert.Equal(OperationStatus.Success, (await Pages.RemovePagesAsync(path, [5], Ct)).Status);
        var trash = await TrashOfAsync(Log, Service, path, ChangeAction.RemoveImages, Ct);
        Assert.Equal(OperationStatus.Success, (await Pages.RemovePagesAsync(path, [3, 4], Ct)).Status); // 3 pages left

        var result = await Service.RestoreTrashAsync(trash, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        using var archive = Archives.Open(path);
        Assert.Equal(4, archive.PageCount);
        Assert.Equal(TestArchives.Page(5), await PageAsync(path, 3)); // appended at the end
    }

    [Fact]
    public async Task AMovedArchiveIsFoundThroughThePathHistory()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "old.cbz"), 5);
        Assert.Equal(OperationStatus.Success, (await Pages.RemovePagesAsync(path, [2], Ct)).Status);
        var trash = await TrashOfAsync(Log, Service, path, ChangeAction.RemoveImages, Ct);
        var moved = Path.Combine(RootDirectory, "new.cbz");
        File.Move(path, moved);
        Factory.Services.GetRequiredService<IFileEventBus>().Publish(new FileEvent(FileEventKind.Moved, path, moved));

        var result = await Service.RestoreTrashAsync(trash, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(TestArchives.Page(2), await PageAsync(moved, 2));
    }

    [Fact]
    public async Task WhenTheArchiveIsGoneTheImageStillGoesIntoThePapierkorbFolder()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "gone.cbz"), 5);
        Assert.Equal(OperationStatus.Success, (await Pages.RemovePagesAsync(path, [1], Ct)).Status);
        var trash = await TrashOfAsync(Log, Service, path, ChangeAction.RemoveImages, Ct);
        File.Delete(path);

        var result = await Service.RestoreTrashAsync(trash, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(Path.Combine(RootDirectory, "gone (Papierkorb)", trash.Name), result.NewPath);
        Assert.Equal(TestArchives.Page(1), File.ReadAllBytes(result.NewPath!));
    }

    [Fact]
    public async Task AnImageWithoutAStoredPositionIsAppended()
    {
        var path = Comic("legacy.cbz");
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.RemoveImages, PathBefore = path, Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashImage, null, "x.png", Bytes: TestArchives.Page(9))] }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);

        var result = await Service.RestoreTrashAsync(Assert.Single(await Service.GetTrashAsync(handle.Id, Ct)), Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        using var archive = Archives.Open(path);
        Assert.Equal(3, archive.PageCount);
        Assert.Equal(TestArchives.Page(9), await PageAsync(path, 2));
    }

    [Theory]
    [InlineData("needs-conversion", OperationStatus.Unsupported, "RAR")]
    [InlineData("read-only", OperationStatus.Skipped, "schreibgeschützt")]
    public async Task AnArchiveThatCannotBeWrittenKeepsTheImageInTheTrashAndSaysWhy(string detail, OperationStatus status, string expected)
    {
        var path = Comic("ro.cbz");
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.RemoveImages, PathBefore = path, Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashImage, "0", "x.png", Bytes: TestArchives.Page(9))] }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);
        var pages = Substitute.For<IPageOperationService>();
        pages.AddPageAsync(path, Arg.Any<byte[]>(), Arg.Any<string>(), 0, Arg.Any<CancellationToken>())
            .Returns(FileResult.Fail(path, status, "nope") with { Detail = detail });

        var result = await ServiceWith(pages).RestoreTrashAsync(Assert.Single(await Service.GetTrashAsync(handle.Id, Ct)), Ct);

        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Contains(expected, result.Message);
        Assert.False(Directory.Exists(Path.Combine(RootDirectory, "ro (Papierkorb)")));
        Assert.Single(await Service.GetTrashAsync(handle.Id, Ct)); // still available
    }

    // ------------------------------------------------------------------ (6) whole version after page operations

    private async Task WriteWithPagesAsync(string path, string series)
    {
        var md = new GenericMetadata();
        using (var read = Archives.Open(path))
        {
            if (read.HasTags("cr"))
            {
                md = (await read.ReadTagsAsync("cr", Ct)).Metadata;
            }
        }

        md.Series = series;
        var result = await Log.RecordTagWriteAsync(Archives, path, ChangeAction.SaveTags, ["cr"], async () =>
        {
            using var archive = Archives.Open(path);
            return await archive.WriteTagsAsync(md, ["cr"], new WriteTagsOptions { ApplyArchiveInfo = true }, Ct);
        }, Ct);
        Assert.Equal(OperationStatus.Success, result.Status);
    }

    private async Task<GenericMetadata> RawComicInfoAsync(string path)
    {
        using var archive = Archives.Open(path);
        var bytes = await archive.ReadRawTagBytesAsync("cr", Ct);
        return Factory.Services.GetRequiredService<IMetadataFormatRegistry>().Find("cr")!.Read(bytes!).Metadata;
    }

    [Fact]
    public async Task ForcedWholeVersionRestoreAfterPageOperationsRebuildsThePageList()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "pg.cbz"), 5);
        await WriteWithPagesAsync(path, "A");
        await WriteWithPagesAsync(path, "B");
        var entries = await EntriesAsync(path);
        Assert.Equal(5, (await RawComicInfoAsync(path)).Pages.Count);
        Assert.Equal(OperationStatus.Success, (await Pages.RemovePagesAsync(path, [1, 3], Ct)).Status); // 3 pages left

        var outcome = await Service.ApplyAsync(new RestoreRequest { EntryIds = [entries[1].Id] }, null, true, Ct);

        Assert.Equal(1, outcome.Succeeded);
        var md = await RawComicInfoAsync(path);
        Assert.Equal("A", md.Series);
        Assert.Equal(3, md.Pages.Count); // the stored original listed 5 pages
        Assert.Equal(3, md.PageCount);
        Assert.Equal([0, 1, 2], md.Pages.Select(p => p.ArchiveIndex));
    }

    [Fact]
    public async Task WholeVersionRestoreWithoutPageChangesKeepsTheOriginalBytes()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "same.cbz"), 4);
        await WriteWithPagesAsync(path, "A");
        byte[] originalBytes;
        using (var archive = Archives.Open(path))
        {
            originalBytes = (await archive.ReadRawTagBytesAsync("cr", Ct))!;
        }

        await WriteWithPagesAsync(path, "B");
        var entries = await EntriesAsync(path);

        await Service.ApplyAsync(new RestoreRequest { EntryIds = [entries[1].Id] }, null, false, Ct);

        using var after = Archives.Open(path);
        Assert.Equal(originalBytes, await after.ReadRawTagBytesAsync("cr", Ct));
    }

    // ------------------------------------------------------------------ (20) foreign archive comment

    private async Task<string> CommentArchiveAsync(string name, string? comment)
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, name), 3);
        if (comment is not null)
        {
            await SetCommentAsync(path, comment);
        }

        return path;
    }

    private async Task<FileResult> WriteCblAsync(string path, bool overwrite)
    {
        return await Log.RecordTagWriteAsync(Archives, path, ChangeAction.SaveTags, ["cbl"], async () =>
        {
            using var archive = Archives.Open(path);
            return await archive.WriteTagsAsync(new GenericMetadata { Series = "S" }, ["cbl"], new WriteTagsOptions { ApplyArchiveInfo = false, OverwriteForeignComment = overwrite }, Ct);
        }, Ct);
    }

    [Fact]
    public async Task AnOverwrittenForeignCommentIsGivenBackFromTheChangeLog()
    {
        var path = await CommentArchiveAsync("c.cbz", "Scanned by Hans");
        Assert.Equal(OperationStatus.Success, (await WriteCblAsync(path, true)).Status);
        using (var archive = Archives.Open(path))
        {
            Assert.True(archive.HasTags("cbl"));
        }

        var entry = Assert.Single(await EntriesAsync(path));
        var request = new RestoreRequest { EntryIds = [entry.Id] };
        var preview = await Service.PreviewAsync(request, Ct);
        Assert.True(Assert.Single(preview.Files).RestoresForeignComment);
        Assert.True(preview.HasWork);

        var outcome = await Service.ApplyAsync(request, null, false, Ct);

        Assert.Equal(1, outcome.Succeeded);
        using var restored = Archives.Open(path);
        Assert.False(restored.HasTags("cbl"));
        Assert.Equal("Scanned by Hans", restored.GetComment());
    }

    [Fact]
    public async Task ARefusedWriteLeavesTheForeignCommentAndNoLogEntry()
    {
        var path = await CommentArchiveAsync("refused.cbz", "Scanned by Hans");

        var result = await WriteCblAsync(path, false);

        Assert.Equal("foreign-comment", result.Detail);
        using var archive = Archives.Open(path);
        Assert.Equal("Scanned by Hans", archive.GetComment());
        Assert.DoesNotContain(await EntriesAsync(path), e => e.State == ChangeState.Done);
    }

    [Fact]
    public async Task WithoutAForeignCommentNothingExtraIsStoredAndTheRestoreRemovesTheBlock()
    {
        var path = await CommentArchiveAsync("none.cbz", null);
        Assert.Equal(OperationStatus.Success, (await WriteCblAsync(path, false)).Status);
        var entry = Assert.Single(await EntriesAsync(path));
        Assert.DoesNotContain(await Log.GetBlobsAsync(entry.Id, Ct), b => b.FormatId == ArchiveComment.FormatId);

        var preview = await Service.PreviewAsync(new RestoreRequest { EntryIds = [entry.Id] }, Ct);
        Assert.False(Assert.Single(preview.Files).RestoresForeignComment);
        await Service.ApplyAsync(new RestoreRequest { EntryIds = [entry.Id] }, null, false, Ct);

        using var archive = Archives.Open(path);
        Assert.False(archive.HasTags("cbl"));
        Assert.Equal("", archive.GetComment());
    }

    [Fact]
    public async Task ARestoredCommentIsKeptWhenTheCommentWasNotChangedByTheWrite()
    {
        // a ComicInfo-only write leaves a foreign comment alone and stores no comment blob; restoring it must not touch the comment
        var path = await CommentArchiveAsync("keep.cbz", "Scanned by Hans");
        await SaveAsync(path, m => m.Series = "A");
        var entry = Assert.Single(await EntriesAsync(path));
        Assert.DoesNotContain(await Log.GetBlobsAsync(entry.Id, Ct), b => b.FormatId == ArchiveComment.FormatId);

        await Service.ApplyAsync(new RestoreRequest { EntryIds = [entry.Id] }, null, false, Ct);

        using var archive = Archives.Open(path);
        Assert.Equal("Scanned by Hans", archive.GetComment());
    }

    [Fact]
    public async Task RawCommentWriteIsVerifiedAndRefusedForNonZipArchives()
    {
        var folder = Path.Combine(RootDirectory, "folder-archive");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "001.png"), TestArchives.Page(0));
        using var archive = Archives.Open(folder);

        var result = await archive.WriteRawTagsAsync(ArchiveComment.FormatId, Encoding.UTF8.GetBytes("x"), new WriteTagsOptions(), Ct);

        Assert.NotEqual(OperationStatus.Success, result.Status);
    }
}
