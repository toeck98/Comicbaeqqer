using Microsoft.Extensions.DependencyInjection;
using NSubstitute.ExceptionExtensions;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>In-memory file set for component tests.</summary>
internal sealed class FakeFileSet : IFileSet
{
    public FileSetKind Kind => FileSetKind.Folder;

    public string Title => "fake";

    public FileLocation? Folder { get; init; } = new("Test", "");

    public Guid? ProjectId => null;

    public bool Recursive => false;

    public IReadOnlyList<BrowserEntry> Subfolders { get; set; } = [];

    public IReadOnlyList<FileEntry> Entries { get; set; } = [];

    public bool IsLoading { get; set; }

    public bool IsTruncated { get; set; }

    public int LoadCalls { get; private set; }

    public List<FileEntry> Visible { get; } = [];

    public event Action? Changed;

    public Task LoadAsync(CancellationToken cancellationToken)
    {
        LoadCalls++;
        return Task.CompletedTask;
    }

    public void RequestVisible(IReadOnlyList<FileEntry> visibleEntries) => Visible.AddRange(visibleEntries);

    public void Raise() => Changed?.Invoke();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static FileEntry File(string name, string? series = null, bool tags = false, ArchiveFormat format = ArchiveFormat.Zip, bool mismatch = false, bool indexed = true) => new()
    {
        Name = name,
        Location = new FileLocation("Test", name),
        FullPath = "/srv/" + name,
        Version = new FileVersion(2048, new DateTime(2024, 3, 4, 12, 0, 0, DateTimeKind.Utc)),
        State = indexed ? FileEntryState.Indexed : FileEntryState.Listed,
        Index = indexed ? new IndexEntry { Location = new FileLocation("Test", name), Version = new FileVersion(2048, DateTime.UtcNow), Format = format, ExtensionMismatch = mismatch, HasTags = tags, Series = series } : null,
    };
}

public abstract class ExplorerComponentTestBase : BunitContext
{
    protected ExplorerComponentTestBase()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        Browser = Substitute.For<IFileBrowserService>();
        Browser.GetRoots().Returns([new FileRoot("Test", "/data/test", false), new FileRoot("Archiv", "/data/archiv", true)]);
        Services.AddSingleton(Browser);
        Services.AddSingleton<IWorkspaceActions>(Actions);
        Services.AddSingleton(Ui);
        var formats = Substitute.For<ComicBaeqqer.Core.Tags.IMetadataFormatRegistry>();
        var settings = Settings();
        Workspace = new WorkspaceState(Substitute.For<ComicBaeqqer.Tagging.Services.ITaggingService>(), formats, settings);
        Services.AddSingleton<IWorkspace>(Workspace);
        Services.AddSingleton(formats);
        Services.AddSingleton(settings);
        Services.AddSingleton<IImageUrlBuilder>(new ImageUrlBuilder());
        Services.AddSingleton(Substitute.For<IDialogLauncher>());
    }

    protected IFileBrowserService Browser { get; }

    private readonly List<Action> _refreshers = [];

    // bUnit snapshots the markup of the root component only; the virtualised body renders on its own, so poll and re-render the root
    protected async Task Eventually(Action assertion, int timeoutMs = 15000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            try
            {
                foreach (var refresh in _refreshers)
                {
                    refresh();
                }

                assertion();
                return;
            }
            catch (Exception) when (DateTime.UtcNow < end)
            {
                await Task.Delay(25, Xunit.TestContext.Current.CancellationToken);
            }
        }
    }

    protected IRenderedComponent<TComponent> Track<TComponent>(IRenderedComponent<TComponent> cut)
        where TComponent : IComponent
    {
        _refreshers.Add(() => cut.Render());
        return cut;
    }

    protected IWorkspaceActions Actions { get; } = Substitute.For<IWorkspaceActions>();

    protected IUiDialogService Ui { get; } = Substitute.For<IUiDialogService>();

    protected WorkspaceState Workspace { get; }

    private static ComicBaeqqer.Tagging.Settings.ISettingsStore Settings()
    {
        var s = Substitute.For<ComicBaeqqer.Tagging.Settings.ISettingsStore>();
        s.Current.Returns(new ComicBaeqqer.Tagging.Settings.AppSettings());
        return s;
    }

    protected IRenderedComponent<TComponent> RenderWithProviders<TComponent>(Action<ComponentParameterCollectionBuilder<TComponent>>? parameters = null)
        where TComponent : IComponent
    {
        Render<MudPopoverProvider>();
        return Track(parameters is null ? Render<TComponent>() : Render(parameters));
    }
}

