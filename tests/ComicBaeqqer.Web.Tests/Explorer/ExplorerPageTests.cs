using Microsoft.Extensions.DependencyInjection;
using NSubstitute.ExceptionExtensions;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Web.Components.Pages;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

public sealed class ExplorerPageTests : ExplorerComponentTestBase
{
    private readonly TempRoot _root = new();
    private readonly List<(FileLocation Folder, bool Recursive, bool IncludeAll)> _created = [];
    private readonly List<IFileSet> _sets = [];
    private bool _providerRendered;

    public ExplorerPageTests()
    {
        // backends of the index are stubs: the page must work anyway
        var factory = Substitute.For<IFileSetFactory>();
        factory.CreateFolderSet(default!, default, default).ReturnsForAnyArgs(call =>
        {
            var folder = call.ArgAt<FileLocation>(0);
            var recursive = call.ArgAt<bool>(1);
            var includeAll = call.ArgAt<bool>(2);
            _created.Add((folder, recursive, includeAll));
            var set = new FolderFileSet(folder, recursive, includeAll, _root.Browser, new FakeIndex(), new FakeQueue(), new FileEventBus()) { WatchFileSystem = false };
            _sets.Add(set);
            return set;
        });
        Services.AddSingleton(factory);
        Services.AddSingleton<ComicBaeqqer.Web.Services.Layout.LayoutController>();
        Browser.GetRoots().Returns(_root.Browser.GetRoots());
        Browser.ListAsync(default!, default, default).ReturnsForAnyArgs(call => _root.Browser.ListAsync(call.ArgAt<FileLocation>(0), call.ArgAt<bool>(1), call.ArgAt<CancellationToken>(2)));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (var s in _sets)
            {
                s.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            _root.Dispose();
        }
    }

    // the virtualised rows render independently of the page: re-render the list itself to get a fresh snapshot
    private static IReadOnlyList<AngleSharp.Dom.IElement> Rows(IRenderedComponent<ExplorerPage> page)
    {
        var list = page.FindComponent<FileList>();
        list.Render();
        return list.FindAll(".cb-row");
    }

    private IRenderedComponent<ExplorerPage> Open(string? root, string? path = null)
    {
        if (!_providerRendered)
        {
            Render<MudBlazor.MudPopoverProvider>();
            _providerRendered = true;
        }

        return Track(Render<ExplorerPage>(p => p.Add(c => c.Root, root).Add(c => c.Path, path)));
    }

