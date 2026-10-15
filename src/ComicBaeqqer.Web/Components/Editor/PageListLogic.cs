using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>One entry of the page type drop-down (spec 08 §5.2).</summary>
/// <param name="Value">Canonical <see cref="PageType"/> value, "" for the blank entry.</param>
/// <param name="Name">Display name ("Front Cover").</param>
/// <param name="Key">Hotkey letter used with Alt ('F' = Alt+F), null for the blank entry.</param>
public sealed record PageTypeOption(string Value, string Name, char? Key)
{
    /// <summary>Drop-down text including the hotkey hint ("Front Cover (Alt+F)").</summary>
    public string Label => Key is null ? Name : $"{Name} (Alt+{Key})";
}

/// <summary>Result of moving rows (spec 08 §5.3 move_current_up/down).</summary>
/// <param name="Pairs">(new row, old row) pairs, both ascending.</param>
/// <param name="SelectedRows">Rows selected after the move (the new rows).</param>
/// <param name="Ranges">Contiguous ranges (first, last) over <see cref="SelectedRows"/>.</param>
public sealed record PageMove(IReadOnlyList<(int New, int Old)> Pairs, IReadOnlyList<int> SelectedRows, IReadOnlyList<(int First, int Last)> Ranges);

/// <summary>
/// Pure logic of the page list editor (docs/spec/08-gui-main-window.md §5; vectors gui-main-page-entry-text.json and
/// gui-main-page-move.json). No UI, no I/O: unit tested on its own.
/// </summary>
public static class PageListLogic
{
    /// <summary>Drop-down entries in the order of the original (spec 08 §5.2); the first entry is the blank type.</summary>
    public static IReadOnlyList<PageTypeOption> TypeOptions { get; } =
    [
        new("", "", null),
        new(PageType.FrontCover, "Front Cover", 'F'),
        new(PageType.InnerCover, "Inner Cover", 'I'),
        new(PageType.Advertisement, "Advertisement", 'A'),
        new(PageType.Roundup, "Roundup", 'R'),
        new(PageType.Story, "Story", 'S'),
        new(PageType.Editorial, "Editorial", 'E'),
        new(PageType.Letters, "Letters", 'L'),
        new(PageType.Preview, "Preview", 'P'),
        new(PageType.BackCover, "Back Cover", 'B'),
        new(PageType.Other, "Other", 'O'),
        new(PageType.Deleted, "Deleted", 'X'),
    ];

    /// <summary>Display name of a known type (case-insensitive, GM-31) or null for blank/unknown types.</summary>
    public static string? TypeName(string? type)
    {
        if (!PageType.TryCanonicalize(type, out var canonical))
        {
            return null;
        }

        return TypeOptions.FirstOrDefault(o => o.Value == canonical)?.Name;
    }

    /// <summary>The drop-down value matching a page type (canonicalised); "" (blank) for unknown types.</summary>
    public static string ComboValue(string? type) =>
        PageType.TryCanonicalize(type, out var canonical) && TypeOptions.Any(o => o.Value == canonical) ? canonical : "";

