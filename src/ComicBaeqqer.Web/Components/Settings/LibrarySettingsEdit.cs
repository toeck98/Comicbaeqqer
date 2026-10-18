using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Components.Settings;

/// <summary>Edit operations of the settings tab "Ablage" on a <see cref="LibrarySettings"/> clone (pure, testable).</summary>
internal static class LibrarySettingsEdit
{
    /// <summary>Adds a download folder unless it is already listed. Returns false for a duplicate.</summary>
    public static bool AddDownload(LibrarySettings library, FileLocation folder)
    {
        if (library.DownloadFolders.Any(d => FileLocation.Comparer.Equals(d.ToLocation(), folder)))
        {
            return false;
        }

        // new download folders start as "general": nothing is filed without asking
        library.DownloadFolders.Add(new LibraryFolderSetting { Root = folder.RootName, Path = folder.RelativePath, Category = DownloadCategories.General });
        return true;
    }

    /// <summary>Sets the category of the download folder at <paramref name="index"/> (unknown values become general; bad index = no change).</summary>
    public static void SetCategory(LibrarySettings library, int index, string? category)
    {
        if (index >= 0 && index < library.DownloadFolders.Count)
        {
            library.DownloadFolders[index].Category = DownloadCategories.Normalize(category);
        }
    }

    /// <summary>Sets (or replaces) the one target folder of a category.</summary>
    public static void SetTarget(LibrarySettings library, string category, FileLocation folder)
    {
        var id = LibraryCategories.Normalize(category);
        var existing = library.Targets.FirstOrDefault(t => LibraryCategories.Normalize(t.Category) == id);
        if (existing is null)
        {
            library.Targets.Add(new LibraryTargetSetting { Category = id, Root = folder.RootName, Path = folder.RelativePath });
        }
        else
        {
            existing.Root = folder.RootName;
            existing.Path = folder.RelativePath;
        }
    }

    /// <summary>Removes the target folder of a category.</summary>
    public static void ClearTarget(LibrarySettings library, string category)
    {
        var id = LibraryCategories.Normalize(category);
        library.Targets.RemoveAll(t => LibraryCategories.Normalize(t.Category) == id);
    }
}
