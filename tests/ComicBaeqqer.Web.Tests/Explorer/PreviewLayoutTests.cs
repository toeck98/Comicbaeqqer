using System.Net;
using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Components.Layout;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services.Layout;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Fixed-height preview helpers (plan 08 8.3).</summary>
public sealed class PreviewSizingTests
{
    [Theory]
    [InlineData(0, 150)]
    [InlineData(-5, 150)]
    [InlineData(149, 150)]
    [InlineData(150, 150)]
    [InlineData(400, 400)]
    [InlineData(900, 900)]
    [InlineData(901, 900)]
    [InlineData(int.MaxValue, 900)]
    public void ClampKeepsTheHeightInsideTheLimits(int height, int expected) => Assert.Equal(expected, PreviewSizing.Clamp(height));

    [Theory]
    [InlineData(400, 1, 450)]
    [InlineData(400, -1, 350)]
    [InlineData(150, -1, 150)]
    [InlineData(900, 1, 900)]
    [InlineData(880, 1, 900)]
    [InlineData(400, 0, 400)]
    public void StepMovesByFiftyAndStaysInside(int height, int direction, int expected) => Assert.Equal(expected, PreviewSizing.Step(height, direction));

    [Theory]
    [InlineData(400, 560)]
    [InlineData(150, 210)]
    [InlineData(900, 1260)]
    [InlineData(10, 210)] // clamped to the minimum first
    public void PageWidthServesDoublePages(int height, int expected) => Assert.Equal(expected, PreviewSizing.PageWidth(height));

    [Theory]
    [InlineData(400, 300)]
    [InlineData(150, 113)]
    [InlineData(100_000, 4096)]
    [InlineData(0, 1)]
    public void ThumbWidthFitsAPortraitCoverIntoTheHeight(int height, int expected) => Assert.Equal(expected, PreviewSizing.ThumbWidth(height));

    [Theory]
    [InlineData("/api/thumb?root=A&path=b", 400, "/api/thumb?root=A&path=b&h=400")]
    [InlineData("/api/thumb", 150, "/api/thumb?h=150")]
    [InlineData("/api/thumb?root=A", 0, "/api/thumb?root=A&h=1")]
    [InlineData("/api/thumb?root=A", 99999, "/api/thumb?root=A&h=4096")]
    public void WithHeightAppendsTheHeightParameter(string url, int height, string expected) => Assert.Equal(expected, PreviewSizing.WithHeight(url, height));

    [Theory]
    [InlineData("500", 500)]
    [InlineData(" 500 ", 500)]
    [InlineData("50", 150)]
    [InlineData("5000", 900)]
    [InlineData("-3", 150)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("4.5", null)]
    public void ParseHeightClampsOrRejects(string? text, int? expected) => Assert.Equal(expected, PreviewSizing.ParseHeight(text));
}

/// <summary>The new layout fields: defaults, limits, tolerant loading, round trip.</summary>
public sealed class LayoutStateExtensionTests
{
    [Fact]
    public void DefaultsMatchThePlan()
    {
        var d = LayoutState.Default;
        Assert.Equal(400, d.PreviewHeight);
        Assert.False(d.PreviewFit);
        Assert.Equal(150, d.TileSize);
        Assert.Equal("list", d.ListView);
        Assert.Null(d.SortColumn);
        Assert.False(d.SortDescending);
        Assert.Empty(d.ColumnWidths);
        Assert.Null(d.ColumnOrder);
        Assert.Null(d.VisibleColumns);
        Assert.Empty(d.DialogSizes);
    }

    [Fact]
    public void OldDocumentsWithoutTheNewFieldsLoadWithDefaults()
    {
        var state = LayoutJson.Parse("""{"version":1,"leftWidth":310,"rightWidth":420}""");
        Assert.Equal(310, state.LeftWidth);
        Assert.Equal(LayoutState.Default.PreviewHeight, state.PreviewHeight);
        Assert.Equal(LayoutState.Default.TileSize, state.TileSize);
        Assert.Empty(state.ColumnWidths);
    }

