#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

// Plan 09 section 9.1 (UI part): role icons, tint, quick jumps, picker and settings tab "Ablage".
public sealed class LibraryTextTests
{
    [Fact]
    public void TooltipsAndIconsFollowTheRole()
    {
        Assert.Equal("Download-Ordner (Allgemein, es wird beim Verschieben gefragt)", LibraryText.Tooltip(new LibraryFolderInfo(LibraryFolderKind.Download)));
        Assert.Equal("Download-Ordner (Comic)", LibraryText.Tooltip(new LibraryFolderInfo(LibraryFolderKind.Download, null, "comic")));
        Assert.Equal("Download-Ordner (Manga)", LibraryText.Tooltip(new LibraryFolderInfo(LibraryFolderKind.Download, null, "manga")));
        Assert.Equal("Zielordner Comic", LibraryText.Tooltip(new LibraryFolderInfo(LibraryFolderKind.Target, "comic")));
        Assert.Equal("Zielordner Manga", LibraryText.Tooltip(new LibraryFolderInfo(LibraryFolderKind.Target, "manga")));
        Assert.Null(LibraryText.Tooltip(LibraryFolderInfo.None));
        Assert.Equal(LibraryText.DownloadIcon, LibraryText.Icon(new LibraryFolderInfo(LibraryFolderKind.Download)));
        Assert.Equal(LibraryText.ComicTargetIcon, LibraryText.Icon(new LibraryFolderInfo(LibraryFolderKind.Target, "comic")));
        Assert.Equal(LibraryText.MangaTargetIcon, LibraryText.Icon(new LibraryFolderInfo(LibraryFolderKind.Target, "manga")));
        Assert.Null(LibraryText.Icon(LibraryFolderInfo.None));
        Assert.NotEqual(LibraryText.ComicTargetIcon, LibraryText.MangaTargetIcon);
    }

    [Fact]
    public void UnknownCategoryIsShownAsIsWithTheShelfIcon()
    {
        Assert.Equal("artbook", LibraryText.CategoryName("ArtBook"));
        Assert.Equal(LibraryText.ComicTargetIcon, LibraryText.TargetIcon("artbook"));
    }

    [Fact]
    public void QuickJumpsListDownloadsAndLibraryPerCategory()
    {
        var map = new LibraryFolderMap(new LibrarySettings
        {
            DownloadFolders = [new() { Root = "A", Path = "dl" }, new() { Root = "A", Path = "dl2" }],
            Targets = [new() { Category = "comic", Root = "A", Path = "c" }, new() { Category = "manga", Root = "A", Path = "m" }],
        });

        Assert.Equal(2, LibraryText.DownloadJumps(map).Count);
        var library = LibraryText.LibraryJumps(map);
        Assert.Equal(["Comics", "Manga"], library.Select(j => j.Label));
        Assert.Equal(new FileLocation("A", "m"), library[1].Folder);
        Assert.Empty(LibraryText.LibraryJumps(new LibraryFolderMap(null)));
    }
}

public sealed class LibrarySettingsEditTests
{
    [Fact]
    public void AddDownloadIgnoresDuplicates()
    {
        var library = new LibrarySettings();

        Assert.True(LibrarySettingsEdit.AddDownload(library, new FileLocation("A", "dl")));
        Assert.False(LibrarySettingsEdit.AddDownload(library, new FileLocation("a", "dl")));
        Assert.Single(library.DownloadFolders);
    }

    [Fact]
    public void SetTargetKeepsOnePerCategoryAndClearRemovesIt()
    {
        var library = new LibrarySettings();

        LibrarySettingsEdit.SetTarget(library, "manga", new FileLocation("A", "m1"));
        LibrarySettingsEdit.SetTarget(library, "Manga", new FileLocation("A", "m2"));
        LibrarySettingsEdit.SetTarget(library, "comic", new FileLocation("B", "c"));

        Assert.Equal(2, library.Targets.Count);
        Assert.Equal("m2", library.Targets.Single(t => t.Category == "manga").Path);
        LibrarySettingsEdit.ClearTarget(library, "MANGA");
        Assert.Equal(["comic"], library.Targets.Select(t => t.Category));
    }

