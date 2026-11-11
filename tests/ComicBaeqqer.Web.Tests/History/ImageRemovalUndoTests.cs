using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.History;

/// <summary>Plan 15 (5): an image removal job (image cleanup) can be undone as a whole job.</summary>
public sealed class ImageRemovalUndoTests : HistoryHostBase
{
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();

    private WorkspaceActions Actions() =>
        new(_workspace, Substitute.For<IJobService>(), Substitute.For<IDialogLauncher>(), _ui, Factory.Services);

    private async Task RemoveImageAsync(Guid jobId, string path, string imageName, byte seed)
    {
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        var handle = await Log.BeginAsync(new ChangeLogRequest
        {
            Action = ChangeAction.RemoveImages,
            PathBefore = path,
            Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashImage, null, imageName, Bytes: TestArchives.Page(seed))],
        }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);
    }

    [Fact]
    public async Task UndoBringsTheRemovedImagesOfEveryFileOfTheJobBackAndMarksTheEntriesReverted()
    {
        var jobId = Guid.NewGuid();
        var a = Comic("a.cbz");
        var b = Comic("b.cbz");
        await RemoveImageAsync(jobId, a, "003.png", 3);
        await RemoveImageAsync(jobId, b, "004.png", 4);
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));

        await Actions().UndoJobAsync(jobId);

        await _ui.Received(1).ConfirmAsync("Rückgängig", Arg.Is<string>(m => m.Contains("2 Datei(en)")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        // since plan 15 H1 the images go back into their archives as pages (no stored position -> appended)
        Assert.Equal(TestArchives.Page(3), await LastPageAsync(a));
        Assert.Equal(TestArchives.Page(4), await LastPageAsync(b));
        var removals = await Log.QueryAsync(new ChangeLogQuery { JobId = jobId, Actions = [ChangeAction.RemoveImages], Reverted = false }, Ct);
        Assert.Empty(removals);
        // the page changes the restore logged under the job id are part of the undo: nothing of the job stays undoable
        Assert.Empty(await Log.QueryAsync(new ChangeLogQuery { JobId = jobId, States = [ChangeState.Done], Reverted = false }, Ct));
        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("2 Bild(er) wiederhergestellt")), Arg.Any<NotificationLevel>());
    }

    [Fact]
    public async Task DecliningTheQuestionRestoresNothing()
    {
        var jobId = Guid.NewGuid();
        var a = Comic("a.cbz");
        await RemoveImageAsync(jobId, a, "003.png", 3);
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(false));

        await Actions().UndoJobAsync(jobId);

        Assert.Equal(2, PageCount(a));
        Assert.Single(await Log.QueryAsync(new ChangeLogQuery { JobId = jobId, Actions = [ChangeAction.RemoveImages], Reverted = false }, Ct));
    }

    [Fact]
    public async Task AJobThatWasUndoneAlreadyDoesNotRestoreAgain()
    {
        var jobId = Guid.NewGuid();
        var a = Comic("a.cbz");
        await RemoveImageAsync(jobId, a, "003.png", 3);
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        var actions = Actions();
        await actions.UndoJobAsync(jobId);

        await actions.UndoJobAsync(jobId);

        Assert.Equal(3, PageCount(a));
    }

    private int PageCount(string path)
    {
        using var archive = Archives.Open(path);
        return archive.PageCount;
    }

    private async Task<byte[]> LastPageAsync(string path)
    {
        using var archive = Archives.Open(path);
        return (await archive.ReadPageAsync(archive.PageCount - 1, Ct)).Data!;
    }

    [Fact]
    public async Task FinishedImageCleanupJobsOfferTheUndo()
    {
        var journal = Substitute.For<IUndoJournal>();
        journal.CanUndo(Arg.Any<Guid>()).Returns(true);
        using var jobs = new JobService(Substitute.For<IProjectStore>(), Substitute.For<ComicBaeqqer.Core.FileSystem.IFileAccessPolicy>(), TimeProvider.System, NullLogger<JobService>.Instance, journal);
        await jobs.StartAsync(Ct);
        var job = jobs.Enqueue(new JobRequest
        {
            Title = "Bildbereinigung (1 Datei)",
            Kind = BatchKind.ImageCleanup,
            Paths = ["a.cbz"],
            Run = (_, _, _) => Task.FromResult(new BatchResult { Kind = BatchKind.ImageCleanup, Files = [FileResult.Ok("a.cbz")], Outcome = BatchOutcome.Succeeded }),
        });
        for (var i = 0; i < 400 && jobs.Get(job.Id) is not { IsFinished: true }; i++)
        {
            await Task.Delay(25, Ct);
        }

        Assert.True(jobs.Get(job.Id)!.CanUndo);
        await jobs.StopAsync(Ct);
    }
}
