#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

// Plan 11 section 11.2: setup hint logic (states, keys), dismiss/reappear, banner, tree line.
public sealed class SetupHintLogicTests
{
    private static LibrarySettings Lib(Action<LibrarySettings>? configure = null)
    {
        var library = new LibrarySettings();
        configure?.Invoke(library);
        return library;
    }

    private static LibraryFolderSetting Dl(string path, string category = "general") => new() { Root = "Test", Path = path, Category = category };

    private static LibraryTargetSetting Tg(string category, string path) => new() { Category = category, Root = "Test", Path = path };

    [Fact]
    public void WithoutSharesThereIsNoHint() => Assert.Null(SetupHintLogic.Compute(0, Lib()));

    [Fact]
    public void NothingSetUp()
    {
        var hint = SetupHintLogic.Compute(2, Lib())!;

        Assert.Equal(SetupHintLogic.NothingKey, hint.StateKey);
        Assert.StartsWith("Die Ablage ist noch nicht eingerichtet.", hint.Text);
        Assert.Equal(SetupHintLevel.Warning, hint.Level);
        Assert.Equal(SetupHintLogic.NothingKey, SetupHintLogic.Compute(1, null)!.StateKey);
    }

    [Fact]
    public void DownloadsButNoTarget()
    {
        var hint = SetupHintLogic.Compute(1, Lib(l => l.DownloadFolders = [Dl("d", "manga")]))!;

        Assert.Equal(SetupHintLogic.NoTargetKey, hint.StateKey); // first matching case wins over the missing manga target
        Assert.StartsWith("Es ist kein Zielordner (Bibliothek) festgelegt.", hint.Text);
        Assert.Equal(SetupHintLevel.Warning, hint.Level);
    }

    [Fact]
    public void TargetsButNoDownloadFolderIsOnlyAnInfo()
    {
        var hint = SetupHintLogic.Compute(1, Lib(l => l.Targets = [Tg("comic", "c")]))!;

        Assert.Equal(SetupHintLogic.NoDownloadKey, hint.StateKey);
        Assert.StartsWith("Es ist kein Download-Ordner festgelegt.", hint.Text);
        Assert.Equal(SetupHintLevel.Info, hint.Level);
    }

    [Fact]
    public void MangaDownloadFolderWithoutMangaTarget()
    {
        var hint = SetupHintLogic.Compute(1, Lib(l =>
        {
            l.DownloadFolders = [Dl("g"), Dl("Manga", "manga")];
            l.Targets = [Tg("comic", "c")];
        }))!;

        Assert.StartsWith(SetupHintLogic.MissingTargetKeyPrefix, hint.StateKey);
        Assert.Equal("Für die Kategorie Manga ist kein Zielordner festgelegt, deshalb kann aus dem Ordner „Test:/Manga“ nicht automatisch verschoben werden.", hint.Text);
        Assert.Equal(SetupHintLevel.Warning, hint.Level);
    }

    [Fact]
    public void SeveralMissingFoldersAreCountedAndChangeTheKey()
    {
        var one = SetupHintLogic.Compute(1, Lib(l => { l.DownloadFolders = [Dl("a", "comic")]; l.Targets = [Tg("manga", "m")]; }))!;
        var two = SetupHintLogic.Compute(1, Lib(l => { l.DownloadFolders = [Dl("a", "comic"), Dl("b", "comic")]; l.Targets = [Tg("manga", "m")]; }))!;

        Assert.NotEqual(one.StateKey, two.StateKey);
        Assert.Contains("Kategorie Comic", two.Text);
        Assert.Contains("(und 1 weitere Ordner)", two.Text);
    }

    [Fact]
    public void CompleteSetupHasNoHint()
    {
        var library = Lib(l =>
        {
            l.DownloadFolders = [Dl("g"), Dl("c", "comic"), Dl("m", "manga")];
            l.Targets = [Tg("comic", "lc"), Tg("manga", "lm")];
        });

        Assert.Null(SetupHintLogic.Compute(1, library));
        Assert.Null(SetupHintLogic.Compute(1, Lib(l => { l.DownloadFolders = [Dl("g")]; l.Targets = [Tg("comic", "c")]; })));
    }

