using System.Globalization;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.History;

/// <summary>German texts and formatting of the change log UI (plan 07 7.1).</summary>
public static class HistoryText
{
    /// <summary>True for the entry of a copy made into the library (plan 11 11.3, logged as "other" with a marker in the message).</summary>
    public static bool IsLibraryCopy(ChangeLogEntry entry) =>
        entry.Action == ChangeAction.Other && entry.Message?.StartsWith(ComicBaeqqer.Tagging.Library.LibraryFilingService.CopyMarker, StringComparison.Ordinal) == true;

    /// <summary>German name of the action of an entry (copies into the library get their own name).</summary>
    public static string Action(ChangeLogEntry entry) =>
        IsLibraryCopy(entry) ? "In Bibliothek kopiert"
        : ComicBaeqqer.Tagging.Library.LibraryFilingService.IsCreatedFolderEntry(entry) ? "Ordner in Bibliothek angelegt"
        : ComicBaeqqer.Tagging.Sorting.FolderSortService.IsCreatedFolderEntry(entry) ? "Ordner beim Einsortieren angelegt"
        : Action(entry.Action);

    /// <summary>German name of an action.</summary>
    public static string Action(ChangeAction action) => action switch
    {
        ChangeAction.SaveTags => "Tags speichern",
        ChangeAction.RemoveTags => "Tags löschen",
        ChangeAction.CopyTags => "Tags kopieren",
        ChangeAction.AutoTag => "Auto-Tag",
        ChangeAction.ApplyMatch => "Treffer übernehmen",
        ChangeAction.BulkEdit => "Massenbearbeitung",
        ChangeAction.ParseFilename => "Dateiname auswerten",
        ChangeAction.ApplyCbl => "Leseliste anwenden",
        ChangeAction.Rename => "Umbenennen/Verschieben",
        ChangeAction.Convert => "Konvertieren",
        ChangeAction.Restore => "Wiederherstellung",
        ChangeAction.ReplaceCover => "Cover austauschen",
        ChangeAction.RemoveImages => "Bilder entfernen",
        ChangeAction.AddImage => "Bild hinzufügen",
        ChangeAction.ReplaceImage => "Bild ersetzen",
        ChangeAction.MoveImage => "Bild verschieben",
        ChangeAction.MoveToLibrary => "In Bibliothek verschoben",
        ChangeAction.SortIntoFolder => "In Ordner einsortiert",
        ChangeAction.RenameFolder => "Ordner umbenannt",
        ChangeAction.MoveFolder => "Ordner verschoben",
        _ => "Sonstiges",
    };

    /// <summary>German name of a state.</summary>
    public static string State(ChangeState state) => state switch
    {
        ChangeState.Done => "ausgeführt",
        ChangeState.Pending => "läuft",
        _ => "nicht ausgeführt",
    };

    /// <summary>Local time as "14.10.2026 18:02".</summary>
    public static string Time(DateTimeOffset utc) => utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Shortens a value for one-line summaries.</summary>
    public static string Short(string? value, int max = 40)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "(leer)";
        }

        var single = value.ReplaceLineEndings(" ");
        return single.Length <= max ? single : single[..(max - 1)] + "…";
    }

    /// <summary>"Verlag: Marvel → Image".</summary>
    public static string Field(ChangeFieldValue f) => $"{HistoryRestoreService.LabelOf(f.Field)}: {Short(f.Before)} → {Short(f.After)}";

    /// <summary>One-line summary of the changed fields ("Verlag: A → B; Titel: …; +2 weitere").</summary>
    public static string Summary(IReadOnlyList<ChangeFieldValue> fields, int show = 3)
    {
        if (fields.Count == 0)
        {
            return "";
        }

        var text = string.Join("; ", fields.Take(show).Select(Field));
        return fields.Count > show ? $"{text}; +{fields.Count - show} weitere" : text;
    }

    /// <summary>Short file name of a stored path.</summary>
    public static string FileName(ChangePath path) => path.Path.Length == 0 ? path.Root : path.Path[(path.Path.LastIndexOf('/') + 1)..];

    /// <summary>"Share/relative/path".</summary>
    public static string Display(ChangePath path) => path.Path.Length == 0 ? path.Root : path.Root + "/" + path.Path;

    /// <summary>Entries whose tags can be restored (they hold a snapshot of the tag formats).</summary>
    public static bool CanRestoreTags(ChangeLogEntry entry) => entry.State == ChangeState.Done && entry.Formats.Count > 0;

    /// <summary>Label of the whole-version restore button.</summary>
    public static string WholeLabel(ChangeLogEntry entry) => $"Auf Stand vor {Time(entry.TimestampUtc)} zurücksetzen";

    /// <summary>Summary line of a restore outcome.</summary>
    public static string OutcomeText(RestoreOutcome outcome)
    {
        var skipped = outcome.Results.Count - outcome.Succeeded - outcome.Failed;
        return $"{outcome.Succeeded} Datei(en) wiederhergestellt" + (skipped > 0 ? $", {skipped} übersprungen" : "") + (outcome.Failed > 0 ? $", {outcome.Failed} fehlgeschlagen" : "") + ".";
    }
}
