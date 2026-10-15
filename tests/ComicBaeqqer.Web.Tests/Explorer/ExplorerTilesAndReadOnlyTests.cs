using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Cover tiles with thumbnails in the explorer (plan 02 "Kacheln").</summary>
public sealed class FileListTileThumbnailTests : ExplorerComponentTestBase
{
    private FakeFileSet Set(params FileEntry[] files)
    {
        var set = new FakeFileSet { Entries = files };
        Workspace.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        return set;
    }

    [Fact]
    public void FileTilesShowTheCoverThumbnailOverTheIcon()
    {
        Set(FakeFileSet.File("a.cbz"), FakeFileSet.File("b #1.cbz", indexed: false));

        var cut = RenderWithProviders<FileList>(p => p.Add(c => c.View, FileListView.Tiles));

        var images = cut.FindAll("[data-testid='tile-img']");
        Assert.Equal(2, images.Count);
        Assert.Equal("/api/thumb?root=Test&path=a.cbz&w=200", images[0].GetAttribute("src"));
        Assert.Equal("/api/thumb?root=Test&path=b%20%231.cbz&w=200", images[1].GetAttribute("src"));
        Assert.Equal("lazy", images[0].GetAttribute("loading"));
        Assert.Contains("visibility", images[0].GetAttribute("onerror")); // an unreadable cover falls back to the icon below
        Assert.Equal(2, cut.FindAll("[data-testid='tile-cover'] .mud-icon-root").Count);
    }

    [Fact]
    public void TilesOfMissingFilesAndFoldersHaveNoThumbnail()
    {
        var set = Set(FakeFileSet.File("a.cbz") with { State = FileEntryState.Missing });
        set.Subfolders = [new BrowserEntry("Sub", new FileLocation("Test", "Sub"), "/x", true, null, null, false)];

        var cut = RenderWithProviders<FileList>(p => p.Add(c => c.View, FileListView.Tiles));

        Assert.Empty(cut.FindAll("[data-testid='tile-img']"));
        Assert.Equal(2, cut.FindAll(".cb-tile").Count);
    }

    [Fact]
    public void ListViewLoadsNoThumbnails()
    {
        Set(FakeFileSet.File("a.cbz"));

        var cut = RenderWithProviders<FileList>();

        Assert.Empty(cut.FindAll("[data-testid='tile-img']"));
    }
}

/// <summary>The Save button is disabled for read-only shares and read-only archives (KI-REQ-04).</summary>
public sealed class EditorReadOnlyTests : EditorUiTestBase
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        var browser = Substitute.For<IFileBrowserService>();
        browser.GetRoots().Returns([new FileRoot("Test", "/data/test", false), new FileRoot("Archiv", "/data/archiv", true)]);
        services.AddSingleton(browser);
    }

    private async Task<IRenderedComponent<MetadataEditor>> RenderForAsync(FileEntry entry)
    {
        await Workspace.SetSelectionAsync([entry], Ct);
        return RenderEditor();
    }

    private FileEntry InRoot(string root, ArchiveCapabilities? caps = null) =>
        Entry("r.cbz") with { Location = new FileLocation(root, "r.cbz"), Capabilities = caps };

    private static readonly ArchiveCapabilities Writable = new(true, true, false, true, null, null);

    [Fact]
    public async Task WritableFileKeepsTheSaveButtonsEnabled()
    {
        var cut = await RenderForAsync(InRoot("Test", Writable));

        WaitUntil(cut, () =>
        {
            Assert.False(cut.Find("[data-testid='editor-save']").HasAttribute("disabled"));
            Assert.False(cut.Find("[data-testid='editor-save-next']").HasAttribute("disabled"));
            Assert.False(cut.Find("[data-testid='editor-remove-tags']").HasAttribute("disabled"));
            Assert.Empty(cut.FindAll("[data-testid='editor-read-only']"));
        });
    }

    [Fact]
    public async Task FileOfAReadOnlyShareCannotBeSaved()
    {
        var cut = await RenderForAsync(InRoot("Archiv", Writable));

        WaitUntil(cut, () =>
        {
            Assert.True(cut.Find("[data-testid='editor-save']").HasAttribute("disabled"));
            Assert.True(cut.Find("[data-testid='editor-save-next']").HasAttribute("disabled"));
            Assert.True(cut.Find("[data-testid='editor-remove-tags']").HasAttribute("disabled"));
            Assert.Contains("schreibgeschützt", cut.Find("[data-testid='editor-read-only']").TextContent);
            Assert.Contains("schreibgeschützt", cut.Find("[data-testid='editor-save']").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task ReadOnlyArchiveShowsTheReason()
    {
        var caps = new ArchiveCapabilities(true, false, false, false, null, "7-Zip ist nicht eingerichtet");

        var cut = await RenderForAsync(InRoot("Test", caps));

        WaitUntil(cut, () =>
        {
            Assert.True(cut.Find("[data-testid='editor-save']").HasAttribute("disabled"));
            Assert.Contains("7-Zip ist nicht eingerichtet", cut.Find("[data-testid='editor-read-only']").TextContent);
        });
    }

    [Fact]
    public async Task FilesThatNeedAConversionStayEditableBecauseTheSaveAsksForIt()
    {
        var caps = new ArchiveCapabilities(true, false, true, false, null, null);

        var cut = await RenderForAsync(InRoot("Test", caps));

        WaitUntil(cut, () => Assert.False(cut.Find("[data-testid='editor-save']").HasAttribute("disabled")));
    }

    [Fact]
    public void ReasonHelperHandlesNullsAndUnknownRoots()
    {
        Assert.Null(EditorReadOnly.Reason(null, null));
        Assert.Null(EditorReadOnly.Reason(InRoot("Unknown"), null));
        Assert.Null(EditorReadOnly.Reason(InRoot("Unknown"), [new FileRoot("Test", "/x", true)]));
        Assert.Equal(EditorReadOnly.RootReason, EditorReadOnly.Reason(InRoot("test"), [new FileRoot("Test", "/x", true)])); // case-insensitive
        Assert.NotNull(EditorReadOnly.Reason(InRoot("Test", ArchiveCapabilities.Unsupported("kaputt")), []));
    }
}
