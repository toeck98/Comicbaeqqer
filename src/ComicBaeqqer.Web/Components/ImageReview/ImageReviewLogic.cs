using System.Globalization;
using ComicBaeqqer.Tagging.ImageCleanup;

namespace ComicBaeqqer.Web.Components.ImageReview;

/// <summary>Pure UI logic of the image review (plan 07 section 7.10): keyboard mapping, cursor, German texts.</summary>
public static class ImageReviewLogic
{
    /// <summary>Maps a keyboard key to a decision (X = not part of the comic, J = part of the comic, space = later); null for other keys.</summary>
    public static ReviewDecision? DecisionForKey(string? key) => key switch
    {
        "x" or "X" => ReviewDecision.NotPartOfComic,
        "j" or "J" => ReviewDecision.PartOfComic,
        " " or "Space" or "Spacebar" => ReviewDecision.Later,
        _ => null,
    };

    /// <summary>Menu counter text, e.g. "3 offene Bildprüfungen".</summary>
    public static string CounterText(int open) => open == 1
        ? "1 offene Bildprüfung"
        : string.Create(CultureInfo.InvariantCulture, $"{open} offene Bildprüfungen");

    /// <summary>PNG thumbnail bytes as data URI; null when there is no thumbnail.</summary>
    public static string? ThumbnailUri(byte[]? png) => png is { Length: > 0 } ? "data:image/png;base64," + Convert.ToBase64String(png) : null;

    /// <summary>German text of the candidate reasons.</summary>
    public static string ReasonText(CandidateReason reasons)
    {
        var parts = new List<string>();
        if (reasons.HasFlag(CandidateReason.Frequency))
        {
            parts.Add("häufig in vielen Dateien");
        }

        if (reasons.HasFlag(CandidateReason.AspectAnomaly))
        {
            parts.Add("ungewöhnliches Seitenverhältnis");
        }

        if (reasons.HasFlag(CandidateReason.TinyFile))
        {
            parts.Add("sehr kleine Datei");
        }

        if (reasons.HasFlag(CandidateReason.AdvertisementType))
        {
            parts.Add("Seitentyp Werbung");
        }

        if (reasons.HasFlag(CandidateReason.FileName))
        {
            parts.Add("auffälliger Dateiname");
        }

        return string.Join(", ", parts);
    }

    /// <summary>Positions as text, e.g. "letzte Seite (4×), erste Seite (1×)".</summary>
    public static string PositionsText(IReadOnlyList<ImagePosition> positions) =>
        string.Join(", ", positions.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Label} ({p.Count}×)")));

    /// <summary>Number of files text ("in 5 Dateien").</summary>
    public static string FilesText(int count) => count == 1 ? "in 1 Datei" : string.Create(CultureInfo.InvariantCulture, $"in {count} Dateien");

    /// <summary>Moves the cursor through the list (clamped); -1 for an empty list.</summary>
    public static int MoveCursor(int current, int delta, int count) => count == 0 ? -1 : Math.Clamp(current + delta, 0, count - 1);

    /// <summary>Index of the entry that should hold the cursor after the decided ids left the list; -1 when nothing remains.</summary>
    public static int CursorAfterRemoval(IReadOnlyList<long> before, IReadOnlySet<long> removed, int cursor)
    {
        var remaining = before.Count(id => !removed.Contains(id));
        if (remaining == 0)
        {
            return -1;
        }

        var passed = before.Take(Math.Max(cursor, 0)).Count(id => !removed.Contains(id));
        return Math.Min(passed, remaining - 1);
    }

    /// <summary>German label of a cleanup outcome.</summary>
    public static string OutcomeText(CleanupOutcome outcome) => outcome switch
    {
        CleanupOutcome.NoMatch => "keine Treffer",
        CleanupOutcome.Removed => "entfernt",
        CleanupOutcome.WouldRemove => "würde entfernt",
        CleanupOutcome.Marked => "markiert (zur Freigabe)",
        CleanupOutcome.CoverProtected => "Titelseite betroffen, übersprungen",
        CleanupOutcome.TooFewPages => "zu wenige Seiten übrig, übersprungen",
        CleanupOutcome.NeedsConversion => "Konvertierung nötig (CBR)",
        CleanupOutcome.ReadOnly => "nicht beschreibbar",
        CleanupOutcome.Failed => "Fehler",
        CleanupOutcome.Cancelled => "abgebrochen",
        _ => outcome.ToString(),
    };

    /// <summary>Summary line of a cleanup result.</summary>
    public static string SummaryText(CleanupResult result, bool dryRun)
    {
        var files = result.Files.Count(f => f.Outcome is CleanupOutcome.Removed or CleanupOutcome.WouldRemove);
        var review = result.Files.Count(f => f.Outcome is CleanupOutcome.CoverProtected or CleanupOutcome.TooFewPages or CleanupOutcome.Marked or CleanupOutcome.NeedsConversion);
        var verb = dryRun ? "würden entfernt" : "entfernt";
        return string.Create(CultureInfo.InvariantCulture, $"{result.PageCount} Seiten in {files} Dateien {verb}; {review} Dateien zur Prüfung; {result.Files.Count} Dateien untersucht.");
    }

    /// <summary>Parses a threshold input; null when it is not a number in 0..64.</summary>
    public static int? ParseThreshold(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 64 ? value : null;
}
