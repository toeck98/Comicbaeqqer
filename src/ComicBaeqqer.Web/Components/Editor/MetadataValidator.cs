using ComicBaeqqer.Core.Gtin;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>One validation finding of the metadata editor (German message, shown inline).</summary>
/// <param name="Field">Affected field.</param>
/// <param name="Message">German message.</param>
/// <param name="IsError">True blocks saving; false is a warning only.</param>
public sealed record FormIssue(MetadataField Field, string Message, bool IsError);

/// <summary>
/// Validation of edited metadata (docs/spec/08-gui-main-window.md §1.5, §1.12, GM-07, GM-09). Errors block saving, warnings
/// never do (GTIN, dates outside 1900..2099, impossible calendar dates, commas inside list items). Pure and culture invariant.
/// </summary>
public static class MetadataValidator
{
    /// <summary>Validates the metadata; an empty list means everything is fine.</summary>
    public static IReadOnlyList<FormIssue> Validate(GenericMetadata md)
    {
        ArgumentNullException.ThrowIfNull(md);
        var issues = new List<FormIssue>();

        Range(issues, MetadataField.Year, "Jahr", md.Year, 1, 9999);
        Range(issues, MetadataField.Month, "Monat", md.Month, 1, 12);
        Range(issues, MetadataField.Day, "Tag", md.Day, 1, 31);
        Range(issues, MetadataField.IssueCount, "Anzahl Ausgaben", md.IssueCount, 1, 99999);
        Range(issues, MetadataField.Volume, "Band", md.Volume, 1, 99999);
        Range(issues, MetadataField.VolumeCount, "Anzahl Bände", md.VolumeCount, 1, 99999);
        Range(issues, MetadataField.AlternateCount, "Alternative Anzahl", md.AlternateCount, 1, 99999);

        if (md.Year is { } year and > 0 && (year < 1900 || year > 2099) && year <= 9999)
        {
            issues.Add(new FormIssue(MetadataField.Year, "Jahr außerhalb 1900–2099 (wird trotzdem gespeichert).", false));
        }

        if (md.Year is > 0 and <= 9999 && md.Month is >= 1 and <= 12 && md.Day is >= 1 and <= 31 &&
            md.Day > DateTime.DaysInMonth(md.Year.Value, md.Month.Value))
        {
            issues.Add(new FormIssue(MetadataField.Day, "Das Datum existiert nicht im Kalender.", false));
        }

        if (md.CriticalRating is { } rating && (rating < 0m || rating > 5m))
        {
            issues.Add(new FormIssue(MetadataField.CriticalRating, "Die Bewertung muss zwischen 0 und 5 liegen.", true));
        }

        var link = 0;
        foreach (var web in md.WebLinks)
        {
            link++;
            if (!web.IsValid)
            {
                issues.Add(new FormIssue(MetadataField.WebLinks, $"Weblink {link} ist ungültig (nur http/https): {Shorten(web.Raw)}", true));
            }
        }

        if (IsGtinInvalid(md.Gtin))
        {
            issues.Add(new FormIssue(MetadataField.Gtin, "Ungültige GTIN/ISBN (Prüfziffer oder Länge).", false));
        }

        CommaWarning(issues, MetadataField.Characters, "Charaktere", md.Characters);
        CommaWarning(issues, MetadataField.Teams, "Teams", md.Teams);
        CommaWarning(issues, MetadataField.Locations, "Orte", md.Locations);
        return issues;
    }

    /// <summary>True when the GTIN text should be shown with the "invalid" colour (never blocks saving).</summary>
    public static bool IsGtinInvalid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            return !GtinValidator.IsValid(text.Trim());
        }
        catch (NotImplementedException)
        {
            return false; // validator module not available yet: no colouring, never a crash
        }
    }

    private static void Range(List<FormIssue> issues, MetadataField field, string label, int? value, int min, int max)
    {
        // 0 is "empty" in the model (GenericMetadata.IsEmpty), so a stored 0 is not an error
        if (value is { } v && v != 0 && (v < min || v > max))
        {
            issues.Add(new FormIssue(field, $"{label}: ganze Zahl von {min} bis {max} erwartet.", true));
        }
    }

    private static void CommaWarning(List<FormIssue> issues, MetadataField field, string label, IEnumerable<string> items)
    {
        // KI #617: ComicInfo stores these lists comma separated, so an item containing ',' is read back as two items
        if (items.Any(i => i.Contains(',', StringComparison.Ordinal)))
        {
            issues.Add(new FormIssue(field, $"{label}: Einträge mit Komma werden in ComicInfo getrennt gespeichert.", false));
        }
    }

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..57] + "...";
}
