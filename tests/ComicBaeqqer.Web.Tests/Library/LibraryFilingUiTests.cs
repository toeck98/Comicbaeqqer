#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Jobs;
using ComicBaeqqer.Web.Components.Library;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// Plan 09 section 9.1 (package D2), Web side: texts and logic of the preview dialog, catalogue entries, folder menu, actions, undo.
public sealed class LibraryFilingLogicTests
{
    private static FilingRow Row(string source, string series = "Saga", bool ready = true, bool selected = true, FilingConflict conflict = FilingConflict.None, string? error = null, string category = "comic") => new()
    {
        Source = source,
        Series = series,
        Category = category,
        Target = error is null ? "/lib/" + Path.GetFileName(source) : null,
        Ready = ready,
        MissingFields = ready ? [] : ["series", "issue"],
        Conflict = conflict,
        Error = error,
        Selected = selected,
    };

    [Fact]
    public void GroupsAreBuiltPerSeriesInNaturalOrder()
    {
        var preview = new FilingPreview([Row("/d/a1", "Saga 10"), Row("/d/a2", "Saga 2"), Row("/d/a3", "saga 2"), Row("/d/a4", "")], "t", null);

        var groups = LibraryFilingLogic.Group(preview);

        Assert.Equal(["", "Saga 2", "Saga 10"], groups.Select(g => g.Series));
        Assert.Equal("(ohne Serie)", groups[0].Title);
        Assert.Equal(2, groups[1].Rows.Count); // case-insensitive
    }

    [Fact]
    public void NotReadyTextNamesTheMissingFields()
    {
        Assert.Equal("Nicht bereit: Serie, Nummer", LibraryFilingLogic.NotReadyText(Row("/x", ready: false)));
        Assert.Equal("", LibraryFilingLogic.NotReadyText(Row("/x")));
        Assert.Equal("Comic-Vine-ID", LibraryFilingLogic.FieldName("comicvine"));
        Assert.Equal("Verlag", LibraryFilingLogic.FieldName("publisher"));
        Assert.Equal("Jahr", LibraryFilingLogic.FieldName("year"));
    }

    [Fact]
    public void ResolutionsFollowThePlan()
    {
        Assert.Equal([FilingResolution.Skip, FilingResolution.KeepBoth, FilingResolution.Replace], LibraryFilingLogic.ResolutionsFor(FilingConflict.Different));
        Assert.Equal([FilingResolution.Skip, FilingResolution.TrashSource], LibraryFilingLogic.ResolutionsFor(FilingConflict.Duplicate));
        Assert.Empty(LibraryFilingLogic.ResolutionsFor(FilingConflict.None));
        Assert.Equal("Überspringen", LibraryFilingLogic.ResolutionText(FilingResolution.Skip));
        Assert.Equal("Mit Zusatz (1) ablegen", LibraryFilingLogic.ResolutionText(FilingResolution.KeepBoth));
        Assert.Equal("Vorhandene Datei in den Papierkorb und ersetzen", LibraryFilingLogic.ResolutionText(FilingResolution.Replace));
        Assert.Contains("Dublette", LibraryFilingLogic.ConflictText(FilingConflict.Duplicate));
    }

    [Fact]
    public void WarningsHaveGermanTexts()
    {
        foreach (var code in new[] { FilingWarnings.NameTooLong, FilingWarnings.InvalidCharacters, FilingWarnings.ReadOnlyTarget, FilingWarnings.NoTargetFolder, FilingWarnings.AlreadyInPlace })
        {
            Assert.DoesNotContain("The ", LibraryFilingLogic.WarningText(new FilingWarning(code, "The English text")), StringComparison.Ordinal);
        }

        Assert.Equal("other", LibraryFilingLogic.WarningText(new FilingWarning("unknown", "other")));
    }

    [Fact]
    public void CarryKeepsTheChoicesOfTheUserWhereTheyStillApply()
    {
        var fresh = new FilingPreview(
            [Row("/a", conflict: FilingConflict.Different), Row("/b", conflict: FilingConflict.Duplicate), Row("/c"), Row("/d", error: "boom", selected: false)],
            "t",
            null);

        var carried = LibraryFilingLogic.Carry(
            fresh,
            new Dictionary<string, bool> { ["/c"] = false, ["/d"] = true },
            new Dictionary<string, FilingResolution> { ["/a"] = FilingResolution.KeepBoth, ["/b"] = FilingResolution.Replace });

        Assert.Equal(FilingResolution.KeepBoth, carried.Rows[0].Resolution);
        Assert.Equal(FilingResolution.Skip, carried.Rows[1].Resolution); // Replace is not offered for duplicates
        Assert.False(carried.Rows[2].Selected);
        Assert.False(carried.Rows[3].Selected); // a row that cannot run is never selected
    }

