#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using AngleSharp.Dom;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Sorting;
using ComicBaeqqer.Web.Components.Library;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Dialogs;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// Plan 14 section 14.2/14.4 (package S2), Web side: texts and logic of the overview, catalogue and menu entries, actions, undo,
// the overview dialog and the settings tab.
public sealed class FolderSortLogicTests
{
    internal static FolderSortRow Row(string name, FolderSortStatus status = FolderSortStatus.WillMove, string folder = "Saga", bool isNew = false) => new()
    {
        Source = P("/down/" + name),
        Status = status,
        BaseFolder = P("/down"),
        Target = status is FolderSortStatus.MissingData or FolderSortStatus.Error ? null : status == FolderSortStatus.AlreadySorted ? P("/down/" + name) : P("/down/" + folder + "/" + name),
        NewFolders = isNew ? [P("/down/" + folder)] : [],
        MissingFields = status == FolderSortStatus.MissingData ? ["series"] : [],
        SimilarFolders = status == FolderSortStatus.SimilarFolder ? [P("/down/saga (2018)")] : [],
        ErrorKind = status == FolderSortStatus.Error ? FolderSortErrorKind.SourceNotWritable : FolderSortErrorKind.None,
        Selected = status is FolderSortStatus.WillMove or FolderSortStatus.SimilarFolder,
    };

    internal static string P(string path) => OperatingSystem.IsWindows() ? "C:" + path.Replace('/', '\\') : path;

    internal static FolderSortPlan Plan(params FolderSortRow[] rows) => new()
    {
        Rows = rows,
        Context = TaggingContext.FromSettings(new AppSettings()),
        FolderTemplate = "{series}",
    };

    [Fact]
    public void AConflictRowWithANumberIsCountedAsMovedAndNotAsTargetExistsAsWell()
    {
        var numbered = Row("b.cbz", FolderSortStatus.TargetExists) with { ConflictChoice = FolderSortConflictChoice.Number, Selected = true };
        var skipped = Row("c.cbz", FolderSortStatus.TargetExists);
        var plan = Plan(Row("a.cbz"), numbered, skipped);

        Assert.Equal(2, plan.MovingCount);
        Assert.Equal(1, plan.TargetExistsCount); // only the skipped conflict
        Assert.Equal("2 Dateien werden in 1 Ordner verschoben, 1 Ziel existiert", FolderSortText.PreviewSummary(plan));

        // unselecting the numbered row moves nothing for it: it is a "Ziel existiert" row again
        var unselected = FolderSortLogic.ApplySelection(plan, new Dictionary<string, bool> { [P("/down/b.cbz")] = false });
        Assert.Equal(1, unselected.MovingCount);
        Assert.Equal(2, unselected.TargetExistsCount);
    }

    [Fact]
    public void ExplicitChoicesWinButRowsThatCannotRunAreNeverSelected()
    {
        var plan = Plan(Row("a.cbz"), Row("b.cbz"), Row("c.cbz", FolderSortStatus.MissingData), Row("d.cbz", FolderSortStatus.TargetExists));

        var applied = FolderSortLogic.ApplySelection(plan, new Dictionary<string, bool> { [P("/down/a.cbz")] = false, [P("/down/c.cbz")] = true, [P("/down/d.cbz")] = true });

        Assert.Equal([false, true, false, false], applied.Rows.Select(r => r.Selected));
        Assert.Equal(1, applied.MovingCount);
    }

    [Fact]
    public void GroupsFollowTheTargetFolderNewFoldersAreMarkedAndRowsWithoutTargetComeLast()
    {
        var plan = Plan(Row("x.cbz", FolderSortStatus.MissingData), Row("a.cbz", folder: "Saga 10", isNew: true), Row("b.cbz", folder: "Saga 2"), Row("c.cbz", folder: "saga 2"));

        var groups = FolderSortLogic.Group(plan);

        Assert.Equal(OperatingSystem.IsLinux() ? 4 : 3, groups.Count);
        Assert.EndsWith("Saga 2", groups[0].Folder, StringComparison.Ordinal); // natural order: 2 before 10
        Assert.True(groups.Single(g => g.Folder?.EndsWith("Saga 10", StringComparison.Ordinal) == true).IsNew);
        Assert.Null(groups[^1].Folder);
        Assert.Single(groups[^1].Rows);
    }

    [Fact]
    public void ResultAndUndoTextsAreGerman()
    {
        var batch = new BatchResult
        {
            Kind = BatchKind.SortIntoFolder,
            Files =
            [
                FileResult.Ok("a") with { NewPath = "b" },
                FileResult.Ok("c") with { Detail = "unchanged" },
                FileResult.Fail("d", OperationStatus.Skipped, "x") with { Detail = "conflict" },
                FileResult.Fail("e", OperationStatus.WriteFailed, "x"),
                FileResult.Fail("f", OperationStatus.Skipped, "x") with { Detail = "not-selected" },
            ],
            Outcome = BatchOutcome.CompletedWithErrors,
        };

        Assert.Equal("In Ordner einsortiert: 1, 1 schon einsortiert, 1 übersprungen, 1 fehlgeschlagen, 2 leere Ordner entfernt.", FolderSortLogic.ResultText(new FolderSortRunResult(batch, Guid.NewGuid(), ["/x", "/y"])));
        Assert.Equal("In Ordner einsortiert: 0.", FolderSortLogic.ResultText(new FolderSortRunResult(batch with { Files = [] }, Guid.NewGuid(), [])));
        Assert.Equal("Einsortieren rückgängig: 1 Datei an den alten Ort zurückgelegt, 1 übersprungen, 1 fehlgeschlagen.",
            FolderSortLogic.UndoText(batch with { Files = [FileResult.Ok("a"), FileResult.Fail("b", OperationStatus.Skipped, "occupied"), FileResult.Fail("c", OperationStatus.WriteFailed, "x")] }));
        Assert.Equal("mit Nummer anhängen", FolderSortLogic.ConflictChoiceText(FolderSortConflictChoice.Number));
        Assert.Equal("überspringen", FolderSortLogic.ConflictChoiceText(FolderSortConflictChoice.Skip));
        Assert.Equal("1 Datei", FolderSortLogic.Files(1));
        Assert.Equal("3 Dateien", FolderSortLogic.Files(3));
    }

