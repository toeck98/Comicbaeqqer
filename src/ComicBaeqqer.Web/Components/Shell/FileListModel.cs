using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Columns of the file list (docs/plans/02-dateiexplorer.md "Spalten").</summary>
public enum FileListColumn
{
    /// <summary>File name.</summary>
    Name,

    /// <summary>Archive format detected by content (extension mismatch marker).</summary>
    Format,

    /// <summary>Size.</summary>
    Size,

    /// <summary>Last modified.</summary>
    Modified,

    /// <summary>Read-only flag.</summary>
    ReadOnly,

    /// <summary>Tags present (yes/no).</summary>
    Tags,

    /// <summary>Series.</summary>
    Series,

    /// <summary>Issue number (natural sort).</summary>
    Number,

    /// <summary>Year.</summary>
    Year,

    /// <summary>Publisher.</summary>
    Publisher,

    /// <summary>Page count.</summary>
    Pages,
}

/// <summary>View mode of the center column.</summary>
public enum FileListView
{
    /// <summary>Virtualised table.</summary>
    List,

    /// <summary>Tiles.</summary>
    Tiles,
}

/// <summary>One row of the list: a sub folder or a file.</summary>
public sealed record ListRow(BrowserEntry? Folder, FileEntry? File)
{
    /// <summary>Stable key (selection/virtualisation).</summary>
    public string Key => File is not null ? File.Key : "dir:" + Folder!.Location;

    /// <summary>True for folder rows.</summary>
    public bool IsFolder => Folder is not null;
}

/// <summary>Pure list logic: filter, natural sorting, cell texts. No I/O, no UI.</summary>
public static class FileListModel
{
    /// <summary>Columns shown by default.</summary>
    public static readonly IReadOnlySet<FileListColumn> DefaultColumns = new HashSet<FileListColumn>
    {
        FileListColumn.Name, FileListColumn.Format, FileListColumn.Size, FileListColumn.Modified,
        FileListColumn.ReadOnly, FileListColumn.Tags, FileListColumn.Series, FileListColumn.Number,
    };

    /// <summary>German header of a column.</summary>
    public static string Header(FileListColumn column) => column switch
    {
        FileListColumn.Name => "Name",
        FileListColumn.Format => "Format",
        FileListColumn.Size => "Größe",
        FileListColumn.Modified => "Geändert",
        FileListColumn.ReadOnly => "Schreibschutz",
        FileListColumn.Tags => "Tags",
        FileListColumn.Series => "Serie",
        FileListColumn.Number => "Nr.",
        FileListColumn.Year => "Jahr",
        FileListColumn.Publisher => "Verlag",
        FileListColumn.Pages => "Seiten",
        _ => column.ToString(),
    };

    /// <summary>
    /// Builds the display rows: folders first (natural order; folders always sort by name), then files sorted by the column
    /// (stable; ties by natural name). The filter matches name and series (case-insensitive substring; folders by name).
    /// </summary>
    public static List<ListRow> BuildRows(IReadOnlyList<BrowserEntry> folders, IReadOnlyList<FileEntry> files, string? filter, FileListColumn sort, bool descending)
    {
        var needle = filter?.Trim();
        var rows = new List<ListRow>(folders.Count + files.Count);

        foreach (var folder in folders.OrderBy(f => f.Name, NaturalComparer.Instance))
        {
            if (Matches(folder.Name, null, needle))
            {
                rows.Add(new ListRow(folder, null));
            }
        }

        var filtered = files.Where(f => Matches(f.Name, f.Index?.Series, needle));
        var ordered = Sort(filtered, sort, descending);
        rows.AddRange(ordered.Select(f => new ListRow(null, f)));
        return rows;
    }

    /// <summary>Sorts file entries by a column (natural for text/number columns; stable, name as tie breaker).</summary>
    public static IEnumerable<FileEntry> Sort(IEnumerable<FileEntry> files, FileListColumn column, bool descending)
    {
        var byName = Comparer<FileEntry>.Create((a, b) => NaturalSort.Compare(a.Name, b.Name));
        Comparison<FileEntry> compare = column switch
        {
            FileListColumn.Name => (a, b) => NaturalSort.Compare(a.Name, b.Name),
            FileListColumn.Format => (a, b) => string.Compare(FormatLabel(a), FormatLabel(b), StringComparison.OrdinalIgnoreCase),
            FileListColumn.Size => (a, b) => Rank(a.Version?.Length).CompareTo(Rank(b.Version?.Length)),
            FileListColumn.Modified => (a, b) => (a.Version?.LastWriteUtc ?? DateTime.MinValue).CompareTo(b.Version?.LastWriteUtc ?? DateTime.MinValue),
            FileListColumn.ReadOnly => (a, b) => IsReadOnly(a, false).CompareTo(IsReadOnly(b, false)),
            FileListColumn.Tags => (a, b) => TagRank(a).CompareTo(TagRank(b)),
            FileListColumn.Series => (a, b) => NaturalSort.Compare(a.Index?.Series, b.Index?.Series),
            FileListColumn.Number => (a, b) => NaturalSort.Compare(a.Index?.Issue, b.Index?.Issue),
            FileListColumn.Year => (a, b) => Rank(a.Index?.Year).CompareTo(Rank(b.Index?.Year)),
            FileListColumn.Publisher => (a, b) => NaturalSort.Compare(a.Index?.Publisher, b.Index?.Publisher),
            FileListColumn.Pages => (a, b) => Rank(a.Index?.PageCount).CompareTo(Rank(b.Index?.PageCount)),
            _ => (a, b) => 0,
        };

        // Descending only flips the primary column; the tie breaker (name) stays ascending so the order is stable and predictable.
        var comparer = Comparer<FileEntry>.Create((a, b) =>
        {
            var c = compare(a, b);
            if (c != 0)
            {
                return descending ? -c : c;
            }

            return byName.Compare(a, b);
        });

        // List.Sort is unstable; the name tie breaker plus key makes the order total.
        var list = files.ToList();
        list.Sort(comparer);
        return list;
    }