    [Fact]
    public void SummaryCountsSelectedNotReadyAndConflicts()
    {
        var preview = new FilingPreview([Row("/a"), Row("/b", conflict: FilingConflict.Different), Row("/c", ready: false, selected: false)], "t", null);

        Assert.Equal("1 Datei wird in die Bibliothek verschoben, 1 nicht bereit, 1 mit vorhandenem Ziel übersprungen.", LibraryFilingLogic.Summary(preview));

        // R8: the summary counts what really happens, not what is merely selected.
        var resolved = new FilingPreview(
            [Row("/a"), Row("/b", conflict: FilingConflict.Different) with { Resolution = FilingResolution.KeepBoth }, Row("/c", conflict: FilingConflict.Duplicate) with { Resolution = FilingResolution.TrashSource }],
            "t",
            null);
        Assert.Equal("2 Dateien werden in die Bibliothek verschoben, 1 mit vorhandenem Ziel, 1 Quelle(n) in den Papierkorb.", LibraryFilingLogic.Summary(resolved));
        Assert.Equal("1 Datei wird in die Bibliothek verschoben.", LibraryFilingLogic.Summary(new FilingPreview([Row("/a")], "t", null)));
    }

    [Fact]
    public void ReasonsOfFilesThatStayAreGerman()
    {
        Assert.Equal("Pflichtfelder fehlen (series)", LibraryFilingLogic.GermanReason("required fields are missing (series)"));
        Assert.Equal("Ziel existiert bereits", LibraryFilingLogic.GermanReason("the target already exists"));
        Assert.Equal("Ziel existiert (gleiche Datei)", LibraryFilingLogic.GermanReason("the target exists and is the same file (duplicate)"));
        Assert.Equal("unbekannt", LibraryFilingLogic.GermanReason("unbekannt"));
    }

    [Fact]
    public void ResultTextAndCategories()
    {
        Assert.Equal("In die Bibliothek verschoben: 3, 1 übersprungen, 2 fehlgeschlagen, 4 leere Ordner entfernt.", LibraryFilingLogic.ResultText(3, 1, 2, 4));
        Assert.Equal("In die Bibliothek verschoben: 0.", LibraryFilingLogic.ResultText(0, 0, 0, 0));
        Assert.Equal(["comic", "manga"], LibraryFilingLogic.Categories("comic"));
        Assert.Equal(["comic", "manga", "bd"], LibraryFilingLogic.Categories("BD"));
        Assert.Equal("Manga", LibraryFilingLogic.CategoryName("manga"));
    }

    [Theory]
    [InlineData("/down/Serie/a.cbz", "/lib/Comics/Saga/a.cbz", "Comics/Saga")]
    [InlineData("/down/a.cbz", "/lib/a.cbz", "lib")]
    [InlineData("/down/a.cbz", "/down/b.cbz", null)]
    [InlineData("/down/a.cbz", null, null)]
    public void JobResultsShowWhereAFileWent(string path, string? newPath, string? hint) =>
        Assert.Equal(hint, JobsText.TargetHint(OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path, OperatingSystem.IsWindows() ? newPath?.Replace('/', '\\') : newPath));
}

/// <summary>Catalogue entries and the folder menu entry of the filing action.</summary>
public sealed class LibraryFilingMenuTests
{
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IWorkspaceActions _actions = Substitute.For<IWorkspaceActions>();
    private readonly IFileBrowserService _browser = Substitute.For<IFileBrowserService>();
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly AppSettings _settings = new();
    private readonly ServiceProvider _services;
    private readonly ActionCatalog _catalog;

