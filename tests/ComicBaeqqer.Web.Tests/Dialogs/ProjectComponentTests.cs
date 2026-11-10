#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using AngleSharp.Dom;
using Microsoft.AspNetCore.Components;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Projects;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Base of the project component tests: real workspace state (explorer test base), substituted project store.</summary>
public abstract class ProjectComponentTestBase : ExplorerComponentTestBase
{
    internal ProjectTestEnv Env { get; } = new();

    protected IUserContext User { get; } = Substitute.For<IUserContext>();

    protected static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    protected ProjectComponentTestBase()
    {
        User.GetProjectOwnerAsync().Returns((string?)null);
        Services.AddSingleton(Env.Store);
        Services.AddSingleton(User);
        Services.AddSingleton<IFileAccessPolicy>(Env.Policy);
    }

    private JobService? _jobService;

    /// <summary>A real, started job service registered as <see cref="IJobService"/> (pages that start jobs and wait for them).</summary>
    protected JobService UseRealJobService()
    {
        if (_jobService is not null)
        {
            return _jobService;
        }

        _jobService = new JobService(Env.Store, Env.Policy, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<JobService>.Instance);
        _jobService.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Services.AddSingleton<IJobService>(_jobService);
        return _jobService;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            if (_jobService is not null)
            {
                _jobService.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
                _jobService.Dispose();
            }

            Env.Dispose();
        }
    }

    protected static IElement Field(IRenderedComponent<IComponent> cut, string testId)
    {
        var el = cut.Find($"[data-testid='{testId}']");
        return el.TagName.Equals("INPUT", StringComparison.OrdinalIgnoreCase) || el.TagName.Equals("TEXTAREA", StringComparison.OrdinalIgnoreCase)
            ? el
            : el.QuerySelector("input, textarea")!;
    }

    protected static Project Proj(string name, int count = 0, string? description = null, bool shared = false) =>
        new() { Id = Guid.NewGuid(), Name = name, ItemCount = count, Description = description, Shared = shared };
}

