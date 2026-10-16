using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Web.Services.Covers;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>Request of the single-file cover dialog (plan 07 7.9).</summary>
/// <param name="Path">Archive path.</param>
/// <param name="Location">Location for the page previews (null = no preview of archive pages).</param>
public sealed record CoverReplaceRequest(string Path, FileLocation? Location);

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