    public LibraryFilingMenuTests()
    {
        _browser.GetRoots().Returns([new FileRoot("Down", "/data/down", false), new FileRoot("Lib", "/data/lib", false), new FileRoot("Ro", "/data/ro", true)]);
        _store.Current.Returns(_settings);
        _settings.Sources.ComicVine.ApiKey = "key";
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

    private void Configure()
    {
        _settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "inbox" }];
        _settings.Library.Targets = [new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "Comics" }];
    }

    private void OpenFolder(FileLocation folder) => _workspace.FileSet.Returns(new FakeFileSet { Folder = folder });

    [Fact]
    public void MoveToLibraryNeedsATargetFolderAndAWritableSelection()
    {
        var action = _catalog.Find("move-to-library")!;

        Assert.Equal(ActionAvailability.No("Kein Zielordner festgelegt (Einstellungen › Ablage)."), _catalog.Check(action));

        Configure();
        Assert.True(_catalog.Check(action).Enabled);

        _workspace.Selection.Returns([File("a.cbz", "Ro")]);
        Assert.False(_catalog.Check(action).Enabled);

        _workspace.Selection.Returns(Array.Empty<FileEntry>());
        Assert.Equal(ActionAvailability.No("Keine Datei ausgewählt."), _catalog.Check(action));
        Assert.Equal(ActionGroup.File, action.Group);
        Assert.Equal("In Bibliothek verschieben", action.Name);
    }

    [Fact]
    public async Task MoveToLibraryRunsTheWorkspaceAction()
    {
        Configure();

        await _catalog.ExecuteAsync("move-to-library");

        await _actions.Received(1).MoveToLibraryAsync();
    }

    [Fact]
    public async Task FolderActionIsOnlyAvailableInTheDownloadArea()
    {
        Configure();
        var action = _catalog.Find("move-folder-to-library")!;

        OpenFolder(new FileLocation("Down", "inbox/Saga"));
        Assert.True(_catalog.Check(action).Enabled);
        await _catalog.ExecuteAsync(action.Id);
        await _actions.Received(1).MoveFolderToLibraryAsync(new FileLocation("Down", "inbox/Saga"));

        OpenFolder(new FileLocation("Down", "elsewhere"));
        Assert.Equal(ActionAvailability.No("Der Ordner liegt nicht in einem Download-Ordner."), _catalog.Check(action));

        _workspace.FileSet.Returns((IFileSet?)null);
        Assert.Equal(ActionAvailability.No("Nur in einer Ordneransicht."), _catalog.Check(action));
    }

    [Fact]
    public void ProjectActionNeedsAProjectView()
    {
        Configure();
        var action = _catalog.Find("move-project-to-library")!;

        _workspace.FileSet.Returns(new FakeFileSet());
        Assert.Equal(ActionAvailability.No("Nur in einer Projektansicht."), _catalog.Check(action));

        var project = Substitute.For<IFileSet>();
        project.Kind.Returns(FileSetKind.Project);
        project.ProjectId.Returns(Guid.NewGuid());
        _workspace.FileSet.Returns(project);
        Assert.True(_catalog.Check(action).Enabled);
        Assert.Equal(ActionGroup.Project, action.Group);
    }

    [Fact]
    public void FolderMenuOffersTheEntryOnlyInTheDownloadArea()
    {
        Configure();
        var ops = new FolderMenuActions(_workspace, _browser, new RecordingNavigation(), _services);
        var context = _catalog.CreateContext();

        var inside = ContextMenuBuilder.FolderItems(ops, new FileLocation("Down", "inbox/Saga"), context);
        var outside = ContextMenuBuilder.FolderItems(ops, new FileLocation("Down", "other"), context);

        var entry = inside.Single(i => i.Id == "folder-to-library");
        Assert.True(entry.Enabled);
        Assert.Contains("Serie fertig", entry.Label);
        Assert.DoesNotContain(outside, i => i.Id == "folder-to-library");
        Assert.Contains(outside, i => i.Id == "folder-auto-tag"); // the rest of the menu is unchanged
    }

    [Fact]
    public async Task FolderMenuEntryIsDisabledWithAReasonAndRunsTheFolderAction()
    {
        Configure();
        var ops = new FolderMenuActions(_workspace, _browser, new RecordingNavigation(), _services);
        var folder = new FileLocation("Down", "inbox/Saga");
        var context = _catalog.CreateContext();

        await ContextMenuBuilder.FolderItems(ops, folder, context).Single(i => i.Id == "folder-to-library").Execute!();
        await _actions.Received(1).MoveFolderToLibraryAsync(folder);

        _settings.Library.Targets = [];
        var disabled = ContextMenuBuilder.FolderItems(ops, folder, context).Single(i => i.Id == "folder-to-library");
        Assert.False(disabled.Enabled);
        Assert.Equal("Kein Zielordner festgelegt (Einstellungen › Ablage).", disabled.Reason);
    }
}

