using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>
/// Choice lists and value normalisation of the editor widgets (docs/spec/08-gui-main-window.md §1.4). Pure helpers, shared by
/// the detail tab and the credit editor.
/// </summary>
public static class EditorOptions
{
    /// <summary>Manga choices (value, German label).</summary>
    public static IReadOnlyList<(string Value, string Label)> MangaChoices { get; } =
        [("", ""), ("Yes", "Ja"), ("YesAndRightToLeft", "Ja (von rechts nach links)"), ("No", "Nein")];

    /// <summary>Age ratings (editable combo).</summary>
    public static IReadOnlyList<string> MaturityRatings { get; } =
        ["Everyone", "G", "Early Childhood", "Everyone 10+", "PG", "Kids to Adults", "Teen", "M", "MA15+", "Mature 17+", "R18+", "X18+", "Adults Only 18+", "Rating Pending"];

    /// <summary>Format suggestions (editable combo; the duplicate "-1" and the Qt artefact "B&amp;&amp;W" of the original are dropped).</summary>
    public static IReadOnlyList<string> Formats { get; } =
    [
        ".1", "-1", "1 Shot", "1/2", "1-Shot", "Annotation", "Annotations", "Annual", "Anthology", "B&W", "B/W", "Black & White", "Box Set", "Box-Set",
        "Crossover", "Director's Cut", "Epilogue", "Event", "FCBD", "Flyer", "Giant", "Giant Size", "Giant-Size", "Graphic Novel", "Hardcover", "Hard-Cover",
        "King", "King Size", "King-Size", "Limited Series", "Magazine", "NSFW", "One Shot", "One-Shot", "Point 1", "Preview", "Prologue", "Reference", "Review",
        "Reviewed", "Scanlation", "Script", "Series", "Sketch", "Special", "TPB", "Trade Paper Back", "WebComic", "Web Comic", "Year 1", "Year One",
    ];

    private static readonly Lazy<IReadOnlyList<(string Code, string Name)>> LanguageList = new(() =>
        [.. IsoCodes.Languages.Select(l => (Code: l.Key, Name: l.Value)).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)]);

    private static readonly Lazy<IReadOnlyList<string>> CountryList = new(() =>
        [.. IsoCodes.Countries.Values.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)]);

    /// <summary>All languages with an alpha-2 code (code, name), sorted by name.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages => LanguageList.Value;

    /// <summary>All country names, sorted.</summary>
    public static IReadOnlyList<string> Countries => CountryList.Value;

    /// <summary>
    /// Language value for the form (GM-03): codes/names are matched case-insensitively and mapped to the alpha-2 code; a value
    /// that cannot be mapped is preserved unchanged (the editor shows it as an extra option).
    /// </summary>
    public static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var iso = IsoCodes.GetLanguageIso(value.Trim());
        return iso is not null && IsoCodes.Languages.ContainsKey(iso) ? iso : value;
    }

    /// <summary>Country value for the form: a country name (any case) becomes the canonical name; everything else is preserved.</summary>
    public static string NormalizeCountry(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var hit = Countries.FirstOrDefault(c => string.Equals(c, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return hit ?? value;
    }

    /// <summary>
    /// Language of the credit editor (GM-38): the typed text decides; a language name or code resolves to the alpha-2 code,
    /// anything else is kept as typed.
    /// </summary>
    public static string ResolveLanguageText(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0)
        {
            return "";
        }

        var iso = IsoCodes.GetLanguageIso(t);
        return iso is not null && IsoCodes.Languages.ContainsKey(iso) ? iso : t;
    }

    /// <summary>Display text of a stored language code ("English"); unknown codes are shown as they are.</summary>
    public static string LanguageDisplay(string? code) =>
        string.IsNullOrWhiteSpace(code) ? "" : IsoCodes.GetLanguageFromIso(code) ?? code;

    /// <summary>The list with <paramref name="current"/> appended when it is not part of it (so unknown values stay visible, GM-03).</summary>
    public static IReadOnlyList<string> WithCurrent(IReadOnlyList<string> options, string? current) =>
        string.IsNullOrEmpty(current) || options.Contains(current, StringComparer.Ordinal) ? options : [.. options, current];

    /// <summary>True when at least one of the write formats supports <paramref name="role"/> (credit role colouring, §1.10).</summary>
    public static bool RoleSupported(IMetadataFormatRegistry formats, IEnumerable<string> writeFormats, string role)
    {
        try
        {
            return writeFormats.Any(id => formats.Find(id) is { Enabled: true } f && f.SupportsCreditRole(role));
        }
        catch (Exception)
        {
            return true; // no hint rather than a crash
        }
    }
}
