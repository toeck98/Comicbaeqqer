namespace ComicBaeqqer.Tagging.Settings;

/// <summary>
/// Sorting tagged files into folders by their tags where they lie ("Einsortieren", docs/plans/14-nach-tags-einsortieren.md 14.4).
/// Older settings files without this group get the defaults (KI-REQ-13).
/// </summary>
public sealed class FolderSortSettings
{
    /// <summary>The folder template used when <see cref="FolderTemplate"/> is empty and the library has no series folder template.</summary>
    public const string DefaultTemplate = "{series}";

    /// <summary>
    /// Folder template (same language as the rename template; several levels with <c>/</c>, e.g. <c>{publisher}/{series} ({volume})</c>).
    /// Empty (default) = the series folder template of the library (<see cref="LibrarySettings.SeriesFolderTemplate"/>, i.e. <c>{series}</c>).
    /// </summary>
    public string FolderTemplate { get; set; } = "";

    /// <summary>Fields a file needs before it is sorted (ids of <see cref="FilingFields"/>; default the series).</summary>
    public List<string> RequiredFields { get; set; } = [FilingFields.Series];

    /// <summary>Remove folders left empty at the old place after sorting (default on); never a base, download or target folder or a share root.</summary>
    public bool RemoveEmptyFolders { get; set; } = true;

    /// <summary>Default of the auto-tag switch "Nach Auto-Tag in Ordner einsortieren" (default off).</summary>
    public bool SortAfterAutoTag { get; set; }

    /// <summary>The template that is actually used: <see cref="FolderTemplate"/>, else the series folder template of the library, else <see cref="DefaultTemplate"/>.</summary>
    public string EffectiveTemplate(LibrarySettings? library)
    {
        if (!string.IsNullOrWhiteSpace(FolderTemplate))
        {
            return FolderTemplate.Trim();
        }

        return string.IsNullOrWhiteSpace(library?.SeriesFolderTemplate) ? DefaultTemplate : library.SeriesFolderTemplate.Trim();
    }
}
