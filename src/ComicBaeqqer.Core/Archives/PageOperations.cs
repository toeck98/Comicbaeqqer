using System.Globalization;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Archives;

/// <summary>Options of the page operations of <see cref="IComicArchive"/> (plan 07 section 7.2).</summary>
public sealed record PageOperationOptions
{
    /// <summary>Default for <see cref="MinimumPages"/>.</summary>
    public const int DefaultMinimumPages = 3;

    /// <summary>An operation that would leave fewer pages than this is rejected (default 3).</summary>
    public int MinimumPages { get; init; } = DefaultMinimumPages;

    /// <summary>Allows removing the front cover (default false: such an operation is rejected).</summary>
    public bool AllowRemovingCover { get; init; }

    /// <summary>Keep the last-write time of the archive file.</summary>
    public bool PreserveLastWriteTime { get; init; }

    /// <summary>Reject the operation if the file changed since it was loaded.</summary>
    public FileVersion? ExpectedVersion { get; init; }

    /// <summary>Check and plan only, write nothing.</summary>
    public bool DryRun { get; init; }
}

/// <summary>Thrown inside the planning step when an operation must be rejected (becomes a skipped <c>FileResult</c>).</summary>
internal sealed class PageOperationRejectedException(string message) : Exception(message);

/// <summary>One page of the result of a page operation: an existing page (by old index) or new content.</summary>
internal sealed record PageEditItem(int? OldIndex, byte[]? NewData, string? NewExtension);

internal sealed record PageEditPlan(IReadOnlyList<string> NewNames, IReadOnlyList<PageEditItem> Items, Dictionary<string, byte[]?> Entries, bool Renumbered);

/// <summary>Computes final page names (natural-sort compatible) and the entry delta of a page operation. Pure, no I/O except <c>readOld</c>.</summary>
internal static class PageEditPlanner
{
    public static PageEditPlan Plan(IReadOnlyList<string> oldNames, IReadOnlyList<PageEditItem> items, Func<int, byte[]> readOld)
    {
        var count = items.Count;
        var oldCount = oldNames.Count;
        var bases = new string[count];
        for (var k = 0; k < count; k++)
        {
            bases[k] = k < oldCount ? StripExtension(oldNames[k]) : Increment(k > 0 ? bases[k - 1] : "");
        }

        var names = new string[count];
        for (var k = 0; k < count; k++)
        {
            names[k] = bases[k] + ExtensionOf(items[k], oldNames);
        }

        var renumbered = false;
        if (!IsConsistent(names))
        {
            names = Renumber(oldNames, items);
            renumbered = true;
        }

        var final = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var entries = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in oldNames)
        {
            if (!final.Contains(old))
            {
                entries[old] = null;
            }
        }

        for (var k = 0; k < count; k++)
        {
            var item = items[k];
            if (item.NewData is not null)
            {
                entries[names[k]] = item.NewData;
            }
            else if (item.OldIndex is { } old && !string.Equals(oldNames[old], names[k], StringComparison.Ordinal))
            {
                entries[names[k]] = readOld(old);
            }
        }