    [Fact]
    public void RoundTripKeepsEveryNewField()
    {
        var state = new LayoutState
        {
            PreviewHeight = 640,
            PreviewFit = true,
            TileSize = 220,
            ListView = "tiles",
            SortColumn = "Series",
            SortDescending = true,
            ColumnWidths = new Dictionary<string, int> { ["Name"] = 300, ["Size"] = 90 },
            ColumnOrder = ["Name", "Series", "Size"],
            VisibleColumns = ["Name", "Series"],
            DialogSizes = new Dictionary<string, DialogSize> { ["online-search"] = new(900, 700) },
        };

        var back = LayoutJson.Parse(LayoutJson.Serialize(state));

        Assert.Equal(state, back);
        Assert.Equal(640, back.PreviewHeight);
        Assert.True(back.PreviewFit);
        Assert.Equal(220, back.TileSize);
        Assert.Equal("tiles", back.ListView);
        Assert.Equal("Series", back.SortColumn);
        Assert.True(back.SortDescending);
        Assert.Equal(300, back.ColumnWidths["Name"]);
        Assert.Equal(["Name", "Series", "Size"], back.ColumnOrder);
        Assert.Equal(["Name", "Series"], back.VisibleColumns);
        Assert.Equal(new DialogSize(900, 700), back.DialogSizes["online-search"]);
    }

