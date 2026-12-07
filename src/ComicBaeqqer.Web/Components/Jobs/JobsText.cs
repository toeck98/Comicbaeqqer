using System.Globalization;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.Jobs;

/// <summary>German display texts and small decisions of the jobs panel (pure, unit tested).</summary>
public static class JobsText
{
    /// <summary>German label of a job state.</summary>
    public static string StateLabel(JobState state) => state switch
    {
        JobState.Queued => "Wartet",
        JobState.Running => "Läuft",
        JobState.Cancelling => "Wird abgebrochen",
        JobState.Succeeded => "Erfolgreich",
        JobState.CompletedWithErrors => "Mit Fehlern beendet",
        JobState.Failed => "Fehlgeschlagen",
        JobState.Cancelled => "Abgebrochen",
        JobState.NeedsUserAction => "Benutzeraktion nötig",
        _ => state.ToString(),
    };

    /// <summary>German label of a per-file status.</summary>
    public static string StatusLabel(OperationStatus status) => status switch
    {
        OperationStatus.Success => "Erfolgreich",
        OperationStatus.NoMatch => "Kein Treffer",
        OperationStatus.LowConfidence => "Unsicherer Treffer",
        OperationStatus.MultipleMatches => "Mehrere Treffer",
        OperationStatus.FetchFailed => "Abruf fehlgeschlagen",
        OperationStatus.RateLimited => "Rate-Limit",
        OperationStatus.ReadFailed => "Lesen fehlgeschlagen",
        OperationStatus.WriteFailed => "Schreiben fehlgeschlagen",
        OperationStatus.Skipped => "Übersprungen",
        OperationStatus.Unsupported => "Nicht unterstützt",
        OperationStatus.Cancelled => "Abgebrochen",
        _ => status.ToString(),
    };

    /// <summary>German label of the operation kind.</summary>
    public static string KindLabel(BatchKind kind) => kind switch
    {
        BatchKind.AutoTag => "Auto-Tag",
        BatchKind.Rename => "Umbenennen",
        BatchKind.Convert => "Konvertieren",
        BatchKind.RemoveTags => "Tags löschen",
        BatchKind.CopyTags => "Tags kopieren",
        BatchKind.BulkEdit => "Massenbearbeitung",
        BatchKind.Undo => "Rückgängig",
        BatchKind.ParseFilenames => "Dateinamen auswerten",
        BatchKind.ApplyCbl => "CBL anwenden",
        BatchKind.ReplaceCovers => "Cover einsetzen",
        BatchKind.ApplyMatches => "Treffer anwenden",
        BatchKind.SortIntoFolder => "In Ordner einsortieren",
        BatchKind.MoveFolder => "Ordner verschieben",
        BatchKind.MoveToLibrary => "In Bibliothek verschieben",
        BatchKind.SaveTags => "Tags speichern",
        BatchKind.ImageCleanup => "Bildbereinigung",
        BatchKind.RemoveDuplicates => "Dubletten entfernen",
        _ => kind.ToString(),
    };

    /// <summary>MudBlazor colour name for a per-file status ("success", "warning", "error", "default").</summary>
    public static string StatusColor(OperationStatus status) =>
        status == OperationStatus.Success ? "success"
        : status.IsFailure() ? "error"
        : status.NeedsReview() || status is OperationStatus.NoMatch or OperationStatus.Unsupported ? "warning"
        : "default";

    /// <summary>Progress text "3 von 12" (finished files); culture invariant.</summary>
    public static string Progress(JobSnapshot job) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Min(job.Done, Math.Max(job.Total, job.Done))} von {Math.Max(job.Total, job.Done)}");

    /// <summary>Progress in percent (0..100), 0 for empty jobs.</summary>
    public static double Percent(JobSnapshot job)
    {
        var total = Math.Max(job.Total, job.Done);
        return total <= 0 ? (job.IsFinished ? 100 : 0) : Math.Clamp(100.0 * job.Done / total, 0, 100);
    }

    /// <summary>
    /// File name (never the absolute server path, ARCHITECTURE "never reveal absolute server paths") of a job path; a file in
    /// the job's own paths keeps the shortest unique tail so equal names in different folders stay distinguishable.
    /// </summary>
    public static string DisplayName(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "";
        }

        var trimmed = path.Replace('\\', '/').TrimEnd('/');
        var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        return name.Length > 0 ? name : path;
    }

    private static string? DirectoryOf(string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        var index = normalized.LastIndexOf('/');
        return index <= 0 ? null : normalized[..index];
    }

    /// <summary>
    /// Target hint of a result whose file moved to another folder: the last two folder names, e.g. "Comics/Saga" (null if the folder did not change).
    /// Used to show "source -> target" for filing into the library without exposing absolute paths.
    /// </summary>
    public static string? TargetHint(string? path, string? newPath)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(newPath))
        {
            return null;
        }

        var from = DirectoryOf(path);
        var to = DirectoryOf(newPath);
        if (string.IsNullOrEmpty(to) || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = to.Split(['/', '\\'],StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', parts.TakeLast(2));
    }

    /// <summary>Hides absolute paths of the job in a message (file names only).</summary>
    public static string? HidePaths(string? message, JobSnapshot job)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        var result = message;
        foreach (var path in job.Paths.Concat(job.Results.Select(r => r.Path)).Concat(job.Results.Where(r => r.NewPath is not null).Select(r => r.NewPath!)).Distinct().OrderByDescending(p => p.Length))
        {
            result = result.Replace(path, DisplayName(path), StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    /// <summary>True if the job can be cancelled.</summary>
    public static bool CanCancel(JobSnapshot job) => job.State is JobState.Queued or JobState.Running;

    /// <summary>True if "Fehlgeschlagene wiederholen" applies.</summary>
    public static bool CanRetry(JobSnapshot job) => job.IsFinished && job.Result is { } r && r.FailedPaths.Count > 0;

    /// <summary>True if the auto-tag review applies (finished job with matches that need a decision).</summary>
    public static bool CanReview(JobSnapshot job) =>
        job.IsFinished && job.Kind == BatchKind.AutoTag && (job.Result?.Files ?? job.Results).Any(f => f.Status.NeedsReview());

    /// <summary>
    /// Hint for a finished job whose files need a manual choice but that also has real failures, so it stays "Mit Fehlern beendet"
    /// ("2 brauchen eine Auswahl"); null if not applicable.
    /// </summary>
    public static string? ReviewHint(JobSnapshot job)
    {
        if (!job.IsFinished || job.State == JobState.NeedsUserAction || job.Kind != BatchKind.AutoTag)
        {
            return null;
        }

        var open = JobStateRules.OpenReviews(job.Result?.Files ?? job.Results);
        return open > 0 ? string.Create(CultureInfo.InvariantCulture, $"{open} brauchen eine Auswahl") : null;
    }

    /// <summary>True if the state asks for the user (warning colour and icon).</summary>
    public static bool NeedsAttention(JobState state) => state == JobState.NeedsUserAction;

    /// <summary>Counts per status for the summary line, in a stable order, German ("3 Erfolgreich, 1 Übersprungen").</summary>
    public static string Summary(IEnumerable<FileResult> results) =>
        string.Join(", ", results.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Count()} {StatusLabel(g.Key)}")));
}
