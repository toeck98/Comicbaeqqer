using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Tri-state of the double page checkbox over the selected rows.</summary>
public enum DoublePageState
{
    /// <summary>No selected page is a double page.</summary>
    None,

    /// <summary>Every selected page is a double page.</summary>
    All,

    /// <summary>The selection is mixed.</summary>
    Mixed,
}

/// <summary>
/// State and operations of the page list editor (spec 08 §5.3, §5.4): the rows (clones in display order), the multi-selection
/// and the current row. All edits work on the rows only; the component turns them into a new metadata copy via
/// <see cref="ToPageList"/>. Guards for the empty list/selection are built in (GM-32, GM-34).
/// </summary>
public sealed class PageListModel
{
    private readonly HashSet<int> _selected = [];
    private int _anchor = -1;

    /// <summary>Rows in display order.</summary>
    public List<PageInfo> Rows { get; private set; } = [];

    /// <summary>Selected row numbers (ascending).</summary>
    public IReadOnlyList<int> SelectedRows => [.. _selected.Order()];

    /// <summary>Current row (the one shown in the preview and the editors), -1 when the list is empty (GM-32).</summary>
    public int Current { get; private set; } = -1;

    /// <summary>The current page or null.</summary>
    public PageInfo? CurrentPage => Current >= 0 && Current < Rows.Count ? Rows[Current] : null;

    /// <summary>The selected pages in row order.</summary>
    public IEnumerable<PageInfo> SelectedPages => SelectedRows.Select(r => Rows[r]);

    /// <summary>Archive index of the first front cover (spec 08 §5.3 get_first_front_cover).</summary>
    public int FirstFrontCover => PageListLogic.FirstFrontCover(Rows);

    /// <summary>Replaces the rows (spec set_data: sorted by display index, selects row 0).</summary>
    public void Load(IEnumerable<PageInfo> pages)
    {
        Rows = PageListLogic.DisplayOrder(pages);
        _selected.Clear();
        Current = -1;
        _anchor = -1;
        if (Rows.Count > 0)
        {
            Select(0, false, false);
        }
    }

    /// <summary>True if the rows describe the same pages as <paramref name="pages"/> (value comparison, display order, indices ignored).</summary>
    public bool SameAs(IEnumerable<PageInfo> pages)
    {
        var other = PageListLogic.ToPageList(PageListLogic.DisplayOrder(pages));
        var mine = PageListLogic.ToPageList(Rows);
        return mine.Count == other.Count && mine.Zip(other).All(p => p.First.Equals(p.Second));
    }

    /// <summary>Pages in list order with <c>DisplayIndex = row</c> (copies).</summary>
    public List<PageInfo> ToPageList() => PageListLogic.ToPageList(Rows);

    /// <summary>Click selection: plain = only this row, ctrl = toggle, shift = range from the anchor.</summary>
    public void Select(int row, bool ctrl, bool shift)
    {
        if (row < 0 || row >= Rows.Count)
        {
            return;
        }

        if (shift && _anchor >= 0)
        {
            _selected.Clear();
            for (var i = Math.Min(_anchor, row); i <= Math.Max(_anchor, row); i++)
            {
                _selected.Add(i);
            }
        }
        else if (ctrl)
        {
            if (!_selected.Remove(row))
            {
                _selected.Add(row);
            }

            _anchor = row;
        }
        else
        {
            _selected.Clear();
            _selected.Add(row);
            _anchor = row;
        }

        Current = row;
    }

    /// <summary>Keyboard navigation (arrow keys, shift extends).</summary>
    public void MoveCursor(int delta, bool shift)
    {
        if (Rows.Count == 0)
        {
            return;
        }

        var target = Math.Clamp((Current < 0 ? 0 : Current) + delta, 0, Rows.Count - 1);
        Select(target, false, shift);
    }

    /// <summary>Selects every row.</summary>
    public void SelectAll()
    {
        _selected.Clear();
        for (var i = 0; i < Rows.Count; i++)
        {
            _selected.Add(i);
        }

        if (Rows.Count > 0 && Current < 0)
        {
            Current = 0;
        }
    }

    /// <summary>Sets the type of every selected page, unconditionally (GM-33); returns false when nothing changed.</summary>
    public bool SetTypeOfSelection(string type)
    {
        var changed = false;
        foreach (var page in SelectedPages)
        {
            var before = page.Type;
            page.SetType(type);
            changed |= before != page.Type;
        }

        return changed;
    }

    /// <summary>State of the double page checkbox.</summary>
    public DoublePageState DoubleState
    {
        get
        {
            var flags = SelectedPages.Select(p => p.DoublePage == true).ToList();
            return flags.Count == 0 || flags.All(f => !f) ? DoublePageState.None : flags.All(f => f) ? DoublePageState.All : DoublePageState.Mixed;
        }
    }

    /// <summary>Sets the double page flag of every selected page; returns false when nothing changed.</summary>
    public bool SetDoublePageOfSelection(bool value)
    {
        var changed = false;
        foreach (var page in SelectedPages)
        {
            changed |= page.DoublePage != value;
            page.DoublePage = value;
        }

        return changed;
    }

    /// <summary>Sets the bookmark of the current page only (trimmed); false when unchanged or no current page.</summary>
    public bool SetBookmarkOfCurrent(string? text)
    {
        var page = CurrentPage;
        var value = (text ?? "").Trim();
        if (page is null || page.Bookmark == value)
        {
            return false;
        }

        page.Bookmark = value;
        return true;
    }

    /// <summary>Moves the selection one row up (-1) or down (+1); null when nothing is selected (GM-34).</summary>
    public PageMove? MoveSelection(int movement)
    {
        if (_selected.Count == 0)
        {
            return null;
        }

        var current = Current >= 0 && Current < Rows.Count ? Rows[Current] : null;
        var move = PageListLogic.Move(Rows, _selected, movement);
        _selected.Clear();
        foreach (var row in move.SelectedRows)
        {
            _selected.Add(row);
        }

        if (current is not null)
        {
            // the current row moves by one with its page (spec: setCurrentRow(row -/+ 1)), blocked rows stay
            Current = Rows.FindIndex(p => ReferenceEquals(p, current));
        }

        _anchor = Current;
        return move;
    }

    /// <summary>Moves a single row to another position (drag and drop); false if nothing changed.</summary>
    public bool MoveRow(int from, int to)
    {
        if (from < 0 || from >= Rows.Count || to < 0 || to >= Rows.Count || from == to)
        {
            return false;
        }

        var page = Rows[from];
        Rows.RemoveAt(from);
        Rows.Insert(to, page);
        _selected.Clear();
        _selected.Add(to);
        Current = to;
        _anchor = to;
        return true;
    }

    /// <summary>
    /// Marks the scanner page as Deleted (spec 08 §5.3, GM-35: found by archive index; the caller raises "modified", GM-36).
    /// Returns the marked page or null when the heuristic found none.
    /// </summary>
    public PageInfo? IdentifyScannerPage()
    {
        if (PageListLogic.ScannerPageArchiveIndex(Rows) is not { } archiveIndex)
        {
            return null;
        }

        var page = Rows.FirstOrDefault(p => p.ArchiveIndex == archiveIndex);
        if (page is null)
        {
            return null;
        }

        page.Type = PageType.Deleted;
        return page;
    }
}