    [Fact]
    public void KeyIsStableForTheSameStateRegardlessOfOrder()
    {
        string Key(params LibraryFolderSetting[] f) => SetupHintLogic.Compute(1, Lib(l => { l.DownloadFolders = [.. f]; l.Targets = [Tg("comic", "x")]; }))!.StateKey;

        Assert.Equal(Key(Dl("a", "manga"), Dl("b", "manga")), Key(Dl("b", "manga"), Dl("a", "manga")));
    }
}

public sealed class SetupHintComponentTests : ExplorerComponentTestBase
{
    private ISettingsStore _store = null!;
    private AppSettings _current = new();

    public SetupHintComponentTests()
    {
        Services.AddScoped<SetupHintService>(); // before the first service is resolved
        _store = Services.GetRequiredService<ISettingsStore>();
        _store.Current.Returns(_ => _current);
        _store.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _current = call.Arg<AppSettings>();
            _store.Changed += Raise.Event<EventHandler<AppSettings>>(_store, _current);
            return Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>()));
        });
    }

    private LibrarySettings Library => _current.Library;

    [Fact]
    public void BannerShowsTheNothingSetUpTextWithThreeButtons()
    {
        var cut = Render<LibrarySetupBanner>();

        Assert.StartsWith("Die Ablage ist noch nicht eingerichtet.", cut.Find("[data-testid='library-setup-text']").TextContent);
        Assert.Equal("Jetzt einrichten", cut.Find("[data-testid='library-setup-open']").TextContent.Trim());
        Assert.Equal("Später", cut.Find("[data-testid='library-setup-later']").TextContent.Trim());
        Assert.Equal("Nicht mehr anzeigen", cut.Find("[data-testid='library-setup-never']").TextContent.Trim());
    }

    [Fact]
    public void BannerIsHiddenWhenSetUpCompletely()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "d" }];
        Library.Targets = [new() { Category = "comic", Root = "Test", Path = "c" }];

        Assert.Empty(Render<LibrarySetupBanner>().FindAll("[data-testid='library-setup-banner']"));
    }

    [Fact]
    public void BannerIsHiddenWithoutShares()
    {
        Browser.GetRoots().Returns([]);

        Assert.Empty(Render<LibrarySetupBanner>().FindAll("[data-testid='library-setup-banner']"));
    }

    [Fact]
    public void InfoLevelForTheMissingDownloadFolder()
    {
        Library.Targets = [new() { Category = "comic", Root = "Test", Path = "c" }];

        var cut = Render<LibrarySetupBanner>();

        Assert.Equal(SetupHintLogic.NoDownloadKey, cut.Find("[data-testid='library-setup-banner']").GetAttribute("data-state"));
        Assert.Contains("mud-alert-text-info", cut.Markup);
    }

    [Fact]
    public void JetztEinrichtenOpensTheAblageTab()
    {
        var cut = Render<LibrarySetupBanner>();

        cut.Find("[data-testid='library-setup-open']").Click();

        Assert.EndsWith("/settings?tab=library", Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Equal("/settings?tab=library", LibrarySetupBanner.SettingsUrl);
    }

    [Fact]
    public void SpaeterHidesForTheSessionButNotTheTreeLineAndReturnsWhenTheStateChanges()
    {
        var banner = Render<LibrarySetupBanner>();
        var hints = Services.GetRequiredService<SetupHintService>();

        banner.Find("[data-testid='library-setup-later']").Click();

        Assert.Empty(banner.FindAll("[data-testid='library-setup-banner']"));
        Assert.NotNull(hints.TreeLine);
        Assert.Equal("", Library.HintDismissed); // nothing is stored for "Später"

        // another state: the banner is back
        Library.DownloadFolders = [new() { Root = "Test", Path = "d" }];
        Assert.Equal(SetupHintLogic.NoTargetKey, hints.Banner!.StateKey);
        Assert.Equal(SetupHintLogic.NoTargetKey, Render<LibrarySetupBanner>().Find("[data-testid='library-setup-banner']").GetAttribute("data-state"));
    }

    [Fact]
    public async Task NichtMehrAnzeigenStoresTheKeyAndReappearsOnlyForAnotherState()
    {
        var banner = Render<LibrarySetupBanner>();

        await banner.Find("[data-testid='library-setup-never']").ClickAsync(new());

        Assert.Equal(SetupHintLogic.NothingKey, _current.Library.HintDismissed);
        await _store.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.Library.HintDismissed == SetupHintLogic.NothingKey), Arg.Any<CancellationToken>());
        Assert.Empty(banner.FindAll("[data-testid='library-setup-banner']"));

        // a fresh circuit (new service instance) still honours the stored key
        var fresh = new SetupHintService(Browser, Services);
        Assert.Null(fresh.Banner);
        Assert.NotNull(fresh.TreeLine);

        // a different state shows the hint again
        _current.Library.DownloadFolders = [new() { Root = "Test", Path = "d" }];
        Assert.Equal(SetupHintLogic.NoTargetKey, fresh.Banner!.StateKey);

        // and when the old state returns, the stored key matches again
        _current.Library.DownloadFolders = [];
        Assert.Null(fresh.Banner);
    }

    [Fact]
    public async Task DismissFallsBackToTheSessionWhenSavingIsRefused()
    {
        _store.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(new SettingsValidationResult(new Dictionary<string, string> { ["Library.Targets[0]"] = "bad" }));
        var hints = new SetupHintService(Browser, Services);

        var stored = await hints.DismissAsync();

        Assert.False(stored);
        Assert.Null(hints.Banner);
        Assert.Equal("", Library.HintDismissed);
    }

    [Fact]
    public void TreeLineShowsUnderTheSharesAndLinksToTheTab()
    {
        var cut = RenderWithProviders<RootsTree>();

        var line = cut.Find("[data-testid='tree-setup-line']");

        Assert.Contains("Ablage nicht eingerichtet", line.TextContent);
        Assert.Equal("/settings?tab=library", line.GetAttribute("href"));
        Assert.Contains("Einstellungen › Ablage", line.GetAttribute("title"));
        Assert.Single(cut.FindAll("[data-testid='tree-setup-line']"));
        // the line comes before the tree
        Assert.True(cut.Markup.IndexOf("tree-setup-line", StringComparison.Ordinal) < cut.Markup.IndexOf("role=\"tree\"", StringComparison.Ordinal));
    }

    [Fact]
    public void TreeLineStaysAfterSpaeterAndDisappearsWhenSetUp()
    {
        var cut = RenderWithProviders<RootsTree>();
        var hints = Services.GetRequiredService<SetupHintService>();

        hints.HideForSession();
        cut.Render();
        Assert.Single(cut.FindAll("[data-testid='tree-setup-line']"));

        Library.DownloadFolders = [new() { Root = "Test", Path = "d" }];
        Library.Targets = [new() { Category = "comic", Root = "Test", Path = "c" }];
        cut.Render();
        Assert.Empty(cut.FindAll("[data-testid='tree-setup-line']"));
    }

    [Fact]
    public void ServicesWithoutTheHintServiceRenderNothing()
    {
        // a host that never registered the service (older tests, tools) simply shows no banner and no line
        using var other = new BunitContext();
        other.JSInterop.Mode = JSRuntimeMode.Loose;
        other.Services.AddMudServices();
        other.Services.AddSingleton(Browser);

        var cut = other.Render<LibrarySetupBanner>();

        Assert.Empty(cut.FindAll("[data-testid='library-setup-banner']"));
    }
}

