using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Tagging.Settings;

/// <summary>A folder inside a configured share (root name + relative path with '/'), as stored in settings.json.</summary>
public sealed class LibraryFolderSetting
{
    /// <summary>Name of the share (FileRootOptions.Name).</summary>
    public string Root { get; set; } = "";

    /// <summary>Path relative to the share with '/' separators; "" = the share itself.</summary>
    public string Path { get; set; } = "";

    /// <summary>The folder as a <see cref="FileLocation"/>.</summary>
    public FileLocation ToLocation() => new(Root, Path);
}

/// <summary>The target folder (library) of one category.</summary>
public sealed class LibraryTargetSetting
{
    /// <summary>Category id (see <see cref="LibraryCategories"/>; open for more categories).</summary>
    public string Category { get; set; } = LibraryCategories.Comic;

    /// <summary>Name of the share.</summary>
    public string Root { get; set; } = "";

    /// <summary>Path relative to the share with '/' separators.</summary>
    public string Path { get; set; } = "";

    /// <summary>The folder as a <see cref="FileLocation"/>.</summary>
    public FileLocation ToLocation() => new(Root, Path);
}

/// <summary>Folder roles of plan 09 section 9.1: any number of download folders, exactly one target folder per category.</summary>
public sealed class LibrarySettings
{
    /// <summary>Download folders (new comics are edited here).</summary>
    public List<LibraryFolderSetting> DownloadFolders { get; set; } = [];

    /// <summary>Target folders (library), at most one per category.</summary>
    public List<LibraryTargetSetting> Targets { get; set; } = [];

    /// <summary>Filing template below the target folder (plan 09 9.1, same language as the rename template). Empty = the rename template.</summary>
    public string FilingTemplate { get; set; } = "";

    /// <summary>Fields a file needs before it counts as ready for filing (ids of <see cref="FilingFields"/>; default series and number).</summary>
    public List<string> RequiredFields { get; set; } = [FilingFields.Series, FilingFields.Issue];

    /// <summary>Remove download sub folders that are empty after filing (default on).</summary>
    public bool RemoveEmptyFolders { get; set; } = true;

    /// <summary>Also take companion files of the series folder (cover.jpg, series.json ...) along (default off).</summary>
    public bool TakeCompanionFiles { get; set; }

    /// <summary>Default of the auto-tag switch "Nach Auto-Tag in Bibliothek verschieben" (default off).</summary>
    public bool MoveAfterAutoTag { get; set; }
}

/// <summary>Ids of the fields that can be required for filing (readiness check).</summary>
public static class FilingFields
{
    /// <summary>Series name.</summary>
    public const string Series = "series";

    /// <summary>Issue number.</summary>
    public const string Issue = "issue";

    /// <summary>Comic Vine id (series or issue id).</summary>
    public const string ComicVine = "comicvine";

    /// <summary>Year.</summary>
    public const string Year = "year";

    /// <summary>Publisher.</summary>
    public const string Publisher = "publisher";

    /// <summary>All ids in display order.</summary>
    public static IReadOnlyList<string> All { get; } = [Series, Issue, ComicVine, Year, Publisher];

    /// <summary>Normalised id list: known ids only, de-duplicated, in display order.</summary>
    public static List<string> Clean(IEnumerable<string?>? ids)
    {
        var wanted = new HashSet<string>((ids ?? []).Select(i => (i ?? "").Trim().ToLowerInvariant()), StringComparer.Ordinal);
        return [.. All.Where(wanted.Contains)];
    }
}

/// <summary>Library categories. Ids are stored lower-case; the set is open (any non-empty id is accepted by the settings).</summary>
public static class LibraryCategories
{
    /// <summary>Comics (default).</summary>
    public const string Comic = "comic";

    /// <summary>Manga.</summary>
    public const string Manga = "manga";

    /// <summary>Categories offered by the UI.</summary>
    public static IReadOnlyList<string> Known { get; } = [Comic, Manga];