    [Fact]
    public void EqualityComparesTheCollectionsByValue()
    {
        var a = new LayoutState { ColumnWidths = new Dictionary<string, int> { ["Name"] = 200 } };
        var b = new LayoutState { ColumnWidths = new Dictionary<string, int> { ["Name"] = 200 } };
        var c = new LayoutState { ColumnWidths = new Dictionary<string, int> { ["Name"] = 201 } };

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void ValuesAreClamped()
    {
        var state = LayoutJson.Parse("""
            {"previewHeight": 5, "tileSize": 99999,
             "columnWidths": {"Name": 1, "Size": 100000},
             "dialogSizes": {"a": [1, 99999]}}
            """);

        Assert.Equal(LayoutLimits.PreviewMin, state.PreviewHeight);
        Assert.Equal(LayoutLimits.TileMax, state.TileSize);
        Assert.Equal(LayoutLimits.ColumnMin, state.ColumnWidths["Name"]);
        Assert.Equal(LayoutLimits.ColumnMax, state.ColumnWidths["Size"]);
        Assert.Equal(new DialogSize(LayoutLimits.DialogMin, LayoutLimits.DialogMax), state.DialogSizes["a"]);
    }

    [Fact]
    public void WrongTypesAndGarbageAreIgnoredPerProperty()
    {
        var state = LayoutJson.Parse("""
            {"previewHeight": "tall", "previewFit": 1, "tileSize": null, "listView": 7, "sortColumn": 5, "sortDescending": "yes",
             "columnWidths": [1,2], "columnOrder": "Name", "visibleColumns": {"a":1}, "dialogSizes": {"x": "big", "y": [1], "z": [800, 600]}}
            """);

        Assert.Equal(LayoutLimits.PreviewDefault, state.PreviewHeight);
        Assert.False(state.PreviewFit);
        Assert.Equal(LayoutLimits.TileDefault, state.TileSize);
        Assert.Equal("list", state.ListView);
        Assert.Null(state.SortColumn);
        Assert.False(state.SortDescending);
        Assert.Empty(state.ColumnWidths);
        Assert.Null(state.ColumnOrder);
        Assert.Null(state.VisibleColumns);
        Assert.Equal(["z"], state.DialogSizes.Keys);
    }

    [Fact]
    public void UnknownListViewFallsBackToList() => Assert.Equal("list", LayoutJson.Parse("""{"listView":"cards"}""").ListView);

    [Fact]
    public void MixedColumnNameArraysKeepOnlyValidDistinctStrings()
    {
        var state = LayoutJson.Parse("""{"columnOrder": ["Name", 3, "Size", "Size", "", null, "Year"]}""");
        Assert.Equal(["Name", "Size", "Year"], state.ColumnOrder);
    }

    [Fact]
    public void CollectionsAreLimited()
    {
        var widths = string.Join(',', Enumerable.Range(0, 100).Select(i => $"\"c{i}\": 100"));
        var state = LayoutJson.Parse("{\"columnWidths\": {" + widths + "}}");
        Assert.Equal(LayoutLimits.MaxEntries, state.ColumnWidths.Count);

        var longKey = new string('x', LayoutLimits.MaxKeyLength + 1);
        state = LayoutJson.Parse("{\"columnWidths\": {\"" + longKey + "\": 100, \"ok\": 100}}");
        Assert.Equal(["ok"], state.ColumnWidths.Keys);
    }

    [Fact]
    public void SanitizeFixesStatesBuiltInCode()
    {
        var state = new LayoutState { PreviewHeight = 1, TileSize = 1, ListView = "?", ColumnWidths = null!, DialogSizes = null! }.Sanitize();
        Assert.Equal(LayoutLimits.PreviewMin, state.PreviewHeight);
        Assert.Equal(LayoutLimits.TileMin, state.TileSize);
        Assert.Equal("list", state.ListView);
        Assert.Empty(state.ColumnWidths);
        Assert.Empty(state.DialogSizes);
    }

    [Fact]
    public async Task ControllerSettersStoreAndSaveEveryNewValue()
    {
        var store = Substitute.For<IUserLayoutStore>();
        store.LoadAsync(null, Arg.Any<CancellationToken>()).Returns(LayoutState.Default);
        using var controller = new LayoutController(store);
        await controller.EnsureLoadedAsync(Xunit.TestContext.Current.CancellationToken);

        controller.SetPreviewHeight(700);
        controller.SetPreviewFit(true);
        controller.SetTileSize(250);
        controller.SetListView("tiles");
        controller.SetSort("Year", true);
        controller.SetColumnWidth("Name", 333);
        controller.SetColumns(["Name", "Year"], ["Name"]);
        controller.SetDialogSize("d", 800, 600);
        await controller.FlushAsync(Xunit.TestContext.Current.CancellationToken);

        var saved = (LayoutState)store.ReceivedCalls().Last(c => c.GetMethodInfo().Name == "SaveAsync").GetArguments()[0]!;
        Assert.Equal(700, saved.PreviewHeight);
        Assert.True(saved.PreviewFit);
        Assert.Equal(250, saved.TileSize);
        Assert.Equal("tiles", saved.ListView);
        Assert.Equal("Year", saved.SortColumn);
        Assert.True(saved.SortDescending);
        Assert.Equal(333, saved.ColumnWidths["Name"]);
        Assert.Equal(["Name", "Year"], saved.ColumnOrder);
        Assert.Equal(["Name"], saved.VisibleColumns);
        Assert.Equal(new DialogSize(800, 600), saved.DialogSizes["d"]);

        controller.ResetColumnWidth("Name");
        Assert.Empty(controller.State.ColumnWidths);
    }

    [Fact]
    public void SettingTheSameValueAgainDoesNotRaiseChanged()
    {
        using var controller = new LayoutController();
        controller.SetColumnWidth("Name", 300);
        var raised = 0;
        controller.Changed += () => raised++;

        controller.SetColumnWidth("Name", 300);
        controller.SetPreviewHeight(LayoutLimits.PreviewDefault);

        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task ResetRestoresTheNewDefaults()
    {
        using var controller = new LayoutController();
        controller.SetPreviewHeight(800);
        controller.SetTileSize(300);
        controller.SetColumnWidth("Name", 500);

        await controller.ResetAsync(Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(LayoutState.Default, controller.State);
        Assert.True(controller.IsLoaded);
    }
}

/// <summary>Pure helpers of the stored file list layout.</summary>
public sealed class FileListLayoutTests
{
    [Fact]
    public void DefaultOrderIsTheEnumOrderWithNameFirst() =>
        Assert.Equal(Enum.GetValues<FileListColumn>(), FileListLayout.Order(null));

    [Fact]
    public void StoredOrderWinsAndMissingColumnsAreAppended()
    {
        var order = FileListLayout.Order(["Size", "Name", "Bogus", "Size", "Series"]);

        Assert.Equal(FileListColumn.Name, order[0]);
        Assert.Equal(FileListColumn.Size, order[1]);
        Assert.Equal(FileListColumn.Series, order[2]);
        Assert.Equal(Enum.GetValues<FileListColumn>().Length, order.Count);
        Assert.Equal(order.Count, order.Distinct().Count());
    }

    [Theory]
    [InlineData("Name", FileListColumn.Name)]
    [InlineData("Series", FileListColumn.Series)]
    [InlineData("series", null)]
    [InlineData("3", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("Nope", null)]
    public void ParseColumnIsStrict(string? name, FileListColumn? expected) => Assert.Equal(expected, FileListLayout.ParseColumn(name));

    [Fact]
    public void VisibleSetAlwaysContainsNameAndFallsBackToTheDefaults()
    {
        Assert.Equal(FileListModel.DefaultColumns.OrderBy(c => c), FileListLayout.VisibleSet(null).OrderBy(c => c));

        var set = FileListLayout.VisibleSet(["Year", "Bogus"]);
        Assert.Contains(FileListColumn.Name, set);
        Assert.Contains(FileListColumn.Year, set);
        Assert.Equal(2, set.Count);

        Assert.Equal([FileListColumn.Name], FileListLayout.VisibleSet([]));
    }

    [Fact]
    public void MoveTakesThePlaceOfTheTargetInBothDirections()
    {
        List<FileListColumn> order = [FileListColumn.Name, FileListColumn.Format, FileListColumn.Size, FileListColumn.Modified];

        Assert.Equal([FileListColumn.Name, FileListColumn.Size, FileListColumn.Modified, FileListColumn.Format],
            FileListLayout.Move(order, FileListColumn.Format, FileListColumn.Modified));
        Assert.Equal([FileListColumn.Name, FileListColumn.Modified, FileListColumn.Format, FileListColumn.Size],
            FileListLayout.Move(order, FileListColumn.Modified, FileListColumn.Format));
    }

    [Fact]
    public void MoveNeverMovesNameOrOntoName()
    {
        List<FileListColumn> order = [FileListColumn.Name, FileListColumn.Format, FileListColumn.Size];

        Assert.Equal(order, FileListLayout.Move(order, FileListColumn.Name, FileListColumn.Size));
        Assert.Equal(order, FileListLayout.Move(order, FileListColumn.Size, FileListColumn.Name));
        Assert.Equal(order, FileListLayout.Move(order, FileListColumn.Size, FileListColumn.Size));
        Assert.Equal(order, FileListLayout.Move(order, FileListColumn.Year, FileListColumn.Size)); // not in the list
    }
}

/// <summary>Cover/page viewer with the fixed preview height (plan 08 8.3).</summary>
public sealed class CoverViewerFixedHeightTests : EditorUiTestBase
{
    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<LayoutController>();

    private LayoutController Layout => Services.GetRequiredService<LayoutController>();

    private async Task<IRenderedComponent<CoverViewer>> RenderAsync(int pages = 3)
    {
        var md = new ComicBaeqqer.Core.Metadata.GenericMetadata { Series = "S" };
        for (var i = 0; i < pages; i++)
        {
            md.Pages.Add(new ComicBaeqqer.Core.Metadata.PageInfo { ArchiveIndex = i, DisplayIndex = i, Filename = $"{i}.png" });
        }

        md.PageCount = pages;
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromResult(new ComicBaeqqer.Tagging.Services.LocalMetadataResult { Path = "p", Metadata = md }));
        await SelectAsync();
        return Render<CoverViewer>();
    }

    private static string Src(IRenderedComponent<CoverViewer> cut) => cut.Find("[data-testid='cover-img']").GetAttribute("src")!;

    [Fact]
    public async Task TheFrameHasTheDefaultFixedHeightAndASplitter()
    {
        var cut = await RenderAsync();

        var frame = cut.Find("[data-testid='cover-frame']");
        Assert.Contains("cb-cover-fixed", frame.ClassName);
        Assert.Equal("height:var(--cb-preview,400px)", frame.GetAttribute("style"));
        Assert.NotNull(cut.Find("[data-testid='splitter-preview']"));
        Assert.Equal("horizontal", cut.Find("[data-testid='splitter-preview']").GetAttribute("aria-orientation"));
        Assert.Equal("400", cut.Find("[data-testid='cover-height-slider']").GetAttribute("value"));
        Assert.Equal("400", cut.Find("[data-testid='cover-height-input']").GetAttribute("value"));
    }

    [Fact]
    public async Task TheFrameHeightIsTheSameForEveryFile()
    {
        var cut = await RenderAsync();
        var first = cut.Find("[data-testid='cover-frame']").GetAttribute("style");

        cut.Find("[data-testid='cover-next']").Click();

        Assert.Equal(first, cut.Find("[data-testid='cover-frame']").GetAttribute("style")); // editor below never moves
    }

    [Fact]
    public async Task ASliderChangeStoresTheHeightAndRequestsAFittingImage()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='cover-height-slider']").Change("600");

        Assert.Equal(600, Layout.State.PreviewHeight);
        Assert.Equal("/api/thumb?root=Test&path=a.cbz&h=600", Src(cut));
        Assert.Equal("height:var(--cb-preview,600px)", cut.Find("[data-testid='cover-frame']").GetAttribute("style"));
        cut.Find("[data-testid='cover-next']").Click();
        Assert.Equal("/api/page?root=Test&path=a.cbz&index=0&w=840", Src(cut));
    }

    [Theory]
    [InlineData("50", 150)]
    [InlineData("2000", 900)]
    [InlineData(" 275 ", 275)]
    public async Task TheNumberFieldIsClamped(string typed, int expected)
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='cover-height-input']").Change(typed);

