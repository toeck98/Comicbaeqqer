using System.Globalization;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Sorting;

/// <summary>German texts of the sorting into folders (plan 14): status per row, preview and after-tag summaries.</summary>
public static class FolderSortText
{
    /// <summary>At most this many reasons are listed in the after-tag summary, then "…".</summary>
    public const int MaxReasons = 5;

    /// <summary>German name of a required field id (<see cref="FilingFields"/>).</summary>
    public static string FieldName(string id) => id switch
    {
        FilingFields.Series => "Serie",
        FilingFields.Issue => "Nummer",
        FilingFields.ComicVine => "Comic-Vine-ID",
        FilingFields.Year => "Jahr",
        FilingFields.Publisher => "Verlag",
        _ => id,
    };

    /// <summary>German status of a preview row ("wird verschoben", "schon einsortiert", "fehlende Angaben: Serie" ...).</summary>
    public static string StatusText(FolderSortRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Status switch
        {
            FolderSortStatus.WillMove => row.UsedSimilarFolder is not null ? $"wird verschoben (in „{Path.GetFileName(row.UsedSimilarFolder)}“)" : "wird verschoben",
            FolderSortStatus.SimilarFolder => $"ähnlicher Ordner vorhanden: „{Path.GetFileName(row.SimilarFolders[0])}“ verwenden?",
            _ => Reason(row),
        };
    }

    /// <summary>German reason why a row is not moved ("schon einsortiert", "fehlende Angaben: Serie", "Ziel existiert", "Fehler: …").</summary>
    public static string Reason(FolderSortRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Status switch
        {
            FolderSortStatus.AlreadySorted => "schon einsortiert",
            FolderSortStatus.MissingData => "fehlende Angaben: " + (row.MissingFields.Count > 0 ? string.Join(", ", row.MissingFields.Select(FieldName)) : "Ordnername leer"),
            FolderSortStatus.TargetExists => "Ziel existiert",
            FolderSortStatus.Error => ErrorText(row.ErrorKind),
            FolderSortStatus.SimilarFolder => "ähnlicher Ordner vorhanden",
            _ => "nicht ausgewählt",
        };
    }

    /// <summary>German text of an error kind.</summary>
    public static string ErrorText(FolderSortErrorKind kind) => kind switch
    {
        FolderSortErrorKind.NotFound => "Datei nicht gefunden",
        FolderSortErrorKind.ReadFailed => "Tags nicht lesbar",
        FolderSortErrorKind.TemplateInvalid => "Vorlage ungültig",
        FolderSortErrorKind.BaseNotWritable => "Basisordner nicht beschreibbar",
        FolderSortErrorKind.SourceNotWritable => "Datei schreibgeschützt",
        FolderSortErrorKind.InvalidTarget => "Ziel nicht möglich",
        _ => "Fehler",
    };

    /// <summary>German reason of a failed or skipped execution step (detail codes of <see cref="IFolderSortService.ExecuteAsync"/>).</summary>
    public static string StepReason(FileResult? step)
    {
        if (step is null)
        {
            return "nicht ausgeführt";
        }

        if (step.Status == OperationStatus.Cancelled)
        {
            return "abgebrochen";
        }

        return step.Detail switch
        {
            "conflict" => "Ziel existiert",
            "missing" => "Datei nicht gefunden",
            "missing-data" => "fehlende Angaben",
            "not-selected" => "nicht ausgewählt",
            _ => "Fehler beim Verschieben",
        };
    }

    /// <summary>"12 Dateien werden in 3 Ordner verschoben (2 neu), 4 schon einsortiert, 1 fehlende Angaben".</summary>
    public static string PreviewSummary(FolderSortPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var moving = plan.MovingCount;
        var folders = plan.TargetFolderCount;
        var parts = new List<string>
        {
            moving == 0
                ? "Keine Datei wird verschoben"
                : string.Create(CultureInfo.InvariantCulture, $"{moving} {(moving == 1 ? "Datei wird" : "Dateien werden")} in {folders} Ordner verschoben")
                    + (plan.NewTargetFolderCount > 0 ? string.Create(CultureInfo.InvariantCulture, $" ({plan.NewTargetFolderCount} neu)") : ""),
        };
        Add(parts, plan.AlreadySortedCount, "schon einsortiert");
        Add(parts, plan.MissingDataCount, "fehlende Angaben");
        Add(parts, plan.TargetExistsCount, "Ziel existiert");
        Add(parts, plan.ErrorCount, "Fehler");
        return string.Join(", ", parts);
    }

    /// <summary>"In Ordner einsortiert: 8, schon einsortiert: 2, nicht einsortiert: 1 (batman_07.cbz: Ziel existiert)"; at most <see cref="MaxReasons"/> reasons, then "…".</summary>
    public static string AfterTagSummary(FolderSortAfterTagResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = string.Create(CultureInfo.InvariantCulture, $"In Ordner einsortiert: {result.Sorted}, schon einsortiert: {result.AlreadySorted}, nicht einsortiert: {result.NotSorted}");
        if (result.NotSortedFiles.Count == 0)
        {
            return text;
        }

        var reasons = result.NotSortedFiles.Take(MaxReasons).Select(f => $"{Path.GetFileName(f.Path)}: {f.Reason}").ToList();
        if (result.NotSortedFiles.Count > MaxReasons)
        {
            reasons.Add("…");
        }

        return $"{text} ({string.Join(", ", reasons)})";
    }

    private static void Add(List<string> parts, int count, string label)
    {
        if (count > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{count} {label}"));
        }
    }
}
