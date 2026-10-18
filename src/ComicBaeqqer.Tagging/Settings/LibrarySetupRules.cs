namespace ComicBaeqqer.Tagging.Settings;

/// <summary>A comic or manga download folder whose category has no target folder (plan 11 11.1).</summary>
/// <param name="Index">Index in <see cref="LibrarySettings.DownloadFolders"/>.</param>
/// <param name="Folder">The download folder.</param>
/// <param name="Category">Its category (comic or manga).</param>
public sealed record MissingTargetWarning(int Index, LibraryFolderSetting Folder, string Category);

/// <summary>Soft checks of the library configuration (warnings, never rejections).</summary>
public static class LibrarySetupRules
{
    /// <summary>Comic/manga download folders without a target folder of their category, in settings order.</summary>
    public static IReadOnlyList<MissingTargetWarning> MissingTargets(LibrarySettings? library)
    {
        var result = new List<MissingTargetWarning>();
        if (library is null)
        {
            return result;
        }

        var targets = new HashSet<string>(
            (library.Targets ?? []).Where(t => t is not null && t.Root.Length > 0).Select(t => LibraryCategories.Normalize(t.Category)),
            StringComparer.Ordinal);
        var downloads = library.DownloadFolders ?? [];
        for (var i = 0; i < downloads.Count; i++)
        {
            var folder = downloads[i];
            if (folder is null)
            {
                continue;
            }

            var category = DownloadCategories.Normalize(folder.Category);
            if (category != DownloadCategories.General && !targets.Contains(category))
            {
                result.Add(new MissingTargetWarning(i, folder, category));
            }
        }

        return result;
    }
}