    [Fact]
    public void WarningWhenTheRenameAfterTaggingAlreadyMovesIntoFolders()
    {
        var settings = new AppSettings();
        settings.FileRename.Template = "{series}/{series} #{issue}";
        Assert.Null(FolderSortLogic.AfterTagRenameWarning(settings)); // rename after tagging is off

        settings.FileRename.RenameAfterTagging = true;
        Assert.Null(FolderSortLogic.AfterTagRenameWarning(settings)); // does not move

        settings.FileRename.Move = true;
        // the rename folder "{series}" equals the sorting folder "{series}": the promise is made
        Assert.Contains("schon einsortiert", FolderSortLogic.AfterTagRenameWarning(settings));

        settings.FileRename.RenameAfterTaggingTemplate = "{series} #{issue}"; // own template without folders
        Assert.Null(FolderSortLogic.AfterTagRenameWarning(settings));
    }

    [Fact]
    public void WarningOnlyPromisesAlreadySortedWhenBothTemplatesGiveTheSameFolder()
    {
        var settings = new AppSettings();
        settings.FileRename.RenameAfterTagging = true;
        settings.FileRename.Move = true;

        settings.FileRename.Template = "{publisher}/{series}/{series} #{issue}"; // other folder than the sorting template "{series}"
        var different = FolderSortLogic.AfterTagRenameWarning(settings)!;
        Assert.DoesNotContain("schon einsortiert", different, StringComparison.Ordinal);
        Assert.Contains("noch einmal", different, StringComparison.Ordinal);
        Assert.Contains("doppelte Verschachtelung entsteht nicht", different, StringComparison.Ordinal);

        settings.FolderSort.FolderTemplate = "{publisher}/{series}";
        Assert.Contains("schon einsortiert", FolderSortLogic.AfterTagRenameWarning(settings), StringComparison.Ordinal);

        settings.FileRename.Template = "{Publisher}\\{series}\\{series} #{issue}"; // case and separators do not matter
        Assert.Contains("schon einsortiert", FolderSortLogic.AfterTagRenameWarning(settings), StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsPreviewShowsTheFolderOfTheSampleFile()
    {
        var renamer = new FileRenamer(new MetadataTemplateFormatter(), Substitute.For<IFileAccessPolicy>());
        var settings = new AppSettings();

        Assert.Equal("Cory Doctorow's Futuristic Tales of the Here and Now", FolderSortSettingsPreview.Build(renamer, settings).Folder);

        settings.FolderSort.FolderTemplate = "{publisher}/{series} ({volume})";
        Assert.Equal("IDW Publishing/Cory Doctorow's Futuristic Tales of the Here and Now (2007)", FolderSortSettingsPreview.Build(renamer, settings).Folder);

        settings.FolderSort.FolderTemplate = "{series";
        Assert.NotNull(FolderSortSettingsPreview.Build(renamer, settings).Error);
    }
}

/// <summary>Catalogue entries, folder menu entry.</summary>
public sealed class FolderSortMenuTests
{
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IWorkspaceActions _actions = Substitute.For<IWorkspaceActions>();
    private readonly IFileBrowserService _browser = Substitute.For<IFileBrowserService>();
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly ServiceProvider _services;
    private readonly ActionCatalog _catalog;

    public FolderSortMenuTests()
    {
        _browser.GetRoots().Returns([new FileRoot("Down", "/data/down", false), new FileRoot("Ro", "/data/ro", true)]);
        _store.Current.Returns(new AppSettings());
        _workspace.Selection.Returns([File("a.cbz")]);
        var sevenZip = Substitute.For<ISevenZipRunner>();
        sevenZip.Status.Returns(new SevenZipStatus(true, "7z", null, default, null, DateTimeOffset.UtcNow));
        var services = new ServiceCollection();
        services.AddSingleton(sevenZip);
        services.AddSingleton(_store);
        services.AddSingleton(_actions);
        _services = services.BuildServiceProvider();
        _catalog = new ActionCatalog(_workspace, _actions, _browser, _store, new RecordingNavigation(), _services);
    }

    private static FileEntry File(string name, string root = "Down") => FakeFileSet.File(name) with { Location = new FileLocation(root, name) };

    [Fact]
    public async Task SelectionEntryNeedsAWritableSelectionAndRunsTheAction()
    {
        var action = _catalog.Find("sort-into-folders")!;

        Assert.Equal("In Ordner einsortieren …", action.Name);
        Assert.Equal(ActionGroup.File, action.Group);
        Assert.True(_catalog.Check(action).Enabled); // no library configuration needed
        await _catalog.ExecuteAsync(action.Id);
        await _actions.Received(1).SortIntoFoldersAsync();

        _workspace.Selection.Returns([File("a.cbz", "Ro")]);
        Assert.False(_catalog.Check(action).Enabled);
        _workspace.Selection.Returns(Array.Empty<FileEntry>());
        Assert.Equal(ActionAvailability.No("Keine Datei ausgewählt."), _catalog.Check(action));
    }

    [Fact]
    public void FileContextMenuOffersTheEntry()
    {
        var items = ContextMenuBuilder.FileItems(_catalog, _catalog.CreateContext(), () => Task.CompletedTask);

        Assert.Contains(items.SelectMany(i => i.Children ?? []), i => i.Id == "sort-into-folders" && i.Enabled);
    }

    [Fact]
    public async Task ProjectEntryNeedsAProjectView()
    {
        var action = _catalog.Find("sort-project-into-folders")!;
        _workspace.FileSet.Returns(new FakeFileSet());
        Assert.Equal(ActionAvailability.No("Nur in einer Projektansicht."), _catalog.Check(action));

        var project = Substitute.For<IFileSet>();
        project.Kind.Returns(FileSetKind.Project);
        project.ProjectId.Returns(Guid.NewGuid());
        _workspace.FileSet.Returns(project);
        Assert.True(_catalog.Check(action).Enabled);
        Assert.Equal(ActionGroup.Project, action.Group);
        await _catalog.ExecuteAsync(action.Id);
        await _actions.Received(1).SortProjectIntoFoldersAsync();
    }

    [Fact]
    public async Task FolderMenuOffersTheEntryEverywhereAndBlocksReadOnlyShares()
    {
        var ops = new FolderMenuActions(_workspace, _browser, new RecordingNavigation(), _services);
        var context = _catalog.CreateContext();
        var folder = new FileLocation("Down", "anywhere");

        var entry = ContextMenuBuilder.FolderItems(ops, folder, context).Single(i => i.Id == "folder-sort");
        Assert.Equal("Inhalt in Ordner einsortieren …", entry.Label);
        Assert.True(entry.Enabled);
        await entry.Execute!();
        await _actions.Received(1).SortFolderIntoFoldersAsync(folder);

        var readOnly = ContextMenuBuilder.FolderItems(ops, new FileLocation("Ro", "x"), context).Single(i => i.Id == "folder-sort");
        Assert.False(readOnly.Enabled);
        Assert.Equal("Nur-Lesen-Freigabe.", readOnly.Reason);
    }
}

/// <summary>The workspace actions: dialog, job, message with undo link, undo wiring.</summary>
public sealed class FolderSortActionsTests : EditorWorkspaceTestBase
{
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IFolderSortService _sorting = Substitute.For<IFolderSortService>();
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly IFileAccessPolicy _policy = Substitute.For<IFileAccessPolicy>();
    private readonly IChangeLog _log = Substitute.For<IChangeLog>();
    private readonly IUndoJournal _journal = Substitute.For<IUndoJournal>();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;
    private Action<JobSnapshot>? _subscriber;

    public FolderSortActionsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        services.AddSingleton(_sorting);
        services.AddSingleton(_filing);
        services.AddSingleton(_policy);
        services.AddSingleton(_log);
        services.AddSingleton(_journal);
        _actions = new WorkspaceActions(Workspace, _jobs, Substitute.For<IDialogLauncher>(), _ui, services.BuildServiceProvider());
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
        _jobs.Subscribe(Arg.Do<Action<JobSnapshot>>(a => _subscriber = a)).Returns(Substitute.For<IDisposable>());
        _log.QueryAsync(Arg.Any<ChangeLogQuery>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<ChangeLogEntry>>([]));
    }

    private async Task SelectManyAsync(params string[] names) => await Workspace.SetSelectionAsync([.. names.Select(n => Entry(n))], Ct);

    private static FolderSortPlan PlanOf(IReadOnlyList<string> paths, params bool[] selected) => FolderSortLogicTests.Plan(
        [.. paths.Select((p, i) => new FolderSortRow { Source = p, Status = FolderSortStatus.WillMove, Target = Path.Combine(Path.GetDirectoryName(p)!, "Saga", Path.GetFileName(p)), Selected = i >= selected.Length || selected[i] })]);

    [Fact]
    public async Task NothingSelectedShowsAHint()
    {
        await _actions.SortIntoFoldersAsync();

        await _ui.Received(1).ShowMessageAsync("In Ordner einsortieren", Arg.Is<string>(s => s.Contains("Keine Dateien")), Arg.Any<Severity>());
    }

    [Fact]
    public async Task CancellingTheOverviewStartsNoJob()
    {
        await SelectManyAsync("a.cbz");
        _actions.FolderSortDialogOverride = _ => Task.FromResult<FolderSortDialogResult?>(null);

        await _actions.SortIntoFoldersAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task UnsavedChangesAreAskedFirstAndCancelStops()
    {
        await SelectAsync("a.cbz");
        Edit(m => m.Title = "geändert");
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Cancel));
        var opened = false;
        _actions.FolderSortDialogOverride = _ =>
        {
            opened = true;
            return Task.FromResult<FolderSortDialogResult?>(null);
        };

        await _actions.SortIntoFoldersAsync();

        await _ui.Received(1).AskSaveDiscardCancelAsync("In Ordner einsortieren", Arg.Any<string>());
        Assert.False(opened);
    }

