using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tags;

/// <summary>
/// Shared low-level helpers for ComicInfo.xml: tolerant loading (no DTD, no resolver, encoding from BOM/declaration,
/// invalid XML 1.0 characters tolerated on read) and the element order of the ComicInfo 2.1 XSD sequence (spec 01 §6.9, §6.10).
/// </summary>
internal static partial class ComicInfoDocument
{
    /// <summary>Root element local name.</summary>
    public const string RootName = "ComicInfo";

    /// <summary>Child elements of the ComicInfo 2.1 <c>xs:sequence</c>, in schema order (the 2.0 sequence is the same without Translator, Tags, StoryArcNumber, GTIN).</summary>
    public static readonly IReadOnlyList<string> Sequence =
    [
        "Title", "Series", "Number", "Count", "Volume", "AlternateSeries", "AlternateNumber", "AlternateCount", "Summary", "Notes",
        "Year", "Month", "Day", "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator",
        "Publisher", "Imprint", "Genre", "Tags", "Web", "PageCount", "LanguageISO", "Format", "BlackAndWhite", "Manga",
        "Characters", "Teams", "Locations", "ScanInformation", "StoryArc", "StoryArcNumber", "SeriesGroup", "AgeRating", "Pages",
        "CommunityRating", "MainCharacterOrTeam", "Review", "GTIN",
    ];

    private static readonly Dictionary<string, int> SequenceIndex = Sequence.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);

    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        CheckCharacters = false,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>Position of an element local name in the XSD sequence, -1 if not a managed element.</summary>
    public static int IndexOf(string localName) => SequenceIndex.TryGetValue(localName, out var i) ? i : -1;

    /// <summary>
    /// Parses a block. Returns null and sets <paramref name="error"/> if it is empty, not well-formed or the root is not
    /// <c>ComicInfo</c> (matched by local name; a namespace is accepted).
    /// </summary>
    public static XDocument? TryLoad(ReadOnlySpan<byte> data, out string? error) => TryLoad(data, out error, out _);

    /// <summary>Same as <see cref="TryLoad(ReadOnlySpan{byte}, out string?)"/>; <paramref name="repaired"/> is set when characters that are invalid in XML 1.0 had to be removed (B-26).</summary>
    public static XDocument? TryLoad(ReadOnlySpan<byte> data, out string? error, out bool repaired)
    {
        error = null;
        repaired = false;
        if (data.IsEmpty)
        {
            error = "The ComicInfo.xml block is empty.";
            return null;
        }

        var bytes = data.ToArray();
        XDocument? doc = null;
        string? firstError = null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, ReaderSettings);
            doc = XDocument.Load(reader, LoadOptions.None);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or NotSupportedException)
        {
            firstError = ex.Message;
        }

        if (doc is null)
        {
            // Fallback for encodings .NET cannot map (e.g. windows-1252 without code pages) or junk before the declaration:
            // decode as UTF-8 text, drop the declaration and parse the string.
            try
            {
                var text = DecodeLenient(bytes);
                var cleaned = UnicodeText.RemoveInvalidXmlChars(text);
                repaired = cleaned.Length != text.Length;
                text = DeclarationRegex().Replace(cleaned.TrimStart(), "", 1);
                using var reader = XmlReader.Create(new StringReader(text), ReaderSettings);
                doc = XDocument.Load(reader, LoadOptions.None);
            }
            catch (Exception ex) when (ex is XmlException or ArgumentException)
            {
                error = "The ComicInfo.xml block is not well-formed XML: " + (firstError ?? ex.Message);
                return null;
            }
        }

        if (doc.Root is null || doc.Root.Name.LocalName != RootName)
        {
            error = $"The root element is '{doc.Root?.Name.LocalName}', expected '{RootName}'.";
            return null;
        }

        return doc;
    }

    /// <summary>Decodes bytes to text: BOM first, then the declared encoding, else UTF-8.</summary>
    public static string DecodeText(byte[] bytes)
    {
        var encoding = DetectEncoding(bytes, out var bomLength);
        return encoding.GetString(bytes, bomLength, bytes.Length - bomLength);
    }

    private static string DecodeLenient(byte[] bytes)
    {
        var bom = DetectBom(bytes, out var len);
        var text = (bom ?? new UTF8Encoding(false)).GetString(bytes, len, bytes.Length - len);
        return text.TrimStart('﻿');
    }

    private static Encoding DetectEncoding(byte[] bytes, out int bomLength)
    {
        var bom = DetectBom(bytes, out bomLength);
        if (bom is not null)
        {
            return bom;
        }

        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200));
        var m = EncodingRegex().Match(head);
        if (m.Success)
        {
            try
            {
                return Encoding.GetEncoding(m.Groups[1].Value);
            }
            catch (ArgumentException)
            {
                // Unknown encoding name: fall through to UTF-8.
            }
        }

        return new UTF8Encoding(false);
    }

    private static Encoding? DetectBom(byte[] b, out int length)
    {
        length = 0;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
        {
            length = 3;
            return new UTF8Encoding(false);
        }

        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
        {
            length = 2;
            return Encoding.Unicode;
        }

        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
        {
            length = 2;
            return Encoding.BigEndianUnicode;
        }

        return null;
    }

    [GeneratedRegex(@"^<\?xml[^>]*\?>", RegexOptions.CultureInvariant)]
    private static partial Regex DeclarationRegex();

    [GeneratedRegex(@"<\?xml[^>]*encoding\s*=\s*[""']([A-Za-z0-9_\-.:]+)[""']", RegexOptions.CultureInvariant)]
    private static partial Regex EncodingRegex();
}