public sealed class ProjectsPanelTests : ProjectComponentTestBase
{
    private IRenderedComponent<ProjectsPanel> Open(params Project[] projects)
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(projects);
        return RenderWithProviders<ProjectsPanel>();
    }

    [Fact]
    public void ListsProjectsNaturallySortedWithCounts()
    {
        var cut = Open(Proj("Projekt 10", 3), Proj("Projekt 2", 12));

        var rows = cut.FindAll("[data-testid='project-row']");
        Assert.Equal(2, rows.Count);
        Assert.Contains("Projekt 2", rows[0].TextContent);
        Assert.Equal("12", rows[0].QuerySelector("[data-testid='project-count']")!.TextContent.Trim());
        Assert.Equal("3", rows[1].QuerySelector("[data-testid='project-count']")!.TextContent.Trim());
    }

    [Fact]
    public void ProjectLinkPointsToTheProjectPage()
    {
        var project = Proj("A");
        var cut = Open(project);

        Assert.Equal("/projekt/" + project.Id, cut.Find("[data-testid='project-link']").GetAttribute("href"));
    }

    [Fact]
    public void EmptyListShowsAHint()
    {
        var cut = Open();

        Assert.Contains("Noch keine Projekte", cut.Find("[data-testid='projects-empty']").TextContent);
    }

    [Fact]
    public void WithoutAProjectStoreNothingIsRendered()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddLogging();
        ctx.Services.AddSingleton(Substitute.For<IWorkspace>());
        ctx.Services.AddSingleton(Substitute.For<IUiDialogService>());
        ctx.Services.AddSingleton(Substitute.For<IDialogLauncher>());

        var cut = ctx.Render<ProjectsPanel>();

        Assert.Empty(cut.FindAll("[data-testid='projects-panel']"));
    }

    [Fact]
    public async Task NewProjectIsCreatedWithTheOwnerKey()
    {
        User.GetProjectOwnerAsync().Returns("tim");
        var cut = Open();
        Env.Store.CreateAsync(default!, default, default, default, default).ReturnsForAnyArgs(Proj("Neu"));

        cut.Find("[data-testid='project-new']").Click();
        Assert.True(cut.Find("[data-testid='project-form-ok']").HasAttribute("disabled"));
        Field(cut, "project-form-name").Input("  Neu  ");
        Field(cut, "project-form-description").Input("Beschreibung");
        await cut.StableClickAsync("[data-testid='project-form-ok']");

        await Env.Store.Received(1).CreateAsync("Neu", "Beschreibung", "tim", false, Arg.Any<CancellationToken>());
        Assert.Empty(cut.FindAll("[data-testid='project-form']"));
    }

    [Fact]
    public void BlankNameDoesNotCreateAProject()
    {
        var cut = Open();

        cut.Find("[data-testid='project-new']").Click();
        Field(cut, "project-form-name").Input("   ");

        Assert.True(cut.Find("[data-testid='project-form-ok']").HasAttribute("disabled"));
        cut.Find("[data-testid='project-form-cancel']").Click();
        Assert.Empty(cut.FindAll("[data-testid='project-form']"));
    }

    [Fact]
    public async Task RenameKeepsTheSharedFlagAndAllowsADescription()
    {
        var project = Proj("Alt", 1, "alt", shared: true);
        var cut = Open(project);
        Env.Store.UpdateAsync(default, default!, default, default, default).ReturnsForAnyArgs(project);

        cut.Find("[data-testid='project-rename']").Click();
        Assert.Equal("Alt", Field(cut, "project-form-name").GetAttribute("value"));
        Field(cut, "project-form-name").Input("Neu");
        Field(cut, "project-form-description").Input("");
        await cut.StableClickAsync("[data-testid='project-form-ok']");

        await Env.Store.Received(1).UpdateAsync(project.Id, "Neu", null, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DuplicateProposesACopyName()
    {
        var project = Proj("Crossover");
        var cut = Open(project);
        Env.Store.DuplicateAsync(default, default!, default, default).ReturnsForAnyArgs(Proj("Crossover (Kopie)"));

        cut.Find("[data-testid='project-duplicate']").Click();
        Assert.Equal("Crossover (Kopie)", Field(cut, "project-form-name").GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-testid='project-form-description']"));
        await cut.StableClickAsync("[data-testid='project-form-ok']");

        await Env.Store.Received(1).DuplicateAsync(project.Id, "Crossover (Kopie)", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteAsksForConfirmationAndNamesTheFilesAreKept()
    {
        var project = Proj("X", 4);
        var cut = Open(project);
        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);

        await cut.StableClickAsync("[data-testid='project-delete']");

        await Ui.Received(1).ConfirmAsync("Projekt löschen", Arg.Is<string>(m => m.Contains("„X“") && m.Contains("Dateien selbst bleiben")), "Löschen", "Abbrechen", true);
        await Env.Store.Received(1).DeleteAsync(project.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteDeclinedKeepsTheProject()
    {
        var cut = Open(Proj("X"));
        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        await cut.StableClickAsync("[data-testid='project-delete']");

        await Env.Store.DidNotReceiveWithAnyArgs().DeleteAsync(default, default);
    }

    [Fact]
    public async Task DeletingTheActiveTargetClearsIt()
    {
        var project = Proj("X");
        var cut = Open(project);
        Workspace.SetTargetProject(project.Id);
        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);

        await cut.StableClickAsync("[data-testid='project-delete']");

        Assert.Null(Workspace.TargetProjectId);
    }

    [Fact]
    public void TargetToggleSetsAndClearsTheActiveProject()
    {
        var project = Proj("X");
        var cut = Open(project);

        cut.Find("[data-testid='project-target']").Click();
        Assert.Equal(project.Id, Workspace.TargetProjectId);
        Assert.Contains("cb-target", cut.Find("[data-testid='project-row']").ClassList);
        Assert.Equal("true", cut.Find("[data-testid='project-target']").GetAttribute("aria-pressed"));

        cut.Find("[data-testid='project-target']").Click();
        Assert.Null(Workspace.TargetProjectId);
    }

    [Fact]
    public async Task StoreChangeRefreshesTheList()
    {
        var cut = Open(Proj("A"));
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([Proj("A"), Proj("B")]);

        Env.Store.Changed += Raise.Event<Action<Guid>>(Guid.Empty);

        await Eventually(() => Assert.Equal(2, cut.FindAll("[data-testid='project-row']").Count));
    }

    [Fact]
    public async Task LoadFailureShowsAnErrorInsteadOfCrashing()
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("locked"));

        var cut = RenderWithProviders<ProjectsPanel>();

        await Eventually(() => Assert.Contains("locked", cut.Find("[data-testid='projects-error']").TextContent));
    }

    [Fact]
    public async Task CreateFailureShowsAnErrorDialog()
    {
        var cut = Open();
        Env.Store.CreateAsync(default!, default, default, default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("duplicate name"));

        cut.Find("[data-testid='project-new']").Click();
        Field(cut, "project-form-name").Input("Neu");
        await cut.StableClickAsync("[data-testid='project-form-ok']");

        await Ui.Received(1).ShowErrorAsync("Projekt", Arg.Is<string>(m => m.Contains("duplicate name")), Arg.Any<string?>());
    }

    [Fact]
    public async Task DropAddsTheWorkspaceSelectionAndReportsDuplicates()
    {
        var project = Proj("Ziel", 1);
        var cut = Open(project);
        var a = Env.Touch("Comics", "a.cbz");
        var b = Env.Touch("Archiv", "b.cbz");
        await Workspace.SetSelectionAsync([Entry(a), Entry(b)], Ct);
        Env.Store.AddFilesAsync(project.Id, Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>()).Returns(new ProjectAddResult(1, 3));

        var row = cut.Find("[data-testid='project-row']");
        row.DragEnter();
        Assert.Contains("cb-drop", cut.Find("[data-testid='project-row']").ClassList);
        await row.DropAsync(new());

        await Env.Store.Received(1).AddFilesAsync(project.Id, Arg.Is<IReadOnlyList<FileLocation>>(l => l.SequenceEqual(new[] { a, b })), Arg.Any<CancellationToken>());
        Ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("1 Datei zu „Ziel“ hinzugefügt") && m.Contains("3 Dateien waren bereits im Projekt")), NotificationLevel.Success);
        Assert.DoesNotContain("cb-drop", cut.Find("[data-testid='project-row']").ClassList);
    }

    [Fact]
    public async Task DropWithEmptySelectionWarnsAndAddsNothing()
    {
        var cut = Open(Proj("Ziel"));

        await cut.Find("[data-testid='project-row']").DropAsync(new());

        await Env.Store.DidNotReceiveWithAnyArgs().AddFilesAsync(default, default!, default);
        Ui.Received(1).Notify(Arg.Any<string>(), NotificationLevel.Warning);
    }

    [Fact]
    public async Task OnlyDuplicatesIsAnInformationNotice()
    {
        var project = Proj("Ziel");
        var cut = Open(project);
        await Workspace.SetSelectionAsync([Entry(Env.Touch("Comics", "a.cbz"))], Ct);
        Env.Store.AddFilesAsync(project.Id, Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>()).Returns(new ProjectAddResult(0, 1));

        await cut.Find("[data-testid='project-row']").DropAsync(new());

        Ui.Received(1).Notify("1 Datei war bereits im Projekt.", NotificationLevel.Info);
    }

    [Fact]
    public async Task ImportOpensTheReadingListDialogWithTheAvailableShares()
    {
        var launcher = Services.GetRequiredService<IDialogLauncher>();
        launcher.ShowImportReadingListAsync(default!).ReturnsForAnyArgs((ImportReadingListResult?)null);
        var cut = Open();

        await cut.StableClickAsync("[data-testid='project-import']");

        await launcher.Received(1).ShowImportReadingListAsync(Arg.Is<ImportReadingListRequest>(r => r.DefaultRootNames.SequenceEqual(new[] { "Comics", "Archiv" })));
    }


    private static FileEntry Entry(FileLocation location) => new() { Name = location.Name, Location = location, State = FileEntryState.Listed };
}