        return new PageEditPlan(names, items, entries, renumbered);
    }

    /// <summary>True if the names are unique and the natural path order equals the given order.</summary>
    internal static bool IsConsistent(IReadOnlyList<string> names)
    {
        if (new HashSet<string>(names, StringComparer.OrdinalIgnoreCase).Count != names.Count)
        {
            return false;
        }

        var sorted = PageList.FromEntries(names);
        return sorted.Count == names.Count && sorted.SequenceEqual(names, StringComparer.Ordinal);
    }

    private static string[] Renumber(IReadOnlyList<string> oldNames, IReadOnlyList<PageEditItem> items)
    {
        var dirs = oldNames.Select(n => n.Contains('/') ? n[..(n.LastIndexOf('/') + 1)] : "").Distinct(StringComparer.Ordinal).ToList();
        var dir = dirs.Count == 1 ? dirs[0] : "";
        var width = Math.Max(3, items.Count.ToString(CultureInfo.InvariantCulture).Length);
        var names = new string[items.Count];
        for (var k = 0; k < items.Count; k++)
        {
            names[k] = dir + (k + 1).ToString("D" + width, CultureInfo.InvariantCulture) + ExtensionOf(items[k], oldNames);
        }

        if (!IsConsistent(names))
        {
            throw new InvalidOperationException("Cannot create natural-sort compatible page names.");
        }

        return names;
    }

    private static string ExtensionOf(PageEditItem item, IReadOnlyList<string> oldNames)
    {
        if (item.NewData is null && item.OldIndex is { } old)
        {
            return Extension(oldNames[old]);
        }

        return item.NewExtension ?? (item.OldIndex is { } o ? Extension(oldNames[o]) : ".jpg");
    }

    internal static string Extension(string name)
    {
        var baseName = name[(name.LastIndexOf('/') + 1)..];
        var trimmed = baseName.TrimStart('.');
        var dot = trimmed.LastIndexOf('.');
        return dot >= 0 ? trimmed[dot..] : "";
    }

    internal static string StripExtension(string name)
    {
        var ext = Extension(name);
        return name[..^ext.Length];
    }

    /// <summary>Increments the trailing number of <paramref name="stem"/> (keeping the width); appends a counter if there is none.</summary>
    internal static string Increment(string stem)
    {
        var end = stem.Length;
        var start = end;
        while (start > 0 && char.IsAsciiDigit(stem[start - 1]))
        {
            start--;
        }

        if (start == end || end - start > 18)
        {
            return stem + "_001";
        }

        var digits = stem[start..end];
        var next = (long.Parse(digits, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0');
        return stem[..start] + next;
    }
}

/// <summary>Keeps the <c>Pages</c> list of a tag consistent with a page operation (index shift, count, cover, double pages).</summary>
public static class PageListEditor
{
    /// <summary>Measurement of new or replaced image content.</summary>
    public sealed record Measure(long ByteSize, int? Width, int? Height);

    /// <summary>
    /// Applies a page operation to the metadata in place. <paramref name="newToOld"/> has one entry per page of the result:
    /// the old archive index, or null for a new page. <paramref name="measures"/> (by new index) holds data of new or replaced pages.
    /// <paramref name="oldNames"/> must be the page names before the operation (used for the default list), <paramref name="newNames"/> after it.
    /// A metadata object without an explicit page list only gets its page count updated (a list is not invented).
    /// </summary>
    public static void Apply(
        GenericMetadata metadata,
        IReadOnlyList<string> oldNames,
        IReadOnlyList<string> newNames,
        IReadOnlyList<int?> newToOld,
        IReadOnlyDictionary<int, Measure> measures)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(oldNames);
        ArgumentNullException.ThrowIfNull(newNames);
        ArgumentNullException.ThrowIfNull(newToOld);
        ArgumentNullException.ThrowIfNull(measures);
        if (metadata.Pages.Count == 0)
        {
            metadata.PageCount = newNames.Count;
            return;
        }

        metadata.ApplyDefaultPageList(oldNames);
        var old = metadata.Pages;
        var identity = old.All(p => p.ArchiveIndex == p.DisplayIndex);
        var result = new List<PageInfo>(newToOld.Count);
        for (var k = 0; k < newToOld.Count; k++)
        {
            var page = newToOld[k] is { } oldIndex && old.FirstOrDefault(p => p.ArchiveIndex == oldIndex) is { } existing
                ? existing.Clone()
                : new PageInfo();
            page.ArchiveIndex = k;
            page.Filename = newNames[k];
            if (measures.TryGetValue(k, out var measure))
            {
                page.ByteSize = measure.ByteSize;
                page.Width = measure.Width;
                page.Height = measure.Height;
                page.Key = null;
                page.DoublePage = null;
                if (measure.Width is not null && measure.Height is not null)
                {
                    page.DoublePage = page.IsDoublePage();
                }
            }

            result.Add(page);
        }

        // Reading order: an identity list stays an identity list; otherwise the old display sequence is kept and new pages
        // are inserted in front of their archive successor.
        var order = new List<int>();
        if (identity)
        {
            order.AddRange(Enumerable.Range(0, result.Count));
        }
        else
        {
            var oldToNew = new Dictionary<int, int>();
            for (var k = 0; k < newToOld.Count; k++)
            {
                if (newToOld[k] is { } o)
                {
                    oldToNew[o] = k;
                }
            }

            foreach (var p in old.OrderBy(p => p.DisplayIndex))
            {
                if (oldToNew.TryGetValue(p.ArchiveIndex, out var n))
                {
                    order.Add(n);
                }
            }

            for (var k = 0; k < result.Count; k++)
            {
                if (newToOld[k] is not null)
                {
                    continue;
                }

                var successor = -1;
                for (var i = k + 1; i < result.Count; i++)
                {
                    if (newToOld[i] is not null)
                    {
                        successor = i;
                        break;
                    }
                }

                var at = successor >= 0 ? order.IndexOf(successor) : -1;
                if (at < 0)
                {
                    order.Add(k);
                }
                else
                {
                    order.Insert(at, k);
                }
            }
        }

        for (var position = 0; position < order.Count; position++)
        {
            result[order[position]].DisplayIndex = position;
        }

        metadata.Pages = result;
        metadata.ApplyDefaultPageList(newNames);
    }
}
