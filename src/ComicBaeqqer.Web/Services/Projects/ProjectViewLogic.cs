using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Web.Components.Jobs;
using ComicBaeqqer.Web.Components.Shell;

namespace ComicBaeqqer.Web.Services;

/// <summary>Display order of the project view (docs/plans/03-projektansicht.md "Projektansicht").</summary>
public enum ProjectViewMode
{
    /// <summary>The user's own order (drag and drop; reading order of a crossover).</summary>
    CustomOrder,

    /// <summary>Grouped by folder (Freigabe › relative folder), files by series/number inside a group.</summary>
    ByFolder,

    /// <summary>Flat, sorted by series and number.</summary>
    Flat,
}

/// <summary>Status filter of the project view ("nur Dateien mit Problemen anzeigen").</summary>
public enum ProjectStatusFilter
{
    /// <summary>Everything.</summary>
    All,

    /// <summary>Last action failed / needs review / skipped, or the file is missing.</summary>
    Problems,

    /// <summary>Last action succeeded.</summary>
    Succeeded,

    /// <summary>Missing files, files of unavailable shares.</summary>
    Missing,
}

/// <summary>Pure logic of the project view: folder text, filter, ordering, drag and drop order, status text. No I/O.</summary>
public static class ProjectViewLogic
{
    /// <summary>Separator of the folder column.</summary>
    public const string FolderSeparator = " › ";

    /// <summary>Group name of entries without a location (placeholders).</summary>
    public const string NoFolderText = "(ohne Ordner)";

    /// <summary>"Freigabe › a › b" for the folder of a file location (just the root name for files in the root).</summary>
    public static string FolderText(FileLocation? location)
    {
        if (location is null)
        {
            return NoFolderText;
        }

        var folder = FolderLocation(location);
        var segments = new List<string> { folder.RootName };
        if (folder.RelativePath.Length > 0)
        {
            segments.AddRange(folder.RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        }

        return string.Join(FolderSeparator, segments);
    }

    /// <summary>Location of the folder that contains the file (the root itself for files in the root).</summary>
    public static FileLocation FolderLocation(FileLocation file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = file.RelativePath;
        var slash = path.LastIndexOf('/');
        return new FileLocation(file.RootName, slash < 0 ? "" : path[..slash]);
    }

    /// <summary>True when the entry needs attention: missing, unavailable, error or a last action that did not succeed.</summary>
    public static bool IsProblem(FileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.State is FileEntryState.Missing or FileEntryState.RootUnavailable or FileEntryState.Error
            || (entry.LastStatus is { } status && status != OperationStatus.Success);
    }

    /// <summary>True for entries whose file cannot be used (missing or share unavailable).</summary>
    public static bool IsUnavailable(FileEntry entry) =>
        entry.State is FileEntryState.Missing or FileEntryState.RootUnavailable;

    /// <summary>Applies the status filter.</summary>
    public static bool Matches(FileEntry entry, ProjectStatusFilter filter) => filter switch
    {
        ProjectStatusFilter.Problems => IsProblem(entry),
        ProjectStatusFilter.Succeeded => entry.LastStatus == OperationStatus.Success && !IsUnavailable(entry),
        ProjectStatusFilter.Missing => IsUnavailable(entry),
        _ => true,
    };

    /// <summary>German text of the "Projektstatus" column ("fehlt", "Freigabe nicht verfügbar", last action result, "–").</summary>
    public static string StatusText(FileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.State switch
        {
            FileEntryState.Missing => "fehlt",
            FileEntryState.RootUnavailable => "Freigabe nicht verfügbar",
            FileEntryState.Placeholder => "fehlt im Bestand",
            _ => entry.LastStatus is { } status ? JobsText.StatusLabel(status) : "–",
        };
    }

    /// <summary>Orders (and filters) the entries for display. <paramref name="all"/> is in custom (store) order.</summary>
    public static IReadOnlyList<FileEntry> Arrange(IReadOnlyList<FileEntry> all, ProjectViewMode mode, ProjectStatusFilter filter)
    {
        ArgumentNullException.ThrowIfNull(all);
        IReadOnlyList<FileEntry> filtered = filter == ProjectStatusFilter.All ? all : [.. all.Where(e => Matches(e, filter))];
        return mode switch
        {
            ProjectViewMode.CustomOrder => filtered,
            ProjectViewMode.ByFolder => [.. Stable(filtered, (a, b) =>
            {
                var c = NaturalSort.Compare(FolderText(a.Location), FolderText(b.Location));
                return c != 0 ? c : CompareSeries(a, b);
            })],
            _ => [.. Stable(filtered, CompareSeries)],
        };
    }

    /// <summary>Series, issue (natural) and name; entries without index data sort after indexed ones.</summary>
    public static int CompareSeries(FileEntry a, FileEntry b)
    {
        var aHas = !string.IsNullOrEmpty(a.Index?.Series);
        var bHas = !string.IsNullOrEmpty(b.Index?.Series);
        if (aHas != bHas)
        {
            return aHas ? -1 : 1;
        }

        var c = NaturalSort.Compare(a.Index?.Series, b.Index?.Series);
        if (c != 0)
        {
            return c;
        }

        c = NaturalSort.Compare(a.Index?.Issue, b.Index?.Issue);
        return c != 0 ? c : NaturalSort.Compare(a.Name, b.Name);
    }

    /// <summary>
    /// Moves <paramref name="moved"/> (in their current relative order) in front of <paramref name="before"/>
    /// (null = to the end). Unknown ids are ignored; moving onto an own member keeps the order.
    /// </summary>
    public static IReadOnlyList<Guid> Reorder(IReadOnlyList<Guid> current, IReadOnlyCollection<Guid> moved, Guid? before)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(moved);
        var movedSet = new HashSet<Guid>(moved);
        var block = current.Where(movedSet.Contains).ToList();
        if (block.Count == 0 || (before is { } b && movedSet.Contains(b)))
        {
            return current;
        }

        var rest = current.Where(id => !movedSet.Contains(id)).ToList();
        var index = before is { } target ? rest.IndexOf(target) : rest.Count;
        rest.InsertRange(index < 0 ? rest.Count : index, block);
        return rest;
    }

    private static IEnumerable<FileEntry> Stable(IReadOnlyList<FileEntry> source, Comparison<FileEntry> compare)
    {
        var comparer = Comparer<(FileEntry Entry, int Position)>.Create((x, y) =>
        {
            var c = compare(x.Entry, y.Entry);
            return c != 0 ? c : x.Position.CompareTo(y.Position);
        });
        return source.Select((e, i) => (Entry: e, Position: i)).Order(comparer).Select(t => t.Entry);
    }
}
