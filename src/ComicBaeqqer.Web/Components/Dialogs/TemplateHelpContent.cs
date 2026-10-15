namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>
/// Content of the template help (spec 09 §13, §11.9, GD-44): the variable table of the original with corrected names
/// ({tag_origin} -> {data_origin}; {comments} is an alias of {description}) plus the variables the renamer computes.
/// </summary>
public static class TemplateHelpContent
{
    /// <summary>One documented template variable.</summary>
    public sealed record Variable(string Name, string Type, string? Note = null);

    /// <summary>Link to the Python format specification (the template syntax is Python-compatible).</summary>
    public const string FormatSyntaxUrl = "https://docs.python.org/3/library/string.html#format-string-syntax";

    /// <summary>Variables of the metadata record (same order as the original table).</summary>
    public static IReadOnlyList<Variable> Variables { get; } =
    [
        new("is_empty", "Ja/Nein"),
        new("data_origin", "Text", "Herkunft der Metadaten (die Originalhilfe nannte dies fälschlich {tag_origin})"),
        new("series", "Text"),
        new("issue", "Text"),
        new("title", "Text"),
        new("publisher", "Text"),
        new("month", "Ganzzahl"),
        new("year", "Ganzzahl"),
        new("day", "Ganzzahl"),
        new("issue_count", "Ganzzahl"),
        new("volume", "Ganzzahl"),
        new("genres", "Liste von Text"),
        new("language", "Text"),
        new("comments", "Text", "Alias für {description}"),
        new("description", "Text"),
        new("volume_count", "Ganzzahl"),
        new("critical_rating", "Dezimalzahl"),
        new("country", "Text"),
        new("alternate_series", "Text"),
        new("alternate_number", "Text"),
        new("alternate_count", "Ganzzahl"),
        new("gtin", "Text"),
        new("imprint", "Text"),
        new("notes", "Text"),
        new("web_links", "Liste von Text"),
        new("format", "Text"),
        new("manga", "Text"),
        new("black_and_white", "Ja/Nein"),
        new("page_count", "Ganzzahl"),
        new("maturity_rating", "Text"),
        new("story_arcs", "Liste von Text"),
        new("series_groups", "Liste von Text"),
        new("scan_info", "Text"),
        new("characters", "Liste von Text"),
        new("teams", "Liste von Text"),
        new("locations", "Liste von Text"),
        new("credits", "Liste von Einträgen {role, person, primary, language}"),
        new("tags", "Liste von Text"),
        new("pages", "Liste von Einträgen {Image, Type, Bookmark, DoublePage}"),
        new("price", "Dezimalzahl", "nur CoMet"),
        new("is_version_of", "Text", "nur CoMet"),
        new("rights", "Text", "nur CoMet"),
        new("identifier", "Text", "nur CoMet"),
        new("last_mark", "Text", "nur CoMet"),
        new("cover_image", "Text", "nur CoMet"),
    ];

    /// <summary>Variables computed by the renamer (single values for lists, date parts, credits per role).</summary>
    public static IReadOnlyList<Variable> Computed { get; } =
    [
        new("genre", "Text", "alle Genres, mit Komma verbunden"),
        new("story_arc", "Text", "erster Handlungsbogen"),
        new("series_group", "Text", "erste Seriengruppe"),
        new("web_link", "Text", "erster Weblink"),
        new("character", "Text", "erste Figur"),
        new("team", "Text", "erstes Team"),
        new("location", "Text", "erster Ort"),
        new("month_name", "Text", "ausgeschriebener Monat"),
        new("month_abbr", "Text", "abgekürzter Monat"),
        new("date", "Text", "Datum als JJJJ-MM-TT"),
        new("credit_writer", "Text", "Mitwirkende pro Rolle: {credit_<Rolle>}, z. B. credit_penciller, credit_inker, credit_colorist, credit_letterer, credit_cover_artist, credit_editor"),
    ];

    /// <summary>Examples (template, result).</summary>
    public static IReadOnlyList<(string Template, string Result)> Examples { get; } =
    [
        ("{series} {issue} ({year})", "Spider-Geddon 1 (2018)"),
        ("{series} #{issue} - {title}", "Spider-Geddon #1 - New Players; Check In"),
    ];

    /// <summary>Plain-text rendering of the whole help (used for the copy button and tests).</summary>
    public static string ToPlainText()
    {
        var lines = new List<string> { "Vorlagenhilfe", "" };
        lines.AddRange(Variables.Concat(Computed).Select(v => "{" + v.Name + "}\t" + v.Type));
        lines.Add("");
        lines.AddRange(Examples.SelectMany(e => new[] { e.Template, e.Result, "" }));
        return string.Join("\n", lines);
    }
}