        Assert.Equal(expected, Layout.State.PreviewHeight);
    }

    [Fact]
    public async Task AnInvalidNumberKeepsTheStoredHeight()
    {
        var cut = await RenderAsync();
        Layout.SetPreviewHeight(500);
        cut.Render();

        cut.Find("[data-testid='cover-height-input']").Change("abc");

        Assert.Equal(500, Layout.State.PreviewHeight);
        Assert.Equal("500", cut.Find("[data-testid='cover-height-input']").GetAttribute("value"));
    }

    [Fact]
    public async Task PlusAndMinusKeysChangeTheHeightWithinTheLimits()
    {
        var cut = await RenderAsync();
        var frame = cut.Find("[data-testid='cover-frame']");

        frame.KeyDown(new KeyboardEventArgs { Key = "+" });
        Assert.Equal(450, Layout.State.PreviewHeight);
        frame = cut.Find("[data-testid='cover-frame']");
        frame.KeyDown(new KeyboardEventArgs { Key = "-" });
        frame.KeyDown(new KeyboardEventArgs { Key = "-" });
        Assert.Equal(350, Layout.State.PreviewHeight);

        for (var i = 0; i < 30; i++)
        {
            cut.Find("[data-testid='cover-frame']").KeyDown(new KeyboardEventArgs { Key = "-" });
        }

        Assert.Equal(150, Layout.State.PreviewHeight);
        for (var i = 0; i < 40; i++)
        {
            cut.Find("[data-testid='cover-frame']").KeyDown(new KeyboardEventArgs { Key = "+" });
        }

        Assert.Equal(900, Layout.State.PreviewHeight);
    }

    [Fact]
    public async Task OtherKeysAndModifiedKeysDoNothing()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='cover-frame']").KeyDown(new KeyboardEventArgs { Key = "a" });
        cut.Find("[data-testid='cover-frame']").KeyDown(new KeyboardEventArgs { Key = "+", CtrlKey = true });

        Assert.Equal(400, Layout.State.PreviewHeight);
    }

    [Fact]
    public async Task FitToColumnRestoresTheFormerBehaviour()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='cover-fit']").Change(true);

        Assert.True(Layout.State.PreviewFit);
        Assert.Equal("/api/thumb?root=Test&path=a.cbz&w=400", Src(cut));
        var frame = cut.Find("[data-testid='cover-frame']");
        Assert.DoesNotContain("cb-cover-fixed", frame.ClassName);
        Assert.Null(frame.GetAttribute("style"));
        Assert.Empty(cut.FindAll("[data-testid='splitter-preview']"));
        Assert.Empty(cut.FindAll("[data-testid='cover-height-slider']"));
        cut.Find("[data-testid='cover-next']").Click();
        Assert.Equal("/api/page?root=Test&path=a.cbz&index=0&w=800", Src(cut));

        frame.KeyDown(new KeyboardEventArgs { Key = "+" }); // no effect in fit mode
        Assert.Equal(400, Layout.State.PreviewHeight);

        cut.Find("[data-testid='cover-fit']").Change(false);
        Assert.NotEmpty(cut.FindAll("[data-testid='splitter-preview']"));
    }

    [Fact]
    public async Task AStoredHeightIsAppliedAtOnce()
    {
        Layout.SetPreviewHeight(720);

        var cut = await RenderAsync();

        Assert.Equal("height:var(--cb-preview,720px)", cut.Find("[data-testid='cover-frame']").GetAttribute("style"));
        Assert.Equal("/api/thumb?root=Test&path=a.cbz&h=720", Src(cut));
    }

    [Fact]
    public async Task ASplitterCommitStoresTheHeight()
    {
        var cut = await RenderAsync();
        var splitter = cut.FindComponent<Splitter>();

        await cut.InvokeAsync(() => splitter.Instance.OnCommit(655));

        Assert.Equal(655, Layout.State.PreviewHeight);
        Assert.Contains("655px", cut.Find("[data-testid='cover-frame']").GetAttribute("style"));
    }

    [Fact]
    public async Task ASplitterCommitIsClampedToTheLimits()
    {
        var cut = await RenderAsync();
        var splitter = cut.FindComponent<Splitter>();

        await cut.InvokeAsync(() => splitter.Instance.OnCommit(5000));

        Assert.Equal(900, Layout.State.PreviewHeight);
    }

    [Fact]
    public async Task ChangesFromElsewhereRerenderTheViewer()
    {
        var cut = await RenderAsync();

        Layout.SetPreviewHeight(800);

        cut.WaitForAssertion(() => Assert.Equal("/api/thumb?root=Test&path=a.cbz&h=800", Src(cut)));
    }
}