public sealed class FileListComponentTests : ExplorerComponentTestBase
{
    private FakeFileSet Set(params FileEntry[] files)
    {
        var set = new FakeFileSet { Entries = files };
        Workspace.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        return set;
    }

    [Fact]
    public void RendersFoldersFirstThenFilesWithColumns()
    {
        var set = Set(FakeFileSet.File("b 10.cbz", "Batman", tags: true), FakeFileSet.File("b 2.cbz", "Batman"));
        set.Subfolders = [new BrowserEntry("Sub", new FileLocation("Test", "Sub"), "/x", true, null, null, false)];

        var cut = RenderWithProviders<FileList>();

        var keys = cut.FindAll(".cb-row").Select(r => r.GetAttribute("data-key")).ToArray();
        Assert.Equal(["dir:Test:/Sub", "Test:/b 2.cbz", "Test:/b 10.cbz"], keys);
        var row = cut.Find("[data-key='Test:/b 10.cbz']");
        Assert.Contains("ZIP", row.TextContent);
        Assert.Contains("2 KB", row.TextContent);
        Assert.Contains("✔", row.TextContent);
        Assert.Contains("Batman", row.TextContent);
        Assert.Contains("2024-03-0", row.TextContent);
    }

    [Fact]
    public void ShowsExtensionMismatchMarkerAndFormatByContent()
    {
        Set(FakeFileSet.File("fake.cbr", format: ArchiveFormat.Zip, mismatch: true));

        var cut = RenderWithProviders<FileList>();

        var row = cut.Find("[data-key='Test:/fake.cbr']");
        Assert.Contains("ZIP", row.TextContent);
        Assert.Contains("passt nicht zum Inhalt", row.InnerHtml);
    }

    [Fact]
    public void UnindexedRowsShowNameSizeAndExtensionFormatWithEmptyIndexColumns()
    {
        Set(FakeFileSet.File("a.cbz", indexed: false));

        var cut = RenderWithProviders<FileList>();

        var row = cut.Find("[data-key='Test:/a.cbz']");
        Assert.Contains("CBZ", row.TextContent);
        Assert.DoesNotContain("✔", row.TextContent);
    }

    [Fact]
    public async Task FilterReducesRowsAndShowsHintWhenNothingMatches()
    {
        Set(FakeFileSet.File("Batman 1.cbz"), FakeFileSet.File("Hulk 1.cbz", series: "Hulk"));

        var cut = RenderWithProviders<FileList>(p => p.Add(c => c.Filter, "hulk"));

        await Eventually(() => Assert.Single(cut.FindAll(".cb-row")));
        cut.Render(p => p.Add(c => c.Filter, "zzz"));
        await Eventually(() => Assert.Empty(cut.FindAll(".cb-row")));
        Assert.Contains("Keine Treffer", cut.Find("[data-testid='empty']").TextContent);
    }

