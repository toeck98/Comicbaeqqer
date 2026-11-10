#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using AngleSharp.Dom;
using Bunit.TestDoubles;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Projects;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Tests.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Context menus (plan 08 section 8.2): model/service, host (keyboard, confirmation, reasons), file/folder/project menus.</summary>
public sealed class ContextMenuTests : ProjectComponentTestBase
{
    private readonly ContextMenuService _menu = new();
    private readonly ComicBaeqqer.Tagging.Folders.IFolderOperationService _folderOps = NSubstitute.Substitute.For<ComicBaeqqer.Tagging.Folders.IFolderOperationService>();

    public ContextMenuTests()
    {
        Services.AddSingleton<IContextMenuService>(_menu);
        Services.AddSingleton(_folderOps);
        Services.AddSingleton<IActionCatalog>(sp => ActivatorUtilities.CreateInstance<ActionCatalog>(sp));
        Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<FolderMenuActions>(sp));
    }

    private BunitNavigationManager Nav => (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    private FakeFileSet Set(params FileEntry[] files)
    {
        var set = new FakeFileSet { Entries = files };
        Workspace.SetFileSetAsync(set, Ct).GetAwaiter().GetResult();
        return set;
    }

    private IRenderedComponent<ContextMenuHost> Host() => Track(Render<ContextMenuHost>());

    private static ContextMenuItem Leaf(string id, Func<Task>? run = null, bool enabled = true, string? reason = null, bool danger = false, string? confirm = null) =>
        new() { Id = id, Label = id.ToUpperInvariant(), Execute = run ?? (() => Task.CompletedTask), Enabled = enabled, Reason = reason, Danger = danger, Confirm = confirm };

    private async Task KeyAsync(IRenderedComponent<ContextMenuHost> host, string key)
    {
        await host.InvokeAsync(() => host.Find("[data-testid='context-menu']").KeyDownAsync(new KeyboardEventArgs { Key = key }));
    }

    // ---- model and service ----

    [Fact]
    public async Task ServiceRoutesTriggersToTheProviderOfTheKind()
    {
        ContextMenuTrigger? seen = null;
        _menu.RegisterProvider("file", t =>
        {
            seen = t;
            return Task.FromResult<ContextMenuRequest?>(new ContextMenuRequest(t.X, t.Y, "H", [Leaf("a")]));
        });

        Assert.True(await _menu.RequestAsync(new ContextMenuTrigger("file", "k", 10, 20)));
        Assert.Equal("k", seen!.Key);
        Assert.Equal("H", _menu.Current!.Header);
        Assert.False(await _menu.RequestAsync(new ContextMenuTrigger("unknown", "k", 0, 0)));
    }

    [Fact]
    public async Task DisposingARegistrationRemovesTheProviderButNotANewerOne()
    {
        var first = _menu.RegisterProvider("file", _ => Task.FromResult<ContextMenuRequest?>(new ContextMenuRequest(0, 0, null, [Leaf("old")])));
        _menu.RegisterProvider("file", _ => Task.FromResult<ContextMenuRequest?>(new ContextMenuRequest(0, 0, null, [Leaf("new")])));

        first.Dispose();

        Assert.True(await _menu.RequestAsync(new ContextMenuTrigger("file", "k", 0, 0)));
        Assert.Equal("new", _menu.Current!.Items[0].Id);
    }

    [Fact]
    public async Task AFailingProviderOrAnEmptyMenuShowsNothing()
    {
        _menu.RegisterProvider("boom", _ => throw new InvalidOperationException("x"));
        _menu.RegisterProvider("empty", _ => Task.FromResult<ContextMenuRequest?>(new ContextMenuRequest(0, 0, null, [])));

        Assert.False(await _menu.RequestAsync(new ContextMenuTrigger("boom", "k", 0, 0)));
        Assert.False(await _menu.RequestAsync(new ContextMenuTrigger("empty", "k", 0, 0)));
        Assert.Null(_menu.Current);
    }

    // ---- host ----

    [Fact]
    public async Task HostShowsHeaderBoldDefaultAndPositionsAtThePointer()
    {
        var host = Host();
        _menu.Open(new ContextMenuRequest(120.4, 80.6, "X-Men 001.cbz", [new ContextMenuItem { Id = "open", Label = "Öffnen im Editor", Bold = true, Execute = () => Task.CompletedTask }]));

        await host.WaitForAssertionAsync(() =>
        {
            var panel = host.Find("[data-testid='context-menu']");
            Assert.Contains("left:120px", panel.GetAttribute("style"));
            Assert.Contains("top:81px", panel.GetAttribute("style"));
            Assert.Equal("X-Men 001.cbz", host.Find("[data-testid='ctx-header']").TextContent);
            Assert.Contains("bold", host.Find("[data-testid='ctx-open']").ClassName);
        });
    }

    [Fact]
    public async Task ArrowKeysMoveFocusSkipDisabledEntriesAndEnterRunsTheEntry()
    {
        var ran = new List<string>();
        var host = Host();
        _menu.Open(new ContextMenuRequest(0, 0, null,
        [
            Leaf("a", () => { ran.Add("a"); return Task.CompletedTask; }),
            Leaf("b", () => { ran.Add("b"); return Task.CompletedTask; }, enabled: false, reason: "Nicht jetzt."),
            ContextMenuItem.Separator,
            Leaf("c", () => { ran.Add("c"); return Task.CompletedTask; }),
        ]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));

        await KeyAsync(host, "ArrowDown");
        await KeyAsync(host, "Enter");

        Assert.Equal(["c"], ran);
        Assert.Null(_menu.Current);
    }

    [Fact]
    public async Task ArrowUpWrapsAroundAndHomeEndJump()
    {
        var ran = new List<string>();
        var host = Host();
        _menu.Open(new ContextMenuRequest(0, 0, null, [Leaf("a", () => { ran.Add("a"); return Task.CompletedTask; }), Leaf("b"), Leaf("c", () => { ran.Add("c"); return Task.CompletedTask; })]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));

        await KeyAsync(host, "ArrowUp");
        await host.WaitForAssertionAsync(() => Assert.Contains("focused", host.Find("[data-testid='ctx-c']").ClassName));
        await KeyAsync(host, "Home");
        await host.WaitForAssertionAsync(() => Assert.Contains("focused", host.Find("[data-testid='ctx-a']").ClassName));
        await KeyAsync(host, "End");
        await KeyAsync(host, "Enter");

        Assert.Equal(["c"], ran);
    }

    [Fact]
    public async Task EscapeClosesAndAnUnavailableEntryNeverRuns()
    {
        var ran = false;
        var host = Host();
        _menu.Open(new ContextMenuRequest(0, 0, null, [Leaf("a", () => { ran = true; return Task.CompletedTask; }, enabled: false, reason: "Nur-Lesen-Freigabe.")]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));

        host.Find("[data-testid='ctx-a']").Click();
        await KeyAsync(host, "Enter");

        Assert.False(ran);
        Assert.NotNull(_menu.Current);
        Assert.Equal("Nur-Lesen-Freigabe.", host.Find("[data-testid='ctx-reason']").TextContent);
        Assert.Equal("Nur-Lesen-Freigabe.", host.Find("[data-testid='ctx-a']").GetAttribute("title"));
        Assert.Equal("true", host.Find("[data-testid='ctx-a']").GetAttribute("aria-disabled"));

        await KeyAsync(host, "Escape");
        Assert.Null(_menu.Current);
    }

    [Fact]
    public async Task SubMenusOpenWithArrowRightAndCloseWithArrowLeftOrEscape()
    {
        var ran = false;
        var host = Host();
        var group = new ContextMenuItem { Id = "group", Label = "Tags", Children = [Leaf("child", () => { ran = true; return Task.CompletedTask; })] };
        _menu.Open(new ContextMenuRequest(0, 0, null, [group, Leaf("other")]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));
        Assert.Empty(host.FindAll("[data-testid='ctx-sub-group']"));

        await KeyAsync(host, "ArrowRight");
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-sub-group']"));
        await KeyAsync(host, "ArrowLeft");
        await host.WaitForAssertionAsync(() => Assert.Empty(host.FindAll("[data-testid='ctx-sub-group']")));
        await KeyAsync(host, "Enter"); // Enter on a group opens it
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-sub-group']"));
        await KeyAsync(host, "Escape"); // first Escape only closes the sub menu
        Assert.NotNull(_menu.Current);
        await KeyAsync(host, "Enter");
        await KeyAsync(host, "Enter");

        Assert.True(ran);
        Assert.Null(_menu.Current);
    }

    [Fact]
    public async Task HoverOpensSubMenuAndClickRunsLeaf()
    {
        var ran = false;
        var host = Host();
        _menu.Open(new ContextMenuRequest(0, 0, null, [new ContextMenuItem { Id = "g", Label = "G", Children = [Leaf("leaf", () => { ran = true; return Task.CompletedTask; })] }]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));

        host.Find("[data-testid='ctx-g']").MouseEnter();
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-leaf']"));
        host.Find("[data-testid='ctx-leaf']").Click();

        Assert.True(ran);
        Assert.Null(_menu.Current);
    }

    [Fact]
    public async Task DangerousEntriesAskFirstAndRunOnlyAfterConfirmation()
    {
        var ran = 0;
        var host = Host();
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(false, true);
        var danger = Leaf("del", () => { ran++; return Task.CompletedTask; }, danger: true, confirm: "Wirklich?");

        _menu.Open(new ContextMenuRequest(0, 0, null, [danger]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-del']"));
        Assert.Contains("danger", host.Find("[data-testid='ctx-del']").ClassName);
        host.Find("[data-testid='ctx-del']").Click();
        await Task.Delay(50, Ct);
        Assert.Equal(0, ran);
        await Ui.Received(1).ConfirmAsync(Arg.Any<string>(), "Wirklich?", Arg.Any<string>(), Arg.Any<string>(), true);

        _menu.Open(new ContextMenuRequest(0, 0, null, [danger]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-del']"));
        host.Find("[data-testid='ctx-del']").Click();
        await host.WaitForAssertionAsync(() => Assert.Equal(1, ran));
    }

    [Fact]
    public async Task BackdropClickAndTabClose()
    {
        var host = Host();
        _menu.Open(new ContextMenuRequest(0, 0, null, [Leaf("a")]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-backdrop']"));

        host.Find("[data-testid='ctx-backdrop']").Click();
        Assert.Null(_menu.Current);

        _menu.Open(new ContextMenuRequest(0, 0, null, [Leaf("a")]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));
        await KeyAsync(host, "Tab");
        Assert.Null(_menu.Current);
    }

    [Fact]
    public async Task AFailingEntryIsReportedNotThrown()
    {
        var host = Host();
        _menu.Open(new ContextMenuRequest(0, 0, null, [Leaf("a", () => throw new InvalidOperationException("kaputt"))]));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-a']"));

        host.Find("[data-testid='ctx-a']").Click();

        await host.WaitForAssertionAsync(() => Ui.Received().Notify(Arg.Is<string>(m => m.Contains("kaputt")), ComicBaeqqer.Web.Services.NotificationLevel.Error));
    }

    // ---- builder ----

    [Fact]
    public void FileHeaderNamesTheTarget()
    {
        Assert.Equal("a.cbz", ContextMenuBuilder.FileHeader([FakeFileSet.File("a.cbz")]));
        Assert.Equal("2 Dateien", ContextMenuBuilder.FileHeader([FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz")]));
    }

    private IReadOnlyList<ContextMenuItem> FileItems(params FileEntry[] selection)
    {
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var context = catalog.CreateContext() with { Selection = selection };
        return ContextMenuBuilder.FileItems(catalog, context, () => Task.CompletedTask);
    }

    [Fact]
    public void FileMenuStartsWithBoldOpenThenGroupsThenDangerousEntriesInRed()
    {
        var items = FileItems(FakeFileSet.File("a.cbz"));

        Assert.Equal("open-in-editor", items[0].Id);
        Assert.True(items[0].Bold);
        var groups = items.Where(i => i.Id.StartsWith("group-", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Datei", "Online", "Tags", "Seiten und Cover", "Projekt", "Prüfen"], groups.Select(g => g.Label));
        Assert.All(groups, g => Assert.NotNull(g.Icon));
        var tail = items.Skip(items.ToList().IndexOf(groups[^1]) + 1).ToList();
        Assert.True(tail[0].IsSeparator);
        Assert.Equal(["remove-tags", "clean-images"], tail.Skip(1).Select(i => i.Id));
        Assert.All(tail.Skip(1), i => { Assert.True(i.Danger); Assert.False(string.IsNullOrEmpty(i.Confirm)); });
        Assert.DoesNotContain(groups.SelectMany(g => g.Children!), c => c.Danger);
    }

    [Fact]
    public void ProjectOnlyEntriesAreHiddenInTheExplorerAndShownInAProjectView()
    {
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var file = FakeFileSet.File("a.cbz");

        var explorer = ContextMenuBuilder.FileItems(catalog, catalog.CreateContext() with { Selection = [file], ProjectId = null }, () => Task.CompletedTask);
        var project = ContextMenuBuilder.FileItems(catalog, catalog.CreateContext() with { Selection = [file], ProjectId = Guid.NewGuid() }, () => Task.CompletedTask);

        static IEnumerable<string> Ids(IReadOnlyList<ContextMenuItem> items) => items.SelectMany(i => i.Children ?? []).Select(c => c.Id);
        Assert.DoesNotContain("remove-from-project", Ids(explorer));
        Assert.DoesNotContain("show-in-explorer", Ids(explorer));
        Assert.Contains("remove-from-project", Ids(project));
        Assert.Contains("show-in-explorer", Ids(project));
    }

    [Fact]
    public void UnavailableEntriesAreGreyedWithTheirReason()
    {
        var items = FileItems(FakeFileSet.File("a.cbz"));

        var online = items.Single(i => i.Id == "group-" + (int)ActionGroup.Online).Children!;
        var search = online.Single(c => c.Id == "search-online");
        Assert.False(search.Enabled);
        Assert.Equal("Kein Comic-Vine-Schlüssel eingerichtet.", search.Reason);
        var noSelection = FileItems();
        Assert.False(noSelection[0].Enabled);
        Assert.Equal("Keine Datei ausgewählt.", noSelection[0].Reason);
    }

    // ---- file list ----

    private async Task<(IRenderedComponent<FileList> List, IRenderedComponent<ContextMenuHost> Host)> OpenListAsync(params FileEntry[] files)
    {
        Set(files);
        var host = Host();
        var list = RenderWithProviders<FileList>();
        await list.WaitForAssertionAsync(() => list.Find(".cb-row"));
        return (list, host);
    }

    [Fact]
    public async Task RightClickOnAnUnselectedFileSelectsItFirstAndNamesItInTheHeader()
    {
        var (list, host) = await OpenListAsync(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));
        await list.InvokeAsync(() => list.Find("[data-key='Test:/a.cbz']").Click());
        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));

        await list.InvokeAsync(() => _menu.RequestAsync(new ContextMenuTrigger("file", "Test:/b.cbz", 5, 6)));

        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.Equal("b.cbz", _menu.Current!.Header);
        await host.WaitForAssertionAsync(() => Assert.Equal("b.cbz", host.Find("[data-testid='ctx-header']").TextContent));
    }

    [Fact]
    public async Task RightClickInsideTheSelectionKeepsItAndAppliesToAllSelectedFiles()
    {
        var (list, _) = await OpenListAsync(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"), FakeFileSet.File("c.cbz"));
        await list.InvokeAsync(() => list.Find("[data-key='Test:/a.cbz']").Click());
        await list.InvokeAsync(() => list.Find("[data-key='Test:/c.cbz']").Click(new MouseEventArgs { CtrlKey = true }));

        await list.InvokeAsync(() => _menu.RequestAsync(new ContextMenuTrigger("file", "Test:/c.cbz", 5, 6)));

        Assert.Equal(["a.cbz", "c.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.Equal("2 Dateien", _menu.Current!.Header);
        Assert.Equal("open-in-editor", _menu.Current.Items[0].Id);
    }

    [Fact]
    public async Task EveryRowAndTileCarriesTheContextKeyAndAMoreButtonThatOpensTheMenu()
    {
        var (list, host) = await OpenListAsync(FakeFileSet.File("a.cbz"));
        Assert.True(list.Find("[data-testid='filelist']").HasAttribute("data-cb-ctx-area"));
        Assert.Equal("file:Test:/a.cbz", list.Find("[data-key='Test:/a.cbz']").GetAttribute("data-cb-ctx"));

        await list.InvokeAsync(() => list.Find("[data-key='Test:/a.cbz'] [data-testid='row-more']").Click(new MouseEventArgs { ClientX = 40, ClientY = 50 }));

        Assert.Equal(40, _menu.Current!.X);
        Assert.Equal(50, _menu.Current.Y);
        Assert.Equal("a.cbz", _menu.Current.Header);
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='context-menu']"));
    }

    [Fact]
    public async Task MoreButtonClickDoesNotChangeTheSelectionByItselfBeyondTheMenuSemantics()
    {
        var (list, _) = await OpenListAsync(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));
        await list.InvokeAsync(() => list.Find("[data-key='Test:/a.cbz']").Click());

        await list.InvokeAsync(() => list.Find("[data-key='Test:/b.cbz'] [data-testid='row-more']").Click());

        // like a right click: the unselected row becomes the selection, and the click did not toggle it back off
        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
    }

    [Fact]
    public async Task FolderRowsOfTheListOfferTheFolderMenu()
    {
        var set = Set();
        set.Subfolders = [new BrowserEntry("Sub", new FileLocation("Test", "Sub"), "/x", true, null, null, false)];
        var host = Host();
        var list = RenderWithProviders<FileList>();
        await list.WaitForAssertionAsync(() => list.Find(".cb-row"));
        Assert.Equal("folder-list:dir:Test:/Sub", list.Find(".cb-row").GetAttribute("data-cb-ctx"));

        await list.InvokeAsync(() => _menu.RequestAsync(new ContextMenuTrigger("folder-list", "dir:Test:/Sub", 1, 2)));

        Assert.Equal("Sub", _menu.Current!.Header);
        Assert.Equal(
            ["folder-open", "folder-open-sub", "-", "folder-new", "folder-rename", "folder-move", "-", "folder-add-project", "folder-add-project-sub", "-", "folder-sort", "folder-auto-tag", "folder-clean-images", "folder-duplicates", "folder-quality", "folder-gaps", "-", "folder-remember-volume", "folder-copy-path"],
            _menu.Current.Items.Select(i => i.Id));
        Assert.True(_menu.Current.Items[0].Bold);
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-folder-open']"));
    }

    [Fact]
    public async Task ListRegistrationEndsWithTheComponent()
    {
        var (list, _) = await OpenListAsync(FakeFileSet.File("a.cbz"));
        await DisposeComponentsAsync();

        Assert.False(await _menu.RequestAsync(new ContextMenuTrigger("file", "Test:/a.cbz", 0, 0)));
    }

    // ---- folder actions ----

    private FolderMenuActions Ops => Services.GetRequiredService<FolderMenuActions>();

    [Fact]
    public async Task FolderActionsNavigateToTheRightPlaces()
    {
        var folder = new FileLocation("Test", "Marvel/X-Men");

        await Ops.OpenAsync(folder);
        await Ops.OpenWithSubfoldersAsync(folder);
        await Ops.AutoTagAsync(folder);
        await Ops.DuplicatesAsync(folder);
        await Ops.QualityAsync(folder);
        await Ops.GapsAsync(folder);
        await Ops.CleanImagesAsync(folder);

        Assert.Equal(
            [
                "/explorer/Test/Marvel/X-Men",
                "/explorer/Test/Marvel/X-Men?unterordner=1",
                "/explorer/Test/Marvel/X-Men?unterordner=1&aktion=autotag",
                "/dubletten?freigabe=Test&ordner=Marvel%2FX-Men",
                "/qualitaet?freigabe=Test&ordner=Marvel%2FX-Men",
                "/luecken?freigabe=Test&ordner=Marvel%2FX-Men",
                "/bildbereinigung?freigabe=Test&ordner=Marvel%2FX-Men",
            ],
            Nav.History.Reverse().Select(h => h.Uri).ToArray());
    }

    [Fact]
    public async Task FolderMenuOffersRenameMoveAndNewFolderAndDelegatesToTheActions()
    {
        var actions = Services.GetRequiredService<IWorkspaceActions>();
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var folder = new FileLocation("Test", "Marvel");

        var items = ContextMenuBuilder.FolderItems(Ops, folder, catalog.CreateContext());
        foreach (var id in new[] { "folder-new", "folder-rename", "folder-move" })
        {
            Assert.True(items.Single(i => i.Id == id).Enabled);
        }

        Assert.Equal("F2", items.Single(i => i.Id == "folder-rename").Shortcut);
        Assert.Equal("Umbenennen …", items.Single(i => i.Id == "folder-rename").Label);
        await items.Single(i => i.Id == "folder-rename").Execute!();
        await items.Single(i => i.Id == "folder-move").Execute!();
        await items.Single(i => i.Id == "folder-new").Execute!();
        await actions.Received(1).RenameFolderAsync(folder);
        await actions.Received(1).MoveFolderAsync(folder);
        await actions.Received(1).NewFolderAsync(folder);
    }

    [Fact]
    public void RenameAndMoveAreDisabledWithAGermanReasonForBlockedFolders()
    {
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var folder = new FileLocation("Test", "Comics");
        _folderOps.CheckFolder(folder).Returns(new ComicBaeqqer.Tagging.Folders.FolderOperationResult(ComicBaeqqer.Tagging.Folders.FolderOperationStatus.Blocked, "role-folder", "x", folder));

        var items = ContextMenuBuilder.FolderItems(Ops, folder, catalog.CreateContext());

        var rename = items.Single(i => i.Id == "folder-rename");
        Assert.False(rename.Enabled);
        Assert.Contains("Einstellungen", rename.Reason, StringComparison.Ordinal);
        Assert.False(items.Single(i => i.Id == "folder-move").Enabled);
        Assert.True(items.Single(i => i.Id == "folder-new").Enabled);
    }

    [Fact]
    public void FolderQueryRoundTrips()
    {
        var query = ExplorerUrls.FolderQuery(new FileLocation("Archiv", "A B/C"));

        Assert.Equal("?freigabe=Archiv&ordner=A%20B%2FC", query);
        Assert.Equal(new FileLocation("Archiv", "A B/C"), ExplorerUrls.FromQuery("Archiv", "A B/C"));
        Assert.Equal(new FileLocation("Archiv", ""), ExplorerUrls.FromQuery("Archiv", null));
        Assert.Null(ExplorerUrls.FromQuery(null, "x"));
    }

    [Fact]
    public void ReadOnlyRootsDisableWritingFolderActionsWithAReason()
    {
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var ro = ContextMenuBuilder.FolderItems(Ops, new FileLocation("Archiv", "X"), catalog.CreateContext() with { ComicVineKeySet = true });
        var rw = ContextMenuBuilder.FolderItems(Ops, new FileLocation("Test", "X"), catalog.CreateContext() with { ComicVineKeySet = true });

        var autoTag = ro.Single(i => i.Id == "folder-auto-tag");
        Assert.False(autoTag.Enabled);
        Assert.Equal("Nur-Lesen-Freigabe.", autoTag.Reason);
        Assert.False(ro.Single(i => i.Id == "folder-clean-images").Enabled);
        Assert.True(rw.Single(i => i.Id == "folder-auto-tag").Enabled);
        Assert.True(ro.Single(i => i.Id == "folder-duplicates").Enabled);
    }

    [Fact]
    public void AutoTagForAFolderNeedsTheComicVineKey()
    {
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var items = ContextMenuBuilder.FolderItems(Ops, new FileLocation("Test", "X"), catalog.CreateContext() with { ComicVineKeySet = false });

        Assert.Equal("Kein Comic-Vine-Schlüssel eingerichtet.", items.Single(i => i.Id == "folder-auto-tag").Reason);
    }

    // ---- folder tree ----

    [Fact]
    public async Task TreeRowsOfferTheFolderMenuViaProviderAndMoreButton()
    {
        Browser.ListAsync(Arg.Any<FileLocation>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => new DirectoryListing(ci.Arg<FileLocation>(), null, [], [], null));
        var host = Host();
        var tree = RenderWithProviders<RootsTree>();
        Assert.True(tree.Find("[role='tree']").HasAttribute("data-cb-ctx-area"));
        var rootKey = new FileLocation("Test", "").ToString();
        Assert.Equal("folder-tree:" + rootKey, tree.FindAll(".cb-tree-row")[0].GetAttribute("data-cb-ctx"));

        await tree.InvokeAsync(() => tree.FindAll("[data-testid='tree-more']")[0].Click(new MouseEventArgs { ClientX = 7, ClientY = 9 }));

        Assert.Equal("Test", _menu.Current!.Header);
        Assert.Equal("folder-open", _menu.Current.Items[0].Id);
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-folder-open']"));
        host.Find("[data-testid='ctx-folder-open']").Click();
        Assert.Equal("/explorer/Test", Nav.Uri[(Nav.BaseUri.Length - 1)..]);
    }

    // ---- projects ----

    private IRenderedComponent<ProjectsPanel> OpenPanel(params Project[] projects)
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(projects);
        return RenderWithProviders<ProjectsPanel>();
    }

    [Fact]
    public async Task ProjectRowsCarryTheContextKeyAndOfferTheProjectMenu()
    {
        var normal = Proj("Normal", 2);
        var smart = new Project { Id = Guid.NewGuid(), Name = "Smart", Kind = ProjectKind.Smart, ItemCount = 5 };
        var panel = OpenPanel(normal, smart);
        Assert.True(panel.Find("[data-testid='projects-panel']").HasAttribute("data-cb-ctx-area"));
        var row = panel.FindAll("[data-testid='project-row']").First(r => r.GetAttribute("data-project-id") == normal.Id.ToString());
        Assert.Equal("project:" + normal.Id, row.GetAttribute("data-cb-ctx"));

        Assert.True(await _menu.RequestAsync(new ContextMenuTrigger("project", normal.Id.ToString(), 1, 1)));
        Assert.Equal("Normal", _menu.Current!.Header);
        Assert.Equal(["project-open", "project-rename", "project-duplicate", "project-export-csv", "-", "project-delete"], _menu.Current.Items.Select(i => i.Id));
        Assert.True(_menu.Current.Items[^1].Danger);

        Assert.True(await _menu.RequestAsync(new ContextMenuTrigger("project", smart.Id.ToString(), 1, 1)));
        Assert.Contains("project-convert", _menu.Current!.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task ProjectMenuRenameOpensTheFormAndOpenNavigates()
    {
        var project = Proj("Alpha", 1);
        var panel = OpenPanel(project);
        await panel.InvokeAsync(() => _menu.RequestAsync(new ContextMenuTrigger("project", project.Id.ToString(), 1, 1)));

        await panel.InvokeAsync(() => _menu.Current!.Items.Single(i => i.Id == "project-rename").Execute!());
        Assert.Equal("Alpha", Field(panel, "project-form-name").GetAttribute("value"));

        await panel.InvokeAsync(() => _menu.Current!.Items.Single(i => i.Id == "project-open").Execute!());
        Assert.EndsWith("/projekt/" + project.Id, Nav.Uri);
    }

    [Fact]
    public async Task ProjectMenuDeleteConfirmsOnceInTheMenuAndDeletes()
    {
        var project = Proj("Alpha", 1);
        var panel = OpenPanel(project);
        var host = Host();
        Ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        await panel.InvokeAsync(() => _menu.RequestAsync(new ContextMenuTrigger("project", project.Id.ToString(), 1, 1)));
        await host.WaitForAssertionAsync(() => host.Find("[data-testid='ctx-project-delete']"));

        host.Find("[data-testid='ctx-project-delete']").Click();

        await host.WaitForAssertionAsync(() => Env.Store.Received(1).DeleteAsync(project.Id, Arg.Any<CancellationToken>()));
        await Ui.Received(1).ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task ProjectMoreButtonOpensTheSameMenu()
    {
        var project = Proj("Alpha", 1);
        var panel = OpenPanel(project);

        await panel.InvokeAsync(() => panel.Find("[data-testid='project-more']").Click(new MouseEventArgs { ClientX = 3, ClientY = 4 }));

        Assert.Equal("Alpha", _menu.Current!.Header);
        Assert.Equal(3, _menu.Current.X);
    }
}