    /// <summary>True if the row matches the filter text (name or series).</summary>
    public static bool Matches(string name, string? series, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return true;
        }

        return name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || (series?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false);
    }

    /// <summary>Format label by content (index) or, until indexed, by file extension.</summary>
    public static string FormatLabel(FileEntry entry)
    {
        if (entry.IsFolderComic)
        {
            return "Ordner";
        }

        var format = entry.Index?.Format ?? ArchiveFormat.Unknown;
        if (format != ArchiveFormat.Unknown)
        {
            return LabelOf(format);
        }

        return entry.Index is not null ? "?" : "";
    }

    /// <summary>Format label from the extension (fallback while the index row is missing).</summary>
    public static string FormatByExtension(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".cbz" or ".zip" => "CBZ",
        ".cbr" or ".rar" => "CBR",
        ".cb7" or ".7z" => "CB7",
        ".cbt" or ".tar" => "CBT",
        _ => "",
    };

    /// <summary>Label of an archive format.</summary>
    public static string LabelOf(ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => "ZIP",
        ArchiveFormat.Rar => "RAR",
        ArchiveFormat.SevenZip => "7Z",
        ArchiveFormat.Tar => "TAR",
        ArchiveFormat.Folder => "Ordner",
        _ => "?",
    };

    /// <summary>True if the file cannot be written: capabilities forbid tag writing or the root is read-only.</summary>
    public static bool IsReadOnly(FileEntry entry, bool rootReadOnly) =>
        rootReadOnly || (entry.Capabilities is { } caps && !caps.CanWriteTags && !caps.NeedsConversionToWrite);

    /// <summary>Tooltip text of the read-only column.</summary>
    public static string? ReadOnlyReason(FileEntry entry, bool rootReadOnly) =>
        rootReadOnly ? "Schreibgeschützte Freigabe" : entry.Capabilities?.ReadOnlyReason ?? entry.Capabilities?.UnsupportedReason;

    /// <summary>Size as text ("45,2 MB"), culture-invariant (dot decimal), binary units.</summary>
    public static string FormatSize(long? bytes)
    {
        if (bytes is null)
        {
            return "";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes.Value;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes.Value.ToString(CultureInfo.InvariantCulture)} B"
            : $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    /// <summary>Modified date as text (invariant, local time, "yyyy-MM-dd HH:mm").</summary>
    public static string FormatDate(DateTime? utc) =>
        utc is null ? "" : DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>German text for a (English) listing error of the browser service.</summary>
    public static string ErrorText(string? error)
    {
        if (string.IsNullOrEmpty(error))
        {
            return "";
        }

        if (error.StartsWith("Folder not found", StringComparison.Ordinal))
        {
            return "Der Ordner existiert nicht (mehr).";
        }

        if (error.StartsWith("Share not available", StringComparison.Ordinal))
        {
            return "Die Freigabe ist nicht verfügbar.";
        }

        if (error.Contains("unknown root", StringComparison.Ordinal))
        {
            return "Diese Freigabe ist nicht konfiguriert.";
        }

        return error.StartsWith("Access denied", StringComparison.Ordinal)
            ? "Zugriff verweigert."
            : "Der Ordner konnte nicht gelesen werden.";
    }

    /// <summary>Tags column: the formats found ("CR/CIX", "CBL"), ✔ if present but unclassified, – if none, empty while not indexed.</summary>
    public static string TagsText(FileEntry entry) =>
        entry.Index is null ? "" : !entry.Index.HasTags ? "–" : entry.Index.TagKinds == 0 ? "✔" : ComicBaeqqer.Tagging.Index.IndexTagKinds.Label(entry.Index.TagKinds);

    private static int TagRank(FileEntry e) => e.Index is null ? 0 : e.Index.HasTags ? 2 : 1;

    private static long Rank(long? v) => v ?? -1;

    private static long Rank(int? v) => v ?? -1;
}
