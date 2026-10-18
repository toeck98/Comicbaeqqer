using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Shell;

namespace ComicBaeqqer.Web.Components.Library;

/// <summary>Request of the filing preview dialog ("In Bibliothek verschieben").</summary>
/// <param name="Paths">Files to file (absolute paths).</param>
/// <param name="Title">What is filed ("3 Dateien", "Serie Saga", "Projekt X").</param>
/// <param name="GeneralChoice">Answer of "In welche Bibliothek?" for general files (see <c>GeneralLibraryChoices</c>); default: by the Manga field.</param>
public sealed record LibraryFilingRequest(IReadOnlyList<string> Paths, string Title, string GeneralChoice = GeneralLibraryChoices.ByField);

/// <summary>Result of the filing preview dialog: exactly the approved rows plus the two switches.</summary>
/// <param name="Preview">The approved preview (selection and conflict resolutions applied).</param>
/// <param name="RemoveEmptyFolders">Remove empty download sub folders afterwards.</param>
/// <param name="TakeCompanionFiles">Take companion files of the series folder along.</param>
public sealed record LibraryFilingResult(FilingPreview Preview, bool RemoveEmptyFolders, bool TakeCompanionFiles);

/// <summary>Rows of one series in the preview.</summary>
/// <param name="Series">Series name ("" = unknown).</param>
/// <param name="Rows">Rows in source order.</param>
public sealed record FilingGroup(string Series, IReadOnlyList<FilingRow> Rows)
{
    /// <summary>Heading of the group.</summary>
    public string Title => Series.Length == 0 ? "(ohne Serie)" : Series;

    /// <summary>Number of rows that will be executed.</summary>
    public int SelectedCount => Rows.Count(r => r.Selected && r.CanRun);
}

/// <summary>Pure logic and German texts of the filing preview dialog.</summary>
public static class LibraryFilingLogic
{
    /// <summary>German name of a required field id.</summary>
    public static string FieldName(string id) => id switch
    {
        FilingFields.Series => "Serie",
        FilingFields.Issue => "Nummer",
        FilingFields.ComicVine => "Comic-Vine-ID",
        FilingFields.Year => "Jahr",
        FilingFields.Publisher => "Verlag",
        _ => id,
    };

    /// <summary>German text of a warning.</summary>
    public static string WarningText(FilingWarning warning) => warning.Code switch
    {
        FilingWarnings.NameTooLong => "Name zu lang (wird gekürzt oder ist nicht möglich)",
        FilingWarnings.InvalidCharacters => "Ungültige Zeichen im Namen werden ersetzt",
        FilingWarnings.ReadOnlyTarget => "Ziel liegt in einer Nur-Lesen-Freigabe",
        FilingWarnings.NoTargetFolder => "Für diese Kategorie ist kein Zielordner festgelegt",
        FilingWarnings.AlreadyInPlace => "Liegt schon am Ziel",
        FilingWarnings.LibraryUndecided => "Bibliothek wählen, sonst wird die Datei nicht verschoben",
        FilingWarnings.FieldContradictsFolder => warning.Message.Contains("say manga", StringComparison.Ordinal)
            ? "Metadaten sagen Manga, Ordner ist Comic"
            : "Metadaten sagen Comic, Ordner ist Manga",
        _ => warning.Message,
    };

    /// <summary>German label of a conflict.</summary>
    public static string ConflictText(FilingConflict conflict) => conflict switch
    {
        FilingConflict.Duplicate => "Dublette: dieselbe Datei liegt schon am Ziel",
        FilingConflict.Different => "Ziel existiert (andere Datei)",
        _ => "",
    };

    /// <summary>German label of a resolution.</summary>
    public static string ResolutionText(FilingResolution resolution) => resolution switch
    {
        FilingResolution.KeepBoth => "Mit Zusatz (1) ablegen",
        FilingResolution.Replace => "Vorhandene Datei in den Papierkorb und ersetzen",
        FilingResolution.TrashSource => "Quelle in den Papierkorb",
        _ => "Überspringen",
    };

    /// <summary>The resolutions offered for a conflict (Skip first = default).</summary>
    public static IReadOnlyList<FilingResolution> ResolutionsFor(FilingConflict conflict) => conflict switch
    {
        FilingConflict.Duplicate => [FilingResolution.Skip, FilingResolution.TrashSource],
        FilingConflict.Different => [FilingResolution.Skip, FilingResolution.KeepBoth, FilingResolution.Replace],
        _ => [],
    };

