using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

internal sealed class RecordingNavigation : NavigationManager
{
    public RecordingNavigation() => Initialize("http://localhost/", "http://localhost/");

    public List<string> Visited { get; } = [];

    protected override void NavigateToCore(string uri, NavigationOptions options) => Visited.Add(uri);
}

/// <summary>The action catalogue (plan 08 8.1): groups, availability rules with their reasons, execution.</summary>
public sealed class ActionCatalogTests
{
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IWorkspaceActions _actions = Substitute.For<IWorkspaceActions>();
    private readonly IFileBrowserService _browser = Substitute.For<IFileBrowserService>();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly ISevenZipRunner _sevenZip = Substitute.For<ISevenZipRunner>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly RecordingNavigation _nav = new();
    private readonly AppSettings _appSettings = new();
    private readonly ActionCatalog _catalog;

    public ActionCatalogTests()
    {
        _browser.GetRoots().Returns([new FileRoot("Test", "/data/test", false), new FileRoot("Archiv", "/data/archiv", true)]);
        _settings.Current.Returns(_appSettings);
        _appSettings.Sources.ComicVine.ApiKey = "key";
        SevenZip(true);
        Select();
        var services = new ServiceCollection();
        services.AddSingleton(_sevenZip);
        services.AddSingleton(_ui);
        _catalog = new ActionCatalog(_workspace, _actions, _browser, _settings, _nav, services.BuildServiceProvider());
    }

    private void SevenZip(bool available) =>
        _sevenZip.Status.Returns(new SevenZipStatus(available, "7z", null, default, null, DateTimeOffset.UtcNow));

    private void Select(params FileEntry[] entries) => _workspace.Selection.Returns(entries);

    private static FileEntry File(string name, string root = "Test") => FakeFileSet.File(name) with { Location = new FileLocation(root, name) };

    private ActionAvailability Check(string id) => _catalog.Check(_catalog.Find(id)!);

    [Fact]
    public void CatalogHasAllSixGroupsInOrderAndUniqueIds()
    {
        Assert.Equal(_catalog.All.Count, _catalog.All.Select(a => a.Id).Distinct().Count());
        Assert.Equal(["Datei", "Online", "Tags", "Seiten und Cover", "Projekt", "Prüfen"], ActionGroups.Ordered.Select(ActionGroups.NameOf));
        Assert.All(ActionGroups.Ordered, g => Assert.NotEmpty(_catalog.InGroup(g)));
        Assert.Equal(_catalog.All.Select(a => a.Group).OrderBy(g => g), _catalog.All.Select(a => a.Group));
    }

    [Theory]
    [InlineData("Datei", "save,rename,convert,move-to-library,sort-into-folders,move-folder-to-library,copy-path,show-in-explorer")]
    [InlineData("Online", "search-online,search-literal,auto-identify,auto-tag,set-covers-online")]
    [InlineData("Tags", "parse-filename,cbl-transform,copy-tags,remove-tags,show-history")]
    [InlineData("Seiten und Cover", "replace-cover,edit-pages,clean-images")]
    [InlineData("Projekt", "add-to-project,move-project-to-library,sort-project-into-folders,remove-from-project")]
    [InlineData("Prüfen", "find-duplicates,check-quality,gap-report")]
    public void GroupsContainTheActionsOfThePlan(string groupName, string ids)
    {
        var group = ActionGroups.Ordered.Single(g => ActionGroups.NameOf(g) == groupName);
        Assert.Equal(ids.Split(','), _catalog.InGroup(group).Select(a => a.Id));
    }

    [Fact]
    public void ShortcutsAndDangerFlagsComeFromTheCatalogue()
    {
        Assert.Equal("Strg+S", _catalog.Find("save")!.Shortcut);
        Assert.Equal("Strg+P", _catalog.Find("add-to-project")!.Shortcut);
        Assert.Equal(["clean-images", "remove-tags"], _catalog.All.Where(a => a.Dangerous).Select(a => a.Id).Order());
        Assert.All(_catalog.All, a => Assert.False(string.IsNullOrWhiteSpace(a.Icon)));
    }

