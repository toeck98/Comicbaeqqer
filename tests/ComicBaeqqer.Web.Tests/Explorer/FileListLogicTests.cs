using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Tests.Explorer;

public sealed class NaturalSortTests
{
    [Theory]
    [InlineData("2", "10", -1)]
    [InlineData("10", "2", 1)]
    [InlineData("Issue 9", "Issue 10", -1)]
    [InlineData("a", "B", -1)]
    [InlineData("X-Men 001.cbz", "X-Men 2.cbz", -1)] // leading zeros ignored: 1 < 2
    [InlineData("1.5", "1.10", -1)]
    [InlineData("abc", "abc", 0)]
    public void ComparesNaturally(string x, string y, int sign) => Assert.Equal(sign, Math.Sign(NaturalSort.Compare(x, y)));

    [Fact]
    public void NullSortsFirstAndOrderIsTotal()
    {
        Assert.True(NaturalSort.Compare(null, "a") < 0);
        Assert.True(NaturalSort.Compare("a", null) > 0);
        Assert.Equal(0, NaturalSort.Compare(null, null));
        // equal numeric value, different text: ordinal fallback keeps the order total
        Assert.NotEqual(0, NaturalSort.Compare("a01", "a1"));
        Assert.Equal(-NaturalSort.Compare("a01", "a1"), NaturalSort.Compare("a1", "a01"));
    }

    [Fact]
    public void SortsRealisticNames()
    {
        var names = new[] { "Batman 10", "Batman 2", "batman 1", "Batman 100", "Batman 21" };
        var sorted = names.OrderBy(n => n, NaturalComparer.Instance).ToArray();
        Assert.Equal(["batman 1", "Batman 2", "Batman 10", "Batman 21", "Batman 100"], sorted);
    }
}

public sealed class SelectionModelTests
{
    private static SelectionModel Model(int count = 10)
    {
        var m = new SelectionModel();
        m.SetOrder([.. Enumerable.Range(0, count).Select(i => "k" + i)]);
        return m;
    }

    [Fact]
    public void PlainClickSelectsOnlyThatRow()
    {
        var m = Model();
        m.Click("k2", false, false);
        m.Click("k5", false, false);
        Assert.Equal(["k5"], m.SelectedKeys);
        Assert.Equal("k5", m.Anchor);
    }

    [Fact]
    public void CtrlClickTogglesAndMovesAnchor()
    {
        var m = Model();
        m.Click("k1", false, false);
        m.Click("k4", true, false);
        Assert.Equal(["k1", "k4"], m.SelectedKeys);
        m.Click("k1", true, false);
        Assert.Equal(["k4"], m.SelectedKeys);
        Assert.Equal("k1", m.Anchor);
    }

    [Fact]
    public void ShiftClickSelectsRangeInBothDirectionsFromAnchor()
    {
        var m = Model();
        m.Click("k3", false, false);
        m.Click("k6", false, true);
        Assert.Equal(["k3", "k4", "k5", "k6"], m.SelectedKeys);
        m.Click("k1", false, true); // anchor stays k3
        Assert.Equal(["k1", "k2", "k3"], m.SelectedKeys);
    }

    [Fact]
    public void CtrlShiftAddsRangeToExistingSelection()
    {
        var m = Model();
        m.Click("k0", false, false);
        m.Click("k5", true, false);
        m.Click("k8", true, true);
        Assert.Equal(["k0", "k5", "k6", "k7", "k8"], m.SelectedKeys);
    }

    [Fact]
    public void ShiftClickWithoutAnchorBehavesLikePlainClick()
    {
        var m = Model();
        m.Click("k4", false, true);
        Assert.Equal(["k4"], m.SelectedKeys);
    }

    [Fact]
    public void SelectAllClearAndUnknownKey()
    {
        var m = Model(4);
        Assert.True(m.SelectAll());
        Assert.Equal(4, m.Count);
        Assert.False(m.SelectAll()); // no change
        Assert.True(m.Clear());
        Assert.False(m.Clear());
        Assert.False(m.Click("nope", false, false));
    }

    [Fact]
    public void ArrowKeysMoveAndClampAtTheEnds()
    {
        var m = Model(3);
        Assert.True(m.Move(1, false, false)); // nothing focused -> first row
        Assert.Equal(["k0"], m.SelectedKeys);
        m.Move(1, false, false);
        m.Move(1, false, false);
        m.Move(1, false, false); // clamped at the end
        Assert.Equal(["k2"], m.SelectedKeys);
        m.Move(int.MinValue, false, false);
        Assert.Equal(["k0"], m.SelectedKeys);
        m.Move(int.MaxValue, false, false);
        Assert.Equal(["k2"], m.SelectedKeys);
    }

    [Fact]
    public void UpArrowWithoutFocusStartsAtTheLastRow()
    {
        var m = Model(3);
        m.Move(-1, false, false);
        Assert.Equal(["k2"], m.SelectedKeys);
    }

