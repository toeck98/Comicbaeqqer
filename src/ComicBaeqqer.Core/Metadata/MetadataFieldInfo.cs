namespace ComicBaeqqer.Core.Metadata;

/// <summary>Value kind of a <see cref="MetadataField"/> (drives editor widgets, bulk edit modes, validation and display).</summary>
public enum MetadataFieldKind
{
    /// <summary>Single-line string.</summary>
    Text,

    /// <summary>Multi-line string (summary, notes, review).</summary>
    LongText,

    /// <summary>Issue number string (normalised with <see cref="IssueString"/>; "1", "½", "1.MU").</summary>
    IssueNumber,

    /// <summary>Nullable integer (strict parsing, no "1,5" -> 15, SRC-16).</summary>
    Integer,

    /// <summary>Nullable decimal (rating, price).</summary>
    Decimal,

    /// <summary>Tri-state boolean (null = unknown, BlackAndWhite).</summary>
    TriState,

    /// <summary>String with a list of known values (Manga, AgeRating); unknown values are kept.</summary>
    Choice,

    /// <summary>Ordered string list (story arcs, story arc numbers, series groups).</summary>
    StringList,

    /// <summary>Insertion-ordered string set (<see cref="OrderedStringSet"/>: genres, tags, characters, ...).</summary>
    StringSet,

    /// <summary>List of <see cref="WebLink"/>.</summary>
    WebLinks,

    /// <summary>List of <see cref="Credit"/>.</summary>
    Credits,

    /// <summary>The page list as a whole.</summary>
    Pages,

    /// <summary>Attribute of a page (type, bookmark, size ...).</summary>
    PageAttribute,

    /// <summary>Attribute of a credit (person, role, primary, language).</summary>
    CreditAttribute,

    /// <summary>Source/internal data never edited by the user (ids, origin, hashes, cover URLs, CoMet-only fields).</summary>
    Internal,
}

/// <summary>Static description of one <see cref="MetadataField"/>.</summary>
/// <param name="Field">Field.</param>
/// <param name="Kind">Value kind.</param>
/// <param name="TemplateName">
/// Name of the field in rename templates and bulk edit variables (spec 07 §1.10: snake_case of the Python attribute, e.g.
/// "series", "issue_count", "maturity_rating"; new ComicInfo 2.1 fields "story_arc_numbers", "main_character_or_team",
/// "review", "gtin"); "" for sub-fields without a variable.
/// </param>
/// <param name="Label">German UI label (editor, bulk edit preview "alt -> neu", column headers).</param>
/// <param name="BulkEditable">True if the field can be changed by the bulk editor (plan 04: never the page list, never ids/hashes).</param>
public sealed record MetadataFieldDescriptor(MetadataField Field, MetadataFieldKind Kind, string TemplateName, string Label, bool BulkEditable);

/// <summary>
/// Complete table of all <see cref="MetadataField"/> values (FROZEN shared data, owned by core-metadata): kind, template
/// variable name, German label, bulk editability. Used by the bulk edit evaluator (field/mode compatibility, variables), the
/// editors (widgets, labels) and the bulk edit display. A unit test guarantees that every enum value is described.
/// </summary>
public static class MetadataFieldInfo
{
    private static readonly Dictionary<MetadataField, MetadataFieldDescriptor> Table = Build();

    /// <summary>All descriptors in <see cref="MetadataField"/> order.</summary>
    public static IReadOnlyList<MetadataFieldDescriptor> All { get; } = [.. Enum.GetValues<MetadataField>().Select(f => Table[f])];

    /// <summary>Descriptors of the bulk-editable fields in <see cref="MetadataField"/> order.</summary>
    public static IReadOnlyList<MetadataFieldDescriptor> BulkEditable { get; } = [.. All.Where(d => d.BulkEditable)];

    /// <summary>Descriptor of a field.</summary>
    public static MetadataFieldDescriptor Get(MetadataField field) => Table[field];

