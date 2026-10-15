using System.Text.Json;
using Bunit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components.Web;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Pure page list logic with the spec vectors (spec 08 §5.2, §5.3; gui-main-page-entry-text.json, gui-main-page-move.json).</summary>
public sealed class PageListLogicTests
{
    private static PageInfo Page(int index, string type = "", string bookmark = "", bool? doublePage = null, string? filename = null) =>
        new() { ArchiveIndex = index, DisplayIndex = index, Type = type, Bookmark = bookmark, DoublePage = doublePage, Filename = filename ?? $"{index + 1:000}.jpg" };

    [Fact]
    public void EntryTextVectors()
    {
        using var doc = TestData.ReadJson("gui-main-page-entry-text.json");
        var count = 0;
        foreach (var vector in doc.RootElement.EnumerateArray())
        {
            var page = new PageInfo
            {
                ArchiveIndex = vector.GetProperty("archiveIndex").GetInt32(),
                Type = vector.GetProperty("type").GetString() ?? "",
                DoublePage = vector.GetProperty("doublePage").ValueKind == JsonValueKind.Null ? null : vector.GetProperty("doublePage").GetBoolean(),
                Bookmark = vector.GetProperty("bookmark").GetString() ?? "",
            };

            Assert.Equal(vector.GetProperty("expectedText").GetString(), PageListLogic.EntryText(page));
            count++;
        }

        Assert.True(count >= 10);
    }

    [Fact]
    public void LowerCaseTypeDoesNotCrash_GM31()
    {
        Assert.Equal("6 (Front Cover)", PageListLogic.EntryText(Page(5, "frontcover")));
        Assert.Equal("1 (Advertisement)", PageListLogic.EntryText(Page(0, "Advertisment")));
        Assert.Equal("2 (Unknown: Splash)", PageListLogic.EntryText(Page(1, "Splash")));
    }

    [Fact]
    public void MoveVectors()
    {
        using var doc = TestData.ReadJson("gui-main-page-move.json");
        var count = 0;
        foreach (var vector in doc.RootElement.EnumerateArray())
        {
            var size = vector.GetProperty("count").GetInt32();
            var selected = vector.GetProperty("selectedRows").EnumerateArray().Select(e => e.GetInt32()).ToList();
            var movement = vector.GetProperty("movement").GetInt32();
            var list = Enumerable.Range(0, size).Select(i => "p" + i).ToList();

            var move = PageListLogic.Move(list, selected, movement);

            var expectedPairs = vector.GetProperty("expectedPairs_newOld").EnumerateArray().Select(p => (p[0].GetInt32(), p[1].GetInt32())).ToList();
            Assert.Equal(expectedPairs, move.Pairs.Select(p => (p.New, p.Old)).ToList());
            Assert.Equal(vector.GetProperty("expectedOrderAfter").EnumerateArray().Select(e => e.GetString()!).ToList(), list);
            Assert.Equal(vector.GetProperty("expectedSelectedRowsAfter").EnumerateArray().Select(e => e.GetInt32()).ToList(), move.SelectedRows);
            Assert.Equal(vector.GetProperty("expectedSelectionRanges").EnumerateArray().Select(r => (r[0].GetInt32(), r[1].GetInt32())).ToList(), move.Ranges);
            count++;
        }

        Assert.Equal(19, count);
    }

    [Fact]
    public void MovingWithoutASelectionIsANoOp_GM34()
    {
        var list = new List<string> { "a", "b", "c" };

        var move = PageListLogic.Move(list, [], -1);

        Assert.Empty(move.Pairs);
        Assert.Empty(move.SelectedRows);
        Assert.Empty(move.Ranges);
        Assert.Equal(["a", "b", "c"], list);
    }

    [Fact]
    public void OutOfRangeSelectionRowsAreIgnored()
    {
        Assert.Empty(PageListLogic.GetNewIndexes(3, [-1, 7], 1));
        Assert.Empty(PageListLogic.GetNewIndexes(0, [0], 1));
    }