/// <summary>File list persistence: sort, columns, widths, order, tile size (plan 08 8.5).</summary>
public sealed class FileListPersistenceTests : ExplorerComponentTestBase
{
    public FileListPersistenceTests() => Services.AddSingleton<LayoutController>();

    private LayoutController Layout => Services.GetRequiredService<LayoutController>();

    private void Files(params string[] names)
    {
        var set = new FakeFileSet { Entries = [.. names.Select(n => FakeFileSet.File(n))] };
        Workspace.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }

    private static string[] Keys(IRenderedComponent<FileList> cut) => [.. cut.FindAll(".cb-row").Select(r => r.GetAttribute("data-key")!)];

    [Fact]
    public void AStoredSortIsAppliedOnFirstRender()
    {
        Files("a.cbz", "b.cbz", "c.cbz");
        Layout.SetSort("Name", true);

        var cut = RenderWithProviders<FileList>();

        Assert.Equal(["Test:/c.cbz", "Test:/b.cbz", "Test:/a.cbz"], Keys(cut));
        Assert.Equal("descending", cut.Find("button.cb-header[data-column='Name']").GetAttribute("aria-sort"));
    }

    [Fact]
    public void ClickingAHeaderStoresTheSort()
    {
        Files("a.cbz", "b.cbz");
        var cut = RenderWithProviders<FileList>();

        cut.Find("button.cb-header[data-column='Name']").Click(); // Name is the default sort: the first click reverses it

        Assert.Equal("Name", Layout.State.SortColumn);
        Assert.True(Layout.State.SortDescending);
        cut.Find("button.cb-header[data-column='Name']").Click();
        Assert.False(Layout.State.SortDescending);
        cut.Find("button.cb-header[data-column='Format']").Click();
        Assert.Equal("Format", Layout.State.SortColumn);
        Assert.False(Layout.State.SortDescending);
        cut.Find("button.cb-header[data-column='Format']").Click();
        Assert.True(Layout.State.SortDescending);
    }