public sealed class DownloadCategoryUiTests : ExplorerComponentTestBase
{
    private LibrarySettings Library => Services.GetRequiredService<ISettingsStore>().Current.Library;

    [Fact]
    public void EveryCategoryHasItsOwnShapeAndColour()
    {
        var roles = new[]
        {
            new LibraryFolderInfo(LibraryFolderKind.Download, null, "general"),
            new LibraryFolderInfo(LibraryFolderKind.Download, null, "comic"),
            new LibraryFolderInfo(LibraryFolderKind.Download, null, "manga"),
            new LibraryFolderInfo(LibraryFolderKind.Target, "comic"),
            new LibraryFolderInfo(LibraryFolderKind.Target, "manga"),
        };

        Assert.Equal(5, roles.Select(LibraryText.Icon).Distinct().Count()); // shape differs per role, not only colour
        Assert.Equal(LibraryText.GeneralColor, LibraryText.Color(roles[0]));
        Assert.Equal(LibraryText.ComicColor, LibraryText.Color(roles[1]));
        Assert.Equal(LibraryText.MangaColor, LibraryText.Color(roles[2]));
        Assert.Equal(LibraryText.ComicColor, LibraryText.Color(roles[3]));
        Assert.Equal(LibraryText.MangaColor, LibraryText.Color(roles[4]));
        Assert.Null(LibraryText.Color(LibraryFolderInfo.None));
    }

