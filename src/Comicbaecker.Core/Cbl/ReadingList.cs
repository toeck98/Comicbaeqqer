namespace Comicbaecker.Core.Cbl;

/// <summary>A database reference of a reading list book (<c>&lt;Database Name="cv" Series="82733" Issue="491733"/&gt;</c>).</summary>
/// <param name="Name">Database name ("cv" = Comic Vine; others are kept but ignored).</param>
/// <param name="SeriesId">Series/volume id.</param>
/// <param name="IssueId">Issue id.</param>
public sealed record ReadingListDatabaseRef(string Name, string? SeriesId, string? IssueId);

/// <summary>One book of a reading list.</summary>
/// <param name="Series">Series.</param>
/// <param name="Number">Issue number.</param>
/// <param name="Volume">Volume (often the start year).</param>
/// <param name="Year">Year.</param>
/// <param name="Databases">Database references.</param>
public sealed record ReadingListBook(string? Series, string? Number, string? Volume, string? Year, IReadOnlyList<ReadingListDatabaseRef> Databases);

/// <summary>A parsed ComicRack reading list (.cbl).</summary>
/// <param name="Name">List name.</param>
/// <param name="Books">Books in reading order.</param>
/// <param name="Warnings">Tolerated problems (missing attributes, unknown elements).</param>
public sealed record ReadingList(string Name, IReadOnlyList<ReadingListBook> Books, IReadOnlyList<string> Warnings);

/// <summary>
/// Tolerant .cbl reading list parser (docs/plans/03-projektansicht.md "Letzte Ausbaustufe: CBL-Import"): BOM/encoding,
/// missing attributes, unknown elements, foreign Database entries kept; XXE-safe (<c>DtdProcessing.Prohibit</c>, no resolver).
/// NOT the CBL transformer (metadata transform). LAST feature of the project plan. Module tagging-projects.
/// </summary>
public static class CblReadingListParser
{
    /// <summary>Parses a .cbl stream (size limited by the caller).</summary>
    /// <exception cref="FormatException">Not a reading list (wrong root element / not XML).</exception>
    public static ReadingList Parse(Stream stream) =>
        throw new NotImplementedException("tagging-projects: see docs/plans/03-projektansicht.md (CBL-Import, Technik)");
}