    [Fact]
    public async Task TheApprovedRowsRunAsAJobUnderItsIdAndTheMessageOffersUndo()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        FolderSortDialogRequest? seen = null;
        _actions.FolderSortDialogOverride = request =>
        {
            seen = request;
            return Task.FromResult<FolderSortDialogResult?>(new FolderSortDialogResult(PlanOf(request.Paths, true, false) with { RemoveEmptyFolders = false }));
        };
        FolderSortPlan? ran = null;
        Guid? ranJob = null;
        _sorting.ExecuteAsync(default!, default, default, default).ReturnsForAnyArgs(call =>
        {
            ran = call.Arg<FolderSortPlan>();
            ranJob = call.ArgAt<Guid>(1);
            var batch = new BatchResult
            {
                Kind = BatchKind.SortIntoFolder,
                Files = [FileResult.Ok(ran.Rows[0].Source) with { NewPath = ran.Rows[0].Target }, FileResult.Fail("b", OperationStatus.Skipped, "x") with { Detail = "not-selected" }],
                Outcome = BatchOutcome.Succeeded,
            };
            return Task.FromResult(new FolderSortRunResult(batch, ranJob.Value, ["/old"]));
        });

        await _actions.SortIntoFoldersAsync();

        Assert.Equal(2, seen!.Paths.Count);
        Assert.Equal("2 Dateien", seen.Title);
        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.SortIntoFolder, _enqueued.Kind);
        Assert.Single(_enqueued.Paths); // only the selected row
        var result = await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
        Assert.Equal(_enqueued.Id, ranJob);
        Assert.False(ran!.RemoveEmptyFolders);
        Assert.Single(ran.Rows); // exactly the rows of the job's path list
        Assert.Single(result.Files); // the not-selected placeholder is not shown
        Assert.Equal("In Ordner einsortiert: 1, 1 leerer Ordner entfernt.", result.Message);

        _subscriber!(new JobSnapshot { Id = _enqueued.Id, Title = "t", Kind = BatchKind.SortIntoFolder, State = JobState.Succeeded, Result = result });
        _ui.Received(1).NotifyWithAction("In Ordner einsortiert: 1, 1 leerer Ordner entfernt.", NotificationLevel.Success, "Rückgängig", Arg.Any<Func<Task>>());
    }

    [Fact]
    public async Task NothingMovedMeansNoUndoLink()
    {
        await SelectManyAsync("a.cbz");
        _actions.FolderSortDialogOverride = request => Task.FromResult<FolderSortDialogResult?>(new FolderSortDialogResult(PlanOf(request.Paths)));
        await _actions.SortIntoFoldersAsync();
        var result = new BatchResult { Kind = BatchKind.SortIntoFolder, Files = [FileResult.Fail("a", OperationStatus.Skipped, "x") with { Detail = "conflict" }], Outcome = BatchOutcome.Succeeded, Message = "In Ordner einsortiert: 0, 1 übersprungen." };

        _subscriber!(new JobSnapshot { Id = _enqueued!.Id, Title = "t", Kind = BatchKind.SortIntoFolder, State = JobState.Succeeded, Result = result });

        _ui.Received(1).Notify("In Ordner einsortiert: 0, 1 übersprungen.", NotificationLevel.Success);
        _ui.DidNotReceiveWithAnyArgs().NotifyWithAction(default!, default, default!, default!);
    }

    [Fact]
    public async Task SelectedFoldersMeanAllComicsInside()
    {
        var file = Entry("a.cbz");
        var folder = Entry("x.cbz") with { Name = "Saga" };
        var directory = Path.Combine(Path.GetDirectoryName(file.FullPath!)!, "Saga");
        Directory.CreateDirectory(directory);
        folder = folder with { FullPath = directory, Location = new FileLocation("Test", "Saga") };
        await Workspace.SetSelectionAsync([file, folder], Ct);
        _filing.CollectComicFilesAsync(directory, Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<string>>([Path.Combine(directory, "1.cbz"), Path.Combine(directory, "2.cbz")]));
        FolderSortDialogRequest? seen = null;
        _actions.FolderSortDialogOverride = request =>
        {
            seen = request;
            return Task.FromResult<FolderSortDialogResult?>(null);
        };

        await _actions.SortIntoFoldersAsync();

        Assert.Equal([file.FullPath!, Path.Combine(directory, "1.cbz"), Path.Combine(directory, "2.cbz")], seen!.Paths);
    }

    [Fact]
    public async Task FolderActionCollectsTheComicsOfTheFolder()
    {
        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(PathCheckResult.Allow("/data/down/inbox", new FileRoot("Down", "/data/down", false)));
        _filing.CollectComicFilesAsync("/data/down/inbox", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<string>>(["/data/down/inbox/1.cbz", "/data/down/inbox/2.cbz"]));
        FolderSortDialogRequest? seen = null;
        _actions.FolderSortDialogOverride = request =>
        {
            seen = request;
            return Task.FromResult<FolderSortDialogResult?>(null);
        };

        await _actions.SortFolderIntoFoldersAsync(new FileLocation("Down", "inbox"));

        Assert.Equal(2, seen!.Paths.Count);
        Assert.Equal("Der Ordner „inbox“ (2 Dateien)", seen.Title);
    }

    [Fact]
    public async Task FolderActionWithoutComicsShowsAMessageAndProjectActionNeedsAProject()
    {
        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(PathCheckResult.Allow("/data/down/x", new FileRoot("Down", "/data/down", false)));
        _filing.CollectComicFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<string>>([]));

        await _actions.SortFolderIntoFoldersAsync(new FileLocation("Down", "x"));
        await _actions.SortProjectIntoFoldersAsync();

        await _ui.Received(1).ShowMessageAsync("In Ordner einsortieren", Arg.Is<string>(s => s.Contains("keine Comics")), Arg.Any<Severity>());
        await _ui.Received(1).ShowMessageAsync("In Ordner einsortieren", Arg.Is<string>(s => s.Contains("Projektansicht")), Arg.Any<Severity>());
    }

    // ---- undo --------------------------------------------------------------------------------------------------------------

    private static BatchResult Undone(params FileResult[] files) => new() { Kind = BatchKind.SortIntoFolder, Files = files, Outcome = BatchOutcome.Succeeded };

    private void FilingAndTagEntriesExist() =>
        _log.QueryAsync(Arg.Any<ChangeLogQuery>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var query = call.Arg<ChangeLogQuery>();
            IReadOnlyList<ChangeLogEntry> entries = query.Actions?.Contains(ChangeAction.MoveToLibrary) == true
                ? [new ChangeLogEntry { Id = 1, TimestampUtc = DateTimeOffset.UtcNow, Action = ChangeAction.MoveToLibrary, State = ChangeState.Done, Before = new ChangePath("Down", "a.cbz") }]
                : query.Actions is null
                    ? [new ChangeLogEntry { Id = 2, TimestampUtc = DateTimeOffset.UtcNow, Action = ChangeAction.SaveTags, State = ChangeState.Done, Formats = ["cr"], Before = new ChangePath("Down", "a.cbz") }]
                    : [];
            return Task.FromResult(entries);
        });

    [Fact]
    public async Task UndoOfASortJobMovesTheFilesBackAfterConfirmation()
    {
        var jobId = Guid.NewGuid();
        _sorting.HasSortMovesAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _sorting.UndoAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(Undone(FileResult.Ok("/down/Saga/a.cbz"), FileResult.Ok("/down/Saga/b.cbz"))));

        await _actions.UndoJobAsync(jobId);

        await _ui.Received(1).ConfirmAsync("Rückgängig", Arg.Is<string>(s => s.Contains("einsortierten Dateien")), "Rückgängig machen", "Abbrechen");
        await _sorting.Received(1).UndoAsync(jobId, Arg.Any<CancellationToken>());
        _ui.Received(1).Notify("Einsortieren rückgängig: 2 Dateien an den alten Ort zurückgelegt.", NotificationLevel.Success);
        await _filing.DidNotReceiveWithAnyArgs().UndoAsync(default, default);
        await _journal.DidNotReceiveWithAnyArgs().UndoAsync(default, default!, default, default);
    }

    [Fact]
    public async Task DecliningTheUndoMovesNothing()
    {
        _sorting.HasSortMovesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(false));

        await _actions.UndoJobAsync(Guid.NewGuid());

        await _sorting.DidNotReceiveWithAnyArgs().UndoAsync(default, default);
    }

    [Fact]
    public async Task CombinedJobUndoesSortingThenFilingThenTags()
    {
        var jobId = Guid.NewGuid();
        FilingAndTagEntriesExist();
        _sorting.HasSortMovesAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _sorting.UndoAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(Undone(FileResult.Ok("/down/Saga/a.cbz"))));
        _filing.UndoAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(Undone(FileResult.Ok("/lib/b.cbz")) with { Kind = BatchKind.MoveToLibrary }));
        _journal.UndoAsync(jobId, Arg.Any<Func<IReadOnlyList<string>, Task<bool>>>(), null, Arg.Any<CancellationToken>()).Returns(Task.FromResult(new UndoResult([FileResult.Ok("/down/a.cbz")])));

        await _actions.UndoJobAsync(jobId);

        await _ui.Received(1).ConfirmAsync("Rückgängig", Arg.Is<string>(s => s.Contains("einsortierten und die in die Bibliothek verschobenen")), "Rückgängig machen", "Abbrechen");
        Received.InOrder(() =>
        {
            _sorting.UndoAsync(jobId, Arg.Any<CancellationToken>());
            _filing.UndoAsync(jobId, Arg.Any<CancellationToken>());
            _journal.UndoAsync(jobId, Arg.Any<Func<IReadOnlyList<string>, Task<bool>>>(), null, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task FailedSortUndoStopsBeforeTheFilingAndTheTags()
    {
        var jobId = Guid.NewGuid();
        FilingAndTagEntriesExist();
        _sorting.HasSortMovesAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _sorting.UndoAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(Undone(FileResult.Fail("/down/Saga/a.cbz", OperationStatus.WriteFailed, "locked"))));

        await _actions.UndoJobAsync(jobId);

        _ui.Received(1).Notify(Arg.Is<string>(s => s.Contains("1 fehlgeschlagen")), NotificationLevel.Warning);
        await _ui.Received(1).ShowErrorAsync(Arg.Any<string>(), Arg.Is<string>(s => s.Contains("locked")), Arg.Any<string?>());
        await _filing.DidNotReceiveWithAnyArgs().UndoAsync(default, default);
        await _journal.DidNotReceiveWithAnyArgs().UndoAsync(default, default!, default, default);
    }
}

/// <summary>The overview dialog "In Ordner einsortieren".</summary>
public sealed class FolderSortDialogTests : DialogTestBase
{
    private readonly IFolderSortService _sorting = Substitute.For<IFolderSortService>();
    private readonly List<FolderSortRequest> _requests = [];
    private FolderSortPlan _next = FolderSortLogicTests.Plan();

    public FolderSortDialogTests()
    {
        _sorting.PreviewAsync(default!, default).ReturnsForAnyArgs(call =>
        {
            _requests.Add(call.Arg<FolderSortRequest>());
            return Task.FromResult(_next);
        });
    }

    protected override void ConfigureOnline()
    {
        base.ConfigureOnline();
        Services.AddSingleton(_sorting);
    }

    private static FolderSortRow Row(string name, FolderSortStatus status = FolderSortStatus.WillMove, string folder = "Saga", bool isNew = false) =>
        FolderSortLogicTests.Row(name, status, folder, isNew);

    private static string P(string path) => FolderSortLogicTests.P(path);

    private async Task<Task<DialogResult?>> OpenAsync(params FolderSortRow[] rows)
    {
        _next = FolderSortLogicTests.Plan(rows);
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await dialogs.ShowAsync<FolderSortDialog>("In Ordner einsortieren", new DialogParameters { ["Request"] = new FolderSortDialogRequest([.. rows.Select(r => r.Source)], "3 Dateien") });
        WaitFor("sort-ok");
        WaitUntil(() => Assert.False(Has("sort-loading")));
        return reference.Result;
    }

    private static FolderSortDialogResult Data(DialogResult? result) => Assert.IsType<FolderSortDialogResult>(result!.Data);

    private IElement RowOf(string name) => All("sort-row").Single(r => r.GetAttribute("data-path") == P("/down/" + name));

    [Fact]
    public async Task EveryRowShowsSourceTargetAndItsStatus()
    {
        await OpenAsync(
            Row("a.cbz", isNew: true),
            Row("b.cbz", FolderSortStatus.AlreadySorted),
            Row("c.cbz", FolderSortStatus.MissingData),
            Row("d.cbz", FolderSortStatus.TargetExists),
            Row("e.cbz", FolderSortStatus.SimilarFolder, isNew: true),
            Row("f.cbz", FolderSortStatus.Error));

        Assert.Contains("3 Dateien nach ihren Tags in Ordner einsortieren", El("sort-header").TextContent);
        Assert.Equal(["wird verschoben", "schon einsortiert", "fehlende Angaben: Serie", "Ziel existiert", "ähnlicher Ordner vorhanden: „saga (2018)“ verwenden?", "Datei schreibgeschützt"],
            All("sort-status-text").Select(e => e.TextContent));
        Assert.Contains(P("/down/a.cbz"), RowOf("a.cbz").QuerySelector("[data-testid='sort-source']")!.TextContent);
        Assert.Contains(P("/down/Saga/a.cbz"), RowOf("a.cbz").QuerySelector("[data-testid='sort-target']")!.TextContent);
        Assert.NotNull(RowOf("a.cbz").QuerySelector("[data-testid='sort-new']"));
        Assert.Null(RowOf("b.cbz").QuerySelector("[data-testid='sort-new']"));
        Assert.Equal("–", RowOf("c.cbz").QuerySelector("[data-testid='sort-target']")!.TextContent.Trim());
        Assert.True(RowOf("c.cbz").QuerySelector("[data-testid='sort-include']")!.HasAttribute("disabled"));
        Assert.False(RowOf("d.cbz").QuerySelector("[data-testid='sort-include']")!.HasAttribute("checked")); // target exists: starts unselected
        Assert.NotNull(RowOf("d.cbz").QuerySelector("[data-testid='sort-conflict']"));
        Assert.NotNull(RowOf("e.cbz").QuerySelector("[data-testid='sort-similar']"));
        Assert.Equal("2 Dateien werden in 1 Ordner verschoben (1 neu), 1 schon einsortiert, 1 fehlende Angaben, 1 Ziel existiert, 1 Fehler", El("sort-summary").TextContent);
    }

    [Fact]
    public async Task TheTableIsBuiltForStackingItsColumnsOnNarrowScreens()
    {
        await OpenAsync(Row("a.cbz", isNew: true), Row("b.cbz", FolderSortStatus.TargetExists));

        // no inline widths or ellipsis: the stylesheet (FolderSortDialog.razor.css) decides, so it can stack the cells at phone width
        var table = El("sort-table");
        Assert.Contains("cb-sort-table", table.ClassName, StringComparison.Ordinal);
        Assert.Null(table.GetAttribute("style"));
        var row = RowOf("a.cbz");
        Assert.Contains("cb-sort-row", row.ClassName, StringComparison.Ordinal);
        Assert.Equal("Bisheriger Ort", row.QuerySelector("[data-testid='sort-source']")!.GetAttribute("data-label"));
        Assert.Equal("Neuer Ort", row.QuerySelector("[data-testid='sort-target']")!.GetAttribute("data-label"));
        Assert.Equal("Status", row.QuerySelector("[data-testid='sort-status']")!.GetAttribute("data-label"));
        Assert.All(new[] { "sort-source", "sort-target" }, id => Assert.Null(row.QuerySelector($"[data-testid='{id}']")!.GetAttribute("style")));
        Assert.Contains("cb-sort-arrow", row.QuerySelectorAll("td")[2].ClassName, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStylesheetStacksTheColumnsAtPhoneWidthWithoutHorizontalScrolling()
    {
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "ComicBaeqqer.Web", "Components", "Library", "FolderSortDialog.razor.css"));

        var phone = css[css.IndexOf("@media (max-width: 640px)", StringComparison.Ordinal)..];
        Assert.Contains("overflow-x: hidden", phone, StringComparison.Ordinal);
        Assert.Contains("thead", phone, StringComparison.Ordinal);
        Assert.Contains("display: grid", phone, StringComparison.Ordinal);
        Assert.Contains("white-space: normal", phone, StringComparison.Ordinal);
        Assert.Contains("grid-column: 2", phone, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SortButtonIsDisabledWithoutSelection()
    {
        await OpenAsync(Row("a.cbz"), Row("b.cbz", FolderSortStatus.AlreadySorted));
        Assert.False(El("sort-ok").HasAttribute("disabled"));

        El("sort-include").Change(false);

        Assert.True(El("sort-ok").HasAttribute("disabled"));
        Assert.StartsWith("Keine Datei wird verschoben", El("sort-summary").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingToMoveDisablesTheButton()
    {
        await OpenAsync(Row("a.cbz", FolderSortStatus.AlreadySorted), Row("b.cbz", FolderSortStatus.MissingData));

        Assert.True(El("sort-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ChangingTheTemplateBuildsThePreviewAgain()
    {
        await OpenAsync(Row("a.cbz"));
        Assert.Equal("{series}", _requests[0].FolderTemplate);
        Assert.Equal(FolderSortBase.Auto, _requests[0].BaseFolder);
        _next = FolderSortLogicTests.Plan(Row("a.cbz", folder: "DC"));

        El("sort-template").Change("{publisher}");

        WaitUntil(() => Assert.Equal("{publisher}", _requests[^1].FolderTemplate));
        WaitUntil(() => Assert.Contains(P("/down/DC/a.cbz"), El("sort-target").TextContent));
    }

    [Fact]
    public async Task TemplateErrorIsShownAndBlocksTheRun()
    {
        await OpenAsync(Row("a.cbz"));
        _next = FolderSortLogicTests.Plan(Row("a.cbz", FolderSortStatus.Error)) with { TemplateError = "unclosed brace" };

        El("sort-template").Change("{series");

        WaitUntil(() => Assert.Contains("unclosed brace", El("sort-template-error").TextContent));
        Assert.True(El("sort-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task TemplateErrorCodeIsShownInGerman()
    {
        await OpenAsync(Row("a.cbz"));
        var detail = new ComicBaeqqer.Core.Templates.TemplateErrorInfo(ComicBaeqqer.Core.Templates.TemplateErrorCode.MissingCloseBrace, "expected '}' before end of string", 0);
        _next = FolderSortLogicTests.Plan(Row("a.cbz", FolderSortStatus.Error)) with { TemplateError = detail.Message, TemplateErrorDetail = detail };

        El("sort-template").Change("{series");

        WaitUntil(() => Assert.Contains("schließende Klammer „}“ fehlt", El("sort-template-error").TextContent));
        Assert.DoesNotContain("expected", El("sort-template-error").TextContent, StringComparison.Ordinal);
        Assert.True(El("sort-ok").HasAttribute("disabled"));
    }

    [Fact]
    public async Task SaveAsDefaultStoresTheTemplate()
    {
        AppSettings? saved = null;
        SettingsStore.SaveAsync(Arg.Do<AppSettings>(s => saved = s), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>())));
        await OpenAsync(Row("a.cbz"));
        Assert.True(El("sort-template-save").HasAttribute("disabled")); // unchanged

        El("sort-template").Change("{publisher}/{series}");
        El("sort-template-save").Click();

        WaitUntil(() => Assert.Equal("{publisher}/{series}", saved?.FolderSort.FolderTemplate));
        Assert.Contains("als Standard gespeichert", El("sort-template-message").TextContent);
    }

    [Fact]
    public async Task InvalidTemplateIsNotSavedAsDefault()
    {
        SettingsStore.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string> { ["FolderSort.FolderTemplate"] = "kaputt" })));
        await OpenAsync(Row("a.cbz"));

        El("sort-template").Change("{series");
        El("sort-template-save").Click();

        WaitUntil(() => Assert.Contains("nicht gespeichert", El("sort-template-message").TextContent));
    }

    [Fact]
    public async Task ConflictChoiceNumberIsPassedToThePreview()
    {
        await OpenAsync(Row("a.cbz", FolderSortStatus.TargetExists));
        Assert.Equal(["überspringen", "mit Nummer anhängen"], El("sort-conflict").QuerySelectorAll("option").Select(o => o.TextContent));
        _next = FolderSortLogicTests.Plan(Row("a.cbz", FolderSortStatus.TargetExists) with { ConflictChoice = FolderSortConflictChoice.Number, Selected = true });

        El("sort-conflict").Change("Number");

        WaitUntil(() => Assert.Equal(FolderSortConflictChoice.Number, _requests[^1].ConflictChoices![P("/down/a.cbz")]));
        WaitUntil(() => Assert.False(El("sort-ok").HasAttribute("disabled")));
    }

    [Fact]
    public async Task SimilarFolderIsOnlyUsedWhenTheUserChecksIt()
    {
        await OpenAsync(Row("a.cbz", FolderSortStatus.SimilarFolder, isNew: true));
        Assert.Null(_requests[0].SimilarChoices);
        Assert.False(El("sort-similar").HasAttribute("checked")); // R12: a literal checked="false" rendered as checked
        _next = FolderSortLogicTests.Plan(Row("a.cbz", folder: "saga (2018)") with { UsedSimilarFolder = P("/down/saga (2018)") });

        El("sort-similar").Change(true);

        WaitUntil(() => Assert.Equal(P("/down/saga (2018)"), _requests[^1].SimilarChoices![P("/down/a.cbz")]));
        WaitUntil(() => Assert.Contains("wird verschoben (in „saga (2018)“)", El("sort-status-text").TextContent));
        Assert.True(El("sort-similar").HasAttribute("checked"));

        El("sort-similar").Change(false);
        WaitUntil(() => Assert.Null(_requests[^1].SimilarChoices));
    }

    [Fact]
    public async Task OptionsAreSentToThePreviewAndTheResultCarriesTheSelection()
    {
        var result = await OpenAsync(Row("a.cbz"), Row("b.cbz"));
        Assert.True(El("sort-remove-empty").HasAttribute("checked")); // default of the settings

        El("sort-also-rename").Change(true);
        WaitUntil(() => Assert.True(_requests[^1].AlsoRename));
        El("sort-base-own").Change(true);
        WaitUntil(() => Assert.Equal(FolderSortBase.OwnFolder, _requests[^1].BaseFolder));
        El("sort-remove-empty").Change(false);
        All("sort-include")[1].Change(false);
        El("sort-ok").Click();

        var plan = Data(await result).Plan;
        Assert.Equal(P("/down/a.cbz"), Assert.Single(plan.Selected).Source);
        Assert.False(plan.RemoveEmptyFolders);
    }

    [Fact]
    public async Task OtherBaseFolderUsesTheFolderPickerForWritableShares()
    {
        Launcher.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns(new FolderPickerResult(new FileLocation("Test", "")));
        Policy.ResolveWritableDirectory(Arg.Any<FileLocation>()).Returns(PathCheckResult.Allow(P("/data/test"), new FileRoot("Test", P("/data/test"), false)));
        Policy.ToDisplayPath(P("/data/test")).Returns("Test:/");
        await OpenAsync(Row("a.cbz"));

        El("sort-base-custom").Change(true);

        WaitUntil(() => Assert.Equal(FolderSortBase.Custom, _requests[^1].BaseFolder));
        Assert.Equal(P("/data/test"), _requests[^1].CustomBaseFolder); // the root of a share is valid
        Assert.Equal("Test:/", El("sort-base-folder").TextContent);
        await Launcher.Received(1).ShowFolderPickerAsync(Arg.Is<FolderPickerRequest>(r => r.RequireWritable));
    }

    [Fact]
    public async Task ReadOnlyBaseFolderIsRejected()
    {
        Launcher.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns(new FolderPickerResult(new FileLocation("Archiv", "")));
        Policy.ResolveWritableDirectory(Arg.Any<FileLocation>()).Returns(PathCheckResult.Deny(null, "read-only"));
        await OpenAsync(Row("a.cbz"));

        El("sort-base-custom").Change(true);

        WaitUntil(() => Assert.Contains("kann nicht einsortiert werden", El("sort-base-error").TextContent));
        Assert.Equal(FolderSortBase.Auto, _requests[^1].BaseFolder);
    }

    [Fact]
    public async Task RowsCanBeGroupedByTargetFolder()
    {
        await OpenAsync(Row("a.cbz", folder: "Saga", isNew: true), Row("b.cbz", folder: "Batman"), Row("c.cbz", folder: "Saga", isNew: true));
        Assert.False(Has("sort-group-row"));

        El("sort-group").Change(true);

        var titles = All("sort-group-title").Select(e => e.TextContent).ToList();
        Assert.Equal(2, titles.Count);
        Assert.EndsWith("Batman", titles[0], StringComparison.Ordinal);
        Assert.Single(All("sort-group-new"));
        Assert.Equal(3, All("sort-row").Count);
    }

    [Fact]
    public async Task CancelClosesWithoutResult()
    {
        var result = await OpenAsync(Row("a.cbz"));

        El("sort-cancel").Click();

        Assert.True((await result)!.Canceled);
    }
}

/// <summary>The settings tab "Einsortieren".</summary>
public sealed class FolderSortTabTests : ExplorerComponentTestBase
{
    public FolderSortTabTests() => Services.AddSingleton<IFileRenamer>(new FileRenamer(new MetadataTemplateFormatter(), Substitute.For<IFileAccessPolicy>()));

    [Fact]
    public void TemplateHasALivePreviewAndFallsBackToTheSeriesFolderTemplate()
    {
        var settings = new AppSettings();
        settings.Library.SeriesFolderTemplate = "{series} ({volume})";
        var cut = Render<FolderSortTab>(p => p.Add(c => c.Settings, settings));

        Assert.Equal("{series} ({volume})", cut.Find("[data-testid='folder-sort-template-input']").GetAttribute("placeholder"));
        Assert.StartsWith("Cory Doctorow's Futuristic Tales of the Here and Now (2007)/", cut.Find("[data-testid='folder-sort-preview-folder']").TextContent, StringComparison.Ordinal);

        cut.Find("[data-testid='folder-sort-template-input']").Input("{publisher}/{series}");

        Assert.Equal("{publisher}/{series}", settings.FolderSort.FolderTemplate);
        Assert.StartsWith("IDW Publishing/Cory Doctorow's", cut.Find("[data-testid='folder-sort-preview-folder']").TextContent, StringComparison.Ordinal);

        cut.Find("[data-testid='folder-sort-template-input']").Input("{series");
        Assert.NotEmpty(cut.FindAll("[data-testid='folder-sort-preview-error']"));
    }

    [Fact]
    public void SwitchesAndRequiredFieldsEditTheSettings()
    {
        var settings = new AppSettings();
        var cut = Render<FolderSortTab>(p => p.Add(c => c.Settings, settings));
        Assert.True(cut.Find("[data-testid='folder-sort-required-series']").HasAttribute("checked"));
        Assert.True(cut.Find("[data-testid='folder-sort-remove-empty']").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid='folder-sort-after-autotag']").HasAttribute("checked"));

        cut.Find("[data-testid='folder-sort-required-publisher']").Change(true);
        cut.Find("[data-testid='folder-sort-required-series']").Change(false);
        cut.Find("[data-testid='folder-sort-remove-empty']").Change(false);
        cut.Find("[data-testid='folder-sort-after-autotag']").Change(true);

        Assert.Equal(["publisher"], settings.FolderSort.RequiredFields);
        Assert.False(settings.FolderSort.RemoveEmptyFolders);
        Assert.True(settings.FolderSort.SortAfterAutoTag);
    }

    [Fact]
    public void ValidationErrorAndRenameWarningAreShown()
    {
        var settings = new AppSettings();
        settings.FileRename.RenameAfterTagging = true;
        settings.FileRename.Move = true;
        settings.FileRename.Template = "{series}/{series} #{issue}";
        var validation = new SettingsValidationResult(new Dictionary<string, string> { ["FolderSort.FolderTemplate"] = "The template is invalid." });

        var cut = Render<FolderSortTab>(p => p.Add(c => c.Settings, settings).Add(c => c.Validation, validation));

        Assert.NotEmpty(cut.FindAll("[data-testid='folder-sort-rename-warning']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='folder-sort-template'] .sf-error, [data-testid='folder-sort-template-error']"));
    }
}