    [Fact]
    public void RoleIconReplacesTheFolderIconInFrontOfTheName()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "", Category = "manga" }];

        var cut = RenderWithProviders<RootsTree>();

        var row = cut.FindAll(".cb-tree-row")[0];
        var html = row.InnerHtml;
        Assert.Equal("Download-Ordner (Manga)", row.QuerySelector("[data-testid='library-icon']")!.GetAttribute("aria-label"));
        Assert.Contains("fb8c00", row.QuerySelector("[data-testid='library-icon']")!.GetAttribute("style"));
        // exactly one icon between the toggle and the name: the role icon, no extra folder icon
        Assert.True(html.IndexOf("library-icon", StringComparison.Ordinal) < html.IndexOf("cb-tree-name", StringComparison.Ordinal));
        Assert.Equal(1, row.QuerySelectorAll("svg").Count(s => !s.ParentElement!.ClassList.Contains("cb-tree-toggle")));
    }

    [Fact]
    public void NormalFoldersKeepTheFolderIconAndSubFoldersToo()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "Downloads", Category = "comic" }];
        var root = new FileLocation("Test", "");
        var sub = root.Combine("Downloads").Combine("Serie");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root, null,
            [new BrowserEntry("Downloads", root.Combine("Downloads"), "/x", true, null, null, false), new BrowserEntry("Other", root.Combine("Other"), "/o", true, null, null, false)], [], null));
        Browser.ListAsync(root.Combine("Downloads"), false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root.Combine("Downloads"), null,
            [new BrowserEntry("Serie", sub, "/y", true, null, null, false)], [], null));
        var cut = RenderWithProviders<RootsTree>();
        cut.Find("button.cb-tree-toggle").Click();
        cut.FindAll("button.cb-tree-toggle")[1].Click();

        var other = cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Other"));
        var serie = cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Serie"));
        var downloads = cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Downloads"));

        Assert.Empty(other.QuerySelectorAll("[data-testid='library-icon']"));
        Assert.Empty(serie.QuerySelectorAll("[data-testid='library-icon']"));
        Assert.Contains("M10 4H4c-1.1", other.InnerHtml); // the Material "folder" path
        Assert.Contains("M10 4H4c-1.1", serie.InnerHtml);
        Assert.DoesNotContain("M10 4H4c-1.1", downloads.InnerHtml);
        Assert.Contains("cb-download-area", serie.ClassName);
        Assert.Equal("Download-Ordner (Comic)", downloads.QuerySelector("[data-testid='library-icon']")!.GetAttribute("title"));
    }

    [Fact]
    public void IconComponentShowsTheFallbackForFoldersWithoutRoleAndNothingWithoutFallback()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "d" }];

        var withFallback = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "x")).Add(c => c.Fallback, MudBlazor.Icons.Material.Filled.Folder));
        var without = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "x")));
        var role = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "d")).Add(c => c.Fallback, MudBlazor.Icons.Material.Filled.Folder));

        Assert.NotEmpty(withFallback.FindAll("svg"));
        Assert.Empty(withFallback.FindAll("[data-testid='library-icon']"));
        Assert.Empty(without.Markup.Trim());
        Assert.Equal("general", role.Find("[data-testid='library-icon']").GetAttribute("data-category"));
        Assert.Single(role.FindAll("svg"));
    }

    [Fact]
    public void QuickJumpUsesTheCategoryIconAndNamesTheRole()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "Manga", Category = "manga" }];
        Library.Targets = [new() { Category = "manga", Root = "Test", Path = "Lib" }];

        var cut = Render<LibraryQuickJump>();

        var downloads = cut.Find("[data-testid='quick-jump-downloads']");
        Assert.Equal("Downloads: Download-Ordner (Manga)", downloads.GetAttribute("aria-label"));
        Assert.Contains("fb8c00", downloads.GetAttribute("style"));
        Assert.Equal("Bibliothek: Zielordner Manga", cut.Find("[data-testid='quick-jump-library']").GetAttribute("aria-label"));
    }

    [Fact]
    public void QuickJumpsCarryTheCategoryOfEachDownloadFolder()
    {
        var map = new LibraryFolderMap(new LibrarySettings
        {
            DownloadFolders = [new() { Root = "A", Path = "g" }, new() { Root = "A", Path = "c", Category = "comic" }, new() { Root = "A", Path = "m", Category = "manga" }],
        });

        var jumps = LibraryText.DownloadJumps(map);

        Assert.Equal([LibraryText.DownloadIcon, LibraryText.DownloadComicIcon, LibraryText.DownloadMangaIcon], jumps.Select(j => j.Icon));
        Assert.Equal("manga", jumps[2].Role.DownloadCategory);
    }

    [Fact]
    public void TabOffersACategorySelectPerDownloadFolderAndNewFoldersStartAsGeneral()
    {
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Test", Path = "a" }, new() { Root = "Test", Path = "b", Category = "manga" }];
        var cut = Render<LibraryTab>(p => p.Add(c => c.Settings, settings));

        var selects = cut.FindAll("[data-testid='download-category']");

        Assert.Equal(2, selects.Count);
        Assert.Equal(["Allgemein", "Comic", "Manga"], selects[0].QuerySelectorAll("option").Select(o => o.TextContent));
        Assert.Equal("general", selects[0].GetAttribute("value"));
        Assert.Equal("manga", selects[1].GetAttribute("value"));

        selects[0].Change("comic");

        Assert.Equal("comic", settings.Library.DownloadFolders[0].Category);
        Assert.Equal("Download-Ordner (Comic)", cut.FindAll("[data-testid='download-icon']")[0].GetAttribute("title"));
    }

    [Fact]
    public void TabWarnsAboutAMissingTargetButDoesNotBlock()
    {
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Test", Path = "Manga", Category = "manga" }, new() { Root = "Test", Path = "g" }];
        var cut = Render<LibraryTab>(p => p.Add(c => c.Settings, settings));

        var warning = Assert.Single(cut.FindAll("[data-testid='category-warning']"));

        Assert.Contains("Für die Kategorie Manga ist kein Zielordner festgelegt. Verschieben ist erst möglich, wenn einer festgelegt ist.", warning.TextContent);

        settings.Library.Targets = [new() { Category = "manga", Root = "Test", Path = "Lib" }];
        cut.Render();
        Assert.Empty(cut.FindAll("[data-testid='category-warning']"));
    }

    [Fact]
    public void EditHelpersSetCategoriesTolerantly()
    {
        var library = new LibrarySettings();
        LibrarySettingsEdit.AddDownload(library, new FileLocation("A", "x"));

        Assert.Equal("general", library.DownloadFolders[0].Category);
        LibrarySettingsEdit.SetCategory(library, 0, "MANGA");
        Assert.Equal("manga", library.DownloadFolders[0].Category);
        LibrarySettingsEdit.SetCategory(library, 0, "nonsense");
        Assert.Equal("general", library.DownloadFolders[0].Category);
        LibrarySettingsEdit.SetCategory(library, 5, "comic"); // out of range: no change, no exception
        Assert.Single(library.DownloadFolders);
    }

    [Fact]
    public void MissingTargetWarningTextIsGerman() =>
        Assert.Equal("Für die Kategorie Comic ist kein Zielordner festgelegt. Verschieben ist erst möglich, wenn einer festgelegt ist.", LibraryText.MissingTargetWarning("comic"));
}

public sealed class SetupDeepLinkTests : ExplorerComponentTestBase
{
    [Fact]
    public void SettingsPageWithTabLibraryOpensTheAblageTab()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(LibrarySetupBanner.SettingsUrl);
        Render<MudBlazor.MudPopoverProvider>();

        var cut = Render<SettingsPage>();

        Assert.NotEmpty(cut.FindAll("[data-testid='library-tab']"));
        Assert.Contains("Ablage", cut.Find(".mud-tab.mud-tab-active").TextContent);
    }
}
