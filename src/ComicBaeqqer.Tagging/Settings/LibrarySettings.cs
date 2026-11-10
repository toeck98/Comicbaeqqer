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

    /// <summary>
    /// Category of a download folder (plan 11 11.1): <c>general</c> (default, asked when filing), <c>comic</c> or <c>manga</c>
    /// (see <see cref="DownloadCategories"/>). Unknown or missing values count as <c>general</c>; ignored for other uses of this type.
    /// </summary>
    public string Category { get; set; } = DownloadCategories.General;

    /// <summary>
    /// Last choice for files of this (general) download folder in the dialog "In welche Bibliothek?" (plan 11 11.1; see
    /// <c>GeneralLibraryChoices</c>). Only preselects the question, which still appears every time. Empty = nothing remembered.
    /// </summary>
    public string RememberedGeneralChoice { get; set; } = "";

    /// <summary>The folder as a <see cref="FileLocation"/>.</summary>
    public FileLocation ToLocation() => new(Root, Path);
}

/// <summary>Ids of the categories of a download folder (plan 11 11.1).</summary>
public static class DownloadCategories
{
    /// <summary>Mixed or unclear: the user is asked into which library to file.</summary>
    public const string General = "general";

    /// <summary>Only comics: files go to the comic library without asking.</summary>
    public const string Comic = LibraryCategories.Comic;

    /// <summary>Only manga: files go to the manga library without asking.</summary>
    public const string Manga = LibraryCategories.Manga;

    /// <summary>All ids in display order.</summary>
    public static IReadOnlyList<string> All { get; } = [General, Comic, Manga];

    /// <summary>Tolerant normalisation: trimmed, lower-case; anything unknown (or null) becomes <see cref="General"/>.</summary>
    public static string Normalize(string? category)
    {
        var id = (category ?? "").Trim().ToLowerInvariant();
        return id is Comic or Manga ? id : General;
    }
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

    /// <summary>State key of the setup hint the user chose to hide (plan 11 11.2); empty = none hidden. The hint returns when the state key changes.</summary>
    public string HintDismissed { get; set; } = "";

    /// <summary>Default filing mode when files are selected (plan 11 11.3): <c>files</c> (default) or <c>folder</c> (see <see cref="FilingModeIds"/>).</summary>
    public string DefaultModeForFiles { get; set; } = FilingModeIds.Files;

    /// <summary>Default filing mode of the folder action "Serie fertig: Ordner" (plan 11 11.3): <c>folder</c> (default) or <c>files</c>.</summary>
    public string DefaultModeForFolder { get; set; } = FilingModeIds.Folder;

    /// <summary>Switch "Serienordner im Zielordner anlegen" for the mode "single files" (default on).</summary>
    public bool CreateSeriesFolder { get; set; } = true;

    /// <summary>Series folder template (same variables as the rename template; default <c>{series}</c>).</summary>
    public string SeriesFolderTemplate { get; set; } = "{series}";

    /// <summary>Default transfer of a whole folder: <c>move</c> (default) or <c>copy</c>.</summary>
    public string FolderTransfer { get; set; } = FolderTransferIds.Move;

    /// <summary>Rename the folder in the library by the series folder template when a whole folder is taken along (default off = keep the name).</summary>
    public bool RenameFolderByTemplate { get; set; }

    /// <summary>Patterns (<c>*</c> and <c>?</c>, e.g. <c>*.nfo</c>, <c>Thumbs.db</c>) of entries that are NOT taken along with a whole folder (default none).</summary>
    public List<string> ExcludePatterns { get; set; } = [];

    /// <summary>
    /// Append the detected format (TPB, One-Shot, Annual) to the series name when a file is filed into the library (plan 15 15.5;
    /// default on). Off: only a choice made by hand in the filing preview appends a suffix.
    /// </summary>
    public bool AppendFormatSuffix { get; set; } = true;

    /// <summary>Suffix text of a TPB (default <c>(TPB)</c>; blank = default).</summary>
    public string SuffixTpb { get; set; } = ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultTpb;

    /// <summary>Suffix text of a One-Shot (default <c>(One-Shot)</c>; blank = default).</summary>
    public string SuffixOneShot { get; set; } = ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultOneShot;

    /// <summary>Suffix text of an Annual (default <c>(Annual)</c>; blank = default).</summary>
    public string SuffixAnnual { get; set; } = ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultAnnual;

    /// <summary>Suffix text of "Digital" (default <c>(Digital)</c>; blank = default).</summary>
    public string SuffixDigital { get; set; } = ComicBaeqqer.Tagging.Library.FormatSuffix.DefaultDigital;