    /// <summary>Finds a field by its template name (case-insensitive); null if unknown.</summary>
    public static MetadataFieldDescriptor? FindByTemplateName(string templateName) =>
        All.FirstOrDefault(d => d.TemplateName.Length > 0 && string.Equals(d.TemplateName, templateName, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<MetadataField, MetadataFieldDescriptor> Build()
    {
        var list = new List<MetadataFieldDescriptor>
        {
            new(MetadataField.DataOrigin, MetadataFieldKind.Internal, "data_origin", "Datenquelle", false),
            new(MetadataField.IssueId, MetadataFieldKind.Internal, "issue_id", "Ausgaben-ID", false),
            new(MetadataField.SeriesId, MetadataFieldKind.Internal, "series_id", "Serien-ID", false),
            new(MetadataField.OriginalHash, MetadataFieldKind.Internal, "original_hash", "Original-Hash", false),
            new(MetadataField.Series, MetadataFieldKind.Text, "series", "Serie", true),
            new(MetadataField.SeriesAliases, MetadataFieldKind.StringSet, "series_aliases", "Serien-Aliase", false),
            new(MetadataField.Issue, MetadataFieldKind.IssueNumber, "issue", "Nummer", true),
            new(MetadataField.IssueCount, MetadataFieldKind.Integer, "issue_count", "Anzahl Ausgaben", true),
            new(MetadataField.Title, MetadataFieldKind.Text, "title", "Titel", true),
            new(MetadataField.TitleAliases, MetadataFieldKind.StringSet, "title_aliases", "Titel-Aliase", false),
            new(MetadataField.Volume, MetadataFieldKind.Integer, "volume", "Band", true),
            new(MetadataField.VolumeCount, MetadataFieldKind.Integer, "volume_count", "Anzahl Bände", false),
            new(MetadataField.Genres, MetadataFieldKind.StringSet, "genres", "Genres", true),
            new(MetadataField.Description, MetadataFieldKind.LongText, "description", "Zusammenfassung", true),
            new(MetadataField.Notes, MetadataFieldKind.LongText, "notes", "Notizen", true),
            new(MetadataField.AlternateSeries, MetadataFieldKind.Text, "alternate_series", "Alternative Serie", true),
            new(MetadataField.AlternateNumber, MetadataFieldKind.IssueNumber, "alternate_number", "Alternative Nummer", true),
            new(MetadataField.AlternateCount, MetadataFieldKind.Integer, "alternate_count", "Alternative Anzahl", true),
            new(MetadataField.StoryArcs, MetadataFieldKind.StringList, "story_arcs", "Story-Arcs", true),
            new(MetadataField.StoryArcNumbers, MetadataFieldKind.StringList, "story_arc_numbers", "Story-Arc-Nummern", true),
            new(MetadataField.SeriesGroups, MetadataFieldKind.StringList, "series_groups", "Seriengruppen", true),
            new(MetadataField.Gtin, MetadataFieldKind.Text, "gtin", "GTIN/ISBN", true),
            new(MetadataField.Publisher, MetadataFieldKind.Text, "publisher", "Verlag", true),
            new(MetadataField.Imprint, MetadataFieldKind.Text, "imprint", "Imprint", true),
            new(MetadataField.Day, MetadataFieldKind.Integer, "day", "Tag", true),
            new(MetadataField.Month, MetadataFieldKind.Integer, "month", "Monat", true),
            new(MetadataField.Year, MetadataFieldKind.Integer, "year", "Jahr", true),
            new(MetadataField.Language, MetadataFieldKind.Text, "language", "Sprache", true),
            new(MetadataField.Country, MetadataFieldKind.Text, "country", "Land", true),
            new(MetadataField.WebLinks, MetadataFieldKind.WebLinks, "web_links", "Weblinks", true),
            new(MetadataField.Format, MetadataFieldKind.Text, "format", "Format", true),
            new(MetadataField.Manga, MetadataFieldKind.Choice, "manga", "Manga", true),
            new(MetadataField.BlackAndWhite, MetadataFieldKind.TriState, "black_and_white", "Schwarz-Weiß", true),
            new(MetadataField.MaturityRating, MetadataFieldKind.Choice, "maturity_rating", "Altersfreigabe", true),
            new(MetadataField.CriticalRating, MetadataFieldKind.Decimal, "critical_rating", "Bewertung", true),
            new(MetadataField.Review, MetadataFieldKind.LongText, "review", "Rezension", true),
            new(MetadataField.MainCharacterOrTeam, MetadataFieldKind.Text, "main_character_or_team", "Hauptfigur/-team", true),
            new(MetadataField.ScanInfo, MetadataFieldKind.Text, "scan_info", "Scan-Informationen", true),
            new(MetadataField.Tags, MetadataFieldKind.StringSet, "tags", "Tags", true),
            new(MetadataField.Pages, MetadataFieldKind.Pages, "pages", "Seiten", false),
            new(MetadataField.PageType, MetadataFieldKind.PageAttribute, "", "Seitentyp", false),
            new(MetadataField.PageBookmark, MetadataFieldKind.PageAttribute, "", "Lesezeichen", false),
            new(MetadataField.PageDoublePage, MetadataFieldKind.PageAttribute, "", "Doppelseite", false),
            new(MetadataField.PageImageIndex, MetadataFieldKind.PageAttribute, "", "Seitenreihenfolge", false),
            new(MetadataField.PageSize, MetadataFieldKind.PageAttribute, "", "Bildgröße", false),
            new(MetadataField.PageHeight, MetadataFieldKind.PageAttribute, "", "Bildhöhe", false),
            new(MetadataField.PageWidth, MetadataFieldKind.PageAttribute, "", "Bildbreite", false),
            new(MetadataField.PageKey, MetadataFieldKind.PageAttribute, "", "Seitenschlüssel", false),
            new(MetadataField.PageCount, MetadataFieldKind.Integer, "page_count", "Seitenzahl", false),
            new(MetadataField.Characters, MetadataFieldKind.StringSet, "characters", "Charaktere", true),
            new(MetadataField.Teams, MetadataFieldKind.StringSet, "teams", "Teams", true),
            new(MetadataField.Locations, MetadataFieldKind.StringSet, "locations", "Orte", true),
            new(MetadataField.Credits, MetadataFieldKind.Credits, "credits", "Mitwirkende", true),
            new(MetadataField.CreditPerson, MetadataFieldKind.CreditAttribute, "", "Person", false),
            new(MetadataField.CreditRole, MetadataFieldKind.CreditAttribute, "", "Rolle", false),
            new(MetadataField.CreditPrimary, MetadataFieldKind.CreditAttribute, "", "Hauptverantwortlich", false),
            new(MetadataField.CreditLanguage, MetadataFieldKind.CreditAttribute, "", "Sprache (Mitwirkende)", false),
            new(MetadataField.Price, MetadataFieldKind.Decimal, "price", "Preis", false),
            new(MetadataField.IsVersionOf, MetadataFieldKind.Internal, "is_version_of", "Version von", false),
            new(MetadataField.Rights, MetadataFieldKind.Internal, "rights", "Rechte", false),
            new(MetadataField.Identifier, MetadataFieldKind.Internal, "identifier", "Kennung", false),
            new(MetadataField.LastMark, MetadataFieldKind.Internal, "last_mark", "Letzte Markierung", false),
            new(MetadataField.CoverImage, MetadataFieldKind.Internal, "", "Cover (Quelle)", false),
            new(MetadataField.AlternateImages, MetadataFieldKind.Internal, "", "Alternative Cover (Quelle)", false),
        };

        return list.ToDictionary(d => d.Field);
    }
}