    [Theory]
    [InlineData("f", PageType.FrontCover)]
    [InlineData("F", PageType.FrontCover)]
    [InlineData("i", PageType.InnerCover)]
    [InlineData("a", PageType.Advertisement)]
    [InlineData("r", PageType.Roundup)]
    [InlineData("s", PageType.Story)]
    [InlineData("e", PageType.Editorial)]
    [InlineData("l", PageType.Letters)]
    [InlineData("p", PageType.Preview)]
    [InlineData("b", PageType.BackCover)]
    [InlineData("o", PageType.Other)]
    [InlineData("x", PageType.Deleted)]
    [InlineData("0", "")]
    [InlineData("z", null)]
    [InlineData("", null)]
    [InlineData("Enter", null)]
    public void HotkeysMapToTheTypesOfTheDropDown(string key, string? expected) =>
        Assert.Equal(expected, PageListLogic.TypeForHotkey(key));

    [Fact]
    public void DropDownOrderAndLabelsFollowTheSpec()
    {
        var options = PageListLogic.TypeOptions;

        Assert.Equal(12, options.Count);
        Assert.Equal("", options[0].Value);
        Assert.Equal("Front Cover (Alt+F)", options[1].Label);
        Assert.Equal("Story (Alt+S)", options.Single(o => o.Value == PageType.Story).Label);
        Assert.Equal("Deleted (Alt+X)", options[^1].Label);
    }

    [Fact]
    public void FirstFrontCoverIsTheFirstFrontCoverRowElseRowZeroElseZero()
    {
        Assert.Equal(0, PageListLogic.FirstFrontCover([]));
        Assert.Equal(3, PageListLogic.FirstFrontCover([Page(3), Page(1)]));
        Assert.Equal(1, PageListLogic.FirstFrontCover([Page(3), Page(1, "FrontCover"), Page(2, "frontcover")]));
    }

    private static List<PageInfo> ScannerList() =>
        [.. Enumerable.Range(0, 21).Select(i => Page(i, filename: i == 20 ? "zz_scanner.jpg" : $"{i + 1:00}.jpg"))];

    [Fact]
    public void ScannerPageIsFoundByArchiveIndexNotByRow_GM35()
    {
        var pages = ScannerList();
        pages.Reverse(); // the list is shown in a different order than the archive

        Assert.Equal(20, PageListLogic.ScannerPageArchiveIndex(pages));
        Assert.Null(PageListLogic.ScannerPageArchiveIndex(pages.Take(4)));
    }

    [Fact]
    public void DisplayOrderIsStableAndClonesThePages()
    {
        var a = Page(0);
        a.DisplayIndex = 1;
        var b = Page(1);
        b.DisplayIndex = 0;
        var c = Page(2);
        c.DisplayIndex = 0;

        var ordered = PageListLogic.DisplayOrder([a, b, c]);

        Assert.Equal([1, 2, 0], ordered.Select(p => p.ArchiveIndex));
        Assert.NotSame(b, ordered[0]);
        Assert.Equal([0, 1, 2], PageListLogic.ToPageList(ordered).Select(p => p.DisplayIndex));
    }
}

/// <summary>State of the page list (spec 08 §5.3, §5.4; GM-32 .. GM-36).</summary>
public sealed class PageListModelTests
{
    private static PageListModel Model(int count = 6, Action<PageInfo>? tweak = null)
    {
        var model = new PageListModel();
        model.Load(Enumerable.Range(0, count).Select(i =>
        {
            var page = new PageInfo { ArchiveIndex = i, DisplayIndex = i, Filename = $"{i + 1:000}.jpg", Type = i == 0 ? PageType.FrontCover : PageType.Story };
            tweak?.Invoke(page);
            return page;
        }));
        return model;
    }

    [Fact]
    public void LoadSelectsRowZero()
    {
        var model = Model();

        Assert.Equal(0, model.Current);
        Assert.Equal([0], model.SelectedRows);
    }

