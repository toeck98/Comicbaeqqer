namespace ComicBaeqqer.Core.Filtering;

/// <summary>A ready-made filter (the quality checks of docs/plans/07 section 7.4 as smart project filters).</summary>
/// <param name="Id">Stable English id.</param>
/// <param name="Name">German display name.</param>
/// <param name="Description">German description.</param>
/// <param name="Filter">The filter.</param>
public sealed record FilterPreset(string Id, string Name, string Description, FilterExpression Filter);

/// <summary>The quality check presets of the quality dashboard (7.4) usable as smart project filters (7.5).</summary>
public static class FilterPresets
{
    private static readonly FilterExpression Readable = FilterExpression.Condition(FilterField.ReadError, FilterOperator.Is, "false");

    private static readonly FilterExpression PasswordError =
        FilterExpression.Condition(FilterField.ReadErrorText, FilterOperator.Regex, "password|passwort|encrypt|verschl");

    /// <summary>All presets in display order.</summary>
    public static IReadOnlyList<FilterPreset> All { get; } =
    [
        new("no-comicinfo", "Ohne ComicInfo", "Lesbare Dateien ohne Metadaten", Readable.AndWith(Cond(FilterField.HasComicInfo, FilterOperator.Is, "false"))),
        new("no-series", "Ohne Serie", "Lesbare Dateien ohne Serienname", Readable.AndWith(Cond(FilterField.Series, FilterOperator.IsEmpty))),
        new("no-number", "Ohne Nummer", "Lesbare Dateien ohne Heftnummer", Readable.AndWith(Cond(FilterField.Number, FilterOperator.IsEmpty))),
        new("no-year", "Ohne Jahr", "Lesbare Dateien ohne Erscheinungsjahr", Readable.AndWith(Cond(FilterField.Year, FilterOperator.IsEmpty))),
        new("no-publisher", "Ohne Verlag", "Lesbare Dateien ohne Verlag", Readable.AndWith(Cond(FilterField.Publisher, FilterOperator.IsEmpty))),
        new("no-source-id", "Ohne Comic-Vine-ID", "Lesbare Dateien ohne Comic-Vine-Heft-ID", Readable.AndWith(Cond(FilterField.HasSourceId, FilterOperator.Is, "false"))),
        new("extension-mismatch", "Endung passt nicht zum Inhalt", "Dateiendung und tatsächliches Format weichen ab", Cond(FilterField.ExtensionMismatch, FilterOperator.Is, "true")),
        new(
            "unreadable",
            "Nicht lesbar oder beschädigt",
            "Dateien mit Lesefehler (ohne Passwortschutz)",
            FilterExpression.And(Cond(FilterField.ReadError, FilterOperator.Is, "true"), FilterExpression.Not(PasswordError))),
        new(
            "password-protected",
            "Passwortgeschützt",
            "Verschlüsselte Archive",
            FilterExpression.And(Cond(FilterField.ReadError, FilterOperator.Is, "true"), PasswordError)),
        new("read-only", "Nur lesbar", "Archive, die zum Schreiben erst konvertiert werden müssen (CBR)", Cond(FilterField.ReadOnly, FilterOperator.Is, "true")),
        new(
            "suspicious-page-count",
            "Auffällige Seitenzahl",
            "Weniger als 5 oder mehr als 600 Seiten",
            Readable.AndWith(FilterExpression.Or(Cond(FilterField.PageCount, FilterOperator.LessThan, "5"), Cond(FilterField.PageCount, FilterOperator.GreaterThan, "600")))),
        new(
            "no-front-cover",
            "Kein Titelseiten-Typ",
            "Dateien mit Metadaten, aber ohne Seite vom Typ „Titelseite“",
            FilterExpression.And(Readable, Cond(FilterField.HasComicInfo, FilterOperator.Is, "true"), Cond(FilterField.HasFrontCover, FilterOperator.Is, "false"))),
        new("no-language", "Sprache fehlt", "Lesbare Dateien ohne Sprachangabe", Readable.AndWith(Cond(FilterField.Language, FilterOperator.IsEmpty))),
    ];

    /// <summary>Looks a preset up by id.</summary>
    public static FilterPreset? Find(string id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private static FilterExpression Cond(FilterField field, FilterOperator op, string? value = null) => FilterExpression.Condition(field, op, value);

    private static FilterExpression AndWith(this FilterExpression first, FilterExpression second) => FilterExpression.And(first, second);
}