    [Fact]
    public async Task ShowsBreadcrumbListAndRowsWithStubbedIndex()
    {
        _root.Touch("Marvel/X-Men 2.cbz");
        _root.Touch("Marvel/X-Men 10.cbz");
        _root.Dir("Marvel/Sub");

        var cut = Open("Test", "Marvel");

        await Eventually(() => Assert.Equal(3, Rows(cut).Count));
        Assert.Equal(["dir:Test:/Marvel/Sub", "Test:/Marvel/X-Men 2.cbz", "Test:/Marvel/X-Men 10.cbz"], Rows(cut).Select(r => r.GetAttribute("data-key")));
        var crumbs = cut.Find("[data-testid='breadcrumb']");
        Assert.Equal("/explorer/Test", crumbs.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Marvel", crumbs.QuerySelector(".current")!.TextContent);
    }

    [Fact]
    public void RootsOverviewIsShownWithoutRootAndNeverShowsServerPaths()
    {
        var cut = Open(null);

        Assert.Contains("Freigaben", cut.Markup);
        Assert.Contains($"/explorer/{_root.Name}", cut.Markup);
        Assert.DoesNotContain(_root.Path, cut.Markup);
        Assert.Empty(cut.FindAll(".cb-row"));
    }

    [Fact]
    public void NoRootsConfiguredShowsAHint()
    {
        Browser.GetRoots().Returns([]);

        var cut = Open(null);

        Assert.NotNull(cut.Find("[data-testid='noroots']"));
    }

    // One case per page: the workspace is shared per test, so a second page would race with the still-alive first one.
    [Theory]
    [InlineData("Test", "does/not/exist", "existiert nicht")]
    [InlineData("Test", "../outside", "Zugriff verweigert")]
    [InlineData("Nope", null, "nicht konfiguriert")]
    public async Task UnknownFolderAndTraversalShowAnErrorInsteadOfCrashing(string root, string? path, string expected)
    {
        var cut = Open(root, path);

        // the alert lives in the FileList, which re-renders on its own after the load: look at a fresh render of it, not at the page snapshot
        await Eventually(() =>
        {
            var list = cut.FindComponent<FileList>();
            list.Render();
            Assert.Contains(expected, list.Find("[data-testid='listerror']").TextContent);
        });
    }

    [Fact]
    public void ReadOnlyRootShowsALockInTheBreadcrumb()
    {
        Browser.GetRoots().Returns([new FileRoot("Test", _root.Path, true)]);
        _root.Touch("a.cbz");

        var cut = Open("Test");

        Assert.Contains("Schreibgeschützte Freigabe", cut.Find("[data-testid='breadcrumb']").InnerHtml);
    }

    [Fact]
    public async Task IncludeSubfoldersTogglesRecursiveSetAndShowsAllComics()
    {
        _root.Touch("a.cbz");
        _root.Touch("Sub/b.cbz");
        var cut = Open("Test");
        await Eventually(() => Assert.Equal(2, Rows(cut).Count)); // folder + a.cbz

        var toggle = cut.FindAll("input.mud-switch-input")[0];
        toggle.Change(true);

        await Eventually(() => Assert.Equal(["Test:/a.cbz", "Test:/Sub/b.cbz"], Rows(cut).Select(r => r.GetAttribute("data-key"))));
        Assert.True(_created[^1].Recursive);
    }

    [Fact]
    public async Task ListTilesToggleSwitchesTheView()
    {
        _root.Touch("a.cbz");
        var cut = Open("Test");
        await Eventually(() => Assert.NotEmpty(Rows(cut)));

        await cut.StableClickAsync("button[aria-label='Kacheln']");
        await Eventually(() =>
        {
            var list = cut.FindComponent<FileList>();
            list.Render();
            Assert.NotEmpty(list.FindAll(".cb-tile"));
        });

        await cut.StableClickAsync("button[aria-label='Liste']");
        await Eventually(() => Assert.NotEmpty(Rows(cut)));
    }

    [Fact]
    public async Task ViewAndTileSizeArePersistedInTheLayout()
    {
        var layout = Services.GetRequiredService<ComicBaeqqer.Web.Services.Layout.LayoutController>();
        _root.Touch("a.cbz");
        var cut = Open("Test");
        await Eventually(() => Assert.NotEmpty(Rows(cut)));
        Assert.Empty(cut.FindAll("[data-testid='tile-size']")); // the slider only exists in the tile view

        await cut.StableClickAsync("button[aria-label='Kacheln']");
        Assert.Equal("tiles", layout.State.ListView);
        await Eventually(() => Assert.NotEmpty(cut.FindAll("[data-testid='tile-size']")));

        cut.Find("[data-testid='tile-size']").Change("260");
        Assert.Equal(260, layout.State.TileSize);
        await Eventually(() =>
        {
            var list = cut.FindComponent<FileList>();
            list.Render();
            Assert.Contains("--cb-tile:260px", list.Find("[data-testid='tiles']").GetAttribute("style"));
        });

        await cut.StableClickAsync("button[aria-label='Liste']");
        Assert.Equal("list", layout.State.ListView);
        Assert.Empty(cut.FindAll("[data-testid='tile-size']"));
    }

    [Fact]
    public async Task AStoredTileViewIsRestoredWhenThePageOpens()
    {
        var layout = Services.GetRequiredService<ComicBaeqqer.Web.Services.Layout.LayoutController>();
        layout.SetListView("tiles");
        _root.Touch("a.cbz");

        var cut = Open("Test");

        await Eventually(() =>
        {
            var list = cut.FindComponent<FileList>();
            list.Render();
            Assert.NotEmpty(list.FindAll(".cb-tile"));
        });
    }

    [Fact]
    public async Task RefreshReReadsTheFolder()
    {
        _root.Touch("a.cbz");
        var cut = Open("Test");
        await Eventually(() => Assert.Single(Rows(cut)));

        _root.Touch("b.cbz");
        cut.Find("button[aria-label='Aktualisieren']").Click();

        await Eventually(() => Assert.Equal(2, Rows(cut).Count));
    }

    [Fact]
    public async Task BackForwardAndUpFollowTheVisitedFolders()
    {
        _root.Dir("A/B");
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = Open("Test");
        await Eventually(() => Assert.True(cut.Find("button[aria-label='Zurück']").HasAttribute("disabled")));

        // navigating to a sub folder re-renders the same component with new route values
        cut.Render(); // no-op render keeps state
        cut.Render(p => p.Add(c => c.Root, "Test").Add(c => c.Path, "A"));
        cut.Render(p => p.Add(c => c.Root, "Test").Add(c => c.Path, "A/B"));
        await Eventually(() => Assert.False(cut.Find("button[aria-label='Zurück']").HasAttribute("disabled")));
        await Eventually(() => Assert.True(cut.Find("button[aria-label='Vor']").HasAttribute("disabled")));

        cut.Find("button[aria-label='Zurück']").Click();
        await Eventually(() => Assert.EndsWith("/explorer/Test/A", nav.Uri));
        cut.Render(p => p.Add(c => c.Root, "Test").Add(c => c.Path, "A"));
        await Eventually(() => Assert.False(cut.Find("button[aria-label='Vor']").HasAttribute("disabled")));

        cut.Find("button[aria-label='Übergeordneter Ordner']").Click();
        await Eventually(() => Assert.EndsWith("/explorer/Test", nav.Uri));
    }

    [Fact]
    public void OpeningAFolderPutsItsFileSetIntoTheWorkspace()
    {
        _root.Touch("Sub/a.cbz");

        Open("Test", "Sub");

        Assert.Equal(new FileLocation("Test", "Sub"), Workspace.FileSet!.Folder);
        Assert.Equal(new FileLocation("Test", "Sub"), _created.Single().Folder);
    }

    [Fact]
    public async Task FilterFieldNarrowsTheList()
    {
        _root.Touch("Batman 1.cbz");
        _root.Touch("Hulk 1.cbz");
        var cut = Open("Test");
        await Eventually(() => Assert.Equal(2, Rows(cut).Count));

        cut.Find("input[aria-label='Filter']").Input("hulk");

        await Eventually(() => Assert.Single(Rows(cut)));
    }
}
