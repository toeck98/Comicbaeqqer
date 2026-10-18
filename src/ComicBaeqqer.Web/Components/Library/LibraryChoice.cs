using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Components.Library;

/// <summary>Request of the dialog "In welche Bibliothek?" (plan 11 11.1, only for general files).</summary>
/// <param name="GeneralCount">Number of general files (general download folders or outside every download folder).</param>
/// <param name="TotalCount">Number of all files of the action (more than <paramref name="GeneralCount"/> in a mixed selection).</param>
/// <param name="Preselected">Remembered choice (see <see cref="GeneralLibraryChoices"/>), empty = none.</param>
/// <param name="RememberPreselected">True if the choice was remembered, so the checkbox starts checked.</param>
public sealed record LibraryChoiceRequest(int GeneralCount, int TotalCount, string Preselected = "", bool RememberPreselected = false);

/// <summary>Answer of the dialog "In welche Bibliothek?".</summary>
/// <param name="Choice">One of <see cref="GeneralLibraryChoices"/> (comic, manga, field).</param>
/// <param name="Remember">Remember the choice for the download folders involved (preselection only).</param>
public sealed record LibraryChoiceResult(string Choice, bool Remember);

/// <summary>Pure logic and German texts around the choice for general files.</summary>
public static class LibraryChoiceLogic
{
    /// <summary>Introduction of the question.</summary>
    public static string Header(LibraryChoiceRequest request)
    {
        var one = request.GeneralCount == 1;
        var files = one ? "1 Datei" : $"{request.GeneralCount} Dateien";
        var liegen = one ? "liegt" : "liegen";
        return request.TotalCount > request.GeneralCount
            ? $"{files} {liegen} in Allgemein-Ordnern oder außerhalb der Download-Ordner. Die übrigen Dateien richten sich nach der Kategorie ihres Download-Ordners."
            : $"{files} {liegen} in Allgemein-Ordnern oder außerhalb der Download-Ordner, deshalb wird gefragt.";
    }

    /// <summary>The remembered choice of the general download folders involved: the first non-empty one, "" if none.</summary>
    public static string Remembered(IEnumerable<string> paths, LibrarySettings library, ComicBaeqqer.Core.FileSystem.IFileAccessPolicy policy)
    {
        var map = new LibraryFolderMap(library);
        foreach (var folder in LibraryFilingScope.GeneralFolders(paths, map, policy))
        {
            var remembered = library.DownloadFolders
                .Where(f => ComicBaeqqer.Core.FileSystem.FileLocation.Comparer.Equals(f.ToLocation(), folder.Folder))
                .Select(f => GeneralLibraryChoices.Normalize(f.RememberedGeneralChoice))
                .FirstOrDefault(c => c.Length > 0);
            if (!string.IsNullOrEmpty(remembered))
            {
                return remembered;
            }
        }

        return "";
    }

    /// <summary>Copy of the settings in which the general folders of <paramref name="folders"/> carry (or lose) the remembered choice.</summary>
    public static AppSettings WithRemembered(AppSettings current, IEnumerable<DownloadFolderInfo> folders, string choice, bool remember)
    {
        var updated = current.Clone();
        var targets = folders.Select(f => f.Folder).ToList();
        foreach (var setting in updated.Library.DownloadFolders)
        {
            if (targets.Any(t => ComicBaeqqer.Core.FileSystem.FileLocation.Comparer.Equals(t, setting.ToLocation())))
            {
                setting.RememberedGeneralChoice = remember ? GeneralLibraryChoices.Normalize(choice) : "";
            }
        }

        return updated;
    }

    /// <summary>German text of the choice for general files in the auto-tag dialog.</summary>
    public static string ChoiceText(string choice) => GeneralLibraryChoices.Normalize(choice) switch
    {
        GeneralLibraryChoices.Comic => "Comic",
        GeneralLibraryChoices.Manga => "Manga",
        GeneralLibraryChoices.ByField => "Nach Feld „Manga“",
        _ => "Nicht verschieben",
    };
}