    [Fact]
    public void EmptyListHasNoCurrentPageAndEveryOperationIsHarmless_GM32_GM34()
    {
        var model = new PageListModel();
        model.Load([]);

        Assert.Null(model.CurrentPage);
        Assert.Equal(-1, model.Current);
        Assert.Null(model.MoveSelection(1));
        Assert.False(model.SetTypeOfSelection("Story"));
        Assert.False(model.SetBookmarkOfCurrent("x"));
        Assert.Null(model.IdentifyScannerPage());
        model.MoveCursor(1, false);
        model.SelectAll();
        Assert.Equal(0, model.FirstFrontCover);
    }

    [Fact]
    public void TypeIsAppliedToAllSelectedPagesEvenIfTheCurrentOneAlreadyHasIt_GM33()
    {
        var model = Model();
        model.Select(1, false, false);
        model.Select(4, false, true); // rows 1..4, current = 4 (already Story)

        var changed = model.SetTypeOfSelection(PageType.Story);

        Assert.False(changed); // all already Story
        model.Rows[2].Type = PageType.Other;
        Assert.True(model.SetTypeOfSelection(PageType.Story));
        Assert.All(model.Rows.Skip(1).Take(4), p => Assert.Equal(PageType.Story, p.Type));
        Assert.Equal(PageType.FrontCover, model.Rows[0].Type);
    }

    [Fact]
    public void TypeIsCanonicalised()
    {
        var model = Model();

        model.SetTypeOfSelection("backcover");

        Assert.Equal(PageType.BackCover, model.Rows[0].Type);
    }

    [Fact]
    public void ClickSelectionSupportsCtrlAndShift()
    {
        var model = Model();

        model.Select(2, false, false);
        model.Select(4, true, false);
        Assert.Equal([2, 4], model.SelectedRows);
        model.Select(2, true, false);
        Assert.Equal([4], model.SelectedRows);
        model.Select(4, false, false);
        model.Select(1, false, true); // range from the anchor (4)
        Assert.Equal([1, 2, 3, 4], model.SelectedRows);
        model.Select(99, false, false); // ignored
        Assert.Equal([1, 2, 3, 4], model.SelectedRows);
    }

    [Fact]
    public void KeyboardCursorClampsAndExtends()
    {
        var model = Model(3);

        model.MoveCursor(-1, false);
        Assert.Equal(0, model.Current);
        model.MoveCursor(1, true);
        model.MoveCursor(1, true);
        model.MoveCursor(1, true);
        Assert.Equal(2, model.Current);
        Assert.Equal([0, 1, 2], model.SelectedRows);
    }

    [Fact]
    public void DoublePageStateIsTriState()
    {
        var model = Model();
        model.SelectAll();
        Assert.Equal(DoublePageState.None, model.DoubleState);

        model.Select(1, false, false);
        Assert.True(model.SetDoublePageOfSelection(true));
        Assert.Equal(DoublePageState.All, model.DoubleState);
        model.Select(2, true, false);
        Assert.Equal(DoublePageState.Mixed, model.DoubleState);
        Assert.True(model.SetDoublePageOfSelection(true));
        Assert.False(model.SetDoublePageOfSelection(true));
        Assert.Equal(DoublePageState.All, model.DoubleState);
    }

    [Fact]
    public void BookmarkAppliesToTheCurrentPageOnlyAndIsTrimmed()
    {
        var model = Model();
        model.Select(1, false, false);
        model.Select(3, true, false);

        Assert.True(model.SetBookmarkOfCurrent("  Chapter 1 "));

        Assert.Equal("Chapter 1", model.Rows[3].Bookmark);
        Assert.Equal("", model.Rows[1].Bookmark);
        Assert.False(model.SetBookmarkOfCurrent("Chapter 1")); // unchanged
        Assert.True(model.SetBookmarkOfCurrent("   ")); // cleared
        Assert.Equal("", model.Rows[3].Bookmark);
    }