    [Fact]
    public void EmptySelectionDisablesFileActionsWithAReason()
    {
        foreach (var id in new[] { "save", "rename", "convert", "copy-path", "auto-tag", "search-online", "remove-tags", "replace-cover", "add-to-project", "show-history" })
        {
            var availability = Check(id);
            Assert.False(availability.Enabled, id);
            Assert.Equal("Keine Datei ausgewählt.", availability.Reason);
        }

        Assert.True(Check("find-duplicates").Enabled);
        Assert.True(Check("check-quality").Enabled);
        Assert.True(Check("gap-report").Enabled);
    }

    [Fact]
    public void ReadOnlyRootBlocksWriteActionsButNotReadActions()
    {
        Select(File("a.cbz", "Archiv"));

        foreach (var id in new[] { "save", "rename", "convert", "auto-tag", "remove-tags", "copy-tags", "parse-filename", "replace-cover", "clean-images" })
        {
            var availability = Check(id);
            Assert.False(availability.Enabled, id);
            Assert.Equal(EditorReadOnly.RootReason, availability.Reason);
        }

        Assert.True(Check("copy-path").Enabled);
        Assert.True(Check("add-to-project").Enabled);
        Assert.True(Check("search-online").Enabled);
    }

    [Fact]
    public void MixedSelectionStaysWritableWhenAtLeastOneFileIs()
    {
        Select(File("a.cbz", "Archiv"), File("b.cbz"));

        Assert.True(Check("remove-tags").Enabled);
    }

    [Fact]
    public void MissingComicVineKeyDisablesOnlineActions()
    {
        _appSettings.Sources.ComicVine.ApiKey = "  ";
        Select(File("a.cbz"));

        foreach (var id in new[] { "search-online", "search-literal", "auto-identify", "auto-tag", "set-covers-online" })
        {
            Assert.Equal(ActionAvailability.No("Kein Comic-Vine-Schlüssel eingerichtet."), Check(id));
        }

        Assert.True(Check("rename").Enabled);

        _appSettings.Sources.ComicVine.ApiKey = "abc";
        Assert.True(Check("auto-tag").Enabled);
    }

    [Fact]
    public void ReplaceCoverIsAvailableForSeveralFiles()
    {
        Select(File("a.cbz"), File("b.cbz"));

        Assert.True(Check("replace-cover").Enabled);
        Assert.True(Check("set-covers-online").Enabled); // the bulk action stays
    }

    [Fact]
    public void MissingSevenZipBlocksConversionOfNonZipFilesOnly()
    {
        SevenZip(false);

        Select(File("a.cbr"));
        Assert.Equal(ActionAvailability.No("7-Zip ist nicht verfügbar."), Check("convert"));

        Select(File("a.cbz"));
        Assert.True(Check("convert").Enabled);

        Select(File("a.cbz"), File("b.cb7"));
        Assert.False(Check("convert").Enabled);
    }

    [Fact]
    public void SingleFileActionsRefuseSeveralFiles()
    {
        Select(File("a.cbz"), File("b.cbz"));

        foreach (var id in new[] { "search-online", "search-literal", "auto-identify", "show-history", "edit-pages", "show-in-explorer" })
        {
            Assert.Equal("Nur für eine einzelne Datei.", Check(id).Reason);
        }

        Assert.True(Check("auto-tag").Enabled);
    }

    [Fact]
    public void RemoveFromProjectNeedsAProjectView()
    {
        Select(File("a.cbz"));
        Assert.Equal("Nur in einer Projektansicht.", Check("remove-from-project").Reason);

        var set = Substitute.For<IFileSet>();
        set.ProjectId.Returns(Guid.NewGuid());
        _workspace.FileSet.Returns(set);

        Assert.Equal("Die Auswahl enthält keine Projekteinträge.", Check("remove-from-project").Reason);
    }

    [Fact]
    public async Task ExecuteRunsTheWorkspaceAction()
    {
        Select(File("a.cbz"));

        await _catalog.ExecuteAsync("auto-tag");
        await _catalog.ExecuteAsync("save");
        await _catalog.ExecuteAsync("search-online");

        await _actions.Received(1).AutoTagAsync();
        await _actions.Received(1).SaveAsync();
        await _actions.Received(1).SearchOnlineAsync(false);
    }