    [Fact]
    public void ClickCtrlClickAndShiftClickDriveTheWorkspaceSelection()
    {
        Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"), FakeFileSet.File("c.cbz"), FakeFileSet.File("d.cbz"));
        var cut = RenderWithProviders<FileList>();

        cut.Find("[data-key='Test:/a.cbz']").Click();
        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.Equal("a.cbz", Workspace.Current!.Name);
        Assert.False(Workspace.IsBulkMode);

        cut.Find("[data-key='Test:/c.cbz']").Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { CtrlKey = true });
        Assert.Equal(["a.cbz", "c.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.True(Workspace.IsBulkMode);
        Assert.Null(Workspace.Current);

        cut.Find("[data-key='Test:/d.cbz']").Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ShiftKey = true });
        // the range starts at the anchor (the last ctrl-clicked row)
        Assert.Equal(["c.cbz", "d.cbz"], Workspace.Selection.Select(e => e.Name));
    }

    [Fact]
    public void SelectAllCheckboxSelectsAndClearsAllFiles()
    {
        Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));
        var cut = RenderWithProviders<FileList>();

        cut.Find("[data-testid='selectall']").Click();
        Assert.Equal(2, Workspace.Selection.Count);
        Assert.Equal(2, cut.FindAll(".cb-row.selected").Count);

        cut.Find("[data-testid='selectall']").Click();
        Assert.Empty(Workspace.Selection);
    }

    [Fact]
    public async Task KeyboardHandlerMovesExtendsAndSelectsAll()
    {
        Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"), FakeFileSet.File("c.cbz"));
        var cut = RenderWithProviders<FileList>();

        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("ArrowDown", false, false));
        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("ArrowDown", false, true));
        Assert.Equal(["a.cbz", "b.cbz"], Workspace.Selection.Select(e => e.Name));
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("a", true, false));
        Assert.Equal(3, Workspace.Selection.Count);
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("Escape", false, false));
        Assert.Empty(Workspace.Selection);
    }

    [Fact]
    public void CancelledDirtyQuestionRestoresThePreviousSelection()
    {
        // GM-24: cancelling must put the old row back (explicit restore) and later clicks must still work
        Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));
        var cut = RenderWithProviders<FileList>();
        cut.Find("[data-key='Test:/a.cbz']").Click();

        MarkDirty(Workspace);
        Actions.ConfirmLeaveCurrentAsync().Returns(false);

        cut.Find("[data-key='Test:/b.cbz']").Click();

        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.Contains("selected", cut.Find("[data-key='Test:/a.cbz']").ClassList);
        Assert.DoesNotContain("selected", cut.Find("[data-key='Test:/b.cbz']").ClassList);

        Actions.ConfirmLeaveCurrentAsync().Returns(true);
        cut.Find("[data-key='Test:/b.cbz']").Click();
        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
    }


    [Fact]
    public async Task VanishedSelectedFileLeavesTheSelectionWithoutCrashing()
    {
        // #187/#19
        var set = Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));
        var cut = RenderWithProviders<FileList>();
        cut.Find("[data-key='Test:/a.cbz']").Click();
        cut.Find("[data-key='Test:/b.cbz']").Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { CtrlKey = true });

        set.Entries = [FakeFileSet.File("b.cbz")];
        set.Raise();

        await Eventually(() => Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name)));
        await Eventually(() => Assert.Contains("nicht mehr", cut.Find("[data-testid='vanished']").TextContent));
        await Task.CompletedTask;
    }

    [Fact]
    public void LockedFolderIsShownDisabledAndDoesNotNavigate()
    {
        var set = Set();
        set.Subfolders = [new BrowserEntry("Secret", new FileLocation("Test", "Secret"), "/x", true, null, null, false, AccessDenied: true), new BrowserEntry("Open", new FileLocation("Test", "Open"), "/y", true, null, null, false)];
        var cut = RenderWithProviders<FileList>();
        var nav = Services.GetRequiredService<NavigationManager>();
        var start = nav.Uri;

        cut.Find("[data-key='dir:Test:/Secret']").Click();
        Assert.Equal(start, nav.Uri);
        Assert.Contains("Zugriff verweigert", cut.Find("[data-key='dir:Test:/Secret']").InnerHtml);

        cut.Find("[data-key='dir:Test:/Open']").Click();
        Assert.EndsWith("/explorer/Test/Open", nav.Uri);
    }

    [Fact]
    public void TruncationHintAndTilesViewRender()
    {
        var set = Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));
        set.IsTruncated = true;

        var cut = RenderWithProviders<FileList>(p => p.Add(c => c.View, FileListView.Tiles));

        Assert.NotNull(cut.Find("[data-testid='truncated']"));
        Assert.Equal(2, cut.FindAll(".cb-tile").Count);
        cut.Find(".cb-tile").Click();
        Assert.Single(Workspace.Selection);
    }

    [Fact]
    public void NoFileSetRendersAHintInsteadOfCrashing()
    {
        var cut = RenderWithProviders<FileList>();

        Assert.Contains("Kein Ordner", cut.Markup);
    }

    [Fact]
    public async Task SortHeaderTogglesDirection()
    {
        Set(FakeFileSet.File("a 2.cbz"), FakeFileSet.File("a 10.cbz"));
        var cut = RenderWithProviders<FileList>();

        cut.Find("[data-column='Name'].cb-header").Click();

        await Eventually(() => Assert.Equal(["Test:/a 10.cbz", "Test:/a 2.cbz"], cut.FindAll(".cb-row").Select(r => r.GetAttribute("data-key"))));
        Assert.Equal("descending", cut.Find("[data-column='Name'].cb-header").GetAttribute("aria-sort"));
    }

    [Fact]
    public void ColumnMenuShowsAndHidesColumns()
    {
        Set(FakeFileSet.File("a.cbz", series: "Batman"));
        var cut = RenderWithProviders<FileList>();
        Assert.Empty(cut.FindAll(".cb-header[data-column='Year']"));

        var yearBox = cut.FindAll(".cb-colmenu label").Single(l => l.TextContent.Contains("Jahr")).QuerySelector("input")!;
        yearBox.Change(true);

        Assert.Single(cut.FindAll(".cb-header[data-column='Year']"));
    }

    [Fact]
    public void RequestsIndexDataForTheRenderedRows()
    {
        var set = Set(FakeFileSet.File("a.cbz", indexed: false));

        RenderWithProviders<FileList>();

        Assert.Contains(set.Visible, e => e.Name == "a.cbz");
    }

    private static void MarkDirty(WorkspaceState workspace) =>
        typeof(WorkspaceState).GetProperty(nameof(IWorkspace.IsDirty))!.GetSetMethod(true)!.Invoke(workspace, [true]);
}

