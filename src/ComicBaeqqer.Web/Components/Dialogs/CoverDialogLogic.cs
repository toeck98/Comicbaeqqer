using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Web.Services.Covers;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>One archive of the cover dialog.</summary>
/// <param name="Path">Archive path.</param>
/// <param name="Location">Location for the page previews (null = no preview of archive pages).</param>
public sealed record CoverFile(string Path, FileLocation? Location);

/// <summary>Request of the cover dialog (plan 07 7.9, plan 15 15.4): the dialog walks through the files one by one.</summary>
/// <param name="Files">The selected archives (at least one).</param>
public sealed record CoverReplaceRequest(IReadOnlyList<CoverFile> Files)
{
    /// <summary>Request for a single file.</summary>
    public CoverReplaceRequest(string path, FileLocation? location)
        : this([new CoverFile(path, location)])
    {
    }

    /// <summary>
    /// Hands a choice to the caller, which writes it in the foreground lane (plan 15 15.4). Returns at once; the task completes with the
    /// result of the write (never waits for the dialog). Null = the dialog writes the choice itself (headless/tests).
    /// </summary>
    public Func<CoverChoice, Task<FileResult>>? Write { get; init; }

    /// <summary>Called when the user deliberately skips a file; null = nobody listens.</summary>
    public Action<string>? Skipped { get; init; }
}

/// <summary>One cover choice of the dialog for one file.</summary>
/// <param name="File">The file.</param>
/// <param name="Apply">What to apply. For a rule with <paramref name="PagesAfterCover"/> the <see cref="CoverApplyRequest.SourcePage"/> is resolved when the write runs.</param>
/// <param name="PagesAfterCover">Rule "first page after the current cover": distance to the current cover (1 = the page right after it); null = <see cref="CoverApplyRequest.SourcePage"/> is fixed.</param>
public sealed record CoverChoice(CoverFile File, CoverApplyRequest Apply, int? PagesAfterCover = null);

/// <summary>Result of the cover dialog.</summary>
/// <param name="Results">Results of the verified writes the dialog knows about.</param>
/// <param name="SkippedPaths">Files the user deliberately skipped.</param>
public sealed record CoverReplaceResult(IReadOnlyList<FileResult> Results, IReadOnlyList<string> SkippedPaths);

/// <summary>What the user confirmed in the bulk dialog.</summary>
/// <param name="Items">Files with an online cover that stay selected.</param>
/// <param name="Options">Batch options.</param>
public sealed record CoverBulkChoice(IReadOnlyList<CoverPlanItem> Items, CoverBatchOptions Options);

/// <summary>Request of the bulk cover dialog.</summary>
/// <param name="Paths">Selected archives.</param>
public sealed record CoverBulkRequest(IReadOnlyList<string> Paths);

/// <summary>German texts and small decisions of the cover dialogs.</summary>
public static class CoverDialogLogic
{
    /// <summary>German label of the old-cover handling.</summary>
    public static string OldCoverLabel(OldCoverHandling handling) => handling switch
    {
        OldCoverHandling.InnerCover => "Als Innenseite (InnerCover) behalten",
        OldCoverHandling.Story => "Als normale Seite (Story) behalten",
        _ => "Entfernen (landet im Papierkorb)",
    };

    /// <summary>Maps the settings value of CoverKeepOldAs to the handling.</summary>
    public static OldCoverHandling FromSetting(string? keepAs) => keepAs switch
    {
        "InnerCover" => OldCoverHandling.InnerCover,
        "Story" => OldCoverHandling.Story,
        _ => OldCoverHandling.Remove,
    };

    /// <summary>Maps the handling to the settings value of CoverKeepOldAs.</summary>
    public static string ToSetting(OldCoverHandling handling) => handling switch
    {
        OldCoverHandling.InnerCover => "InnerCover",
        OldCoverHandling.Story => "Story",
        _ => "",
    };

    /// <summary>One-line German explanation of what will happen.</summary>
    public static string Describe(CoverMode mode, OldCoverHandling old) => mode == CoverMode.Add
        ? "Das neue Bild wird die Titelseite; das bisherige Cover rückt nach hinten und behält seinen Seitentyp."
        : old == OldCoverHandling.Remove
            ? "Das neue Bild ersetzt das Cover; das alte Cover wird entfernt (im Papierkorb wiederherstellbar)."
            : "Das neue Bild ersetzt das Cover; das alte Cover bleibt als " + (old == OldCoverHandling.InnerCover ? "InnerCover" : "Story") + "-Seite erhalten.";

    /// <summary>German status of one row of the bulk preview.</summary>
    public static string RowStatus(CoverPlanItem item) => item.CanApply
        ? item.Online.Urls.Count > 1 ? $"Cover gefunden (+{item.Online.Urls.Count - 1} alternative)" : "Cover gefunden"
        : "Kein Cover: " + (string.IsNullOrWhiteSpace(item.Online.Problem) ? "keine Online-Zuordnung" : item.Online.Problem);

    /// <summary>German summary of a finished bulk run.</summary>
    public static string Summary(int success, int skipped, int failed) =>
        $"{success} Cover eingesetzt, {skipped} übersprungen, {failed} fehlgeschlagen.";

    /// <summary>True if the single-file dialog can apply with the current state.</summary>
    public static bool CanApply(bool busy, string source, int pageNumber, int pageCount, bool hasImage) =>
        !busy && (source == "page" ? pageNumber >= 1 && pageNumber <= pageCount : hasImage);
}
