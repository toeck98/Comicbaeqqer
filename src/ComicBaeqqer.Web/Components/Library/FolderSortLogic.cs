using System.Globalization;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Sorting;
using ComicBaeqqer.Web.Components.Shell;

namespace ComicBaeqqer.Web.Components.Library;

/// <summary>Input of the overview dialog "In Ordner einsortieren" (plan 14 14.2).</summary>
/// <param name="Paths">Comic files to sort (folders of the selection already expanded).</param>
/// <param name="Title">What is sorted ("3 Dateien", "Der Ordner „Downloads“ (12 Dateien)", "Das Projekt „X“ (5 Dateien)").</param>
public sealed record FolderSortDialogRequest(IReadOnlyList<string> Paths, string Title);

/// <summary>Result of the overview dialog: the approved plan (selection and choices applied).</summary>
/// <param name="Plan">Exactly the rows shown; <see cref="FolderSortPlan.Selected"/> are executed.</param>
public sealed record FolderSortDialogResult(FolderSortPlan Plan);

/// <summary>Rows that end up in the same target folder.</summary>
/// <param name="Folder">Absolute target folder; null for rows without a target (missing data, errors).</param>
/// <param name="IsNew">True when the folder does not exist yet ("neu").</param>
/// <param name="Rows">Rows in input order.</param>
public sealed record FolderSortGroup(string? Folder, bool IsNew, IReadOnlyList<FolderSortRow> Rows);

/// <summary>Pure helpers of the overview dialog and of the sorting job (texts, selection, grouping).</summary>
public static class FolderSortLogic
{
    /// <summary>Title of the action, the job and the messages.</summary>
    public const string Title = "In Ordner einsortieren";

    // Same rule as the services: paths are case-insensitive on Windows and macOS.
    private static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Applies the user's check box choices to a (fresh) plan: an explicit choice wins over the default of the service, a row that cannot
    /// run is never selected.
    /// </summary>
    public static FolderSortPlan ApplySelection(FolderSortPlan plan, IReadOnlyDictionary<string, bool> selection)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(selection);
        return plan with
        {
            Rows = [.. plan.Rows.Select(r => r with { Selected = r.CanRun && (selection.TryGetValue(r.Source, out var chosen) ? chosen : r.Selected) })],
        };
    }

    /// <summary>Groups the rows by target folder (natural order, rows without target last).</summary>
    public static IReadOnlyList<FolderSortGroup> Group(FolderSortPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var groups = plan.Rows
            .GroupBy(r => r.Target is null ? "" : r.TargetFolder!, PathComparer)
            .Select(g => new FolderSortGroup(g.Key.Length == 0 ? null : g.Key, g.Any(r => r.CreatesFolder), [.. g]))
            .ToList();
        return
        [
            .. groups.Where(g => g.Folder is not null).OrderBy(g => g.Folder, NaturalComparer.Instance),
            .. groups.Where(g => g.Folder is null),
        ];
    }

    /// <summary>German caption of a conflict choice.</summary>
    public static string ConflictChoiceText(FolderSortConflictChoice choice) => choice switch
    {
        FolderSortConflictChoice.Number => "mit Nummer anhängen",
        _ => "überspringen",
    };

    /// <summary>"In Ordner einsortiert: 3, 1 schon einsortiert, 1 übersprungen, 2 fehlgeschlagen, 4 leere Ordner entfernt."</summary>
    public static string ResultText(FolderSortRunResult run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var files = run.Batch.Files.Where(f => f.Detail is not "not-selected").ToList();
        var already = files.Count(f => f.Status == OperationStatus.Success && f.Detail == "unchanged");
        var skipped = files.Count(f => f.Status == OperationStatus.Skipped);
        var failed = files.Count(f => f.Status.IsFailure());
        var text = string.Create(CultureInfo.InvariantCulture, $"In Ordner einsortiert: {run.Moved}");
        if (already > 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $", {already} schon einsortiert");
        }

        if (skipped > 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $", {skipped} übersprungen");
        }

        if (failed > 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $", {failed} fehlgeschlagen");
        }

        if (run.RemovedFolders.Count > 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $", {run.RemovedFolders.Count} leere{(run.RemovedFolders.Count == 1 ? "r" : "")} Ordner entfernt");
        }

        return text + ".";
    }

    /// <summary>German toast after undoing a sorting: "Einsortieren rückgängig: 3 Dateien an den alten Ort zurückgelegt, 1 übersprungen, 1 fehlgeschlagen."</summary>
    public static string UndoText(BatchResult undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        var back = undo.Files.Count(f => f.Status == OperationStatus.Success);
        var failed = undo.Files.Count(f => f.Status.IsFailure());
        var skipped = undo.Files.Count - back - failed;
        return $"Einsortieren rückgängig: {Files(back)} an den alten Ort zurückgelegt"
            + (skipped > 0 ? string.Create(CultureInfo.InvariantCulture, $", {skipped} übersprungen") : "")
            + (failed > 0 ? string.Create(CultureInfo.InvariantCulture, $", {failed} fehlgeschlagen") : "")
            + ".";
    }

    /// <summary>
    /// Warning of plan 14 14.3 "doppelte Ordnerbildung" (settings tab and auto-tag dialog): "Umbenennen nach dem Taggen" is on, moves files
    /// and its template has folder parts, so the file is already moved into a folder by the rename. "Schon einsortiert" is only promised
    /// when the folder part of the rename template equals the sorting folder template; otherwise the file is sorted once more (without
    /// nesting the folders twice). Null when that is not the case.
    /// </summary>
    public static string? AfterTagRenameWarning(Tagging.Settings.AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var rename = settings.FileRename;
        if (!rename.RenameAfterTagging || !(rename.Move || rename.OnlyMove))
        {
            return null;
        }

        var template = string.IsNullOrWhiteSpace(rename.RenameAfterTaggingTemplate) ? rename.Template : rename.RenameAfterTaggingTemplate;
        var renameFolders = FolderPartOf(template);
        if (renameFolders is null)
        {
            return null;
        }

        const string Start = "„Umbenennen nach dem Taggen“ ist an, verschiebt Dateien und die Vorlage enthält Ordner („/“): Die Datei wird dann schon durch das Umbenennen in einen Ordner verschoben. ";
        var sortFolders = NormalizeTemplate(settings.FolderSort?.EffectiveTemplate(settings.Library));
        return string.Equals(renameFolders, sortFolders, StringComparison.OrdinalIgnoreCase)
            ? Start + "Beide Vorlagen ergeben denselben Ordner, die Datei gilt danach als „schon einsortiert“."
            : Start + "Die Ordner der beiden Vorlagen sind verschieden: Die Datei wird danach noch einmal in den Ordner der Einsortieren-Vorlage gelegt. Eine doppelte Verschachtelung entsteht nicht.";
    }

    /// <summary>The folder part of a rename template (everything before its last "/"), normalised; null when the template has no folder part.</summary>
    private static string? FolderPartOf(string? template)
    {
        var normalized = NormalizeTemplate(template);
        var slash = normalized.LastIndexOf('/');
        return slash > 0 ? normalized[..slash] : null;
    }

    private static string NormalizeTemplate(string? template) => (template ?? string.Empty).Replace('\\', '/').Trim().Trim('/');

    /// <summary>"3 Dateien" / "1 Datei".</summary>
    public static string Files(int count) => count == 1 ? "1 Datei" : string.Create(CultureInfo.InvariantCulture, $"{count} Dateien");
}
