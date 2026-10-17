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

        library.DownloadFolders.Add(new LibraryFolderSetting { Root = folder.RootName, Path = folder.RelativePath });
        return true;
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