/// <summary>The workspace actions: dialog, job, extras, auto-tag step, undo.</summary>
public sealed class LibraryFilingActionsTests : EditorWorkspaceTestBase
{
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly IFileAccessPolicy _policy = Substitute.For<IFileAccessPolicy>();
    private readonly IChangeLog _log = Substitute.For<IChangeLog>();
    private readonly AppSettings _settings = new();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public LibraryFilingActionsTests()
    {
        Settings.Current.Returns(_settings);
        _settings.Library.Targets = [new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "Comics" }];
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        services.AddSingleton(_filing);
        services.AddSingleton(_policy);
        services.AddSingleton(_log);
        _actions = new WorkspaceActions(Workspace, _jobs, Substitute.For<IDialogLauncher>(), _ui, services.BuildServiceProvider());
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        // plan 11: files outside every download folder are general, so the question "In welche Bibliothek?" comes first
        _actions.LibraryChoiceDialogOverride = _ => Task.FromResult<LibraryChoiceResult?>(new LibraryChoiceResult(GeneralLibraryChoices.ByField, false));
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
    }

    private static FilingPreview Preview(params string[] sources) => new(
        [.. sources.Select(s => new FilingRow { Source = s, Target = "/lib/" + Path.GetFileName(s), Selected = true })],
        "{series}",
        null);

    private async Task SelectManyAsync(params string[] names) => await Workspace.SetSelectionAsync([.. names.Select(n => Entry(n))], Ct);

    [Fact]
    public async Task WithoutATargetFolderTheUserIsToldWhereToSetOne()
    {
        _settings.Library.Targets = [];
        await SelectManyAsync("a.cbz");

        await _actions.MoveToLibraryAsync();

        await _ui.Received(1).ShowMessageAsync("In Bibliothek verschieben", Arg.Is<string>(s => s.Contains("Zielordner")), Arg.Any<Severity>());
        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task NothingSelectedShowsAHint()
    {
        await _actions.MoveToLibraryAsync();

        await _ui.Received(1).ShowMessageAsync("In Bibliothek verschieben", Arg.Is<string>(s => s.Contains("Keine Dateien")), Arg.Any<Severity>());
    }

    [Fact]
    public async Task CancellingThePreviewStartsNoJob()
    {
        await SelectManyAsync("a.cbz");
        _actions.LibraryFilingDialogOverride = _ => Task.FromResult<LibraryFilingResult?>(null);

        await _actions.MoveToLibraryAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task TheApprovedRowsStartAJobThatUsesTheJobIdForTheChangeLog()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        LibraryFilingRequest? seen = null;
        FilingPreview? preview = null;
        _actions.LibraryFilingDialogOverride = request =>
        {
            seen = request;
            preview = Preview([.. request.Paths]) with { Rows = [.. Preview([.. request.Paths]).Rows.Select((r, i) => r with { Selected = i == 0 })] };
            return Task.FromResult<LibraryFilingResult?>(new LibraryFilingResult(preview, RemoveEmptyFolders: false, TakeCompanionFiles: true));
        };
        FilingRunOptions? options = null;
        FilingPreview? ran = null;
        _filing.RunAsync(default!, default!, default, default).ReturnsForAnyArgs(call =>
        {
            ran = call.Arg<FilingPreview>();
            options = call.Arg<FilingRunOptions>();
            var batch = new BatchResult
            {
                Kind = BatchKind.MoveToLibrary,
                Files = [FileResult.Ok("a") with { NewPath = "/lib/a" }, FileResult.Fail("b", OperationStatus.Skipped, "x") with { Detail = "not-selected" }],
                Outcome = BatchOutcome.Succeeded,
                StartedUtc = DateTimeOffset.UtcNow,
                FinishedUtc = DateTimeOffset.UtcNow,
            };
            return Task.FromResult(new FilingRunResult(batch, options.JobId!.Value, ["/down/empty"], []));
        });

        await _actions.MoveToLibraryAsync();

        Assert.Equal(2, seen!.Paths.Count);
        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.MoveToLibrary, _enqueued.Kind);
        Assert.Single(_enqueued.Paths); // only the selected row
        var result = await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
        Assert.Equal(_enqueued.Id, options!.JobId);
        Assert.False(options.RemoveEmptyFolders);
        Assert.True(options.TakeCompanionFiles);
        Assert.Single(ran!.Rows); // exactly the rows of the job's path list
        Assert.Single(result.Files); // the not-selected placeholder is not shown
        Assert.Equal("In die Bibliothek verschoben: 1, 1 leere Ordner entfernt.", result.Message);
    }

    [Fact]
    public async Task RetryRunsOnlyTheRequestedPaths()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        _actions.LibraryFilingDialogOverride = request => Task.FromResult<LibraryFilingResult?>(new LibraryFilingResult(Preview([.. request.Paths]), true, false));
        FilingPreview? ran = null;
        _filing.RunAsync(default!, default!, default, default).ReturnsForAnyArgs(call =>
        {
            ran = call.Arg<FilingPreview>();
            return Task.FromResult(new FilingRunResult(new BatchResult { Kind = BatchKind.MoveToLibrary, Files = [], Outcome = BatchOutcome.Succeeded }, Guid.NewGuid(), [], []));
        });
        await _actions.MoveToLibraryAsync();

        await _enqueued!.Run([_enqueued.Paths[1]], new Progress<BatchProgress>(), Ct);

        Assert.Equal(_enqueued.Paths[1], Assert.Single(ran!.Rows).Source);
    }

    [Fact]
    public async Task FolderActionCollectsTheComicsOfTheFolderAndShowsThePreview()
    {
        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(PathCheckResult.Allow("/data/down/inbox/Saga", new FileRoot("Down", "/data/down", false)));
        _filing.CollectComicFilesAsync("/data/down/inbox/Saga", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<string>>(["/data/down/inbox/Saga/1.cbz", "/data/down/inbox/Saga/2.cbz"]));
        LibraryFilingRequest? seen = null;
        _actions.LibraryFilingDialogOverride = request =>
        {
            seen = request;
            return Task.FromResult<LibraryFilingResult?>(null);
        };

        await _actions.MoveFolderToLibraryAsync(new FileLocation("Down", "inbox/Saga"));

        Assert.Equal(2, seen!.Paths.Count);
        Assert.Contains("Saga", seen.Title);
    }

    [Fact]
    public async Task FolderActionWithoutComicsOrAccessShowsAMessage()
    {
        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(PathCheckResult.Allow("/data/down/x", new FileRoot("Down", "/data/down", false)));
        _filing.CollectComicFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<string>>([]));

        await _actions.MoveFolderToLibraryAsync(new FileLocation("Down", "x"));
        await _ui.Received(1).ShowMessageAsync("In Bibliothek verschieben", Arg.Is<string>(s => s.Contains("keine Comics")), Arg.Any<Severity>());

        _policy.Resolve(Arg.Any<FileLocation>(), FileAccessKind.List).Returns(PathCheckResult.Deny(null, "nope"));
        await _actions.MoveFolderToLibraryAsync(new FileLocation("Down", "x"));
        await _ui.Received(1).ShowMessageAsync("In Bibliothek verschieben", Arg.Is<string>(s => s.Contains("nicht zugänglich")), Arg.Any<Severity>());
    }

    [Fact]
    public async Task ProjectActionNeedsAProjectView()
    {
        await _actions.MoveProjectToLibraryAsync();

        await _ui.Received(1).ShowMessageAsync("In Bibliothek verschieben", Arg.Is<string>(s => s.Contains("Projektansicht")), Arg.Any<Severity>());
    }

    // ---- plan 11 11.1: which library ---------------------------------------------------------------------------------------

    // Files are named by their folder: c-* in the comic download folder, m-* in the manga one, g-* in the general one, o-* outside.
    private void UseCategoryFolders()
    {
        _settings.Library.DownloadFolders =
        [
            new LibraryFolderSetting { Root = "Down", Path = "", Category = "general" },
            new LibraryFolderSetting { Root = "Down", Path = "Comics", Category = "comic" },
            new LibraryFolderSetting { Root = "Down", Path = "Mangas", Category = "manga" },
        ];
        _policy.ToLocation(Arg.Any<string>()).Returns(call =>
        {
            var name = Path.GetFileName(call.Arg<string>());
            return name switch
            {
                _ when name.StartsWith("c-", StringComparison.Ordinal) => new FileLocation("Down", "Comics/" + name),
                _ when name.StartsWith("m-", StringComparison.Ordinal) => new FileLocation("Down", "Mangas/" + name),
                _ when name.StartsWith("g-", StringComparison.Ordinal) => new FileLocation("Down", "x/" + name),
                _ => null,
            };
        });
    }

    private (List<LibraryChoiceRequest> Questions, List<LibraryFilingRequest> Previews) Spy(string answer = GeneralLibraryChoices.Manga, bool remember = false)
    {
        var questions = new List<LibraryChoiceRequest>();
        var previews = new List<LibraryFilingRequest>();
        _actions.LibraryChoiceDialogOverride = request =>
        {
            questions.Add(request);
            return Task.FromResult<LibraryChoiceResult?>(new LibraryChoiceResult(answer, remember));
        };
        _actions.LibraryFilingDialogOverride = request =>
        {
            previews.Add(request);
            return Task.FromResult<LibraryFilingResult?>(null);
        };
        return (questions, previews);
    }

    [Fact]
    public async Task OnlyCategoryFoldersMeansNoQuestion()
    {
        UseCategoryFolders();
        var (questions, previews) = Spy();
        await SelectManyAsync("c-1.cbz", "m-1.cbz");

        await _actions.MoveToLibraryAsync();

        Assert.Empty(questions);
        Assert.Single(previews);
    }

    [Fact]
    public async Task GeneralFilesAskOnceAndThePreviewGetsTheAnswer()
    {
        UseCategoryFolders();
        var (questions, previews) = Spy(GeneralLibraryChoices.Manga);
        await SelectManyAsync("g-1.cbz", "g-2.cbz");

        await _actions.MoveToLibraryAsync();

        var question = Assert.Single(questions);
        Assert.Equal(2, question.GeneralCount);
        Assert.Equal(2, question.TotalCount);
        Assert.Equal(GeneralLibraryChoices.Manga, Assert.Single(previews).GeneralChoice);
    }

    [Fact]
    public async Task FilesOutsideEveryDownloadFolderCountAsGeneral()
    {
        UseCategoryFolders();
        var (questions, _) = Spy();
        await SelectManyAsync("o-1.cbz");

        await _actions.MoveToLibraryAsync();

        Assert.Equal(1, Assert.Single(questions).GeneralCount);
    }

    [Fact]
    public async Task MixedSelectionAsksOnceForTheGeneralFilesOnly()
    {
        UseCategoryFolders();
        var (questions, previews) = Spy(GeneralLibraryChoices.Comic);
        await SelectManyAsync("c-1.cbz", "m-1.cbz", "g-1.cbz", "g-2.cbz", "o-1.cbz");

        await _actions.MoveToLibraryAsync();

        var question = Assert.Single(questions);
        Assert.Equal(3, question.GeneralCount);
        Assert.Equal(5, question.TotalCount);
        Assert.Equal(5, Assert.Single(previews).Paths.Count);
    }

    [Fact]
    public async Task CancellingTheQuestionStopsBeforeThePreview()
    {
        UseCategoryFolders();
        var (_, previews) = Spy();
        _actions.LibraryChoiceDialogOverride = _ => Task.FromResult<LibraryChoiceResult?>(null);
        await SelectManyAsync("g-1.cbz");

        await _actions.MoveToLibraryAsync();

        Assert.Empty(previews);
        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task RememberStoresTheChoiceForTheGeneralFolderOnly()
    {
        UseCategoryFolders();
        Spy(GeneralLibraryChoices.ByField, remember: true);
        AppSettings? saved = null;
        Settings.SaveAsync(Arg.Do<AppSettings>(s => saved = s), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>())));
        await SelectManyAsync("c-1.cbz", "g-1.cbz");

        await _actions.MoveToLibraryAsync();

        Assert.NotNull(saved);
        Assert.Equal(["field", "", ""], saved.Library.DownloadFolders.Select(f => f.RememberedGeneralChoice));
    }

    [Fact]
    public async Task WithoutRememberTheStoredChoiceIsCleared()
    {
        UseCategoryFolders();
        _settings.Library.DownloadFolders[0].RememberedGeneralChoice = "manga";
        Spy(GeneralLibraryChoices.Comic, remember: false);
        AppSettings? saved = null;
        Settings.SaveAsync(Arg.Do<AppSettings>(s => saved = s), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>())));
        await SelectManyAsync("g-1.cbz");

        await _actions.MoveToLibraryAsync();

        Assert.Equal("", saved!.Library.DownloadFolders[0].RememberedGeneralChoice);
    }

    [Fact]
    public async Task RememberedChoiceOnlyPreselectsTheQuestionWhichStillAppears()
    {
        UseCategoryFolders();
        _settings.Library.DownloadFolders[0].RememberedGeneralChoice = "manga";
        var (questions, _) = Spy();
        await SelectManyAsync("g-1.cbz");

        await _actions.MoveToLibraryAsync();

        var question = Assert.Single(questions);
        Assert.Equal("manga", question.Preselected);
        Assert.True(question.RememberPreselected);
    }

    [Fact]
    public async Task NothingRememberedMeansNoPreselection()
    {
        UseCategoryFolders();
        var (questions, _) = Spy();
        await SelectManyAsync("g-1.cbz");

        await _actions.MoveToLibraryAsync();

        var question = Assert.Single(questions);
        Assert.Equal("", question.Preselected);
        Assert.False(question.RememberPreselected);
    }

    [Fact]
    public void LibraryChoiceLogic_PicksTheFirstRememberedChoiceOfTheGeneralFolders()
    {
        var library = new LibrarySettings
        {
            DownloadFolders =
            [
                new LibraryFolderSetting { Root = "Down", Path = "a", Category = "general", RememberedGeneralChoice = "" },
                new LibraryFolderSetting { Root = "Down", Path = "b", Category = "general", RememberedGeneralChoice = "comic" },
                new LibraryFolderSetting { Root = "Down", Path = "c", Category = "comic", RememberedGeneralChoice = "manga" },
            ],
        };
        _policy.ToLocation(Arg.Any<string>()).Returns(call => new FileLocation("Down", Path.GetFileName(Path.GetDirectoryName(call.Arg<string>()))!));

        Assert.Equal("comic", LibraryChoiceLogic.Remembered(["/x/a/1.cbz", "/x/b/2.cbz", "/x/c/3.cbz"], library, _policy));
        Assert.Equal("", LibraryChoiceLogic.Remembered(["/x/c/3.cbz"], library, _policy)); // comic folder: never asked, nothing remembered
    }

    // ---- after auto-tag --------------------------------------------------------------------------------------------------

    private static BatchResult Tagged() => new()
    {
        Kind = BatchKind.AutoTag,
        Files = [FileResult.Ok("/d/a.cbz")],
        Outcome = BatchOutcome.Succeeded,
        StartedUtc = DateTimeOffset.UtcNow,
        FinishedUtc = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task LibraryStepDoesNothingWhenTheSwitchIsOff()
    {
        var tagged = Tagged();
        var run = _actions.WithLibraryStep((_, _, _) => Task.FromResult(tagged), Workspace.CreateContext(), Guid.NewGuid(), enabled: false);

        var result = await run(["/d/a.cbz"], new Progress<BatchProgress>(), Ct);

        Assert.Same(tagged, result);
        await _filing.DidNotReceiveWithAnyArgs().FileAfterTaggingAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task LibraryStepFilesTheTaggedFilesUnderTheJobIdAndReportsTheCounts()
    {
        var tagged = Tagged();
        var jobId = Guid.NewGuid();
        var filed = tagged with { Files = [FileResult.Ok("/d/a.cbz") with { NewPath = "/lib/a.cbz" }] };
        _filing.FileAfterTaggingAsync(tagged, Arg.Any<TaggingContext>(), jobId, Arg.Any<CancellationToken>(), "").Returns(Task.FromResult(new FilingAfterTagResult(filed, 1, 2, jobId)));
        var run = _actions.WithLibraryStep((_, _, _) => Task.FromResult(tagged), Workspace.CreateContext(), jobId, enabled: true);

        var result = await run(["/d/a.cbz"], new Progress<BatchProgress>(), Ct);

        Assert.Equal("/lib/a.cbz", result.Files[0].NewPath);
        Assert.Equal("In die Bibliothek verschoben: 1, nicht verschoben: 2.", result.Message);
    }

    [Theory]
    [InlineData("comic")]
    [InlineData("manga")]
    [InlineData("field")]
    public async Task LibraryStepPassesTheChoiceForGeneralFilesToTheService(string choice)
    {
        var tagged = Tagged();
        _filing.FileAfterTaggingAsync(default!, default!, default, default, default!).ReturnsForAnyArgs(Task.FromResult(new FilingAfterTagResult(tagged, 0, 0, null)));
        var run = _actions.WithLibraryStep((_, _, _) => Task.FromResult(tagged), Workspace.CreateContext(), Guid.NewGuid(), enabled: true, generalChoice: choice);

        await run(["/d/a.cbz"], new Progress<BatchProgress>(), Ct);

        await _filing.Received(1).FileAfterTaggingAsync(tagged, Arg.Any<TaggingContext>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), choice);
    }

    [Fact]
    public async Task LibraryStepKeepsTheTagResultWhenFilingFails()
    {
        var tagged = Tagged();
        _filing.FileAfterTaggingAsync(default!, default!, default, default).ReturnsForAnyArgs<Task<FilingAfterTagResult>>(_ => throw new IOException("share gone"));
        var run = _actions.WithLibraryStep((_, _, _) => Task.FromResult(tagged), Workspace.CreateContext(), Guid.NewGuid(), enabled: true);

        var result = await run(["/d/a.cbz"], new Progress<BatchProgress>(), Ct);

        Assert.Same(tagged, result);
        _ui.Received(1).Notify(Arg.Is<string>(s => s.Contains("fehlgeschlagen")), NotificationLevel.Warning);
    }

    [Fact]
    public async Task LibraryStepWithNothingToFileLeavesTheMessageAlone()
    {
        var tagged = Tagged();
        _filing.FileAfterTaggingAsync(default!, default!, default, default).ReturnsForAnyArgs(Task.FromResult(new FilingAfterTagResult(tagged, 0, 0, null)));
        var run = _actions.WithLibraryStep((_, _, _) => Task.FromResult(tagged), Workspace.CreateContext(), Guid.NewGuid(), enabled: true);

        Assert.Null((await run(["/d/a.cbz"], new Progress<BatchProgress>(), Ct)).Message);
    }

    // ---- undo --------------------------------------------------------------------------------------------------------------

    private void FilingEntryExists(bool exists) =>
        _log.QueryAsync(Arg.Any<ChangeLogQuery>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var query = call.Arg<ChangeLogQuery>();
            IReadOnlyList<ChangeLogEntry> entries = exists && query.Actions?.Contains(ChangeAction.MoveToLibrary) == true
                ? [new ChangeLogEntry { Id = 1, TimestampUtc = DateTimeOffset.UtcNow, Action = ChangeAction.MoveToLibrary, State = ChangeState.Done, Before = new ChangePath("Down", "a.cbz") }]
                : [];
            return Task.FromResult(entries);
        });

    [Fact]
    public async Task UndoOfAFilingJobMovesTheFilesBackAfterConfirmation()
    {
        FilingEntryExists(true);
        var jobId = Guid.NewGuid();
        var result = new BatchResult { Kind = BatchKind.MoveToLibrary, Files = [FileResult.Ok("/lib/a.cbz")], Outcome = BatchOutcome.Succeeded, StartedUtc = DateTimeOffset.UtcNow, FinishedUtc = DateTimeOffset.UtcNow };
        _filing.UndoAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(result));

        await _actions.UndoJobAsync(jobId);

        await _filing.Received(1).UndoAsync(jobId, Arg.Any<CancellationToken>());
        _ui.Received(1).Notify(Arg.Is<string>(s => s.StartsWith("Zurück verschoben: 1", StringComparison.Ordinal)), NotificationLevel.Success);
    }

    [Fact]
    public async Task DecliningTheUndoMovesNothing()
    {
        FilingEntryExists(true);
        _ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(false));

        await _actions.UndoJobAsync(Guid.NewGuid());

        await _filing.DidNotReceiveWithAnyArgs().UndoAsync(default, default);
    }

    [Fact]
    public async Task UndoReportsFilesThatCouldNotGoBack()
    {
        FilingEntryExists(true);
        var jobId = Guid.NewGuid();
        var result = new BatchResult
        {
            Kind = BatchKind.MoveToLibrary,
            Files = [FileResult.Ok("/lib/a.cbz"), FileResult.Fail("/lib/b.cbz", OperationStatus.Skipped, "'/down/b.cbz' is occupied")],
            Outcome = BatchOutcome.Succeeded,
            StartedUtc = DateTimeOffset.UtcNow,
            FinishedUtc = DateTimeOffset.UtcNow,
        };
        _filing.UndoAsync(jobId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(result));

        await _actions.UndoJobAsync(jobId);

        _ui.Received(1).Notify(Arg.Is<string>(s => s.Contains("1 übersprungen")), NotificationLevel.Warning);
        await _ui.Received(1).ShowErrorAsync(Arg.Any<string>(), Arg.Is<string>(s => s.Contains("occupied")), Arg.Any<string?>());
    }
}
