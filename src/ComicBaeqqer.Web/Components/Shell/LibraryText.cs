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
    /// <summary>Icon of a download folder (arrow down into a tray).</summary>
    public const string DownloadIcon = Icons.Material.Filled.MoveToInbox;

    /// <summary>Icon of the comic target folder (bookshelf).</summary>
    public const string ComicTargetIcon = Icons.Material.Filled.LibraryBooks;

    /// <summary>Icon of the manga target folder (open book).</summary>
    public const string MangaTargetIcon = Icons.Material.Filled.AutoStories;

    /// <summary>German plural name of a category ("Comics", "Manga"); unknown ids are shown as they are.</summary>
    public static string CategoryName(string? category) => LibraryCategories.Normalize(category) switch
    {
        LibraryCategories.Comic => "Comics",
        LibraryCategories.Manga => "Manga",
        var other => other,
    };

    /// <summary>Tooltip of a folder role ("Download-Ordner", "Zielordner: Comics"); null for no role.</summary>
    public static string? Tooltip(LibraryFolderInfo info) => info.Kind switch
    {
        LibraryFolderKind.Download => "Download-Ordner",
        LibraryFolderKind.Target => "Zielordner: " + CategoryName(info.Category),
        _ => null,
    };

    /// <summary>Icon of a folder role; null for no role.</summary>
    public static string? Icon(LibraryFolderInfo info) => info.Kind switch
    {
        LibraryFolderKind.Download => DownloadIcon,
        LibraryFolderKind.Target => TargetIcon(info.Category),
        _ => null,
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
    public sealed record QuickJump(string Label, FileLocation Folder, string Icon);

    /// <summary>Quick-jump targets of the group "Downloads" (all download folders, in settings order).</summary>
    public static IReadOnlyList<QuickJump> DownloadJumps(LibraryFolderMap map) =>
        [.. map.DownloadFolders.Select(f => new QuickJump(f.ToString(), f, DownloadIcon))];

    /// <summary>Quick-jump targets of the group "Bibliothek" (one per category with a target folder).</summary>
    public static IReadOnlyList<QuickJump> LibraryJumps(LibraryFolderMap map) =>
        [.. map.Targets.Select(t => new QuickJump(CategoryName(t.Category), t.Folder, TargetIcon(t.Category)))];
}
