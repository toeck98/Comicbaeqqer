using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

/// <summary>Choices for files of general download folders (and files outside every download folder), plan 11 11.1.</summary>
public static class GeneralLibraryChoices
{
    /// <summary>All files into the comic library.</summary>
    public const string Comic = "comic";

    /// <summary>All files into the manga library.</summary>
    public const string Manga = "manga";

    /// <summary>By the Manga field of each file (files without a value count as comic).</summary>
    public const string ByField = "field";

    /// <summary>No choice (empty): the library is undecided; in a preview the user must pick one, after auto-tag the file is not filed.</summary>
    public const string Undecided = "";

    /// <summary>Tolerant normalisation: unknown values become <see cref="Undecided"/>.</summary>
    public static string Normalize(string? choice)
    {
        var id = (choice ?? "").Trim().ToLowerInvariant();
        return id is Comic or Manga or ByField ? id : Undecided;
    }
}

/// <summary>Where the library of a file was decided.</summary>
public enum LibrarySource
{
    /// <summary>From the Manga field (the choice "by field", or the legacy default).</summary>
    Field,

    /// <summary>The user's choice for this file.</summary>
    User,

    /// <summary>The category of the download folder.</summary>
    Folder,

    /// <summary>The choice for general files (comic or manga).</summary>
    General,

    /// <summary>Not decided.</summary>
    Undecided,
}

/// <summary>Result of <c>LibraryFilingService.ResolveLibrary</c>.</summary>
/// <param name="Category">Library category, null if undecided.</param>
/// <param name="Source">How it was decided.</param>
public sealed record LibraryResolution(string? Category, LibrarySource Source)
{
    /// <summary>True when no library could be determined.</summary>
    public bool Undecided => Category is null;
}

/// <summary>Which files of a selection are general (ask the user) and which have a category folder (plan 11 11.1).</summary>
public static class LibraryFilingScope
{
    /// <summary>The effective download folder of a file; null outside every download folder or outside every share.</summary>
    public static DownloadFolderInfo? FolderOf(string path, LibraryFolderMap map, IFileAccessPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(policy);
        return policy.ToLocation(path) is { } location ? map.DownloadFolderOf(location) : null;
    }

    /// <summary>True if the file is general: in a general download folder or outside every download folder.</summary>
    public static bool IsGeneral(string path, LibraryFolderMap map, IFileAccessPolicy policy) =>
        FolderOf(path, map, policy) is not { } folder || DownloadCategories.Normalize(folder.Category) == DownloadCategories.General;

    /// <summary>The general download folders (distinct) that contain files of the selection (for "remember the choice").</summary>
    public static IReadOnlyList<DownloadFolderInfo> GeneralFolders(IEnumerable<string> paths, LibraryFolderMap map, IFileAccessPolicy policy) =>
    [
        .. paths.Select(p => FolderOf(p, map, policy))
            .OfType<DownloadFolderInfo>()
            .Where(f => DownloadCategories.Normalize(f.Category) == DownloadCategories.General)
            .DistinctBy(f => f.Folder, FileLocation.Comparer),
    ];
}
