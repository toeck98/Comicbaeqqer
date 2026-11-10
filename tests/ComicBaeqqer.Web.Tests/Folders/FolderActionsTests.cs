#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Folders;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Folders;

// Plan 15 15.6 (package F1): the texts of the folder operations.
public sealed class FolderOperationTextTests
{
    private static FolderOperationResult Result(string code, string message = "m") =>
        new(FolderOperationStatus.Blocked, code, message, new FileLocation("Lib", "Comics"));

    [Theory]
    [InlineData("root", "Wurzel einer Freigabe")]
    [InlineData("role-folder", "Einstellungen (Ablage)")]
    [InlineData("contains-role-folder", "enthält einen Download- oder Zielordner")]
    [InlineData("read-only", "schreibgeschützt")]
    [InlineData("target-exists", "nicht zusammengeführt")]
    [InlineData("locked", "nichts verschoben")]
    [InlineData("target-inside-source", "in sich selbst")]
    [InlineData("source-not-removed", "vollständig kopiert")]
    public void ReasonsAreGermanAndNameTheProblem(string code, string expected) =>
        Assert.Contains(expected, FolderOperationText.Reason(Result(code)), StringComparison.Ordinal);

    [Fact]
    public void DoneTextsNameOldAndNewFolder()
    {
        var rename = new FolderOperationResult(FolderOperationStatus.Success, "ok", "m", new FileLocation("Down", "a")) { NewLocation = new FileLocation("Down", "b") };
        var move = new FolderOperationResult(FolderOperationStatus.Success, "ok", "m", new FileLocation("Down", "a")) { NewLocation = new FileLocation("Lib", "Neu/a") };

        Assert.Equal("Ordner „a“ umbenannt in „b“.", FolderOperationText.Done(rename, rename: true));
        Assert.Equal("Ordner „a“ verschoben nach „Neu“.", FolderOperationText.Done(move, rename: false));
    }

    [Fact]
    public void RebaseFollowsTheMovedFolderAndItsSubFolders()
    {
        var from = new FileLocation("Down", "a");
        var to = new FileLocation("Lib", "x/a");

        Assert.Equal(to, FolderOperationText.Rebase(from, from, to));
        Assert.Equal(new FileLocation("Lib", "x/a/sub/deep"), FolderOperationText.Rebase(new FileLocation("Down", "a/sub/deep"), from, to));
        Assert.Equal(new FileLocation("Down", "ab"), FolderOperationText.Rebase(new FileLocation("Down", "ab"), from, to));
        Assert.Equal(new FileLocation("Down", "other"), FolderOperationText.Rebase(new FileLocation("Down", "other"), from, to));
    }
}