public sealed class RootsTreeComponentTests : ExplorerComponentTestBase
{
    [Fact]
    public void ShowsRootsByNameWithLockOnReadOnlyRoots()
    {
        var cut = RenderWithProviders<RootsTree>();

        var items = cut.FindAll("[role='treeitem']");
        Assert.Equal(2, items.Count);
        Assert.Contains("Test", items[0].TextContent);
        Assert.DoesNotContain("/data/test", cut.Markup); // never the server path
        Assert.Contains("Schreibgeschützte Freigabe", items[1].InnerHtml);
        Assert.DoesNotContain("Schreibgeschützte Freigabe", items[0].InnerHtml);
        Assert.Equal("/explorer/Archiv", cut.FindAll("a.cb-tree-name")[1].GetAttribute("href"));
    }

    [Fact]
    public void UnavailableRootIsDisabled()
    {
        Browser.GetRoots().Returns([new FileRoot("Weg", "/gone", false, Available: false)]);

        var cut = RenderWithProviders<RootsTree>();

        Assert.Empty(cut.FindAll("a.cb-tree-name"));
        Assert.Contains("Freigabe nicht verfügbar", cut.Markup);
    }

    [Fact]
    public void ExpandingLoadsChildrenLazilyAndShowsLockedFolders()
    {
        var root = new FileLocation("Test", "");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root, null,
            [new BrowserEntry("Marvel", root.Combine("Marvel"), "/x", true, null, null, false), new BrowserEntry("Secret", root.Combine("Secret"), "/y", true, null, null, false, AccessDenied: true)], [], null));
        var cut = RenderWithProviders<RootsTree>();
        Browser.DidNotReceive().ListAsync(Arg.Any<FileLocation>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        cut.Find("button.cb-tree-toggle").Click();

        Assert.Contains("Marvel", cut.Markup);
        Assert.Equal("/explorer/Test/Marvel", cut.FindAll("a.cb-tree-name").First(a => a.TextContent == "Marvel").GetAttribute("href"));
        Assert.Contains("Zugriff verweigert", cut.Markup);
        cut.Find("button.cb-tree-toggle").Click(); // collapse
        Assert.DoesNotContain("Marvel", cut.Markup);
    }

    [Fact]
    public void FailingListingMarksTheNodeLockedInsteadOfCrashing()
    {
        Browser.ListAsync(Arg.Any<FileLocation>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns<Task<DirectoryListing>>(_ => throw new NotImplementedException("stub"));
        var cut = RenderWithProviders<RootsTree>();

        cut.Find("button.cb-tree-toggle").Click();

        Assert.Contains("Zugriff verweigert", cut.Markup);
    }

    [Fact]
    public async Task OpensThePathOfTheActiveFolder()
    {
        var root = new FileLocation("Test", "");
        var marvel = root.Combine("Marvel");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root, null, [new BrowserEntry("Marvel", marvel, "/x", true, null, null, false)], [], null));
        Browser.ListAsync(marvel, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(marvel, null, [new BrowserEntry("X-Men", marvel.Combine("X-Men"), "/z", true, null, null, false)], [], null));
        var cut = RenderWithProviders<RootsTree>();

        await cut.InvokeAsync(() => Workspace.SetFileSetAsync(new FakeFileSet { Folder = marvel }, Xunit.TestContext.Current.CancellationToken));

        await Eventually(() => Assert.Contains("X-Men", cut.Markup));
        Assert.Contains("current", cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Marvel")).ClassList);
    }

    [Fact]
    public async Task FolderEventsRefreshTheLoadedParentNodeImmediately()
    {
        var root = new FileLocation("Test", "");
        var listing = new List<BrowserEntry> { new("Marvel", root.Combine("Marvel"), "/x", true, null, null, false) };
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(_ => new DirectoryListing(root, null, [.. listing], [], null));
        var bus = new ComicBaeqqer.Core.FileSystem.FileEventBus();
        var policy = Substitute.For<ComicBaeqqer.Core.FileSystem.IFileAccessPolicy>();
        policy.ToLocation(Arg.Any<string>()).Returns(call => call.Arg<string>().Replace('\\', '/') == "/data/test" ? root : null);
        Services.AddSingleton<ComicBaeqqer.Core.FileSystem.IFileEventBus>(bus);
        Services.AddSingleton(policy);
        var cut = RenderWithProviders<RootsTree>();
        cut.Find("button.cb-tree-toggle").Click();
        Assert.DoesNotContain("Neu", cut.Markup);

        listing.Add(new BrowserEntry("Neu", root.Combine("Neu"), "/y", true, null, null, false));
        listing.RemoveAt(0);
        bus.Publish(new ComicBaeqqer.Core.FileSystem.FileEvent(ComicBaeqqer.Core.FileSystem.FileEventKind.Moved, "/data/test/Marvel", "/data/test/Neu"));

        await Eventually(() => Assert.Contains("Neu", cut.Markup));
        Assert.DoesNotContain("Marvel", cut.Markup);
    }

    [Fact]
    public async Task F2OnAFolderOfTheTreeRenamesIt()
    {
        var root = new FileLocation("Test", "");
        var marvel = root.Combine("Marvel");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root, null, [new BrowserEntry("Marvel", marvel, "/x", true, null, null, false)], [], null));
        var cut = RenderWithProviders<RootsTree>();
        cut.Find("button.cb-tree-toggle").Click();
        var row = cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Marvel"));

        await row.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "F2" });

        await Actions.Received(1).RenameFolderAsync(marvel);
    }

    [Fact]
    public async Task F2OnAShareRootDoesNothing()
    {
        var cut = RenderWithProviders<RootsTree>();

        await cut.FindAll(".cb-tree-row")[0].KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "F2" });

        await Actions.DidNotReceiveWithAnyArgs().RenameFolderAsync(default!);
    }

    [Fact]
    public void NoRootsShowsAHint()
    {
        Browser.GetRoots().Returns([]);

        var cut = RenderWithProviders<RootsTree>();

        Assert.Contains("Keine Freigaben", cut.Markup);
    }
}