    [Fact]
    public void ASortChangedElsewhereIsFollowed()
    {
        Files("a.cbz", "b.cbz");
        var cut = RenderWithProviders<FileList>();
        Assert.Equal(["Test:/a.cbz", "Test:/b.cbz"], Keys(cut));

        Layout.SetSort("Name", true);

        cut.WaitForAssertion(() => Assert.Equal(["Test:/b.cbz", "Test:/a.cbz"], Keys(cut)));
    }

    [Fact]
    public void ResettingTheLayoutRestoresTheDefaultSort()
    {
        Files("a.cbz", "b.cbz");
        Layout.SetSort("Name", true);
        var cut = RenderWithProviders<FileList>();
        Assert.Equal(["Test:/b.cbz", "Test:/a.cbz"], Keys(cut));

        cut.InvokeAsync(() => Layout.ResetAsync(Xunit.TestContext.Current.CancellationToken));

        cut.WaitForAssertion(() => Assert.Equal(["Test:/a.cbz", "Test:/b.cbz"], Keys(cut)));
    }

    [Fact]
    public void AnUnknownStoredSortColumnFallsBackToName()
    {
        Files("b.cbz", "a.cbz");
        Layout.Update(s => s with { SortColumn = "Gone" });

        var cut = RenderWithProviders<FileList>();

        Assert.Equal(["Test:/a.cbz", "Test:/b.cbz"], Keys(cut));
    }

    [Fact]
    public void TogglingAColumnStoresTheVisibleSet()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();
        Assert.NotEmpty(cut.FindAll("button.cb-header[data-column='Format']"));

        cut.FindAll(".cb-colmenu-body label").First(l => l.TextContent.Contains("Format")).QuerySelector("input")!.Change(false);

