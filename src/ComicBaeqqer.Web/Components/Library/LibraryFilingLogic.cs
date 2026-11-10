using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Shell;

namespace ComicBaeqqer.Web.Components.Library;

/// <summary>Request of the filing preview dialog ("In Bibliothek verschieben").</summary>
/// <param name="Paths">Files to file (absolute paths).</param>
/// <param name="Title">What is filed ("3 Dateien", "Serie Saga", "Projekt X").</param>
/// <param name="GeneralChoice">Answer of "In welche Bibliothek?" for general files (see <c>GeneralLibraryChoices</c>); default: by the Manga field.</param>
/// <param name="FolderEntry">True when started from the folder action "Serie fertig" (default mode: whole folder, plan 11 11.3).</param>
/// <param name="SourceFolder">The folder of the folder action (absolute); null for selections and projects.</param>
public sealed record LibraryFilingRequest(IReadOnlyList<string> Paths, string Title, string GeneralChoice = GeneralLibraryChoices.ByField, bool FolderEntry = false, string? SourceFolder = null);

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
        FilingWarnings.SimilarFolder => "Ähnlicher Ordner im Ziel vorhanden (siehe Vorschlag unten)",
        FilingWarnings.LibraryUndecided => "Bibliothek wählen, sonst wird die Datei nicht verschoben",
        FilingWarnings.FormatSuffixNotWritable => "Die Tags dieser Datei sind schreibgeschützt: kein Format-Zusatz am Seriennamen",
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

    /// <summary>Text of the automatic choice: "automatisch (erkannt: TPB)".</summary>
    public static string AutoFormatText(FormatDetection detected) => $"automatisch (erkannt: {FormatSuffix.DisplayName(detected.Kind)})";

    /// <summary>German text of one choice of the format suffix list.</summary>
    public static string FormatChoiceText(FormatChoiceKind kind, FormatDetection detected) => kind switch
    {
        FormatChoiceKind.Auto => AutoFormatText(detected),
        FormatChoiceKind.None => "keiner",
        FormatChoiceKind.Tpb => "TPB",
        FormatChoiceKind.OneShot => "One-Shot",
        FormatChoiceKind.Annual => "Annual",
        _ => kind.ToString(),
    };

    /// <summary>The choices of the format suffix list in display order.</summary>
    public static IReadOnlyList<FormatChoiceKind> FormatChoices { get; } =
        [FormatChoiceKind.Auto, FormatChoiceKind.None, FormatChoiceKind.Tpb, FormatChoiceKind.OneShot, FormatChoiceKind.Annual];

    /// <summary>Parses the value of the format select; unknown text means automatic.</summary>
    public static FormatChoiceKind ParseFormatChoice(string? value) => Enum.TryParse<FormatChoiceKind>(value, out var kind) ? kind : FormatChoiceKind.Auto;

    /// <summary>
    /// Sets the format choice and/or the Digital choice for some rows (one row, or all marked rows with the bulk list). A null
    /// <paramref name="kind"/> / <paramref name="digital"/> leaves that part as it is. Returns a new dictionary.
    /// </summary>
    public static Dictionary<string, FormatChoice> WithFormat(IReadOnlyDictionary<string, FormatChoice> current, IEnumerable<string> paths, FormatChoiceKind? kind, bool? digital)
    {
        var result = new Dictionary<string, FormatChoice>(current, StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var old = result.TryGetValue(path, out var existing) ? existing : new FormatChoice();
            var updated = new FormatChoice(kind ?? old.Kind, digital ?? old.Digital);
            if (updated == new FormatChoice())
            {
                result.Remove(path);
            }
            else
            {
                result[path] = updated;
            }
        }

        return result;
    }

    /// <summary>The paths of the marked rows (selected and executable): the target of the bulk selection.</summary>
    public static IReadOnlyList<string> MarkedPaths(FilingPreview preview) => [.. preview.Rows.Where(r => r.Selected && r.CanRun).Select(r => r.Source)];

    /// <summary>"Serie: Batman → Batman (TPB)" for rows that get a suffix, otherwise "".</summary>
    public static string NewSeriesText(FilingRow row) => row.NewSeries is null ? "" : $"Serie: {row.Series} → {row.NewSeries}";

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

    // ---- plan 11 11.3: filing mode, whole folders ---------------------------------------------------------------------------

    /// <summary>German text of a skip code of a folder entry or sub folder.</summary>
    public static string SkipText(string? code) => code switch
    {
        FolderSkipCodes.Excluded => "Ausgeschlossen (Dateimuster)",
        FolderSkipCodes.Link => "Verknüpfung, wird nicht verfolgt (übersprungen)",
        FolderSkipCodes.Unreadable => "Nicht lesbar (Zugriff verweigert), wird nicht verschoben",
        FolderSkipCodes.BadTarget => "Name oder Pfad im Ziel nicht möglich",
        _ => "",
    };

    /// <summary>German name of a kind of file.</summary>
    public static string KindName(FolderEntryKind kind) => kind switch
    {
        FolderEntryKind.Comic => "Comic",
        FolderEntryKind.Image => "Bild",
        FolderEntryKind.Text => "Textdatei",
        _ => "Sonstiges",
    };

    /// <summary>Size as text ("1,5 MB").</summary>
    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : value.ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " " + units[unit];
    }

    /// <summary>Content summary of a folder plan ("24 Comics, 3 Bilder, 2 Textdateien, 1 Sonstiges, 2 Unterordner, 1,2 GB").</summary>
    public static string ContentSummary(FolderPlan plan)
    {
        var parts = new List<string> { plan.ComicCount == 1 ? "1 Comic" : $"{plan.ComicCount} Comics" };
        var images = plan.Count(FolderEntryKind.Image);
        var texts = plan.Count(FolderEntryKind.Text);
        var others = plan.Count(FolderEntryKind.Other);
        if (images > 0)
        {
            parts.Add(images == 1 ? "1 Bild" : $"{images} Bilder");
        }

        if (texts > 0)
        {
            parts.Add(texts == 1 ? "1 Textdatei" : $"{texts} Textdateien");
        }

        if (others > 0)
        {
            parts.Add($"{others} Sonstiges");
        }

        if (plan.SubFolders.Count > 0)
        {
            parts.Add(plan.SubFolders.Count == 1 ? "1 Unterordner" : $"{plan.SubFolders.Count} Unterordner");
        }

        parts.Add(FormatBytes(plan.TotalBytes));
        return string.Join(", ", parts);
    }

    /// <summary>"3 von 24 Comics nicht bereit, bleiben in ..." (empty if every comic goes along).</summary>
    public static string NotReadyNote(FolderPlan plan, string folderDisplay)
    {
        var left = plan.Entries.Count(e => e.Kind == FolderEntryKind.Comic && !e.Selected);
        return left == 0 ? "" : $"{left} von {plan.ComicCount} Comics {(plan.NotReadyComics >= left ? "nicht bereit" : "abgewählt")}, bleiben in {folderDisplay}";
    }

    /// <summary>The choice "ganzen Ordner mitnehmen (n weitere Dateien, x MB)".</summary>
    public static string WholeFolderChoiceText(int extraFiles, long extraBytes) =>
        $"Ganzen Ordner mitnehmen ({(extraFiles == 1 ? "1 weitere Datei" : extraFiles + " weitere Dateien")}, {FormatBytes(extraBytes)})";

    /// <summary>Patterns from the text field (one per line or separated by commas/semicolons).</summary>
    public static IReadOnlyList<string> ParsePatterns(string? text) =>
    [
        .. (text ?? "").Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// Carries the user's choices over to a freshly computed preview: entry selection and conflict resolution per entry and the include
    /// switch per folder. An entry keeps its choice only while it can still run (and the resolution still applies).
    /// </summary>
    public static FilingPreview CarryFolders(FilingPreview fresh, IReadOnlyDictionary<string, bool> entrySelection, IReadOnlyDictionary<string, FilingResolution> entryResolutions, IReadOnlyDictionary<string, bool> folderSelection)
    {
        if (fresh.FolderPlans.Count == 0)
        {
            return fresh;
        }

        return fresh with
        {
            FolderPlans =
            [
                .. fresh.FolderPlans.Select(plan => plan with
                {
                    Selected = folderSelection.TryGetValue(plan.Source, out var include) ? include && plan.CanRun : plan.Selected,
                    Entries =
                    [
                        .. plan.Entries.Select(e =>
                        {
                            var selected = entrySelection.TryGetValue(e.Source, out var s) ? s && e.CanRun : e.Selected;
                            var resolution = entryResolutions.TryGetValue(e.Source, out var o) && ResolutionsFor(e.Conflict).Contains(o) ? o : FilingResolution.Skip;
                            return e with { Selected = selected, Resolution = resolution };
                        }),
                    ],
                }),
            ],
        };
    }

    /// <summary>Summary line of the whole folders ("18 Dateien aus 2 Ordnern werden in die Bibliothek verschoben, 3 bleiben zurück").</summary>
    public static string FolderSummary(FilingPreview preview)
    {
        var folders = preview.SelectedFolders.ToList();
        var files = folders.Sum(f => f.SelectedEntries.Count());
        var left = preview.FolderPlans.Where(f => f.CanRun).Sum(f => f.Entries.Count(e => !e.Selected || !e.CanRun));
        var copy = folders.Count > 0 && folders.All(f => f.Transfer == FolderTransfer.Copy);
        var verb = copy ? "kopiert" : "in die Bibliothek verschoben";
        var text = $"{files} {(files == 1 ? "Datei" : "Dateien")} aus {(folders.Count == 1 ? "1 Ordner" : folders.Count + " Ordnern")} {(files == 1 ? "wird" : "werden")} {verb}";
        if (copy)
        {
            text = text.Replace("kopiert", "in die Bibliothek kopiert", StringComparison.Ordinal);
        }

        if (left > 0)
        {
            text += $", {left} {(left == 1 ? "bleibt" : "bleiben")} in der Quelle";
        }

        return text + ".";
    }

    /// <summary>Result line of a whole folder ("Ordner „Saga“: 6 Dateien verschoben, leerer Quellordner entfernt.").</summary>
    public static string FolderResultText(FolderRunSummary summary)
    {
        var verb = summary.Transfer == FolderTransfer.Copy ? "kopiert" : "verschoben";
        var name = System.IO.Path.GetFileName(summary.Source.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        var text = $"Ordner „{name}“: {summary.Done} {(summary.Done == 1 ? "Datei" : "Dateien")} {verb}";
        if (summary.Skipped > 0)
        {
            text += $", {summary.Skipped} übersprungen";
        }

        if (summary.Failed > 0)
        {
            text += $", {summary.Failed} fehlgeschlagen";
        }

        if (summary.Transfer == FolderTransfer.Move)
        {
            text += summary.SourceRemoved ? ", leerer Quellordner entfernt" : summary.LeftBehind > 0 ? $", {summary.LeftBehind} Dateien bleiben im Quellordner" : "";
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