    [Theory]
    [InlineData("The share 'X' is not configured.", "Die Freigabe „X“ ist nicht eingerichtet.")]
    [InlineData("The share 'Archiv' is read-only.", "Die Freigabe „Archiv“ ist schreibgeschützt; ein Zielordner muss beschreibbar sein.")]
    [InlineData("The category 'manga' has more than one target folder.", "Für die Kategorie „Manga“ ist mehr als ein Zielordner festgelegt.")]
    [InlineData("The folder is used twice.", "Dieser Ordner ist doppelt eingetragen.")]
    [InlineData("A folder must not be both a download folder and a target folder.", "Ein Ordner kann nicht zugleich Download-Ordner und Zielordner sein.")]
    public void ValidationMessagesAreGerman(string english, string german) => Assert.Equal(german, SettingsValidationText.Translate(english));
}

public sealed class LibraryComponentTests : ExplorerComponentTestBase
{
    private LibrarySettings Library => Services.GetRequiredService<ISettingsStore>().Current.Library;

    private void Configure()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "Downloads" }];
        Library.Targets = [new() { Category = "comic", Root = "Test", Path = "Lib/Comics" }, new() { Category = "manga", Root = "Test", Path = "Lib/Manga" }];
    }

    [Fact]
    public void IconAppearsOnlyOnTheConfiguredFolderWithTooltip()
    {
        Configure();

        var download = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "Downloads")));
        var comic = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "Lib/Comics")));
        var manga = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "Lib/Manga")));
        var sub = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "Downloads/Serie")));

        Assert.Equal("Download-Ordner (Allgemein, es wird beim Verschieben gefragt)", download.Find("[data-testid='library-icon']").GetAttribute("title"));
        Assert.Equal("Download-Ordner (Allgemein, es wird beim Verschieben gefragt)", download.Find("[data-testid='library-icon']").GetAttribute("aria-label"));
        Assert.Equal("Zielordner Comic", comic.Find("[data-testid='library-icon']").GetAttribute("title"));
        Assert.Equal("Zielordner Manga", manga.Find("[data-testid='library-icon']").GetAttribute("title"));
        Assert.NotEqual(comic.Markup, manga.Markup);
        Assert.Empty(sub.FindAll("[data-testid='library-icon']"));
    }

    [Fact]
    public void IconRendersNothingWithoutSettings()
    {
        Library.DownloadFolders = [];
        Library.Targets = [];

        var cut = Render<LibraryFolderIcon>(p => p.Add(c => c.Location, new FileLocation("Test", "Downloads")));

        Assert.Empty(cut.FindAll("[data-testid='library-icon']"));
    }

    [Fact]
    public void RootsTreeShowsIconsAndTintsTheDownloadAreaOnly()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "" }];
        Library.Targets = [new() { Category = "comic", Root = "Archiv", Path = "" }];

        var cut = RenderWithProviders<RootsTree>();

        var rows = cut.FindAll(".cb-tree-row");
        Assert.Contains("cb-download-area", rows[0].ClassName);
        Assert.DoesNotContain("cb-download-area", rows[1].ClassName);
        Assert.Equal("download", rows[0].QuerySelector("[data-testid='library-icon']")!.GetAttribute("data-kind"));
        Assert.Equal("Zielordner Comic", rows[1].QuerySelector("[data-testid='library-icon']")!.GetAttribute("title"));
    }

    [Fact]
    public void RootsTreeMarksSubFoldersOfTheDownloadFolderWithTintButWithoutIcon()
    {
        Configure();
        var root = new FileLocation("Test", "");
        var downloads = root.Combine("Downloads");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root, null, [new BrowserEntry("Downloads", downloads, "/x", true, null, null, false)], [], null));
        Browser.ListAsync(downloads, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(downloads, null, [new BrowserEntry("Serie", downloads.Combine("Serie"), "/y", true, null, null, false)], [], null));
        var cut = RenderWithProviders<RootsTree>();

        cut.Find("button.cb-tree-toggle").Click();
        cut.FindAll("button.cb-tree-toggle")[1].Click();

        var serie = cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Serie"));
        Assert.Contains("cb-download-area", serie.ClassName);
        Assert.Empty(serie.QuerySelectorAll("[data-testid='library-icon']"));
        var downloadRow = cut.FindAll(".cb-tree-row").First(r => r.TextContent.Contains("Downloads"));
        Assert.Single(downloadRow.QuerySelectorAll("[data-testid='library-icon']"));
    }


    [Fact]
    public void RootsTreeRefreshesWhenTheSettingsChange()
    {
        Library.DownloadFolders = [];
        Library.Targets = [];
        var store = Services.GetRequiredService<ISettingsStore>();
        var cut = RenderWithProviders<RootsTree>();
        Assert.Empty(cut.FindAll("[data-testid='library-icon']"));

        var changed = new AppSettings();
        changed.Library.DownloadFolders = [new() { Root = "Test", Path = "" }];
        store.Current.Returns(changed);
        cut.InvokeAsync(() => store.Changed += Raise.Event<EventHandler<AppSettings>>(store, changed));
        cut.Render();

        Assert.Single(cut.FindAll("[data-testid='library-icon']"));
        Assert.Contains("cb-download-area", cut.FindAll(".cb-tree-row")[0].ClassName);
    }

    [Fact]
    public void QuickJumpShowsOneButtonPerGroupAndNavigates()
    {
        Library.DownloadFolders = [new() { Root = "Test", Path = "Downloads" }];
        Library.Targets = [new() { Category = "comic", Root = "Test", Path = "Lib" }];
        Render<MudPopoverProvider>();

        var cut = Render<LibraryQuickJump>();

        Assert.StartsWith("Downloads: Test:/Downloads", cut.Find("[data-testid='quick-jump-downloads']").GetAttribute("title"));
        Assert.StartsWith("Bibliothek: Comics", cut.Find("[data-testid='quick-jump-library']").GetAttribute("title"));
        cut.Find("[data-testid='quick-jump-downloads']").Click();
        Assert.EndsWith("/explorer/Test/Downloads", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void QuickJumpIsEmptyWithoutConfiguration()
    {
        Library.DownloadFolders = [];
        Library.Targets = [];

        var cut = Render<LibraryQuickJump>();

        Assert.Empty(cut.FindAll("[data-testid='quick-jump-downloads']"));
        Assert.Empty(cut.FindAll("[data-testid='quick-jump-library']"));
    }

    [Fact]
    public async Task SettingsTabAddsDownloadFolderAndSetsTargets()
    {
        var launcher = Services.GetRequiredService<IDialogLauncher>();
        launcher.ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns(
            new FolderPickerResult(new FileLocation("Test", "Downloads")),
            new FolderPickerResult(new FileLocation("Test", "Lib/Manga")));
        var settings = new AppSettings();
        var cut = Render<LibraryTab>(p => p.Add(c => c.Settings, settings));
        Assert.Contains("Keine Download-Ordner", cut.Markup);

        await cut.Find("[data-testid='add-download']").ClickAsync(new());
        await cut.Find("[data-testid='target-pick-manga']").ClickAsync(new());

        Assert.Equal("Test:/Downloads", cut.Find("[data-testid='download-path']").TextContent);
        Assert.Equal("Test:/Lib/Manga", cut.Find("[data-testid='target-path-manga']").TextContent);
        Assert.Equal("nicht festgelegt", cut.Find("[data-testid='target-path-comic']").TextContent);
        Assert.Equal("manga", settings.Library.Targets.Single().Category);
        await launcher.Received(1).ShowFolderPickerAsync(Arg.Is<FolderPickerRequest>(r => r.RequireWritable && r.Title.Contains("Manga")));
        await launcher.Received(1).ShowFolderPickerAsync(Arg.Is<FolderPickerRequest>(r => !r.RequireWritable));

        cut.Find("[data-testid='target-remove-manga']").Click();
        cut.Find("[data-testid='download-remove']").Click();
        Assert.Empty(settings.Library.Targets);
        Assert.Empty(settings.Library.DownloadFolders);
    }

    [Fact]
    public async Task SettingsTabCancelledPickerChangesNothing()
    {
        Services.GetRequiredService<IDialogLauncher>().ShowFolderPickerAsync(Arg.Any<FolderPickerRequest>()).Returns((FolderPickerResult?)null);
        var settings = new AppSettings();
        var cut = Render<LibraryTab>(p => p.Add(c => c.Settings, settings));

        await cut.Find("[data-testid='add-download']").ClickAsync(new());
        await cut.Find("[data-testid='target-pick-comic']").ClickAsync(new());

        Assert.Empty(settings.Library.DownloadFolders);
        Assert.Empty(settings.Library.Targets);
    }

    [Fact]
    public void SettingsTabShowsGermanValidationErrorsNextToTheFolder()
    {
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Test", Path = "d" }];
        settings.Library.Targets = [new() { Category = "manga", Root = "Archiv", Path = "m" }];
        var validation = new SettingsValidationResult(new Dictionary<string, string>
        {
            ["Library.DownloadFolders[0]"] = "The share 'Test' is not configured.",
            ["Library.Targets[0]"] = "The share 'Archiv' is read-only.",
        });

        var cut = Render<LibraryTab>(p => p.Add(c => c.Settings, settings).Add(c => c.Validation, validation));

        Assert.Equal("Die Freigabe „Test“ ist nicht eingerichtet.", cut.Find("[data-testid='download-error']").TextContent);
        Assert.Contains("schreibgeschützt", cut.Find("[data-testid='target-error-manga']").TextContent);
    }
}

public sealed class FolderPickerDialogTests : ExplorerComponentTestBase
{
    private async Task<IRenderedComponent<MudDialogProvider>> OpenAsync(FolderPickerRequest request, Action<FolderPickerResult?>? onResult = null)
    {
        var provider = Render<MudDialogProvider>();
        Render<MudPopoverProvider>();
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await provider.InvokeAsync(() => dialogs.ShowAsync<FolderPickerDialog>("Test", new DialogParameters<FolderPickerDialog> { { d => d.Request, request } }));
        _ = Task.Run(async () =>
        {
            var result = await reference.Result;
            onResult?.Invoke(result is { Canceled: false } ? result.Data as FolderPickerResult : null);
        });
        return provider;
    }

    private static DirectoryListing Listing(FileLocation folder, params string[] children) =>
        new(folder, null, [.. children.Select(c => new BrowserEntry(c, folder.Combine(c), "/x", true, null, null, false))], [], null);

    [Fact]
    public async Task ListsRootsAndLocksReadOnlyOnesWhenWritableIsRequired()
    {
        var provider = await OpenAsync(new FolderPickerRequest("Ziel", null, true));

        var roots = provider.FindAll("[data-testid='picker-root']");
        Assert.Equal(2, roots.Count);
        Assert.Single(roots[0].QuerySelectorAll("a"));
        Assert.Empty(roots[1].QuerySelectorAll("a")); // Archiv is read-only
        Assert.Contains("Schreibgeschützte Freigabe", roots[1].InnerHtml);
        Assert.True(provider.Find("[data-testid='picker-choose']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ReadOnlyRootsAreSelectableWhenWritableIsNotRequired()
    {
        var provider = await OpenAsync(new FolderPickerRequest("Download", null, false));

        Assert.All(provider.FindAll("[data-testid='picker-root']"), r => Assert.Single(r.QuerySelectorAll("a")));
    }

    [Fact]
    public async Task NavigatesIntoFoldersShowsRoleIconsAndReturnsTheChoice()
    {
        var libs = Services.GetRequiredService<ISettingsStore>().Current.Library;
        libs.DownloadFolders = [new() { Root = "Test", Path = "Downloads" }];
        libs.Targets = [new() { Category = "manga", Root = "Test", Path = "Manga" }];
        var root = new FileLocation("Test", "");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(Listing(root, "Downloads", "Manga", "Other"));
        Browser.ListAsync(root.Combine("Manga"), false, Arg.Any<CancellationToken>()).Returns(Listing(root.Combine("Manga")));
        FolderPickerResult? chosen = null;
        var provider = await OpenAsync(new FolderPickerRequest("Ziel", null, true), r => chosen = r);

        await provider.FindAll("[data-testid='picker-root'] a")[0].ClickAsync(new());

        var folders = provider.FindAll("[data-testid='picker-folder']");
        Assert.Equal(3, folders.Count);
        Assert.Equal("Download-Ordner (Allgemein, es wird beim Verschieben gefragt)", folders[0].QuerySelector("[data-testid='library-icon']")!.GetAttribute("title"));
        Assert.Equal("Zielordner Manga", folders[1].QuerySelector("[data-testid='library-icon']")!.GetAttribute("title"));
        Assert.Null(folders[2].QuerySelector("[data-testid='library-icon']"));

        await folders[1].QuerySelector("a")!.ClickAsync(new());
        Assert.Contains("Test:/Manga", provider.Find("[data-testid='picker-selection']").TextContent);
        Assert.Contains("Keine Unterordner", provider.Markup);
        await provider.Find("[data-testid='picker-choose']").ClickAsync(new());

        await Eventually(() => Assert.Equal(new FileLocation("Test", "Manga"), chosen?.Folder));
    }

    [Fact]
    public async Task StartsInTheStartFolderAndGoesUp()
    {
        var root = new FileLocation("Test", "");
        var start = root.Combine("Lib");
        Browser.ListAsync(start, false, Arg.Any<CancellationToken>()).Returns(Listing(start, "Sub"));
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(Listing(root, "Lib"));
        var provider = await OpenAsync(new FolderPickerRequest("Ziel", start, true));
        Assert.Contains("Test:/Lib", provider.Find("[data-testid='picker-selection']").TextContent);

        await provider.Find("[data-testid='picker-up']").ClickAsync(new());
        Assert.Contains("Test:/", provider.Find("[data-testid='picker-selection']").TextContent);
        await provider.Find("[data-testid='picker-up']").ClickAsync(new());

        Assert.Equal(2, provider.FindAll("[data-testid='picker-root']").Count);
        Assert.Empty(provider.FindAll("[data-testid='picker-selection']"));
    }

    [Fact]
    public async Task StartFolderInAReadOnlyRootIsIgnoredWhenWritableIsRequired()
    {
        var provider = await OpenAsync(new FolderPickerRequest("Ziel", new FileLocation("Archiv", "x"), true));

        Assert.Equal(2, provider.FindAll("[data-testid='picker-root']").Count);
    }

    [Fact]
    public async Task UnreadableFolderShowsMessageAndFailingListingNeverCrashes()
    {
        var root = new FileLocation("Test", "");
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns(new DirectoryListing(root, null, [], [], "Access denied: x"));
        var provider = await OpenAsync(new FolderPickerRequest("Ziel", null, false));

        await provider.FindAll("[data-testid='picker-root'] a")[0].ClickAsync(new());

        Assert.Contains("kann nicht geöffnet werden", provider.Find("[data-testid='picker-error']").TextContent);
        Browser.ListAsync(root, false, Arg.Any<CancellationToken>()).Returns<Task<DirectoryListing>>(_ => throw new NotImplementedException("stub"));
        await provider.Find("[data-testid='picker-up']").ClickAsync(new());
        await provider.FindAll("[data-testid='picker-root'] a")[0].ClickAsync(new());
        Assert.Contains("kann nicht geöffnet werden", provider.Find("[data-testid='picker-error']").TextContent);
    }
}