// The workspace actions: dialog, service call, messages, undo link, copy route as a job.
public sealed class FolderActionsTests : EditorWorkspaceTestBase
{
    private static readonly FileLocation Folder = new("Down", "Batman");

    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IFolderOperationService _folders = Substitute.For<IFolderOperationService>();
    private readonly IFileAccessPolicy _policy = Substitute.For<IFileAccessPolicy>();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public FolderActionsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_folders);
        services.AddSingleton(_policy);
        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(call => PathCheckResult.Allow("/data/down/" + call.Arg<FileLocation>().RelativePath, new FileRoot("Down", "/data/down", false)));
        _jobs.GetJobs().Returns([]);
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
        _jobs.Subscribe(Arg.Any<Action<JobSnapshot>>()).Returns(Substitute.For<IDisposable>());
        _actions = new WorkspaceActions(Workspace, _jobs, _dialogs, _ui, services.BuildServiceProvider());
    }

    private static FolderOperationResult Ok(FileLocation from, FileLocation to, long? entry = 7) =>
        new(FolderOperationStatus.Success, "ok", "done", from) { NewLocation = to, OldPath = "/data/down/" + from.RelativePath, NewPath = "/data/down/" + to.RelativePath, ChangeEntryId = entry };

    [Fact]
    public async Task Rename_AsksForTheNameCallsTheServiceAndOffersUndo()
    {
        _actions.FolderNameDialogOverride = (_, initial, _) => Task.FromResult<string?>(initial + " (2016)");
        var target = new FileLocation("Down", "Batman (2016)");
        _folders.RenameAsync(Folder, "Batman (2016)", Arg.Any<CancellationToken>()).Returns(Ok(Folder, target));

        await _actions.RenameFolderAsync(Folder);

        await _folders.Received(1).RenameAsync(Folder, "Batman (2016)", Arg.Any<CancellationToken>());
        _ui.Received(1).NotifyWithAction("Ordner „Batman“ umbenannt in „Batman (2016)“.", NotificationLevel.Success, "Rückgängig", Arg.Any<Func<Task>>());
    }

    [Fact]
    public async Task Rename_UndoLinkCallsTheUndoOfTheEntry()
    {
        _actions.FolderNameDialogOverride = (_, _, _) => Task.FromResult<string?>("New");
        Func<Task>? undo = null;
        _ui.When(u => u.NotifyWithAction(Arg.Any<string>(), Arg.Any<NotificationLevel>(), Arg.Any<string>(), Arg.Any<Func<Task>>())).Do(c => undo = c.Arg<Func<Task>>());
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        _folders.RenameAsync(Folder, "New", Arg.Any<CancellationToken>()).Returns(Ok(Folder, new FileLocation("Down", "New"), 42));
        _folders.UndoAsync(42, null, Arg.Any<CancellationToken>()).Returns(Ok(new FileLocation("Down", "New"), Folder, null));

        await _actions.RenameFolderAsync(Folder);
        await undo!();

        await _folders.Received(1).UndoAsync(42, null, Arg.Any<CancellationToken>());
        _ui.Received().Notify(Arg.Is<string>(t => t.StartsWith("Rückgängig", StringComparison.Ordinal)), NotificationLevel.Success);
    }

    [Fact]
    public async Task Rename_BlockedFolderShowsTheHintAndDoesNotAsk()
    {
        var asked = false;
        _actions.FolderNameDialogOverride = (_, _, _) =>
        {
            asked = true;
            return Task.FromResult<string?>("x");
        };
        _folders.CheckFolder(Folder).Returns(new FolderOperationResult(FolderOperationStatus.Blocked, "role-folder", "x", Folder));

        await _actions.RenameFolderAsync(Folder);

        Assert.False(asked);
        await _ui.Received(1).ShowMessageAsync("Ordner umbenennen", Arg.Is<string>(t => t.Contains("Einstellungen", StringComparison.Ordinal)), Severity.Warning);
        await _folders.DidNotReceiveWithAnyArgs().RenameAsync(default!, default!, default);
    }

    [Fact]
    public async Task Rename_CancelledDialogOrSameNameDoesNothing()
    {
        _actions.FolderNameDialogOverride = (_, _, _) => Task.FromResult<string?>(null);
        await _actions.RenameFolderAsync(Folder);
        _actions.FolderNameDialogOverride = (_, _, _) => Task.FromResult<string?>("Batman");
        await _actions.RenameFolderAsync(Folder);

        await _folders.DidNotReceiveWithAnyArgs().RenameAsync(default!, default!, default);
    }

    [Fact]
    public async Task Rename_RunningJobInTheFolderBlocksWithAMessage()
    {
        _actions.FolderNameDialogOverride = (_, _, _) => Task.FromResult<string?>("New");
        _jobs.GetJobs().Returns([new JobSnapshot { Id = Guid.NewGuid(), Title = "Auto-Tag (3 Dateien)", Kind = BatchKind.AutoTag, State = JobState.Running, Paths = ["/data/down/Batman/a.cbz"] }]);

        await _actions.RenameFolderAsync(Folder);

        await _ui.Received(1).ShowMessageAsync("Ordner umbenennen", Arg.Is<string>(t => t.Contains("Auto-Tag", StringComparison.Ordinal)), Severity.Warning);
        await _folders.DidNotReceiveWithAnyArgs().RenameAsync(default!, default!, default);
    }

    [Fact]
    public async Task Rename_FailureOfTheServiceIsShownWithTheReason()
    {
        _actions.FolderNameDialogOverride = (_, _, _) => Task.FromResult<string?>("b");
        _folders.RenameAsync(Folder, "b", Arg.Any<CancellationToken>()).Returns(new FolderOperationResult(FolderOperationStatus.TargetExists, "target-exists", "x", Folder));

        await _actions.RenameFolderAsync(Folder);

        await _ui.Received(1).ShowMessageAsync("Ordner umbenennen", Arg.Is<string>(t => t.Contains("zusammengeführt", StringComparison.Ordinal)), Severity.Warning);
    }

    [Fact]
    public async Task Move_OnOneVolumeRunsInlineWithoutAJob()
    {
        var target = new FileLocation("Lib", "");
        _dialogs.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns(new FolderPickerResult(target));
        _folders.RequiresCopy(Folder, target).Returns(false);
        _folders.MoveAsync(Folder, target, null, Arg.Any<CancellationToken>()).Returns(Ok(Folder, new FileLocation("Lib", "Batman")));

        await _actions.MoveFolderAsync(Folder);

        await _dialogs.Received(1).ShowFolderPickerAsync(Arg.Is<FolderPickerRequest>(r => r.RequireWritable));
        await _folders.Received(1).MoveAsync(Folder, target, null, Arg.Any<CancellationToken>());
        _jobs.DidNotReceive().Enqueue(Arg.Any<JobRequest>());
        _ui.Received(1).NotifyWithAction(Arg.Is<string>(t => t.Contains("verschoben", StringComparison.Ordinal)), NotificationLevel.Success, "Rückgängig", Arg.Any<Func<Task>>());
    }

    [Fact]
    public async Task Move_ToAnotherVolumeIsAJobWithProgress()
    {
        var target = new FileLocation("Lib", "");
        _dialogs.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns(new FolderPickerResult(target));
        _folders.RequiresCopy(Folder, target).Returns(true);
        _folders.MoveAsync(Folder, target, Arg.Any<IProgress<BatchProgress>>(), Arg.Any<CancellationToken>()).Returns(Ok(Folder, new FileLocation("Lib", "Batman")) with { Copied = true });

        await _actions.MoveFolderAsync(Folder);

        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.MoveFolder, _enqueued!.Kind);
        Assert.Equal(["/data/down/Batman"], _enqueued.Paths);
        await _folders.DidNotReceiveWithAnyArgs().MoveAsync(default!, default!, default, default);
        var progress = Substitute.For<IProgress<BatchProgress>>();
        var batch = await _enqueued.Run(_enqueued.Paths, progress, CancellationToken.None);
        Assert.Equal(BatchOutcome.Succeeded, batch.Outcome);
        Assert.Equal(OperationStatus.Success, Assert.Single(batch.Files).Status);
        await _folders.Received(1).MoveAsync(Folder, target, progress, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Move_CancelledPickerDoesNothing()
    {
        _dialogs.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns((FolderPickerResult?)null);

        await _actions.MoveFolderAsync(Folder);

        await _folders.DidNotReceiveWithAnyArgs().MoveAsync(default!, default!, default, default);
        _jobs.DidNotReceive().Enqueue(Arg.Any<JobRequest>());
    }

    [Fact]
    public async Task NewFolder_AsksForTheNameAndCreatesIt()
    {
        _actions.FolderNameDialogOverride = (_, _, ok) => Task.FromResult<string?>(ok == "Anlegen" ? "Neu" : null);
        var created = new FileLocation("Down", "Batman/Neu");
        _folders.CreateAsync(Folder, "Neu", Arg.Any<CancellationToken>()).Returns(new FolderOperationResult(FolderOperationStatus.Success, "ok", "m", created) { NewLocation = created });

        await _actions.NewFolderAsync(Folder);

        await _folders.Received(1).CreateAsync(Folder, "Neu", Arg.Any<CancellationToken>());
        _ui.Received(1).Notify("Ordner „Neu“ angelegt.", NotificationLevel.Success);
    }
}