    [Fact]
    public async Task SaveInBulkModeOpensThePreviewOfTheBulkEditorInsteadOfTheSingleFileSave()
    {
        Select(File("a.cbz"), File("b.cbz"));
        _workspace.IsBulkMode.Returns(true);
        var hub = new ShortcutHub();
        var applied = 0;
        hub.BulkApply = () => { applied++; return Task.CompletedTask; };
        var services = new ServiceCollection();
        services.AddSingleton(_sevenZip);
        services.AddSingleton(_ui);
        services.AddSingleton(hub);
        var catalog = new ActionCatalog(_workspace, _actions, _browser, _settings, _nav, services.BuildServiceProvider());

        await catalog.ExecuteAsync("save");

        Assert.Equal(1, applied);
        await _actions.DidNotReceive().SaveAsync();
    }

    [Fact]
    public async Task SaveInBulkModeWithoutAnOpenBulkEditorFallsBackToTheNormalSave()
    {
        Select(File("a.cbz"), File("b.cbz"));
        _workspace.IsBulkMode.Returns(true);

        await _catalog.ExecuteAsync("save");

        await _actions.Received(1).SaveAsync();
    }

    [Fact]
    public async Task ExecuteOfAnUnavailableActionShowsTheReasonAndRunsNothing()
    {
        await _catalog.ExecuteAsync("remove-tags");

        await _actions.DidNotReceive().RemoveTagsAsync();
        _ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("Tags löschen") && m.Contains("Keine Datei ausgewählt.")), NotificationLevel.Warning);
    }

    [Fact]
    public async Task ExecuteReportsFailuresInsteadOfThrowing()
    {
        Select(File("a.cbz"));
        _actions.RenameAsync().Returns<Task>(_ => throw new InvalidOperationException("boom"));

        await _catalog.ExecuteAsync("rename");

        _ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("boom")), NotificationLevel.Error);
    }

    [Fact]
    public async Task CheckActionsNavigateToTheirPages()
    {
        await _catalog.ExecuteAsync("find-duplicates");
        await _catalog.ExecuteAsync("check-quality");
        await _catalog.ExecuteAsync("gap-report");
        Select(File("a.cbz"));
        await _catalog.ExecuteAsync("clean-images");

        Assert.Equal(["/dubletten", "/qualitaet", "/luecken", "/bildbereinigung"], _nav.Visited);
    }

    [Fact]
    public async Task ShowInExplorerOpensTheFolderOfTheFile()
    {
        Select(File("a.cbz") with { Location = new FileLocation("Test", "Marvel/a.cbz") });

        await _catalog.ExecuteAsync("show-in-explorer");

        Assert.Single(_nav.Visited);
        Assert.Contains("Test", _nav.Visited[0]);
        Assert.Contains("Marvel", _nav.Visited[0]);
    }

    [Fact]
    public async Task HistoryAndPagesJumpToTheEditorTabs()
    {
        Select(File("a.cbz"));
        var jumps = new List<(string? Id, string Tab)>();
        var bridge = new EditorJumpBridge { Jump = (id, tab) => { jumps.Add((id, tab)); return Task.CompletedTask; } };
        var services = new ServiceCollection();
        services.AddSingleton(bridge);
        var catalog = new ActionCatalog(_workspace, _actions, _browser, _settings, _nav, services.BuildServiceProvider());

        await catalog.ExecuteAsync("show-history");
        await catalog.ExecuteAsync("edit-pages");

        Assert.Equal([(null, "Verlauf"), (null, "Seiten")], jumps);
    }
}

/// <summary>Toolbar, palette and shortcut help rendered from the catalogue.</summary>
public sealed class ActionToolbarComponentTests : ExplorerComponentTestBase
{
    public ActionToolbarComponentTests()
    {
        Services.AddSingleton<IActionCatalog, ActionCatalog>();
        var runner = Substitute.For<ISevenZipRunner>();
        runner.Status.Returns(new SevenZipStatus(true, "7z", null, default, null, DateTimeOffset.UtcNow));
        Services.AddSingleton(runner);
        Services.AddSingleton<ISettingsStore>(_ =>
        {
            var s = Substitute.For<ISettingsStore>();
            s.Current.Returns(new AppSettings { Sources = { ComicVine = { ApiKey = KeyConfigured ? "key" : null } } });
            return s;
        });
    }

    private bool KeyConfigured { get; set; } = true;