public sealed class AddToProjectDialogTests : ProjectComponentTestBase
{
    private async Task<(Task<AddToProjectResult?> Result, IRenderedComponent<MudDialogProvider> Provider)> OpenDialogAsync(int count = 3)
    {
        var provider = Render<MudDialogProvider>();
        Render<MudPopoverProvider>();
        var launcher = new DialogLauncher(Services.GetRequiredService<IDialogService>());
        var task = launcher.ShowAddToProjectAsync(new AddToProjectRequest(count));
        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='addproj-ok']")), 5000);
        return (task, provider);
    }

    [Fact]
    public async Task NoProjectsPreselectsNewProjectAndCreatesIt()
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Project>());
        var created = Proj("Neu");
        Env.Store.CreateAsync("Neu", null, null, false, Arg.Any<CancellationToken>()).Returns(created);
        var (task, provider) = await OpenDialogAsync(5);

        Assert.Contains("5 Dateien", provider.Find("[data-testid='addproj-count']").TextContent);
        Assert.True(provider.Find("[data-testid='addproj-ok']").HasAttribute("disabled"));
        Field(provider, "addproj-name").Input("Neu");
        provider.Find("[data-testid='addproj-active']").Change(true);
        await provider.StableClickAsync("[data-testid='addproj-ok']");

        var result = await task;
        Assert.Equal(new AddToProjectResult(created.Id, true), result);
    }

    [Fact]
    public async Task ExistingProjectIsPreselectedAndReturnedWithoutCreating()
    {
        var first = Proj("Alpha", 2);
        var second = Proj("Beta", 5);
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([first, second]);
        var (task, provider) = await OpenDialogAsync();

        Assert.False(provider.Find("[data-testid='addproj-ok']").HasAttribute("disabled"));
        await provider.StableClickAsync("[data-testid='addproj-ok']");

        var result = await task;
        Assert.Equal(first.Id, result!.ProjectId);
        Assert.False(result.SetAsActiveTarget);
        await Env.Store.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default, default, default);
    }

    [Fact]
    public async Task ActiveTargetProjectIsPreselectedAndKeptActive()
    {
        var first = Proj("Alpha");
        var second = Proj("Beta");
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([first, second]);
        Workspace.SetTargetProject(second.Id);
        var (task, provider) = await OpenDialogAsync();

        await provider.StableClickAsync("[data-testid='addproj-ok']");

        Assert.Equal(new AddToProjectResult(second.Id, true), await task);
    }

    [Fact]
    public async Task CancelReturnsNull()
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([Proj("Alpha")]);
        var (task, provider) = await OpenDialogAsync();

        await provider.StableClickAsync("[data-testid='addproj-cancel']");

        Assert.Null(await task);
    }

    [Fact]
    public async Task CreateFailureKeepsTheDialogOpenWithAnError()
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Project>());
        Env.Store.CreateAsync(default!, default, default, default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("kaputt"));
        var (task, provider) = await OpenDialogAsync();

        Field(provider, "addproj-name").Input("Neu");
        await provider.StableClickAsync("[data-testid='addproj-ok']");

        await Eventually(() => Assert.Contains("kaputt", provider.Find("[data-testid='addproj-error']").TextContent));
        Assert.False(task.IsCompleted);
        await provider.StableClickAsync("[data-testid='addproj-cancel']");
        Assert.Null(await task);
    }
}