    [Fact]
    public void MovingKeepsTheCurrentPageWithItsRowAndTheSelection()
    {
        var model = Model();
        model.Select(2, false, false);
        model.Select(3, false, true);

        var move = model.MoveSelection(-1);

        Assert.NotNull(move);
        Assert.Equal([1, 2], model.SelectedRows);
        Assert.Equal(2, model.Current); // the current page (archive index 3) moved from row 3 to row 2
        Assert.Equal([0, 2, 3, 1, 4, 5], model.Rows.Select(p => p.ArchiveIndex));
        Assert.Equal([0, 1, 2, 3, 4, 5], model.ToPageList().Select(p => p.DisplayIndex));
    }

    [Fact]
    public void MovingTheFirstRowUpChangesNothing()
    {
        var model = Model();

        var move = model.MoveSelection(-1);

        Assert.NotNull(move);
        Assert.All(move.Pairs, p => Assert.Equal(p.New, p.Old));
        Assert.Equal([0, 1, 2, 3, 4, 5], model.Rows.Select(p => p.ArchiveIndex));
    }

    [Fact]
    public void DragMovesASingleRow()
    {
        var model = Model();

        Assert.True(model.MoveRow(0, 3));
        Assert.False(model.MoveRow(3, 3));
        Assert.False(model.MoveRow(-1, 3));
        Assert.False(model.MoveRow(0, 9));

        Assert.Equal([1, 2, 3, 0, 4, 5], model.Rows.Select(p => p.ArchiveIndex));
        Assert.Equal(3, model.Current);
    }

    [Fact]
    public void ScannerPageIsMarkedDeletedByArchiveIndex_GM35()
    {
        var model = new PageListModel();
        model.Load(ScannerPages());
        model.MoveRow(20, 0); // the scanner page is now the first row

        var page = model.IdentifyScannerPage();

        Assert.NotNull(page);
        Assert.Equal(20, page.ArchiveIndex);
        Assert.Equal(PageType.Deleted, model.Rows[0].Type);
        Assert.Equal(PageType.Story, model.Rows[1].Type);
    }

    [Fact]
    public void NoScannerPageCandidateMarksNothing()
    {
        var model = Model(3);

        Assert.Null(model.IdentifyScannerPage());
        Assert.All(model.Rows.Skip(1), p => Assert.Equal(PageType.Story, p.Type));
    }

    internal static List<PageInfo> ScannerPages() =>
        [.. Enumerable.Range(0, 21).Select(i => new PageInfo { ArchiveIndex = i, DisplayIndex = i, Type = PageType.Story, Filename = i == 20 ? "zz_scanner.jpg" : $"{i + 1:00}.jpg" })];

    [Fact]
    public void SameAsComparesValuesInDisplayOrder()
    {
        var model = Model();
        var copy = model.ToPageList();

        Assert.True(model.SameAs(copy));
        copy[2].Bookmark = "x";
        Assert.False(model.SameAs(copy));
        Assert.False(model.SameAs(copy.Take(3)));
    }
}

/// <summary>The page list tab (spec 08 §5): selection, type per selection, reordering, tri-state double page, hotkeys, dirty (bUnit).</summary>
public sealed class PageListEditorComponentTests : EditorUiTestBase
{
    private static GenericMetadata WithPages(int count = 6)
    {
        var md = Loaded();
        for (var i = 0; i < count; i++)
        {
            md.Pages.Add(new PageInfo { ArchiveIndex = i, DisplayIndex = i, Filename = $"{i + 1:000}.jpg", Type = i == 0 ? PageType.FrontCover : PageType.Story });
        }

        md.PageCount = count;
        return md;
    }

