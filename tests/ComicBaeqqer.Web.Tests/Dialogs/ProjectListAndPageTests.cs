#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using AngleSharp.Dom;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Projects;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class ProjectListTests : ProjectComponentTestBase
{
    private readonly List<ProjectFileSet> _sets = [];

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var set in _sets)
            {
                set.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        base.Dispose(disposing);
    }

    private async Task<(IRenderedComponent<ProjectList> Cut, ProjectFileSet Set)> OpenAsync(params ProjectItem[] items)
    {
        Env.Setup(items);
        var set = Env.CreateSet();
        _sets.Add(set);
        await set.LoadAsync(Ct);
        await Workspace.SetFileSetAsync(set, Ct);
        var cut = RenderWithProviders<ProjectList>(p => p.Add(c => c.Set, set));
        return (cut, set);
    }

    private static IReadOnlyList<string> Keys(IRenderedComponent<ProjectList> cut) =>
        [.. cut.FindAll("[data-testid='prow']").Select(r => r.GetAttribute("data-key")!)];

    [Fact]
    public async Task ShowsFolderSeriesNumberAndStatusColumns()
    {
        var a = Env.Touch("Comics", "Marvel/X-Men/a.cbz");
        var (cut, _) = await OpenAsync(Env.Item(a, 0, OperationStatus.NoMatch, "nichts gefunden"));
        Env.Queue.Indexed += Raise.Event<Action<IndexEntry>>(Env.IndexRow(a, "X-Men", "7"));

        await Eventually(() => Assert.Contains("X-Men", cut.Find("[data-testid='prow']").TextContent));
        var row = cut.Find("[data-testid='prow']");
        Assert.Equal("Comics › Marvel › X-Men", row.QuerySelector("[data-testid='prow-folder']")!.TextContent);
        Assert.Contains("7", row.TextContent);
        Assert.Equal("nichts gefunden", row.QuerySelector("[data-testid='prow-status']")!.GetAttribute("title"));
        Assert.Contains("Kein Treffer", row.QuerySelector("[data-testid='prow-status']")!.TextContent);
    }

    [Fact]
    public async Task EmptyProjectShowsAHint()
    {
        var (cut, _) = await OpenAsync();

        Assert.NotEmpty(cut.FindAll("[data-testid='project-empty']"));
    }

    [Fact]
    public async Task ByFolderGroupsRowsAndGroupsCanBeCollapsed()
    {
        var a = Env.Touch("Comics", "A/a.cbz");
        var b = Env.Touch("Comics", "B/b.cbz");
        var c = Env.Touch("Comics", "A/c.cbz");
        var (cut, set) = await OpenAsync(Env.Item(a, 0), Env.Item(b, 1), Env.Item(c, 2));

        set.SetView(ProjectViewMode.ByFolder, ProjectStatusFilter.All);

        await Eventually(() => Assert.Equal(2, cut.FindAll("[data-testid='pgroup']").Count));
        var groups = cut.FindAll("[data-testid='pgroup']");
        Assert.Equal(["Comics › A", "Comics › B"], groups.Select(g => g.GetAttribute("data-group")));
        Assert.Contains("(2)", groups[0].TextContent);
        Assert.Equal(3, Keys(cut).Count);

        groups[0].Click();

        Assert.Equal(["Comics:/B/b.cbz"], Keys(cut));
        cut.FindAll("[data-testid='pgroup']")[0].Click();
        Assert.Equal(3, Keys(cut).Count);
    }

    [Fact]
    public async Task ProblemFilterHidesSuccessfulFiles()
    {
        var ok = Env.Touch("Comics", "ok.cbz");
        var bad = Env.Touch("Comics", "bad.cbz");
        var (cut, set) = await OpenAsync(Env.Item(ok, 0, OperationStatus.Success), Env.Item(bad, 1, OperationStatus.WriteFailed));

        set.SetView(ProjectViewMode.CustomOrder, ProjectStatusFilter.Problems);

        await Eventually(() => Assert.Equal(["Comics:/bad.cbz"], Keys(cut)));
    }

    [Fact]
    public async Task ClickSelectsAndCtrlClickAddsToTheWorkspaceSelection()
    {
        var a = Env.Touch("Comics", "a.cbz");
        var b = Env.Touch("Comics", "b.cbz");
        var (cut, _) = await OpenAsync(Env.Item(a, 0), Env.Item(b, 1));

        await cut.FindAll("[data-testid='prow']")[0].ClickAsync(new());
        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
        await cut.FindAll("[data-testid='prow']")[1].ClickAsync(new() { CtrlKey = true });
        Assert.Equal(["a.cbz", "b.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.Contains("selected", cut.FindAll("[data-testid='prow']")[1].ClassList);
    }

    [Fact]
    public async Task SelectAllChecksEveryFileButNotPlaceholders()
    {
        var a = Env.Touch("Comics", "a.cbz");
        var placeholder = new ProjectPlaceholder("Secret Wars", "1", null, null, []);
        var (cut, _) = await OpenAsync(Env.Item(a, 0), Env.Item(null, 1, placeholder: placeholder));

        await cut.StableClickAsync("[data-testid='pselectall']");

        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
        var placeholderRow = cut.FindAll("[data-testid='prow']").Single(r => r.GetAttribute("data-state") == "Placeholder");
        Assert.True(placeholderRow.QuerySelector("[data-testid='prow-check']")!.HasAttribute("disabled"));
        Assert.Equal("false", placeholderRow.GetAttribute("draggable"));
        await placeholderRow.ClickAsync(new());
        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
    }

    [Fact]
    public async Task MissingFilesShowABarAndRowActions()
    {
        var a = Env.Touch("Comics", "a.cbz");
        var gone = new FileLocation("Comics", "gone.cbz");
        var (cut, _) = await OpenAsync(Env.Item(a, 0), Env.Item(gone, 1));

        Assert.Contains("1 Datei fehlt", cut.Find("[data-testid='missing-bar']").TextContent);
        var goneRow = cut.FindAll("[data-testid='prow']").Single(r => r.GetAttribute("data-state") == "Missing");
        Assert.Contains("fehlt", goneRow.QuerySelector("[data-testid='prow-status']")!.TextContent);
        Assert.NotNull(goneRow.QuerySelector("[data-testid='prow-relocate']"));
        Assert.NotNull(goneRow.QuerySelector("[data-testid='prow-remove']"));
        var okRow = cut.FindAll("[data-testid='prow']").Single(r => r.GetAttribute("data-state") != "Missing");
        Assert.Null(okRow.QuerySelector("[data-testid='prow-relocate']"));
    }

    [Fact]
    public async Task RelocateUsesTheRecursiveOption()
    {
        var gone = new FileLocation("Comics", "gone.cbz");
        var item = Env.Item(gone, 0);
        var (cut, _) = await OpenAsync(item);
        Env.Store.RelocateAsync(item.ItemId, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns((FileLocation?)null);

        await cut.StableClickAsync("[data-testid='prow-relocate']");
        cut.Find("[data-testid='missing-recursive']").Change(true);
        await cut.StableClickAsync("[data-testid='prow-relocate']");

        await Env.Store.Received(1).RelocateAsync(item.ItemId, false, Arg.Any<CancellationToken>());
        await Env.Store.Received(1).RelocateAsync(item.ItemId, true, Arg.Any<CancellationToken>());
        Ui.Received(2).Notify(Arg.Is<string>(m => m.Contains("nicht gefunden")), NotificationLevel.Warning);
    }

    [Fact]
    public async Task RelocateReportsTheNewFolder()
    {
        var gone = new FileLocation("Comics", "gone.cbz");
        var item = Env.Item(gone, 0);
        var (cut, _) = await OpenAsync(item);
        Env.Store.RelocateAsync(item.ItemId, false, Arg.Any<CancellationToken>()).Returns(new FileLocation("Comics", "Neu/gone.cbz"));

        await cut.StableClickAsync("[data-testid='prow-relocate']");

        Ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("Comics › Neu")), NotificationLevel.Success);
    }

    [Fact]
    public async Task RelocateAllCountsTheFoundFiles()
    {
        var item1 = Env.Item(new FileLocation("Comics", "g1.cbz"), 0);
        var item2 = Env.Item(new FileLocation("Comics", "g2.cbz"), 1);
        var (cut, _) = await OpenAsync(item1, item2);
        Env.Store.RelocateAsync(item1.ItemId, false, Arg.Any<CancellationToken>()).Returns(new FileLocation("Comics", "x/g1.cbz"));
        Env.Store.RelocateAsync(item2.ItemId, false, Arg.Any<CancellationToken>()).Returns((FileLocation?)null);

        await cut.StableClickAsync("[data-testid='missing-relocate-all']");

        Ui.Received(1).Notify("1 von 2 fehlenden Dateien gefunden.", NotificationLevel.Warning);
    }

    [Fact]
    public async Task RemoveMissingRowRemovesOnlyThatItem()
    {
        var item = Env.Item(new FileLocation("Comics", "gone.cbz"), 0);
        var (cut, _) = await OpenAsync(item);

        await cut.StableClickAsync("[data-testid='prow-remove']");

        await Env.Store.Received(1).RemoveItemsAsync(Env.ProjectId, Arg.Is<IReadOnlyList<Guid>>(l => l.SequenceEqual(new[] { item.ItemId })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveAllMissingAsksFirst()
    {
        var item1 = Env.Item(new FileLocation("Comics", "g1.cbz"), 0);
        var item2 = Env.Item(new FileLocation("Weg", "g2.cbz"), 1);
        var ok = Env.Touch("Comics", "ok.cbz");
        var (cut, _) = await OpenAsync(item1, item2, Env.Item(ok, 2));

        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        await cut.StableClickAsync("[data-testid='missing-remove-all']");
        await Env.Store.DidNotReceiveWithAnyArgs().RemoveItemsAsync(default, default!, default);

        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        await cut.StableClickAsync("[data-testid='missing-remove-all']");
        await Env.Store.Received(1).RemoveItemsAsync(Env.ProjectId, Arg.Is<IReadOnlyList<Guid>>(l => l.Count == 2 && l.Contains(item1.ItemId) && l.Contains(item2.ItemId)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DragToReorderMovesTheDraggedRowBeforeTheTarget()
    {
        var items = new[] { "a", "b", "c" }.Select((n, i) => Env.Item(Env.Touch("Comics", n + ".cbz"), i)).ToArray();
        var (cut, _) = await OpenAsync(items);

        var rows = cut.FindAll("[data-testid='prow']");
        await rows[2].DragStartAsync(new());
        await cut.FindAll("[data-testid='prow']")[0].DropAsync(new());

        await Env.Store.Received(1).ReorderAsync(Env.ProjectId, Arg.Is<IReadOnlyList<Guid>>(l => l.SequenceEqual(new[] { items[2].ItemId, items[0].ItemId, items[1].ItemId })), Arg.Any<CancellationToken>());
        Assert.Equal(["c.cbz"], Workspace.Selection.Select(e => e.Name)); // the dragged unselected row became the selection
    }

    [Fact]
    public async Task DragOfASelectionMovesAllSelectedRowsToTheEnd()
    {
        var items = new[] { "a", "b", "c" }.Select((n, i) => Env.Item(Env.Touch("Comics", n + ".cbz"), i)).ToArray();
        var (cut, _) = await OpenAsync(items);

        await cut.FindAll("[data-testid='prow']")[0].ClickAsync(new());
        await cut.FindAll("[data-testid='prow']")[1].ClickAsync(new() { CtrlKey = true });
        await cut.FindAll("[data-testid='prow']")[0].DragStartAsync(new());
        await cut.Find("[data-testid='plist-end']").DropAsync(new());

        await Env.Store.Received(1).ReorderAsync(Env.ProjectId, Arg.Is<IReadOnlyList<Guid>>(l => l.SequenceEqual(new[] { items[2].ItemId, items[0].ItemId, items[1].ItemId })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DroppingOnTheOwnPositionDoesNotWrite()
    {
        var items = new[] { "a", "b" }.Select((n, i) => Env.Item(Env.Touch("Comics", n + ".cbz"), i)).ToArray();
        var (cut, _) = await OpenAsync(items);

        await cut.FindAll("[data-testid='prow']")[0].DragStartAsync(new());
        await cut.FindAll("[data-testid='prow']")[1].DropAsync(new()); // a before b: unchanged

        await Env.Store.DidNotReceiveWithAnyArgs().ReorderAsync(default, default!, default);
    }

    [Fact]
    public async Task ReorderIsOnlyOfferedInCustomOrderWithoutFilter()
    {
        var items = new[] { "a", "b" }.Select((n, i) => Env.Item(Env.Touch("Comics", n + ".cbz"), i)).ToArray();
        var (cut, set) = await OpenAsync(items);
        Assert.NotEmpty(cut.FindAll("[data-testid='plist-end']"));

        set.SetView(ProjectViewMode.Flat, ProjectStatusFilter.All);
        await Eventually(() => Assert.Empty(cut.FindAll("[data-testid='plist-end']")));
        await cut.FindAll("[data-testid='prow']")[0].DragStartAsync(new());
        await cut.FindAll("[data-testid='prow']")[1].DropAsync(new());
        await Env.Store.DidNotReceiveWithAnyArgs().ReorderAsync(default, default!, default);

        set.SetView(ProjectViewMode.CustomOrder, ProjectStatusFilter.Problems);
        await Eventually(() => Assert.Empty(cut.FindAll("[data-testid='plist-end']")));
    }

    [Fact]
    public async Task ReorderFailureIsShown()
    {
        var items = new[] { "a", "b" }.Select((n, i) => Env.Item(Env.Touch("Comics", n + ".cbz"), i)).ToArray();
        var (cut, _) = await OpenAsync(items);
        Env.Store.ReorderAsync(default, default!, default).ReturnsForAnyArgs(Task.FromException(new IOException("locked")));

        await cut.FindAll("[data-testid='prow']")[1].DragStartAsync(new());
        await cut.FindAll("[data-testid='prow']")[0].DropAsync(new());

        await Ui.Received(1).ShowErrorAsync("Reihenfolge ändern", Arg.Is<string>(m => m.Contains("locked")), Arg.Any<string?>());
    }

    [Fact]
    public async Task ManyRowsUseVirtualizationWithoutLosingTheList()
    {
        var items = Enumerable.Range(0, 450).Select(i => Env.Item(new FileLocation("Comics", $"gone{i:000}.cbz"), i)).ToArray();
        var (cut, _) = await OpenAsync(items);

        Assert.Contains("450 Dateien fehlen", cut.Find("[data-testid='missing-bar']").TextContent);
        Assert.NotNull(cut.Find("[data-testid='plist-body']"));
    }
}

public sealed class ProjectPageTests : ProjectComponentTestBase
{
    private readonly List<ProjectFileSet> _sets = [];
    private readonly IFileSetFactory _factory = Substitute.For<IFileSetFactory>();

    public ProjectPageTests()
    {
        _factory.CreateProjectSet(Arg.Any<Guid>()).Returns(_ =>
        {
            var set = Env.CreateSet();
            _sets.Add(set);
            return set;
        });
        Services.AddSingleton(_factory);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var set in _sets)
            {
                set.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        base.Dispose(disposing);
    }

    private string _name = "X-Men Crossover";
    private string? _description;

    private IRenderedComponent<ProjectPage> Open(params ProjectItem[] items)
    {
        Env.Setup(items, _name, _description);
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Project>());
        Render<MudBlazor.MudPopoverProvider>();
        return Track(Render<ProjectPage>(p => p.Add(c => c.ProjectId, Env.ProjectId)));
    }

    private static IReadOnlyList<IElement> Rows(IRenderedComponent<ProjectPage> page) => page.FindAll("[data-testid='prow']");

    [Fact]
    public async Task ShowsHeaderWithNameAndCounts()
    {
        var a = Env.Touch("Comics", "a.cbz");
        var gone = new FileLocation("Comics", "gone.cbz");
        _name = "Crossover";
        _description = "Lesereihenfolge";
        var page = Open(Env.Item(a, 0, OperationStatus.Success), Env.Item(gone, 1));

        await Eventually(() => Assert.Equal("Crossover", page.Find("[data-testid='project-title']").TextContent));
        await Eventually(() => Assert.Equal("Lesereihenfolge", page.Find("[data-testid='project-description']").TextContent));
        await Eventually(() => Assert.Equal("2 Dateien · 1 fehlen · 1 mit Problemen", page.Find("[data-testid='project-counts']").TextContent));
        Assert.IsType<ProjectFileSet>(Workspace.FileSet);
    }

    [Fact]
    public async Task UnknownProjectShowsAMessage()
    {
        Env.Store.GetProjectAsync(Env.ProjectId, Arg.Any<CancellationToken>()).Returns((Project?)null);
        Env.Store.GetItemsAsync(Env.ProjectId, Arg.Any<CancellationToken>()).Returns(Array.Empty<ProjectItem>());
        Render<MudBlazor.MudPopoverProvider>();
        var page = Track(Render<ProjectPage>(p => p.Add(c => c.ProjectId, Env.ProjectId)));

        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='project-notfound']")));
    }

    [Fact]
    public async Task ViewAndFilterSelectorsChangeTheList()
    {
        var a = Env.Touch("Comics", "A/a.cbz");
        var b = Env.Touch("Comics", "B/b.cbz");
        var page = Open(Env.Item(a, 0, OperationStatus.Success), Env.Item(b, 1, OperationStatus.NoMatch));
        await Eventually(() => Assert.Equal(2, Rows(page).Count));

        page.Find("[data-testid='project-view']").Change(ProjectViewMode.ByFolder.ToString());
        await Eventually(() => Assert.Equal(2, page.FindComponent<ProjectList>().FindAll("[data-testid='pgroup']").Count));

        page.Find("[data-testid='project-filter']").Change(ProjectStatusFilter.Problems.ToString());
        await Eventually(() => Assert.Equal(["Comics:/B/b.cbz"], page.FindAll("[data-testid='prow']").Select(r => r.GetAttribute("data-key"))));
    }

    [Fact]
    public async Task SelectProblemsSelectsFailedFilesForARerun()
    {
        var a = Env.Touch("Comics", "a.cbz");
        var b = Env.Touch("Comics", "b.cbz");
        var page = Open(Env.Item(a, 0, OperationStatus.Success), Env.Item(b, 1, OperationStatus.LowConfidence));
        await Eventually(() => Assert.Equal(2, Rows(page).Count));

        await page.StableClickAsync("[data-testid='project-select-problems']");

        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
    }

    /// <summary>
    /// Selects the first row and presses <paramref name="buttonId"/>. Under load the page re-renders between lookup and click
    /// (background index refresh), so every step is retried until the expected effect is observed (generous timeout, no fixed delays).
    /// </summary>
    private async Task SelectFirstRowAndPressAsync(IRenderedComponent<ProjectPage> page, string buttonId, Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        Exception? last = null;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "The action '" + buttonId + "' did not take effect in time. Last error: " + last + " Selection=" + Workspace.Selection.Count + " Markup=" + page.Markup);
            try
            {
                await page.InvokeAsync(async () =>
                {
                    page.Render();
                    if (page.Find("[data-testid='" + buttonId + "']").HasAttribute("disabled"))
                    {
                        await page.Find("[data-testid='prow']").ClickAsync(new());
                    }
                    else
                    {
                        await page.Find("[data-testid='" + buttonId + "']").ClickAsync(new());
                    }
                });
            }
            catch (Exception ex) when (ex is ArgumentException or Bunit.Rendering.UnknownEventHandlerIdException or Bunit.ElementNotFoundException or InvalidOperationException)
            {
                // The row or button was re-rendered between lookup and click; look it up again.
                last = ex;
            }

            await Task.Delay(25, Ct);
        }
    }

    [Fact]
    public async Task RemoveSelectedRemovesOnlyTheReferences()
    {
        var a = Env.Touch("Comics", "a.cbz");
        var item = Env.Item(a, 0);
        var page = Open(item);
        await Eventually(() => Assert.Single(Rows(page)));
        Assert.True(page.Find("[data-testid='project-remove']").HasAttribute("disabled"));

        await SelectFirstRowAndPressAsync(page, "project-remove", () => Env.Store.ReceivedCalls().Any(c => c.GetMethodInfo().Name == "RemoveItemsAsync"));

        await Env.Store.Received(1).RemoveItemsAsync(Env.ProjectId, Arg.Is<IReadOnlyList<Guid>>(l => l.SequenceEqual(new[] { item.ItemId })), Arg.Any<CancellationToken>());
        await Eventually(() => Ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("Datei bleibt erhalten")), NotificationLevel.Success));
    }

    [Fact]
    public async Task ShowInExplorerNavigatesToTheFolderOfTheFirstSelectedFile()
    {
        var a = Env.Touch("Comics", "Marvel/X-Men/a.cbz");
        var page = Open(Env.Item(a, 0));
        await Eventually(() => Assert.Single(Rows(page)));
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();

        await SelectFirstRowAndPressAsync(page, "project-show", () => nav.Uri.EndsWith("/explorer/Comics/Marvel/X-Men", StringComparison.Ordinal));

        Assert.EndsWith("/explorer/Comics/Marvel/X-Men", nav.Uri);
    }

    [Fact]
    public async Task CsvExportStreamsTheStoreOutputToTheBrowser()
    {
        var module = JSInterop.SetupModule("./Components/Projects/ProjectPage.razor.js");
        module.SetupVoid("downloadFile", _ => true).SetVoidResult();
        _name = "Mein/Projekt";
        Env.Store.ExportCsvAsync(Env.ProjectId, Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.ArgAt<Stream>(1).Write("Ordner;Datei\r\n"u8);
                return Task.CompletedTask;
            });
        var page = Open(Env.Item(Env.Touch("Comics", "a.cbz"), 0));
        await Eventually(() => Assert.Equal("Mein/Projekt", page.Find("[data-testid='project-title']").TextContent));

        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='project-export']")));
        await page.StableClickAsync("[data-testid='project-export']");
        await Eventually(() => Assert.Single(module.Invocations["downloadFile"]));

        var call = Assert.Single(module.Invocations["downloadFile"]);
        Assert.Equal("Mein_Projekt.csv", call.Arguments[0]);
        Assert.IsType<Microsoft.JSInterop.DotNetStreamReference>(call.Arguments[1]);
        await Env.Store.Received(1).ExportCsvAsync(Env.ProjectId, Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CsvExportFailureIsShown()
    {
        Env.Store.ExportCsvAsync(default, default!, default).ReturnsForAnyArgs(Task.FromException(new IOException("io")));
        var page = Open(Env.Item(Env.Touch("Comics", "a.cbz"), 0));
        await Eventually(() => Assert.Single(Rows(page)));

        await page.StableClickAsync("[data-testid='project-export']");

        await Ui.Received(1).ShowErrorAsync("CSV exportieren", Arg.Is<string>(m => m.Contains("io")), Arg.Any<string?>());
    }

    [Fact]
    public async Task LeavingThePageDisposesTheFileSet()
    {
        var page = Open(Env.Item(Env.Touch("Comics", "a.cbz"), 0));
        await Eventually(() => Assert.Single(Rows(page)));
        var set = Assert.Single(_sets);

        await page.Instance.DisposeAsync();
        Env.Store.ClearReceivedCalls();
        Env.Store.Changed += NSubstitute.Raise.Event<Action<Guid>>(Env.ProjectId);
        await Task.Delay(100, Ct);

        await Env.Store.DidNotReceive().GetProjectAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        Assert.NotNull(set);
    }
}