    [Fact]
    public void ShiftArrowExtendsRangeFromAnchor()
    {
        var m = Model();
        m.Click("k2", false, false);
        m.Move(1, false, true);
        m.Move(1, false, true);
        Assert.Equal(["k2", "k3", "k4"], m.SelectedKeys);
        m.Move(-1, false, true);
        Assert.Equal(["k2", "k3"], m.SelectedKeys);
    }

    [Fact]
    public void CtrlArrowMovesFocusOnlyAndSpaceToggles()
    {
        var m = Model();
        m.Click("k1", false, false);
        m.Move(2, true, false);
        Assert.Equal(["k1"], m.SelectedKeys);
        Assert.Equal("k3", m.Focus);
        Assert.True(m.ToggleFocus());
        Assert.Equal(["k1", "k3"], m.SelectedKeys);
        Assert.True(m.ToggleFocus());
        Assert.Equal(["k1"], m.SelectedKeys);
    }

    [Fact]
    public void MoveOnEmptyListAndToggleWithoutFocusAreNoOps()
    {
        var m = new SelectionModel();
        Assert.False(m.Move(1, false, false));
        Assert.False(m.ToggleFocus());
        Assert.False(m.SelectAll());
    }

    [Fact]
    public void VanishedRowsLeaveTheSelection()
    {
        // #187/#19: a file removed outside the app must not stay selected (and crash later actions)
        var m = Model(5);
        m.Click("k1", false, false);
        m.Click("k3", true, false);
        var changed = m.SetOrder(["k0", "k1", "k2", "k4"]);
        Assert.True(changed);
        Assert.Equal(["k1"], m.SelectedKeys);
        Assert.False(m.SetOrder(["k0", "k1", "k2", "k4"]));
    }

    [Fact]
    public void SelectionKeepsListOrderNotClickOrder()
    {
        var m = Model();
        m.Click("k7", false, false);
        m.Click("k2", true, false);
        Assert.Equal(["k2", "k7"], m.SelectedKeys);
    }

    [Fact]
    public void RestoreBringsBackThePreviousSelectionAfterACancelledChange()
    {
        // GM-24: cancelling the "unsaved changes" question restores the previous row explicitly
        var m = Model();
        m.Click("k2", false, false);
        var snapshot = m.Save();
        m.Click("k5", false, false);
        m.Restore(snapshot);
        Assert.Equal(["k2"], m.SelectedKeys);
        Assert.Equal("k2", m.Focus);
    }

    [Fact]
    public void ReplaceIgnoresUnknownKeysAndReportsChanges()
    {
        var m = Model(3);
        Assert.True(m.Replace(["k1", "zzz"]));
        Assert.Equal(["k1"], m.SelectedKeys);
        Assert.False(m.Replace(["k1"]));
    }
}

public sealed class FileListModelTests
{
    private static FileEntry File(string name, long size = 1, string? series = null, string? issue = null, bool tags = false, ArchiveFormat format = ArchiveFormat.Zip, bool indexed = true, DateTime? written = null) => new()
    {
        Name = name,
        Location = new FileLocation("R", name),
        Version = new FileVersion(size, written ?? new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        Index = indexed ? new IndexEntry { Location = new FileLocation("R", name), Version = new FileVersion(size, DateTime.UtcNow), Format = format, Series = series, Issue = issue, HasTags = tags } : null,
    };

    private static BrowserEntry Dir(string name, bool denied = false) =>
        new(name, new FileLocation("R", name), "/x/" + name, true, null, null, false, denied);

    [Fact]
    public void FoldersComeFirstThenFilesInNaturalOrder()
    {
        var rows = FileListModel.BuildRows([Dir("b10"), Dir("b2")], [File("z 10.cbz"), File("z 2.cbz")], null, FileListColumn.Name, false);
        Assert.Equal(["dir:R:/b2", "dir:R:/b10", "R:/z 2.cbz", "R:/z 10.cbz"], rows.Select(r => r.Key));
    }

    [Fact]
    public void NumberColumnSortsNaturally()
    {
        // #475: "10" must not sort before "2"
        var files = new[] { File("a", issue: "10"), File("b", issue: "2"), File("c", issue: "1.5"), File("d", issue: null) };
        var sorted = FileListModel.Sort(files, FileListColumn.Number, false).Select(f => f.Name);
        Assert.Equal(["d", "c", "b", "a"], sorted);
        Assert.Equal(["a", "b", "c", "d"], FileListModel.Sort(files, FileListColumn.Number, true).Select(f => f.Name));
    }

    [Fact]
    public void DescendingKeepsNameTieBreakerAscending()
    {
        var files = new[] { File("b", series: "S"), File("a", series: "S"), File("c", series: "T") };
        Assert.Equal(["c", "a", "b"], FileListModel.Sort(files, FileListColumn.Series, true).Select(f => f.Name));
    }

    [Fact]
    public void SortsBySizeDateTagsAndUnindexedFirst()
    {
        var files = new[] { File("a", 300), File("b", 100), File("c", 200) };
        Assert.Equal(["b", "c", "a"], FileListModel.Sort(files, FileListColumn.Size, false).Select(f => f.Name));
        var dated = new[] { File("a", written: new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc)), File("b", written: new DateTime(2023, 5, 1, 0, 0, 0, DateTimeKind.Utc)) };
        Assert.Equal(["b", "a"], FileListModel.Sort(dated, FileListColumn.Modified, false).Select(f => f.Name));
        var tagged = new[] { File("t", tags: true), File("n", tags: false), File("u", indexed: false) };
        Assert.Equal(["u", "n", "t"], FileListModel.Sort(tagged, FileListColumn.Tags, false).Select(f => f.Name));
    }