    /// <summary>"Nicht bereit: Serie, Nummer" or "" for ready rows.</summary>
    public static string NotReadyText(FilingRow row) =>
        row.Ready ? "" : "Nicht bereit: " + string.Join(", ", row.MissingFields.Select(FieldName));

    /// <summary>Rows grouped by series (series ordered naturally, rows in input order).</summary>
    public static IReadOnlyList<FilingGroup> Group(FilingPreview preview) =>
    [
        .. preview.Rows
            .GroupBy(r => r.Series, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, ComicBaeqqer.Core.Text.NaturalPathComparer.Instance)
            .Select(g => new FilingGroup(g.First().Series, [.. g])),
    ];

    /// <summary>
    /// Carries the user's choices over to a freshly computed preview (after the template, the required fields or a category changed):
    /// rows keep their selection and conflict resolution as long as the row can still run and the resolution still applies.
    /// </summary>
    public static FilingPreview Carry(FilingPreview fresh, IReadOnlyDictionary<string, bool> selection, IReadOnlyDictionary<string, FilingResolution> resolutions) =>
        fresh with
        {
            Rows =
            [
                .. fresh.Rows.Select(r =>
                {
                    var selected = selection.TryGetValue(r.Source, out var s) ? s && r.CanRun : r.Selected;
                    var resolution = resolutions.TryGetValue(r.Source, out var o) && ResolutionsFor(r.Conflict).Contains(o) ? o : FilingResolution.Skip;
                    return r with { Selected = selected, Resolution = resolution };
                }),
            ],
        };

    /// <summary>One line below the table: what really happens with the selected rows (a conflict row set to "skip" is not filed).</summary>
    public static string Summary(FilingPreview preview)
    {
        var selected = preview.Selected.ToList();
        var notReady = preview.Rows.Count(r => !r.Ready);
        var undecided = preview.Rows.Count(r => r.Undecided);
        var skipped = selected.Count(r => r.Conflict != FilingConflict.None && r.Resolution == FilingResolution.Skip);
        var trashed = selected.Count(r => r.Resolution == FilingResolution.TrashSource);
        var filed = selected.Count - skipped - trashed;
        var conflicts = selected.Count(r => r.Conflict != FilingConflict.None && r.Resolution is FilingResolution.KeepBoth or FilingResolution.Replace);
        var text = filed == 1 ? "1 Datei wird in die Bibliothek verschoben" : $"{filed} Dateien werden in die Bibliothek verschoben";
        if (notReady > 0)
        {
            text += $", {notReady} nicht bereit";
        }

        if (undecided > 0)
        {
            text += $", {undecided} ohne Bibliothek (bitte wählen)";
        }

        if (conflicts > 0)
        {
            text += $", {conflicts} mit vorhandenem Ziel";
        }

        if (skipped > 0)
        {
            text += $", {skipped} mit vorhandenem Ziel übersprungen";
        }

        if (trashed > 0)
        {
            text += $", {trashed} Quelle(n) in den Papierkorb";
        }

        return text + ".";
    }

    /// <summary>German text for the reasons the filing service reports in English ("not filed" after auto-tag).</summary>
    public static string GermanReason(string reason) => reason
        .Replace("required fields are missing (", "Pflichtfelder fehlen (", StringComparison.Ordinal)
        .Replace("the file already is at its target", "liegt schon am Ziel", StringComparison.Ordinal)
        .Replace("the target exists and is the same file (duplicate)", "Ziel existiert (gleiche Datei)", StringComparison.Ordinal)
        .Replace("the target already exists", "Ziel existiert bereits", StringComparison.Ordinal)
        .Replace("not selected", "nicht ausgewählt", StringComparison.Ordinal);

    /// <summary>Text of the result notification after a job.</summary>
    public static string ResultText(int filed, int skipped, int failed, int folders)
    {
        var text = $"In die Bibliothek verschoben: {filed}";
        if (skipped > 0)
        {
            text += $", {skipped} übersprungen";
        }

        if (failed > 0)
        {
            text += $", {failed} fehlgeschlagen";
        }

        if (folders > 0)
        {
            text += $", {folders} leere Ordner entfernt";
        }

        return text + ".";
    }

    /// <summary>Label of the empty option of an undecided row.</summary>
    public const string ChooseLibraryText = "Bitte wählen";

    /// <summary>Category options of a row: every known category plus the row's own.</summary>
    public static IReadOnlyList<string> Categories(string? current) =>
        [.. LibraryCategories.Known.Append(LibraryCategories.Normalize(current)).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>Display name of a category.</summary>
    public static string CategoryName(string category) => LibraryText.CategoryName(category);
}