    /// <summary>The type belonging to an Alt+key hotkey (case-insensitive), null if the key is not assigned; "0" selects the blank entry.</summary>
    public static string? TypeForHotkey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length != 1)
        {
            return null;
        }

        if (key[0] == '0')
        {
            return "";
        }

        return TypeOptions.FirstOrDefault(o => o.Key is { } k && char.ToUpperInvariant(key[0]) == k)?.Value;
    }

    /// <summary>List entry text (spec 08 §5.3 list_entry_text): "3 (Story) ② 🔖"; unknown types "(Unknown: x)".</summary>
    public static string EntryText(PageInfo page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = (page.ArchiveIndex + 1).ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(page.Type))
        {
            text += TypeName(page.Type) is { } name ? $" ({name})" : $" (Unknown: {page.Type})";
        }

        if (page.DoublePage == true)
        {
            text += " ②";
        }

        if (!string.IsNullOrEmpty(page.Bookmark))
        {
            text += " \U0001F516";
        }

        return text;
    }

    /// <summary>
    /// (new row, old row) pairs for moving the selected rows by <paramref name="movement"/> (-1 up, +1 down); a row blocked by
    /// the list border or by an already blocked neighbour stays (spec 08 §5.3). An empty selection yields no pairs (GM-34).
    /// </summary>
    public static IReadOnlyList<(int New, int Old)> GetNewIndexes(int count, IEnumerable<int> selectedRows, int movement)
    {
        var selection = selectedRows.Where(r => r >= 0 && r < count).Distinct().ToList();
        if (selection.Count == 0 || movement == 0)
        {
            return [];
        }

        selection = movement < 0 ? [.. selection.Order()] : [.. selection.OrderDescending()];
        var newRows = new List<int>();
        var oldRows = new List<int>();
        foreach (var start in selection)
        {
            var current = start;
            oldRows.Add(current);
            if (current + movement >= 0 && current + movement <= count - 1 && (newRows.Count == 0 || current + movement != newRows[^1]))
            {
                current += movement;
            }

            newRows.Add(current);
        }

        oldRows.Sort();
        newRows.Sort();
        return [.. newRows.Zip(oldRows, (n, o) => (n, o))];
    }

    /// <summary>Contiguous ranges (first, last) of the given rows.</summary>
    public static IReadOnlyList<(int First, int Last)> ToRanges(IEnumerable<int> rows)
    {
        var ranges = new List<(int First, int Last)>();
        foreach (var row in rows.Distinct().Order())
        {
            if (ranges.Count > 0 && ranges[^1].Last + 1 == row)
            {
                ranges[^1] = (ranges[^1].First, row);
            }
            else
            {
                ranges.Add((row, row));
            }
        }

        return ranges;
    }

    /// <summary>Moves the selected rows of <paramref name="list"/> in place (take + insert per pair, like the original) and describes the move.</summary>
    public static PageMove Move<T>(List<T> list, IEnumerable<int> selectedRows, int movement)
    {
        ArgumentNullException.ThrowIfNull(list);
        var pairs = GetNewIndexes(list.Count, selectedRows, movement);
        foreach (var (newRow, oldRow) in movement < 0 ? pairs : pairs.Reverse())
        {
            var item = list[oldRow];
            list.RemoveAt(oldRow);
            list.Insert(newRow, item);
        }

        var selected = pairs.Select(p => p.New).Order().ToList();
        return new PageMove(pairs, selected, ToRanges(selected));
    }

    /// <summary>
    /// Archive index of the first FrontCover page in list order, else of the first row, else 0 (spec 08 §5.3 get_first_front_cover).
    /// </summary>
    public static int FirstFrontCover(IReadOnlyList<PageInfo> rows)
    {
        var front = rows.FirstOrDefault(p => string.Equals(PageType.TryCanonicalize(p.Type, out var c) ? c : p.Type, PageType.FrontCover, StringComparison.Ordinal));
        return front?.ArchiveIndex ?? (rows.Count > 0 ? rows[0].ArchiveIndex : 0);
    }

    /// <summary>
    /// Archive index of the scanner page heuristic over the page names (ordered by archive index), or null (GM-35: callers look up the
    /// page by archive index, never by list row).
    /// </summary>
    public static int? ScannerPageArchiveIndex(IEnumerable<PageInfo> pages)
    {
        var ordered = pages.OrderBy(p => p.ArchiveIndex).ToList();
        return PageList.GuessScannerPageIndex([.. ordered.Select(p => p.Filename)]) is { } index ? ordered.ElementAtOrDefault(index)?.ArchiveIndex : null;
    }

    /// <summary>Pages in display order (stable sort by <see cref="PageInfo.DisplayIndex"/>), cloned so that edits never touch the source.</summary>
    public static List<PageInfo> DisplayOrder(IEnumerable<PageInfo> pages) =>
        [.. pages.OrderBy(p => p.DisplayIndex).Select(p => p.Clone())];

    /// <summary>Clones of the rows with <see cref="PageInfo.DisplayIndex"/> = row (spec 08 §5.3 get_page_list).</summary>
    public static List<PageInfo> ToPageList(IReadOnlyList<PageInfo> rows)
    {
        var result = new List<PageInfo>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var page = rows[i].Clone();
            page.DisplayIndex = i;
            result.Add(page);
        }

        return result;
    }
}