public sealed class WorkspaceAddToProjectTests : ProjectComponentTestBase
{
    private readonly IDialogLauncher _launcher = Substitute.For<IDialogLauncher>();
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();

    private WorkspaceActions Actions2(params FileEntry[] selection)
    {
        _workspace.Selection.Returns(selection);
        var services = new ServiceCollection().AddSingleton(Env.Store).BuildServiceProvider();
        return new WorkspaceActions(_workspace, _jobs, _launcher, _ui, services);
    }

    private FileEntry File(string name)
    {
        var location = Env.Touch("Comics", name);
        return new FileEntry { Name = name, Location = location, State = FileEntryState.Listed };
    }

    [Fact]
    public async Task EmptySelectionOnlyWarns()
    {
        var actions = Actions2();

        await actions.AddToProjectAsync(false);

        _ui.Received(1).Notify("Keine Dateien ausgewählt.", NotificationLevel.Warning);
        await _launcher.DidNotReceiveWithAnyArgs().ShowAddToProjectAsync(default!);
    }

    [Fact]
    public async Task DialogResultAddsTheSelectionAndCanSetTheTarget()
    {
        var project = Proj("Ziel");
        var actions = Actions2(File("a.cbz"), File("b.cbz"));
        _launcher.ShowAddToProjectAsync(Arg.Any<AddToProjectRequest>()).Returns(new AddToProjectResult(project.Id, true));
        Env.Store.AddFilesAsync(project.Id, Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>()).Returns(new ProjectAddResult(2, 0));
        Env.Store.GetProjectAsync(project.Id, Arg.Any<CancellationToken>()).Returns(project);

        await actions.AddToProjectAsync(false);

        await _launcher.Received(1).ShowAddToProjectAsync(new AddToProjectRequest(2));
        _workspace.Received(1).SetTargetProject(project.Id);
        _ui.Received(1).Notify("2 Dateien zu „Ziel“ hinzugefügt.", NotificationLevel.Success);
    }