    /// <summary>Category of a file from its ComicInfo Manga field: Yes / YesAndRightToLeft = manga, everything else = comic.</summary>
    public static string FromMangaField(string? manga) =>
        MetadataEnums.TryParseManga(manga, out var parsed) && parsed is MangaType.Yes or MangaType.YesAndRightToLeft ? Manga : Comic;

    /// <summary>Normalised category id (trimmed, lower-case).</summary>
    public static string Normalize(string? category) => (category ?? "").Trim().ToLowerInvariant();
}

/// <summary>Kind of a folder in the library configuration.</summary>
public enum LibraryFolderKind
{
    /// <summary>Not configured.</summary>
    None,

    /// <summary>Download folder.</summary>
    Download,

    /// <summary>Target folder (library) of a category.</summary>
    Target,
}

/// <summary>Role of one folder. <see cref="Category"/> is set for targets only.</summary>
public sealed record LibraryFolderInfo(LibraryFolderKind Kind, string? Category = null)
{
    /// <summary>No role.</summary>
    public static LibraryFolderInfo None { get; } = new(LibraryFolderKind.None);
}

/// <summary>
/// Lookup over <see cref="LibrarySettings"/> (pure, immutable snapshot): which folder is a download or target folder, and whether a
/// location lies in the download area (the configured folder or anything below it).
/// </summary>
public sealed class LibraryFolderMap
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly List<FileLocation> _downloads;
    private readonly List<(string Category, FileLocation Folder)> _targets;

    /// <summary>Creates the map from a settings snapshot (null = nothing configured).</summary>
    public LibraryFolderMap(LibrarySettings? settings)
    {
        _downloads = [.. (settings?.DownloadFolders ?? []).Where(f => f is not null && f.Root.Length > 0).Select(f => f.ToLocation())];
        _targets = [.. (settings?.Targets ?? []).Where(t => t is not null && t.Root.Length > 0).Select(t => (LibraryCategories.Normalize(t.Category), t.ToLocation()))];
    }

    /// <summary>Download folders.</summary>
    public IReadOnlyList<FileLocation> DownloadFolders => _downloads;

    /// <summary>Target folders with their category.</summary>
    public IReadOnlyList<(string Category, FileLocation Folder)> Targets => _targets;

    /// <summary>Target folder of a category, null if none is configured.</summary>
    public FileLocation? TargetFor(string category)
    {
        var id = LibraryCategories.Normalize(category);
        foreach (var (c, folder) in _targets)
        {
            if (c == id)
            {
                return folder;
            }
        }

        return null;
    }

    /// <summary>Role of exactly this folder (sub folders have none: the icon only marks the configured folder).</summary>
    public LibraryFolderInfo Classify(FileLocation? folder)
    {
        if (folder is null)
        {
            return LibraryFolderInfo.None;
        }

        foreach (var (category, target) in _targets)
        {
            if (FileLocation.Comparer.Equals(target, folder))
            {
                return new LibraryFolderInfo(LibraryFolderKind.Target, category);
            }
        }

        return _downloads.Any(d => FileLocation.Comparer.Equals(d, folder)) ? new LibraryFolderInfo(LibraryFolderKind.Download) : LibraryFolderInfo.None;
    }

    /// <summary>True if the location is a download folder or lies below one.</summary>
    public bool IsInDownloadArea(FileLocation? location) => location is not null && _downloads.Any(d => IsSameOrBelow(d, location));

    /// <summary>True if the location is a target folder or lies below one.</summary>
    public bool IsInTargetArea(FileLocation? location) => location is not null && _targets.Any(t => IsSameOrBelow(t.Folder, location));

    private static bool IsSameOrBelow(FileLocation folder, FileLocation location)
    {
        if (!string.Equals(folder.RootName, location.RootName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (folder.RelativePath.Length == 0)
        {
            return true;
        }

        return location.RelativePath.Equals(folder.RelativePath, PathComparison)
            || location.RelativePath.StartsWith(folder.RelativePath + "/", PathComparison);
    }
}
