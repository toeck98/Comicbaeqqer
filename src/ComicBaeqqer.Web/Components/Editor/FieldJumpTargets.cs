namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Entry of the field jump palette (Ctrl+K): a field of the editor or one of its tabs.</summary>
/// <param name="Label">German label shown in the palette.</param>
/// <param name="TestId">data-testid of the input (null = jump to the tab only).</param>
/// <param name="Tab">Tab header text that must be open to show the field.</param>
/// <param name="Aliases">Additional search words (English names, short forms).</param>
public sealed record FieldJumpTarget(string Label, string? TestId, string Tab, params string[] Aliases);

/// <summary>Targets of the field jump palette and its search.</summary>
public static class FieldJumpTargets
{
    private const string Details = "Details";
    private const string Notes = "Notizen/Sonstiges";

    /// <summary>All targets in tab order.</summary>
    public static IReadOnlyList<FieldJumpTarget> All { get; } =
    [
        new("Serie", "field-Series", Details, "Series"),
        new("Nummer", "field-Issue", Details, "Issue", "Number"),
        new("Titel", "field-Title", Details, "Title"),
        new("Verlag", "field-Publisher", Details, "Publisher"),
        new("Imprint", "field-Imprint", Details),
        new("Jahr", "field-Year", Details, "Year"),
        new("Monat", "field-Month", Details, "Month"),
        new("Tag", "field-Day", Details, "Day"),
        new("Anzahl Ausgaben", "field-IssueCount", Details, "Issue count"),
        new("Band", "field-Volume", Details, "Volume"),
        new("Anzahl Bände", "field-VolumeCount", Details, "Volume count"),
        new("Alternative Serie", "field-AlternateSeries", Details),
        new("Alternative Nummer", "field-AlternateNumber", Details),
        new("Alternative Anzahl", "field-AlternateCount", Details),
        new("Genres", "field-Genres", Details, "Genre"),
        new("Sprache", "field-Language", Details, "Language"),
        new("Land", "field-Country", Details, "Country"),
        new("Format", "field-Format", Details),
        new("Manga", "field-Manga", Details),
        new("Schwarz-Weiß", "field-BlackAndWhite", Details, "Black and white", "sw"),
        new("Altersfreigabe", "field-MaturityRating", Details, "Age rating", "FSK"),
        new("Bewertung (0–5)", "field-CriticalRating", Details, "Rating"),
        new("GTIN/ISBN", "field-Gtin", Details, "ISBN", "EAN"),
        new("Story-Arcs", "field-StoryArcs", Details, "Story arc"),
        new("Story-Arc-Nummern", "field-StoryArcNumbers", Details),
        new("Seriengruppen", "field-SeriesGroups", Details, "Series group"),
        new("Scan-Informationen", "field-ScanInfo", Details, "Scan info"),
        new("Zusammenfassung", "field-Description", Notes, "Summary", "Beschreibung"),
        new("Notizen", "field-Notes", Notes, "Notes"),
        new("Rezension", "field-Review", Notes, "Review"),
        new("Hauptfigur/-team", "field-MainCharacterOrTeam", Notes, "Main character"),
        new("Charaktere", "field-Characters", Notes, "Characters", "Figuren"),
        new("Teams", "field-Teams", Notes, "Team"),
        new("Orte", "field-Locations", Notes, "Locations"),
        new("Tags", "field-Tags", Notes),
        new("Tab Details", null, Details),
        new("Tab Mitwirkende", null, "Mitwirkende", "Credits", "Autoren"),
        new("Tab Notizen/Sonstiges", null, Notes),
        new("Tab Seiten", null, "Seiten", "Pages"),
        new("Tab Verlauf", null, "Verlauf", "History"),
    ];

    /// <summary>
    /// Filters and ranks the targets for a query: prefix of the label first, then prefix of a word / alias, then substring.
    /// Case and umlaut insensitive. An empty query returns everything in tab order.
    /// </summary>
    public static IReadOnlyList<FieldJumpTarget> Filter(string? query) => Filter(All, query);

    /// <summary>The same ranking over any list of targets (the command palette also ranks catalogue actions with it).</summary>
    public static IReadOnlyList<FieldJumpTarget> Filter(IReadOnlyList<FieldJumpTarget> source, string? query)
    {
        var q = Normalize(query, false);
        if (q.Length == 0)
        {
            return source;
        }

        var ranked = new List<(int Rank, int Index, FieldJumpTarget Target)>();
        for (var i = 0; i < source.Count; i++)
        {
            var rank = Math.Min(RankOf(source[i], q, false), RankOf(source[i], Normalize(query, true), true));
            if (rank < int.MaxValue)
            {
                ranked.Add((rank, i, source[i]));
            }
        }

        return [.. ranked.OrderBy(r => r.Rank).ThenBy(r => r.Index).Select(r => r.Target)];
    }

    private static int RankOf(FieldJumpTarget target, string q, bool expandUmlauts)
    {
        var best = int.MaxValue;
        var names = new[] { target.Label }.Concat(target.Aliases).ToArray();
        for (var n = 0; n < names.Length; n++)
        {
            var name = Normalize(names[n], expandUmlauts);
            var penalty = n == 0 ? 0 : 1; // the German label wins over aliases
            if (name.StartsWith(q, StringComparison.Ordinal))
            {
                best = Math.Min(best, penalty);
            }
            else if (name.Split([' ', '-', '/', '(']).Any(w => w.StartsWith(q, StringComparison.Ordinal)))
            {
                best = Math.Min(best, 2 + penalty);
            }
            else if (name.Contains(q, StringComparison.Ordinal))
            {
                best = Math.Min(best, 4 + penalty);
            }
        }

        return best;
    }

    // umlauts either fold to the base letter ("bande") or to the transcription ("baende"); both spellings find the field
    private static string Normalize(string? text, bool expandUmlauts)
    {
        var t = (text ?? "").Trim().ToLowerInvariant().Replace("ß", "ss");
        return expandUmlauts
            ? t.Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue")
            : t.Replace("ä", "a").Replace("ö", "o").Replace("ü", "u");
    }
}