    [Fact]
    public async Task CancelledDialogAddsNothing()
    {
        var actions = Actions2(File("a.cbz"));
        _launcher.ShowAddToProjectAsync(default!).ReturnsForAnyArgs((AddToProjectResult?)null);

        await actions.AddToProjectAsync(false);

        await Env.Store.DidNotReceiveWithAnyArgs().AddFilesAsync(default, default!, default);
        _workspace.DidNotReceiveWithAnyArgs().SetTargetProject(default);
    }

    [Fact]
    public async Task CtrlPAddsStraightToTheActiveTargetWithoutDialog()
    {
        var project = Proj("Ziel");
        var actions = Actions2(File("a.cbz"));
        _workspace.TargetProjectId.Returns(project.Id);
        Env.Store.AddFilesAsync(project.Id, Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>()).Returns(new ProjectAddResult(0, 1));
        Env.Store.GetProjectAsync(project.Id, Arg.Any<CancellationToken>()).Returns(project);

        await actions.AddToProjectAsync(true);

        await _launcher.DidNotReceiveWithAnyArgs().ShowAddToProjectAsync(default!);
        _ui.Received(1).Notify("1 Datei war bereits im Projekt.", NotificationLevel.Info);
    }

    [Fact]
    public async Task CtrlPWithoutATargetFallsBackToTheDialog()
    {
        var actions = Actions2(File("a.cbz"));
        _launcher.ShowAddToProjectAsync(default!).ReturnsForAnyArgs((AddToProjectResult?)null);

        await actions.AddToProjectAsync(true);

        await _launcher.ReceivedWithAnyArgs(1).ShowAddToProjectAsync(default!);
    }

    [Fact]
    public async Task StoreFailureIsShownAsAnErrorBox()
    {
        var project = Proj("Ziel");
        var actions = Actions2(File("a.cbz"));
        _workspace.TargetProjectId.Returns(project.Id);
        Env.Store.AddFilesAsync(default, default!, default).ThrowsAsyncForAnyArgs(new IOException("disk full"));

        await actions.AddToProjectAsync(true);

        await _ui.Received(1).ShowErrorAsync("Zu Projekt hinzufügen", Arg.Is<string>(m => m.Contains("disk full")), Arg.Any<string?>());
    }
}