public sealed class SelectionToolbarComponentTests : ExplorerComponentTestBase
{

    [Fact]
    public async Task ShowsTheSelectionCount()
    {
        var cut = RenderWithProviders<SelectionToolbar>();

        await cut.InvokeAsync(() => Workspace.SetSelectionAsync([FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz")], Xunit.TestContext.Current.CancellationToken));

        await Eventually(() => Assert.Contains("Auswahl: 2 Dateien", cut.Markup));
    }
}

public sealed class WorkspaceStateTests
{
    private static WorkspaceState Create()
    {
        var settings = Substitute.For<ComicBaeqqer.Tagging.Settings.ISettingsStore>();
        settings.Current.Returns(new ComicBaeqqer.Tagging.Settings.AppSettings());
        return new WorkspaceState(Substitute.For<ComicBaeqqer.Tagging.Services.ITaggingService>(), Substitute.For<ComicBaeqqer.Core.Tags.IMetadataFormatRegistry>(), settings);
    }

    [Fact]
    public async Task SettingANewFileSetDisposesTheOldOneAndClearsTheSelection()
    {
        var ws = Create();
        var first = Substitute.For<IFileSet>();
        var second = Substitute.For<IFileSet>();
        var raised = 0;
        ws.Changed += () => raised++;
        await ws.SetFileSetAsync(first, Xunit.TestContext.Current.CancellationToken);
        await ws.SetSelectionAsync([FakeFileSet.File("a.cbz")], Xunit.TestContext.Current.CancellationToken);

        await ws.SetFileSetAsync(second, Xunit.TestContext.Current.CancellationToken);

        await first.Received(1).DisposeAsync();
        await second.DidNotReceive().DisposeAsync();
        Assert.Same(second, ws.FileSet);
        Assert.Empty(ws.Selection);
        Assert.Null(ws.Current);
        Assert.True(raised >= 3);
    }

    [Fact]
    public async Task ReSettingTheSameFileSetDoesNotDisposeIt()
    {
        var ws = Create();
        var set = Substitute.For<IFileSet>();
        await ws.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken);

        await ws.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken);

        await set.DidNotReceive().DisposeAsync();
    }

    [Fact]
    public async Task SelectionOfOneIsCurrentSeveralIsBulkMode()
    {
        var ws = Create();
        var a = FakeFileSet.File("a.cbz");
        var b = FakeFileSet.File("b.cbz");

        await ws.SetSelectionAsync([a], Xunit.TestContext.Current.CancellationToken);
        Assert.Same(a, ws.Current);
        Assert.False(ws.IsBulkMode);

        await ws.SetSelectionAsync([a, b], Xunit.TestContext.Current.CancellationToken);
        Assert.Null(ws.Current);
        Assert.True(ws.IsBulkMode);
        Assert.Equal(["a.cbz", "b.cbz"], ws.Selection.Select(e => e.Name));

        await ws.SetSelectionAsync([], Xunit.TestContext.Current.CancellationToken);
        Assert.Null(ws.Current);
        Assert.False(ws.IsDirty);
    }

    [Fact]
    public void TargetProjectIsStoredAndRaisedOnlyOnChange()
    {
        var ws = Create();
        var raised = 0;
        ws.Changed += () => raised++;
        var id = Guid.NewGuid();

        ws.SetTargetProject(id);
        ws.SetTargetProject(id);
        ws.SetTargetProject(null);

        Assert.Null(ws.TargetProjectId);
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task FailingSubscriberDoesNotBreakTheWorkspaceAndDisposeReleasesTheFileSet()
    {
        var ws = Create();
        ws.Changed += () => throw new InvalidOperationException("boom");
        var set = Substitute.For<IFileSet>();

        await ws.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken);
        await ws.DisposeAsync();

        await set.Received(1).DisposeAsync();
        Assert.Null(ws.FileSet);
    }
}
