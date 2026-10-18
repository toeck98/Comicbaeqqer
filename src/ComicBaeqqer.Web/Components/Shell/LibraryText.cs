using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using MudBlazor;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>
/// German texts, icons and lookups for the folder roles of plan 09 section 9.1 (download folders, target folders per category).
/// Shared by the roots tree, the breadcrumb, the folder picker, the quick-jump icons and the settings tab "Ablage".
/// </summary>
public static class LibraryText
{
    /// <summary>Icon of a general download folder (inbox tray; shape differs per category, not only the colour).</summary>
    public const string DownloadIcon = Icons.Material.Filled.MoveToInbox;

    /// <summary>Icon of a comic download folder (arrow down into a tray).</summary>
    public const string DownloadComicIcon = Icons.Material.Filled.Download;

    /// <summary>Icon of a manga download folder (arrow into an open box).</summary>
    public const string DownloadMangaIcon = Icons.Material.Filled.SaveAlt;

    /// <summary>Icon of the comic target folder (bookshelf).</summary>
    public const string ComicTargetIcon = Icons.Material.Filled.LibraryBooks;

    /// <summary>Icon of the manga target folder (open book).</summary>
    public const string MangaTargetIcon = Icons.Material.Filled.AutoStories;

    /// <summary>Colour of the general download folder (neutral grey-blue).</summary>
    public const string GeneralColor = "#78909c";

    /// <summary>Colour of comic folders (blue, download and target alike).</summary>
    public const string ComicColor = "#1e88e5";

    /// <summary>Colour of manga folders (orange, download and target alike).</summary>
    public const string MangaColor = "#fb8c00";

    /// <summary>German plural name of a category ("Comics", "Manga"); unknown ids are shown as they are.</summary>
    public static string CategoryName(string? category) => LibraryCategories.Normalize(category) switch
    {
        LibraryCategories.Comic => "Comics",
        LibraryCategories.Manga => "Manga",
        var other => other,
    };

    /// <summary>German singular label of a category ("Comic", "Manga") for role names; unknown ids are shown as they are.</summary>
    public static string CategoryLabel(string? category) => LibraryCategories.Normalize(category) switch
    {
        LibraryCategories.Comic => "Comic",
        LibraryCategories.Manga => "Manga",
        var other => other,
    };

    /// <summary>German label of a download category ("Allgemein", "Comic", "Manga").</summary>
    public static string DownloadCategoryLabel(string? category) => DownloadCategories.Normalize(category) switch
    {
        DownloadCategories.Comic => "Comic",
        DownloadCategories.Manga => "Manga",
        _ => "Allgemein",
    };

    /// <summary>
    /// Name of a folder role for tooltip and aria-label ("Download-Ordner (Comic)", "Download-Ordner (Allgemein, es wird beim Verschieben gefragt)",
    /// "Zielordner Manga"); null for no role.
    /// </summary>
    public static string? Tooltip(LibraryFolderInfo info) => info.Kind switch
    {
        LibraryFolderKind.Download => DownloadRoleName(info.DownloadCategory),
        LibraryFolderKind.Target => "Zielordner " + CategoryLabel(info.Category),
        _ => null,
    };

    /// <summary>Role name of a download folder of the given category.</summary>
    public static string DownloadRoleName(string? category) => DownloadCategories.Normalize(category) switch
    {
        DownloadCategories.Comic => "Download-Ordner (Comic)",
        DownloadCategories.Manga => "Download-Ordner (Manga)",
        _ => "Download-Ordner (Allgemein, es wird beim Verschieben gefragt)",
    };

    /// <summary>Icon of a folder role; null for no role.</summary>
    public static string? Icon(LibraryFolderInfo info) => info.Kind switch
    {
        LibraryFolderKind.Download => DownloadIconOf(info.DownloadCategory),
        LibraryFolderKind.Target => TargetIcon(info.Category),
        _ => null,
    };

    /// <summary>Colour (CSS value) of a folder role; null for no role.</summary>
    public static string? Color(LibraryFolderInfo info) => info.Kind switch
    {
        LibraryFolderKind.Download => DownloadCategories.Normalize(info.DownloadCategory) switch
        {
            DownloadCategories.Comic => ComicColor,
            DownloadCategories.Manga => MangaColor,
            _ => GeneralColor,
        },
        LibraryFolderKind.Target => LibraryCategories.Normalize(info.Category) == LibraryCategories.Manga ? MangaColor : ComicColor,
        _ => null,
    };

    /// <summary>Warning text for a comic/manga download folder without a target folder of its category (settings tab "Ablage").</summary>
    public static string MissingTargetWarning(string category) =>
        $"Für die Kategorie {CategoryLabel(category)} ist kein Zielordner festgelegt. Verschieben ist erst möglich, wenn einer festgelegt ist.";

    /// <summary>Download icon of a download category (a different shape per category).</summary>
    public static string DownloadIconOf(string? category) => DownloadCategories.Normalize(category) switch
    {
        DownloadCategories.Comic => DownloadComicIcon,
        DownloadCategories.Manga => DownloadMangaIcon,
        _ => DownloadIcon,
    };

    /// <summary>Target icon of a category (the comic shelf for every category without an icon of its own).</summary>
    public static string TargetIcon(string? category) =>
        LibraryCategories.Normalize(category) == LibraryCategories.Manga ? MangaTargetIcon : ComicTargetIcon;

    /// <summary>Folder map of the current settings (empty map when no settings store is available).</summary>
    public static LibraryFolderMap MapOf(ISettingsStore? store) => new(store?.Current.Library);

    /// <summary>One quick-jump target of the collapsed explorer rail.</summary>
    /// <param name="Label">Short label of the target ("Download-Ordner", "Comics").</param>
    /// <param name="Folder">Folder to open.</param>
    /// <param name="Icon">Icon of the role.</param>
    /// <param name="Role">Folder role (tooltip, aria-label, colour).</param>
    public sealed record QuickJump(string Label, FileLocation Folder, string Icon, LibraryFolderInfo Role);

    /// <summary>Quick-jump targets of the group "Downloads" (all download folders, in settings order).</summary>
    public static IReadOnlyList<QuickJump> DownloadJumps(LibraryFolderMap map) =>
        [.. map.DownloadFolders.Select(f => new QuickJump(f.ToString(), f, DownloadIconOf(map.DownloadCategoryOf(f)), map.Classify(f)))];

    /// <summary>Quick-jump targets of the group "Bibliothek" (one per category with a target folder).</summary>
    public static IReadOnlyList<QuickJump> LibraryJumps(LibraryFolderMap map) =>
        [.. map.Targets.Select(t => new QuickJump(CategoryName(t.Category), t.Folder, TargetIcon(t.Category), map.Classify(t.Folder)))];
}