    private IRenderedComponent<SelectionToolbar> RenderToolbar(bool key = true)
    {
        KeyConfigured = key;
        return RenderWithProviders<SelectionToolbar>();
    }

    private Task SelectAsync(params FileEntry[] files) =>
        Workspace.SetSelectionAsync(files, Xunit.TestContext.Current.CancellationToken);

    [Fact]
    public void ShowsThreeDirectButtonsWithIconAndTextAndSixGroups()
    {
        var cut = RenderToolbar();

        Assert.Equal(["Speichern", "Auto-Tag", "Online suchen"], cut.FindAll("[data-testid^='direct-'] button").Select(b => b.TextContent.Trim()));
        Assert.All(cut.FindAll("[data-testid^='direct-'] button"), b => Assert.NotEmpty(b.QuerySelectorAll("svg")));
        Assert.Equal(6, cut.FindAll("[data-cb-group]").Count);
        Assert.Empty(cut.FindAll("[data-testid='toolbar-more']"));
        Assert.Equal(["Datei", "Online", "Tags", "Seiten und Cover", "Projekt", "Prüfen"], cut.FindAll("[data-cb-group] button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public void DirectButtonsAreDisabledWithTheReasonAsTooltipWhenNothingIsSelected()
    {
        var cut = RenderToolbar();

        var save = cut.Find("[data-testid='direct-save']");
        Assert.Equal("Keine Datei ausgewählt.", save.GetAttribute("title"));
        Assert.True(save.QuerySelector("button")!.HasAttribute("disabled"));
        Assert.Contains("Keine Auswahl", cut.Find("[data-testid='selection-count']").TextContent);
    }

    [Fact]
    public async Task DirectButtonsEnableWithASelectionAndRunTheAction()
    {
        var cut = RenderToolbar();
        await cut.InvokeAsync(() => SelectAsync(FakeFileSet.File("a.cbz")));

        await Eventually(() => Assert.False(cut.Find("[data-testid='direct-save'] button").HasAttribute("disabled")));
        Assert.Equal("Speichern (Strg+S)", cut.Find("[data-testid='direct-save']").GetAttribute("title"));
        await cut.InvokeAsync(() => cut.Find("[data-testid='direct-auto-tag'] button").Click());

        await Actions.Received(1).AutoTagAsync();
    }

    [Fact]
    public async Task ReadOnlyRootShowsTheReasonOnSave()
    {
        var cut = RenderToolbar();
        await cut.InvokeAsync(() => SelectAsync(FakeFileSet.File("a.cbz") with { Location = new FileLocation("Archiv", "a.cbz") }));

        await Eventually(() => Assert.Equal(EditorReadOnly.RootReason, cut.Find("[data-testid='direct-save']").GetAttribute("title")));
    }

    [Fact]
    public async Task MissingKeyShowsTheReasonOnAutoTagAndSearch()
    {
        var cut = RenderToolbar(key: false);
        await cut.InvokeAsync(() => SelectAsync(FakeFileSet.File("a.cbz")));

        await Eventually(() =>
        {
            Assert.Equal("Kein Comic-Vine-Schlüssel eingerichtet.", cut.Find("[data-testid='direct-auto-tag']").GetAttribute("title"));
            Assert.Equal("Kein Comic-Vine-Schlüssel eingerichtet.", cut.Find("[data-testid='direct-search-online']").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task GroupMenuListsAllActionsWithShortcutAndDisabledOnesKeepTheirReason()
    {
        var provider = Render<MudPopoverProvider>();
        var cut = Track(Render<SelectionToolbar>());
        await cut.InvokeAsync(() => SelectAsync(FakeFileSet.File("a.cbz") with { Location = new FileLocation("Archiv", "a.cbz") }));

        await cut.InvokeAsync(() => cut.Find("[data-testid='group-0'] button").Click());

        await Eventually(() =>
        {
            var markup = provider.Markup;
            Assert.Contains("data-testid=\"menu-save\"", markup);
            Assert.Contains("Strg+S", markup);
            Assert.Contains("Im Explorer zeigen", markup);
            Assert.Contains(EditorReadOnly.RootReason, markup);
        });
    }

    [Fact]
    public async Task FittingOnlyTwoGroupsMovesTheRestIntoMehr()
    {
        var cut = RenderToolbar();

        await cut.InvokeAsync(() => cut.Instance.OnFitAsync(2));

        Assert.Equal(2, cut.FindAll("[data-cb-group]").Count);
        Assert.Single(cut.FindAll("[data-testid='toolbar-more']"));
        Assert.Contains("Mehr", cut.Find("[data-testid='toolbar-more']").TextContent);
    }

    [Fact]
    public async Task MehrDisappearsAgainWhenEverythingFits()
    {
        var cut = RenderToolbar();
        var instance = cut.Instance;

        await cut.InvokeAsync(() => instance.OnFitAsync(0));
        Assert.Empty(cut.FindAll("[data-cb-group]"));
        Assert.Single(cut.FindAll("[data-testid='toolbar-more']"));

        await cut.InvokeAsync(() => instance.OnFitAsync(99));
        Assert.Equal(6, cut.FindAll("[data-cb-group]").Count);
        Assert.Empty(cut.FindAll("[data-testid='toolbar-more']"));
    }

    // ---- command palette ----

    private async Task<(IRenderedComponent<MudDialogProvider> Provider, Task<IDialogReference> Dialog)> OpenPaletteAsync(bool fields)
    {
        var provider = Render<MudDialogProvider>();
        var dialogs = Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<FieldJumpDialog> { { x => x.IncludeFields, fields } };
        var dialog = dialogs.ShowAsync<FieldJumpDialog>("Befehlspalette", parameters);
        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='jump-query']")));
        return (provider, dialog);
    }

    [Fact]
    public async Task PaletteListsCatalogActionsAndRunsTheChosenOne()
    {
        await SelectAsync(FakeFileSet.File("a.cbz"));
        var (provider, dialog) = await OpenPaletteAsync(fields: false);

        provider.Find("input[data-testid='jump-query']").Input("auto-tag");
        Assert.Equal("auto-tag", provider.FindAll("[data-testid='jump-action']")[0].GetAttribute("data-action-id"));
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        var result = await (await dialog).Result;
        Assert.Equal("auto-tag", Assert.IsType<ActionDescriptor>(result!.Data).Id);
    }

    [Fact]
    public async Task PaletteKeepsUnavailableActionsListedButDoesNotChooseThem()
    {
        var (provider, dialog) = await OpenPaletteAsync(fields: false);

        provider.Find("input[data-testid='jump-query']").Input("tags löschen");
        var row = provider.FindAll("[data-testid='jump-action']")[0];
        Assert.Equal("remove-tags", row.GetAttribute("data-action-id"));
        Assert.Equal("true", row.GetAttribute("aria-disabled"));
        Assert.Equal("Keine Datei ausgewählt.", row.GetAttribute("title"));
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.False((await dialog).Result.IsCompleted);
    }

    [Fact]
    public async Task PaletteOffersFieldsOnlyWithAnOpenFile()
    {
        var (withoutFields, _) = await OpenPaletteAsync(fields: false);
        Assert.Empty(withoutFields.FindAll("[data-testid='jump-item']"));
        Assert.NotEmpty(withoutFields.FindAll("[data-testid='jump-action']"));
    }

    [Fact]
    public async Task PaletteMixesFieldsAndActions()
    {
        var (provider, _) = await OpenPaletteAsync(fields: true);

        Assert.NotEmpty(provider.FindAll("[data-testid='jump-item']"));
        Assert.Equal(Services.GetRequiredService<IActionCatalog>().All.Count, provider.FindAll("[data-testid='jump-action']").Count);
    }

    // ---- shortcut help ----

    [Fact]
    public async Task ShortcutHelpListsEveryCatalogAction()
    {
        var provider = Render<MudDialogProvider>();
        await Services.GetRequiredService<IDialogService>().ShowAsync<ShortcutHelpDialog>("Tastenkürzel");

        await Eventually(() => Assert.NotEmpty(provider.FindAll("[data-testid='action-table']")));
        var catalog = Services.GetRequiredService<IActionCatalog>();
        var rows = provider.FindAll("[data-testid='action-table'] tr");
        Assert.Equal(catalog.All.Select(a => a.Id), rows.Select(r => r.GetAttribute("data-action-id")));
        Assert.Contains("Strg+P", rows.Single(r => r.GetAttribute("data-action-id") == "add-to-project").TextContent);
    }
}
