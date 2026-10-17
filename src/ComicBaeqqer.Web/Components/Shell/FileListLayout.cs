namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Pure helpers for the stored file list layout (column order, visibility, default track sizes; plan 08 8.5).</summary>
public static class FileListLayout
{
    /// <summary>Default grid track of a column.</summary>
    public static string DefaultTrack(FileListColumn column) => column switch
    {
        FileListColumn.Name => "minmax(160px, 3fr)",
        FileListColumn.Size or FileListColumn.Year or FileListColumn.Pages or FileListColumn.Number => "70px",
        FileListColumn.Format or FileListColumn.Tags or FileListColumn.ReadOnly => "80px",
        FileListColumn.Modified => "130px",
        _ => "minmax(80px, 1fr)",
    };

    /// <summary>Parses a stored column name; null for unknown or numeric names.</summary>
    public static FileListColumn? ParseColumn(string? name) =>
        !string.IsNullOrEmpty(name) && !char.IsDigit(name[0]) && Enum.TryParse<FileListColumn>(name, ignoreCase: false, out var column) && Enum.IsDefined(column) ? column : null;

    /// <summary>Complete column order: Name first, then the stored order (unknown/duplicate entries dropped), then the missing columns in default order.</summary>
    public static List<FileListColumn> Order(IReadOnlyList<string>? stored)
    {
        var result = new List<FileListColumn> { FileListColumn.Name };
        foreach (var name in stored ?? [])
        {
            if (ParseColumn(name) is { } column && !result.Contains(column))
            {
                result.Add(column);
            }
        }

        foreach (var column in Enum.GetValues<FileListColumn>())
        {
            if (!result.Contains(column))
            {
                result.Add(column);
            }
        }

        return result;
    }

    /// <summary>Visible columns: the stored selection (Name always included) or the defaults.</summary>
    public static HashSet<FileListColumn> VisibleSet(IReadOnlyList<string>? stored)
    {
        if (stored is null)
        {
            return [.. FileListModel.DefaultColumns];
        }

        var set = new HashSet<FileListColumn> { FileListColumn.Name };
        foreach (var name in stored)
        {
            if (ParseColumn(name) is { } column)
            {
                set.Add(column);
            }
        }

        return set;
    }

    /// <summary>Moves <paramref name="dragged"/> to the place of <paramref name="target"/> (Name stays first).</summary>
    public static List<FileListColumn> Move(IReadOnlyList<FileListColumn> order, FileListColumn dragged, FileListColumn target)
    {
        var result = order.ToList();
        if (dragged == target || dragged == FileListColumn.Name || target == FileListColumn.Name)
        {
            return result;
        }

        var from = result.IndexOf(dragged);
        var to = result.IndexOf(target);
        if (from < 0 || to < 0)
        {
            return result;
        }

        result.RemoveAt(from);
        result.Insert(to, dragged);
        return result;
    }
}