    [Fact]
    public void FilterMatchesNameAndSeriesCaseInsensitively()
    {
        var files = new[] { File("Batman 1.cbz"), File("x.cbz", series: "Batman Beyond"), File("other.cbz") };
        var rows = FileListModel.BuildRows([Dir("Batman Specials"), Dir("Other")], files, " batman ", FileListColumn.Name, false);
        Assert.Equal(["dir:R:/Batman Specials", "R:/Batman 1.cbz", "R:/x.cbz"], rows.Select(r => r.Key));
    }

    [Fact]
    public void FormatLabelUsesContentAndFallsBackToExtension()
    {
        Assert.Equal("ZIP", FileListModel.FormatLabel(File("a.cbr", format: ArchiveFormat.Zip)));
        Assert.Equal("RAR", FileListModel.FormatLabel(File("a.cbz", format: ArchiveFormat.Rar)));
        Assert.Equal("", FileListModel.FormatLabel(File("a.cbz", indexed: false)));
        Assert.Equal("?", FileListModel.FormatLabel(File("a.cbz", format: ArchiveFormat.Unknown)));
        Assert.Equal("CBR", FileListModel.FormatByExtension("a.CBR"));
        Assert.Equal("", FileListModel.FormatByExtension("readme.txt"));
        Assert.Equal("Ordner", FileListModel.FormatLabel(new FileEntry { Name = "f", IsFolderComic = true }));
    }

    [Fact]
    public void ReadOnlyFollowsRootAndCapabilities()
    {
        var plain = File("a");
        Assert.False(FileListModel.IsReadOnly(plain, false));
        Assert.True(FileListModel.IsReadOnly(plain, true));
        var rar = plain with { Capabilities = new ArchiveCapabilities(true, false, false, true, null, "RAR cannot be written") };
        Assert.True(FileListModel.IsReadOnly(rar, false));
        var convertible = plain with { Capabilities = new ArchiveCapabilities(true, false, true, true, null, null) };
        Assert.False(FileListModel.IsReadOnly(convertible, false)); // writable through conversion
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(47_395_635L, "45.2 MB")]
    public void FormatsSizeInvariantly(long? bytes, string expected) => Assert.Equal(expected, FileListModel.FormatSize(bytes));

    [Fact]
    public void TagsColumnShowsYesNoOrNothingWhileLoading()
    {
        Assert.Equal("✔", FileListModel.TagsText(File("a", tags: true)));
        Assert.Equal("–", FileListModel.TagsText(File("a", tags: false)));
        Assert.Equal("", FileListModel.TagsText(File("a", indexed: false)));
    }

    [Theory]
    [InlineData("Folder not found", "Der Ordner existiert nicht (mehr).")]
    [InlineData("Access denied: x", "Zugriff verweigert.")]
    [InlineData("Access denied: unknown root 'X'", "Diese Freigabe ist nicht konfiguriert.")]
    [InlineData("Share not available", "Die Freigabe ist nicht verfügbar.")]
    [InlineData("boom", "Der Ordner konnte nicht gelesen werden.")]
    public void TranslatesListingErrors(string error, string expected) => Assert.Equal(expected, FileListModel.ErrorText(error));

    [Fact]
    public void ExplorerUrlsEscapeSegmentsAndRoundTrip()
    {
        var loc = new FileLocation("Com ics", "Marvel/X-Men #1");
        Assert.Equal("/explorer/Com%20ics/Marvel/X-Men%20%231", ExplorerUrls.For(loc));
        Assert.Equal("/explorer/Comics", ExplorerUrls.For(new FileLocation("Comics", "")));
        Assert.Equal(new FileLocation("Comics", "a/b"), ExplorerUrls.Parse("Comics", "/a/b/"));
        Assert.Null(ExplorerUrls.Parse(null, "x"));
        Assert.Equal(["Comics", "Marvel", "X-Men"], ExplorerUrls.Breadcrumb(new FileLocation("Comics", "Marvel/X-Men")).Select(b => b.Text));
    }
}