        Assert.DoesNotContain("Format", Layout.State.VisibleColumns!);
        Assert.Contains("Name", Layout.State.VisibleColumns!);
        Assert.Empty(cut.FindAll("button.cb-header[data-column='Format']"));
    }

    [Fact]
    public void StoredVisibleColumnsAndOrderAreApplied()
    {
        Files("a.cbz");
        Layout.SetColumns(["Name", "Year", "Size"], ["Name", "Year", "Size"]);

        var cut = RenderWithProviders<FileList>();

        var headers = cut.FindAll("button.cb-header").Select(h => h.GetAttribute("data-column")).ToArray();
        Assert.Equal(["Name", "Year", "Size"], headers);
    }

    [Fact]
    public void StoredWidthsGoIntoTheGridTemplate()
    {
        Files("a.cbz");
        Layout.SetColumnWidth("Size", 123);

        var cut = RenderWithProviders<FileList>();

        var style = cut.Find(".cb-list-header").GetAttribute("style")!;
        Assert.Contains("var(--cb-col-Size,123px)", style);
        Assert.Contains("var(--cb-col-Format,80px)", style); // default of a column without a stored width
        Assert.Contains("var(--cb-col-Name,minmax(160px, 3fr))", style);
    }

    [Fact]
    public void RowsUseTheSameTemplateAsTheHeader()
    {
        Files("a.cbz");
        Layout.SetColumnWidth("Size", 123);

        var cut = RenderWithProviders<FileList>();

        Assert.Equal(cut.Find(".cb-list-header").GetAttribute("style"), cut.Find(".cb-row").GetAttribute("style")!.Replace("; height:32px", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AResizeFromTheModuleStoresTheWidthAndZeroResetsIt()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();

        await cut.InvokeAsync(() => cut.Instance.OnColumnResizedAsync("Size", 150));
        Assert.Equal(150, Layout.State.ColumnWidths["Size"]);
        Assert.Contains("var(--cb-col-Size,150px)", cut.Find(".cb-list-header").GetAttribute("style"));

        await cut.InvokeAsync(() => cut.Instance.OnColumnResizedAsync("Size", 0));
        Assert.False(Layout.State.ColumnWidths.ContainsKey("Size"));

        await cut.InvokeAsync(() => cut.Instance.OnColumnResizedAsync("Bogus", 150)); // ignored
        Assert.Empty(Layout.State.ColumnWidths);
    }

    [Fact]
    public async Task AWidthFromTheModuleIsClampedByTheController()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();

        await cut.InvokeAsync(() => cut.Instance.OnColumnResizedAsync("Size", 99999));

        Assert.Equal(LayoutLimits.ColumnMax, Layout.State.ColumnWidths["Size"]);
    }

    [Fact]
    public void DraggingAHeaderOntoAnotherMovesTheColumn()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();

        cut.Find("button.cb-header[data-column='Series']").DragStart();
        cut.Find("[data-headcell='Format']").Drop();

        var order = Layout.State.ColumnOrder!.ToList();
        Assert.Equal("Name", order[0]);
        Assert.True(order.IndexOf("Series") < order.IndexOf("Format"));
        var headers = cut.FindAll("button.cb-header").Select(h => h.GetAttribute("data-column")).ToList();
        Assert.True(headers.IndexOf("Series") < headers.IndexOf("Format"));
        Assert.Equal("Name", headers[0]);
    }

    [Fact]
    public void TheNameColumnCannotBeDraggedOrReplaced()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();
        Assert.Equal("false", cut.Find("button.cb-header[data-column='Name']").GetAttribute("draggable"));

        cut.Find("button.cb-header[data-column='Series']").DragStart();
        cut.Find("[data-headcell='Name']").Drop();

        Assert.Null(Layout.State.ColumnOrder);
    }

    [Fact]
    public void ADropWithoutADragDoesNothing()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();

        cut.Find("[data-headcell='Format']").Drop();

        Assert.Null(Layout.State.ColumnOrder);
    }

    [Fact]
    public void EveryHeaderHasAResizeHandle()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>();

        var headers = cut.FindAll("button.cb-header").Count;
        Assert.Equal(headers, cut.FindAll(".cb-colresize").Count);
    }

    [Fact]
    public void TileSizeSetsTheCssVariableAndTheRequestedThumbnailHeight()
    {
        Files("a.cbz");
        Layout.SetTileSize(240);

        var cut = RenderWithProviders<FileList>(p => p.Add(c => c.View, FileListView.Tiles));

        Assert.Contains("--cb-tile:240px", cut.Find("[data-testid='tiles']").GetAttribute("style"));
        Assert.Equal("/api/thumb?root=Test&path=a.cbz&h=240", cut.Find("[data-testid='tile-img']").GetAttribute("src"));
    }

    [Fact]
    public void ChangingTheTileSizeRerendersTheTiles()
    {
        Files("a.cbz");
        var cut = RenderWithProviders<FileList>(p => p.Add(c => c.View, FileListView.Tiles));

        Layout.SetTileSize(300);

        cut.WaitForAssertion(() => Assert.Contains("--cb-tile:300px", cut.Find("[data-testid='tiles']").GetAttribute("style")));
    }
}

