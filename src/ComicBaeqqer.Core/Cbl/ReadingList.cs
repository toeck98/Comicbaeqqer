using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ComicBaeqqer.Core.Cbl;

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
/// NOT the CBL transformer (metadata transform). LAST feature of the project plan. Module tagging-data.
/// </summary>
public static class CblReadingListParser
{
    /// <summary>Upper bound of bytes read from the stream (defence in depth; the caller limits uploads as well).</summary>
    private const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>Parses a .cbl stream (size limited by the caller).</summary>
    /// <exception cref="FormatException">Not a reading list (wrong root element / not XML).</exception>
    public static ReadingList Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var bytes = ReadAll(stream);
        XDocument document;
        try
        {
            document = Load(new MemoryStream(bytes, writable: false));
        }
        catch (XmlException first)
        {
            // Wrong declared encoding or stray bytes: retry as text (UTF-8, else Latin-1) without the XML declaration.
            var text = DecodeLenient(bytes);
            try
            {
                document = LoadText(text);
            }
            catch (XmlException)
            {
                throw new FormatException("The file is not a valid XML reading list: " + first.Message, first);
            }
        }

        var root = document.Root;
        if (root is null || !Is(root, "ReadingList"))
        {
            throw new FormatException("The file is not a reading list (root element must be 'ReadingList').");
        }

        var warnings = new List<string>();
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var name = Text(Child(root, "Name"));
        if (name is null)
        {
            warnings.Add("The reading list has no name.");
            name = "Reading list";
        }

        foreach (var element in root.Elements())
        {
            if (!Is(element, "Name") && !Is(element, "Books") && !Is(element, "Book") && unknown.Add(element.Name.LocalName))
            {
                warnings.Add("Unknown element '" + element.Name.LocalName + "' ignored.");
            }
        }

        var bookElements = new List<XElement>();
        foreach (var books in root.Elements().Where(e => Is(e, "Books")))
        {
            bookElements.AddRange(books.Elements().Where(e => Is(e, "Book")));
        }

        bookElements.AddRange(root.Elements().Where(e => Is(e, "Book")));
        var result = new List<ReadingListBook>(bookElements.Count);
        foreach (var element in bookElements)
        {
            var databases = new List<ReadingListDatabaseRef>();
            foreach (var database in element.Elements().Where(e => Is(e, "Database")))
            {
                databases.Add(new ReadingListDatabaseRef(Attr(database, "Name") ?? "", Attr(database, "Series"), Attr(database, "Issue")));
            }

            var book = new ReadingListBook(Attr(element, "Series"), Attr(element, "Number"), Attr(element, "Volume"), Attr(element, "Year"), databases);
            if (book.Series is null && book.Number is null && !databases.Any(d => d.IssueId is not null))
            {
                warnings.Add("Book " + (result.Count + 1).ToString(CultureInfo.InvariantCulture) + " has neither series, number nor issue id.");
            }
            else if (book.Series is null && databases.All(d => d.IssueId is null))
            {
                warnings.Add("Book " + (result.Count + 1).ToString(CultureInfo.InvariantCulture) + " has no series.");
            }

            result.Add(book);
        }

        return new ReadingList(name, result, warnings);
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
            {
                throw new FormatException("The reading list is too large.");
            }
        }

        return buffer.ToArray();
    }

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 0,
        MaxCharactersInDocument = MaxBytes,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CheckCharacters = false,
    };

    private static XDocument Load(Stream stream)
    {
        using var reader = XmlReader.Create(stream, Settings());
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static XDocument LoadText(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), Settings());
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static string DecodeLenient(byte[] bytes)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (ArgumentException)
        {
            text = Encoding.Latin1.GetString(bytes);
        }

        text = text.TrimStart((char)0xFEFF, ' ', (char)9, (char)13, (char)10);
        if (text.StartsWith("<?xml", StringComparison.Ordinal))
        {
            var end = text.IndexOf("?>", StringComparison.Ordinal);
            if (end > 0)
            {
                text = text[(end + 2)..];
            }
        }

        return text;
    }

    private static bool Is(XElement element, string name) => string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

    private static XElement? Child(XElement parent, string name) => parent.Elements().FirstOrDefault(e => Is(e, name));

    private static string? Text(XElement? element)
    {
        var value = element?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string? Attr(XElement element, string name)
    {
        var attribute = element.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
        var value = attribute?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