    private async Task<IRenderedComponent<PageListEditor>> RenderAsync(GenericMetadata? md = null, IReadOnlyList<string>? writeFormats = null)
    {
        var loaded = md ?? WithPages();
        Tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new LocalMetadataResult { Path = call.ArgAt<string>(0), Metadata = loaded.Clone() }));
        await SelectAsync();
        if (writeFormats is not null)
        {
            Workspace.SetWriteFormats(writeFormats);
        }

        return Render<PageListEditor>();
    }

    private static IReadOnlyList<string> Texts(IRenderedComponent<PageListEditor> cut) =>
        [.. cut.FindAll("[data-testid^='page-text-']").Select(e => e.TextContent.Trim())];

    private static void ClickRow(IRenderedComponent<PageListEditor> cut, int row, bool ctrl = false, bool shift = false) =>
        cut.Find($"[data-testid='page-row-{row}']").Click(new MouseEventArgs { CtrlKey = ctrl, ShiftKey = shift });

    [Fact]
    public async Task RowsShowTheEntryTextAndThumbnails()
    {
        var cut = await RenderAsync();

        Assert.Equal(["1 (Front Cover)", "2 (Story)", "3 (Story)", "4 (Story)", "5 (Story)", "6 (Story)"], Texts(cut));
        Assert.Equal(6, cut.FindAll(".cb-page-thumb").Count);
        Assert.Contains("/api/page?root=Test&path=a.cbz&index=0&w=80", cut.Find(".cb-page-thumb").GetAttribute("src"));
        Assert.Contains("index=0&w=900", cut.Find("[data-testid='page-preview']").GetAttribute("src"));
    }

    [Fact]
    public async Task APageListWithoutEntriesShowsAHint()
    {
        var cut = await RenderAsync(Loaded());

        Assert.Contains("Keine Seiteninformationen", cut.Find("[data-testid='pages-empty']").TextContent);
    }

    [Fact]
    public async Task RowsAreShownInDisplayOrder()
    {
        var md = WithPages(3);
        md.Pages[0].DisplayIndex = 2;
        md.Pages[1].DisplayIndex = 0;
        md.Pages[2].DisplayIndex = 1;
        var cut = await RenderAsync(md);

        Assert.Equal(["2 (Story)", "3 (Story)", "1 (Front Cover)"], Texts(cut));
    }

    [Fact]
    public async Task TypeIsAppliedToAllSelectedPagesAndTheFormBecomesDirty_GM33()
    {
        var cut = await RenderAsync();
        ClickRow(cut, 1);
        ClickRow(cut, 4, shift: true);
        Assert.False(Workspace.IsDirty);

        cut.Find("[data-testid='page-type']").Change(PageType.Other); // the current page (row 4) was already "Story", others too

        Assert.Equal(["1 (Front Cover)", "2 (Other)", "3 (Other)", "4 (Other)", "5 (Other)", "6 (Story)"], Texts(cut));
        Assert.True(Workspace.IsDirty);
        Assert.Equal(PageType.Other, Workspace.EditedMetadata!.Pages[2].Type);
        Assert.Equal(PageType.Story, Workspace.LoadedMetadata!.Pages[2].Type); // the loaded baseline is untouched
    }

    [Fact]
    public async Task ChoosingTheTypeTheCurrentPageAlreadyHasStillChangesTheOtherSelectedPages_GM33()
    {
        var md = WithPages();
        md.Pages[2].Type = PageType.Other;
        var cut = await RenderAsync(md);
        ClickRow(cut, 1);
        ClickRow(cut, 3, shift: true); // current row 3 = Story, row 2 = Other

        cut.Find("[data-testid='page-type']").Change(PageType.Story);

        Assert.Equal("3 (Story)", Texts(cut)[2]);
    }

    [Fact]
    public async Task HotkeyAppliesTheTypeOnlyThroughTheFocusedList_GM30()
    {
        var cut = await RenderAsync();
        ClickRow(cut, 2);

        cut.Find("[data-testid='page-list']").KeyDown(new KeyboardEventArgs { Key = "b", AltKey = true });
        cut.Find("[data-testid='page-list']").KeyDown(new KeyboardEventArgs { Key = "z", AltKey = true }); // unassigned
        cut.Find("[data-testid='page-list']").KeyDown(new KeyboardEventArgs { Key = "i" }); // no Alt

        Assert.Equal("3 (Back Cover)", Texts(cut)[2]);
        Assert.Equal("2 (Story)", Texts(cut)[1]);
    }

    [Fact]
    public async Task ArrowKeysMoveTheCurrentRowAndSelectAllWorks()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='page-list']").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        cut.Find("[data-testid='page-list']").KeyDown(new KeyboardEventArgs { Key = "ArrowDown", ShiftKey = true });

        Assert.Equal(2, cut.FindAll(".cb-page-row.selected").Count);
        cut.Find("[data-testid='page-list']").KeyDown(new KeyboardEventArgs { Key = "a", CtrlKey = true });
        Assert.Equal(6, cut.FindAll(".cb-page-row.selected").Count);
    }

    [Fact]
    public async Task DownButtonMovesTheSelectionAndStoresTheNewOrder()
    {
        var cut = await RenderAsync();
        ClickRow(cut, 0);

        cut.Find("[data-testid='page-down']").Click();

        Assert.Equal("1 (Front Cover)", Texts(cut)[1]);
        Assert.Equal("2 (Story)", Texts(cut)[0]);
        Assert.Equal([1, 0, 2, 3, 4, 5], Workspace.EditedMetadata!.Pages.OrderBy(p => p.DisplayIndex).Select(p => p.ArchiveIndex));
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task UpAtTheTopDoesNothingAndStaysClean()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='page-up']").Click();

        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task DragAndDropReordersARow()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='page-row-0']").DragStart();
        cut.Find("[data-testid='page-row-2']").Drop();

        Assert.Equal(["2 (Story)", "3 (Story)", "1 (Front Cover)", "4 (Story)", "5 (Story)", "6 (Story)"], Texts(cut));
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task WithoutPagesImageIndexInTheWriteFormatsReorderingIsDisabled()
    {
        var cut = await RenderAsync(); // ComicInfo supports it: enabled
        Assert.False(cut.Find("[data-testid='page-down']").HasAttribute("disabled"));
        Assert.Equal("true", cut.Find("[data-testid='page-row-0']").GetAttribute("draggable"));

        Workspace.SetWriteFormats([]); // no write format: nothing is stored

        cut.WaitForAssertion(() =>
        {
            Assert.True(cut.Find("[data-testid='page-down']").HasAttribute("disabled"));
            Assert.Equal("false", cut.Find("[data-testid='page-row-0']").GetAttribute("draggable"));
            Assert.True(cut.Find("[data-testid='page-type']").HasAttribute("disabled"));
            Assert.True(cut.Find("[data-testid='page-bookmark']").HasAttribute("disabled"));
            Assert.True(cut.Find("[data-testid='page-double']").HasAttribute("disabled"));
        });
    }

    [Fact]
    public async Task DropIsIgnoredWhenReorderingIsNotSupported()
    {
        var cut = await RenderAsync(writeFormats: []);

        cut.Find("[data-testid='page-row-0']").DragStart();
        cut.Find("[data-testid='page-row-2']").Drop();

        Assert.False(Workspace.IsDirty);
        Assert.Equal("1 (Front Cover)", Texts(cut)[0]);
    }

    [Fact]
    public async Task DoublePageCheckboxAppliesToTheSelectionAndShowsMixedState()
    {
        var cut = await RenderAsync();
        ClickRow(cut, 1);
        ClickRow(cut, 2, shift: true);

        cut.Find("[data-testid='page-double']").Change(true);

        Assert.Equal(["1 (Front Cover)", "2 (Story) ②", "3 (Story) ②", "4 (Story)", "5 (Story)", "6 (Story)"], Texts(cut));
        Assert.Empty(cut.FindAll("[data-testid='page-double-mixed']"));
        ClickRow(cut, 3, ctrl: true);
        Assert.Single(cut.FindAll("[data-testid='page-double-mixed']"));
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task BookmarkChangeAppliesToTheCurrentPage()
    {
        var cut = await RenderAsync();
        ClickRow(cut, 3);

        cut.Find("[data-testid='page-bookmark']").Change(" Kapitel 2 ");

        Assert.Equal("4 (Story) \U0001F516", Texts(cut)[3]);
        Assert.Equal("Kapitel 2", Workspace.EditedMetadata!.Pages[3].Bookmark);
    }

    [Fact]
    public async Task ScannerPageButtonWithoutAnyCandidateJustSaysSo()
    {
        var cut = await RenderAsync(WithPages(3)); // fewer than 5 pages: no candidate

        cut.Find("[data-testid='page-identify-scanner']").Click();

        Ui.Received().Notify(Arg.Is<string>(s => s.Contains("Scanner")), Arg.Any<NotificationLevel>());
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task ScannerPageIsMarkedDeletedAndTheFormBecomesDirty_GM35_GM36()
    {
        var md = Loaded();
        md.Pages = PageListModelTests.ScannerPages();
        md.PageCount = 21;
        var cut = await RenderAsync(md);
        Assert.False(Workspace.IsDirty);

        cut.Find("[data-testid='page-identify-scanner']").Click();

        Assert.True(Workspace.IsDirty);
        Assert.Equal(PageType.Deleted, Workspace.EditedMetadata!.Pages.Single(p => p.ArchiveIndex == 20).Type);
        Assert.Equal("21 (Deleted)", Texts(cut)[20]);
    }

    [Fact]
    public async Task ModifiedAndFirstFrontCoverCallbacksFire()
    {
        var loaded = WithPages();
        Tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new LocalMetadataResult { Path = call.ArgAt<string>(0), Metadata = loaded.Clone() }));
        await SelectAsync();
        var modified = 0;
        var front = new List<int>();
        var cut = Render<PageListEditor>(p => p
            .Add(c => c.OnModified, () => { modified++; })
            .Add(c => c.OnFirstFrontCoverChanged, i => { front.Add(i); }));
        ClickRow(cut, 2);

        cut.Find("[data-testid='page-type']").Change(PageType.FrontCover); // now row 0 and row 2 are front covers: first stays 0
        ClickRow(cut, 0);
        cut.Find("[data-testid='page-type']").Change(PageType.Story); // row 0 no longer a front cover: first becomes 2

        Assert.Equal(2, modified);
        Assert.Equal([2], front);
    }

    [Fact]
    public async Task BlurIsPersistedAtOnce_GM42()
    {
        var cut = await RenderAsync();

        cut.Find("[data-testid='page-blur']").Change(true);

        await Settings.Received().SaveAsync(Arg.Is<AppSettings>(s => s.General.Blur), Arg.Any<CancellationToken>());
        Assert.Contains("blur", cut.Find("[data-testid='page-preview']").ClassList);
    }

    [Fact]
    public async Task ExternalChangesRebuildTheList()
    {
        var cut = await RenderAsync();
        ClickRow(cut, 3);

        var md = Workspace.EditedMetadata!.Clone();
        md.Pages.RemoveAt(5);
        Workspace.UpdateEditedMetadata(md);

        cut.WaitForAssertion(() => Assert.Equal(5, Texts(cut).Count));
        Assert.Single(cut.FindAll(".cb-page-row.selected")); // spec set_data: row 0 selected again
    }

    [Fact]
    public async Task TheEditedMetadataIsReplacedByACopyNeverMutated()
    {
        var cut = await RenderAsync();
        var before = Workspace.EditedMetadata!;
        var beforePage = before.Pages[1];

        ClickRow(cut, 1);
        cut.Find("[data-testid='page-type']").Change(PageType.Letters);

        Assert.NotSame(before, Workspace.EditedMetadata);
        Assert.Equal(PageType.Story, beforePage.Type);
    }
}