/// <summary>Dialog size memory.</summary>
public sealed class DialogSizeMemoryTests : ExplorerComponentTestBase
{
    public DialogSizeMemoryTests() => Services.AddSingleton<LayoutController>();

    [Fact]
    public async Task ResizedStoresTheSizeUnderTheKey()
    {
        var cut = Render<DialogSizeMemory>(p => p.Add(c => c.Key, "online-search"));

        await cut.InvokeAsync(() => cut.Instance.OnResized(900, 650));

        var layout = Services.GetRequiredService<LayoutController>();
        Assert.Equal(new DialogSize(900, 650), layout.State.DialogSizes["online-search"]);
        Assert.Equal(new DialogSize(900, 650), cut.Instance.Stored);
    }

    [Fact]
    public async Task SizesAreClampedAndKeysAreIndependent()
    {
        var a = Render<DialogSizeMemory>(p => p.Add(c => c.Key, "a"));
        var b = Render<DialogSizeMemory>(p => p.Add(c => c.Key, "b"));

        await a.InvokeAsync(() => a.Instance.OnResized(10, 99999));
        await b.InvokeAsync(() => b.Instance.OnResized(800, 600));

        Assert.Equal(new DialogSize(LayoutLimits.DialogMin, LayoutLimits.DialogMax), a.Instance.Stored);
        Assert.Equal(new DialogSize(800, 600), b.Instance.Stored);
    }

    [Fact]
    public void ARenderWithoutAKnownSizeHasNothingStored()
    {
        var cut = Render<DialogSizeMemory>(p => p.Add(c => c.Key, "fresh"));

        Assert.Null(cut.Instance.Stored);
        Assert.Equal("fresh", cut.Find("[data-testid='dialog-size']").GetAttribute("data-dialog-key"));
    }
}

/// <summary>/api/thumb with a display height (plan 08 8.3).</summary>
public sealed class ThumbHeightEndpointTests : HostTestBase
{
    private readonly IThumbnailService _thumbs = Substitute.For<IThumbnailService>();

    private WebApplicationFactory<Program> Factory() => CreateFactory(s =>
    {
        s.RemoveAll<IThumbnailService>();
        s.AddSingleton(_thumbs);
    });

    private async Task<HttpStatusCode> GetAsync(string query)
    {
        TestArchives.CreateCbz(Path.Combine(RootDirectory, "a.cbz"));
        _thumbs.GetCoverAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(TestArchives.Page(1), "image/png", "e", null)));
        await using var factory = Factory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/thumb?root=Test&path=a.cbz" + query, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task HeightIsTranslatedIntoAWidthForTheService()
    {
        Assert.Equal(HttpStatusCode.OK, await GetAsync("&h=400"));

        await _thumbs.Received(1).GetCoverAsync(Path.Combine(RootDirectory, "a.cbz"), 300, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnExplicitWidthWinsOverTheHeight()
    {
        Assert.Equal(HttpStatusCode.OK, await GetAsync("&w=250&h=400"));

        await _thumbs.Received(1).GetCoverAsync(Path.Combine(RootDirectory, "a.cbz"), 250, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("&h=0")]
    [InlineData("&h=-5")]
    [InlineData("")]
    public async Task NoUsableSizeMeansTheFullCover(string query)
    {
        Assert.Equal(HttpStatusCode.OK, await GetAsync(query));

        await _thumbs.Received(1).GetCoverAsync(Path.Combine(RootDirectory, "a.cbz"), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AHugeHeightIsLimited()
    {
        Assert.Equal(HttpStatusCode.OK, await GetAsync("&h=2000000000"));

        await _thumbs.Received(1).GetCoverAsync(Path.Combine(RootDirectory, "a.cbz"), 4096, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ADeniedPathStaysDeniedWithAHeight()
    {
        _thumbs.GetCoverAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(TestArchives.Page(1), "image/png", "e", null)));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/thumb?root=Test&path=..%2Fx.cbz&h=300", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await _thumbs.DidNotReceiveWithAnyArgs().GetCoverAsync(default!, default, Ct);
    }
}