    /// <summary>
    /// Set "(Digital)" automatically when the file name, the Format field or the scan information says so (plan 15 15.5; default off:
    /// Digital is only set by hand).
    /// </summary>
    public bool DetectDigital { get; set; }
}

/// <summary>Ids of the filing modes in the settings (plan 11 11.3).</summary>
public static class FilingModeIds
{
    /// <summary>Every file is filed on its own by the filing template.</summary>
    public const string Files = "files";

    /// <summary>The whole source folder with all its content is taken along.</summary>
    public const string Folder = "folder";

    /// <summary>Tolerant normalisation; unknown values become <paramref name="fallback"/>.</summary>
    public static string Normalize(string? id, string fallback)
    {
        var value = (id ?? "").Trim().ToLowerInvariant();
        return value is Files or Folder ? value : fallback;
    }
}

/// <summary>Ids of the transfer of a whole folder in the settings (plan 11 11.3).</summary>
public static class FolderTransferIds
{
    /// <summary>Move (the source is removed).</summary>
    public const string Move = "move";

    /// <summary>Copy with verification (the source stays).</summary>
    public const string Copy = "copy";

    /// <summary>Tolerant normalisation: anything but <c>copy</c> is <c>move</c>.</summary>
    public static string Normalize(string? id) => string.Equals((id ?? "").Trim(), Copy, StringComparison.OrdinalIgnoreCase) ? Copy : Move;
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

/// <summary>A configured download folder with its category (see <see cref="DownloadCategories"/>).</summary>
public sealed record DownloadFolderInfo(FileLocation Folder, string Category);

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
/// <remarks><see cref="DownloadCategory"/> is set for download folders (effective category, plan 11).</remarks>
public sealed record LibraryFolderInfo(LibraryFolderKind Kind, string? Category = null, string? DownloadCategory = null)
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
    private readonly List<(FileLocation Folder, string Category)> _downloadsWithCategory;
    private readonly List<(string Category, FileLocation Folder)> _targets;

    /// <summary>Creates the map from a settings snapshot (null = nothing configured).</summary>
    public LibraryFolderMap(LibrarySettings? settings)
    {
        var downloads = (settings?.DownloadFolders ?? []).Where(f => f is not null && f.Root.Length > 0).ToList();
        _downloads = [.. downloads.Select(f => f.ToLocation())];
        _downloadsWithCategory = [.. downloads.Select(f => (f.ToLocation(), DownloadCategories.Normalize(f.Category)))];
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

        foreach (var (download, category) in _downloadsWithCategory)
        {
            if (FileLocation.Comparer.Equals(download, folder))
            {
                // the folder is configured itself: its own category, not that of an enclosing download folder
                return new LibraryFolderInfo(LibraryFolderKind.Download, null, category);
            }
        }

        return LibraryFolderInfo.None;
    }

    /// <summary>
    /// Effective download category of a folder or file location (plan 11 11.1): the category of the DEEPEST download folder that is the
    /// location or lies above it; null if the location is outside every download folder.
    /// </summary>
    public string? DownloadCategoryOf(FileLocation? location) => DownloadFolderOf(location)?.Category;

    /// <summary>The deepest download folder containing the location (or equal to it) with its category; null outside the download area.</summary>
    public DownloadFolderInfo? DownloadFolderOf(FileLocation? location)
    {
        if (location is null)
        {
            return null;
        }

        DownloadFolderInfo? best = null;
        var bestDepth = -1;
        foreach (var (folder, category) in _downloadsWithCategory)
        {
            if (!IsSameOrBelow(folder, location))
            {
                continue;
            }

            var depth = folder.RelativePath.Length == 0 ? 0 : folder.RelativePath.Count(c => c == '/') + 1;
            if (depth > bestDepth)
            {
                best = new DownloadFolderInfo(folder, category);
                bestDepth = depth;
            }
        }

        return best;
    }

    /// <summary>The deepest target folder containing the location (or equal to it); null outside the library (plan 14 base folder rule).</summary>
    public FileLocation? TargetFolderOf(FileLocation? location)
    {
        if (location is null)
        {
            return null;
        }

        FileLocation? best = null;
        var bestDepth = -1;
        foreach (var (_, folder) in _targets)
        {
            if (!IsSameOrBelow(folder, location))
            {
                continue;
            }

            var depth = folder.RelativePath.Length == 0 ? 0 : folder.RelativePath.Count(c => c == '/') + 1;
            if (depth > bestDepth)
            {
                best = folder;
                bestDepth = depth;
            }
        }

        return best;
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
