using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tags;

/// <summary>
/// Tolerant ComicInfo.xml reader (spec 01 §6.3-§6.5, §6.10): every field is parsed on its own; a bad value produces a
/// warning and leaves the field unset - the document is never discarded for it (SRC-14, KI-REQ-08, B-16, B-18..B-23).
/// </summary>
internal static partial class ComicInfoReader
{
    private static readonly string[] CreditElements = ["Writer", "Penciller", "Inker", "Colorist", "Letterer", "Editor", "CoverArtist", "Translator"];

    internal static readonly string[] MangaValues = ["Unknown", "No", "Yes", "YesAndRightToLeft"];

    internal static readonly string[] AgeRatingValues =
    [
        "Unknown", "Adults Only 18+", "Early Childhood", "Everyone", "Everyone 10+", "G", "Kids to Adults", "M", "MA15+",
        "Mature 17+", "PG", "R18+", "Rating Pending", "Teen", "X18+",
    ];

    public static TagReadResult Read(ReadOnlySpan<byte> data)
    {
        var doc = ComicInfoDocument.TryLoad(data, out var error, out var repaired);
        if (doc?.Root is null)
        {
            return TagReadResult.Failed(error ?? "The ComicInfo.xml block cannot be read.");
        }

        try
        {
            var result = Convert(doc.Root);
            return repaired
                ? result with { Warnings = ["The block contained characters that are not allowed in XML 1.0; they were removed.", .. result.Warnings] }
                : result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Defensive: parsing is per-field tolerant, so this indicates an unexpected document shape.
            return TagReadResult.Failed("The ComicInfo.xml block could not be interpreted: " + ex.Message);
        }
    }

    private static TagReadResult Convert(XElement root)
    {
        var warnings = new List<string>();
        var ns = root.Name.Namespace;
        if (ns != XNamespace.None)
        {
            warnings.Add($"The root element <ComicInfo> has the namespace '{ns.NamespaceName}'; it is accepted, but ComicInfo files normally have none.");
        }

        var byName = new Dictionary<string, List<XElement>>(StringComparer.Ordinal);
        foreach (var child in root.Elements())
        {
            if (child.Name.Namespace != ns)
            {
                continue;
            }

            if (!byName.TryGetValue(child.Name.LocalName, out var list))
            {
                byName[child.Name.LocalName] = list = [];
            }

            list.Add(child);
        }

        foreach (var (name, list) in byName)
        {
            if (list.Count > 1 && Array.IndexOf(CreditElements, name) < 0)
            {
                warnings.Add($"Duplicate element <{name}> ({list.Count}x); only the first one is read.");
            }
        }

        string? Raw(string name) => byName.TryGetValue(name, out var l) ? (string)l[0] : null;
        string? Str(string name) => TextUtil.Xlate(Raw(name));

        int? Int(string name)
        {
            var text = TextUtil.Xlate(Raw(name));
            if (text is null)
            {
                return null;
            }

            var value = StrictNumbers.ParseOptionalInt(text);
            if (value is null && !IsNegativeNumber(text))
            {
                warnings.Add($"<{name}> value '{Shorten(text)}' is not a valid integer and is ignored.");
            }

            return value;
        }

        var md = new GenericMetadata
        {
            Series = Str("Series"),
            Issue = Str("Number"),
            IssueCount = Int("Count"),
            Title = Str("Title"),
            Volume = Int("Volume"),
            Description = Str("Summary"),
            Notes = Str("Notes"),
            AlternateSeries = Str("AlternateSeries"),
            AlternateNumber = Str("AlternateNumber"),
            AlternateCount = Int("AlternateCount"),
            Publisher = Str("Publisher"),
            Imprint = Str("Imprint"),
            Day = Int("Day"),
            Month = Int("Month"),
            Year = Int("Year"),
            Language = Str("LanguageISO"),
            Format = Str("Format"),
            Manga = Canonical(Str("Manga"), MangaValues),
            MaturityRating = Canonical(Str("AgeRating"), AgeRatingValues),
            PageCount = Int("PageCount"),
            Gtin = Str("GTIN"),
            Review = Str("Review"),
            MainCharacterOrTeam = Str("MainCharacterOrTeam"),
        };

        md.Genres.AddRange(SplitList(Raw("Genre")));
        md.Tags.AddRange(SplitList(Raw("Tags")));
        md.Characters.AddRange(SplitList(Raw("Characters")));
        md.Teams.AddRange(SplitList(Raw("Teams")));
        md.Locations.AddRange(SplitList(Raw("Locations")));
        md.StoryArcs = SplitList(Raw("StoryArc"));
        md.SeriesGroups = SplitList(Raw("SeriesGroup"));
        md.StoryArcNumbers = SplitPositional(Raw("StoryArcNumber"));

        // BlackAndWhite: tri-state (B-20).
        var bw = Str("BlackAndWhite");
        if (bw is not null)
        {
            md.BlackAndWhite = StrictNumbers.ParseYesNo(bw);
            if (md.BlackAndWhite is null && !bw.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"<BlackAndWhite> value '{Shorten(bw)}' is not Yes/No/Unknown and is ignored.");
            }
        }

        // CommunityRating: '.' or ',' as decimal separator, 0..5 (B-19).
        var rating = Str("CommunityRating");
        if (rating is not null)
        {
            md.CriticalRating = StrictNumbers.ParseRating(rating);
            if (md.CriticalRating is null)
            {
                warnings.Add($"<CommunityRating> value '{Shorten(rating)}' is not a number between 0 and 5 and is ignored.");
            }
        }

        // Web: whitespace separated links, never throws (SRC-14, U-03/U-04).
        foreach (var link in SplitLinks(Str("Web")))
        {
            md.WebLinks.Add(link);
            if (!link.IsValid)
            {
                warnings.Add($"<Web> entry '{Shorten(link.Raw)}' is not a valid http(s) URL; kept as text.");
            }
        }

        ReadScanInformation(md, Str("ScanInformation"));
        ReadCredits(root, ns, md);
        ReadPages(byName, md, warnings);
        return new TagReadResult(md, warnings);
    }

    private static void ReadScanInformation(GenericMetadata md, string? text)
    {
        if (text is null)
        {
            return;
        }

        // Only the first valid "sum:<algo>:<hash>" token is the original hash; the rest is kept verbatim (B-21).
        foreach (Match m in SumToken().Matches(text))
        {
            var hash = FileHash.Parse(m.Groups[1].Value);
            if (!hash.IsValid)
            {
                continue;
            }

            md.OriginalHash = hash;
            var before = text[..m.Index].TrimEnd();
            var after = text[(m.Index + m.Length)..];
            text = (before + after).Trim();
            break;
        }

        md.ScanInfo = text.Length == 0 ? null : text;
    }

    private static void ReadCredits(XElement root, XNamespace ns, GenericMetadata md)
    {
        foreach (var child in root.Elements())
        {
            if (child.Name.Namespace != ns)
            {
                continue;
            }

            var name = child.Name.LocalName;
            if (Array.IndexOf(CreditElements, name) < 0)
            {
                continue;
            }

            var role = name == "CoverArtist" ? CreditRoles.Cover : name;
            foreach (var person in SplitList((string)child))
            {
                md.AddCredit(person, role);
            }
        }
    }

    private static void ReadPages(Dictionary<string, List<XElement>> byName, GenericMetadata md, List<string> warnings)
    {
        if (!byName.TryGetValue("Pages", out var pagesList))
        {
            return;
        }

        // ComicRack semantics (B-22): Page/@Image = archive image index, element order = reading (display) order.
        var used = new HashSet<int>();
        var position = 0;
        foreach (var page in pagesList[0].Elements())
        {
            var index = position;
            var imageText = (string?)page.Attribute("Image");
            if (!string.IsNullOrWhiteSpace(imageText))
            {
                var parsed = StrictNumbers.ParseOptionalInt(imageText);
                if (parsed is null)
                {
                    warnings.Add($"<Page> #{position} has an invalid Image attribute '{Shorten(imageText)}'; its list position is used instead.");
                }
                else
                {
                    index = parsed.Value;
                }
            }

            position++;
            if (!used.Add(index))
            {
                warnings.Add($"<Page> #{position - 1} refers to archive image {index}, which is already used by an earlier <Page>; the entry is skipped.");
                continue;
            }

            var info = new PageInfo
            {
                DisplayIndex = md.Pages.Count,
                ArchiveIndex = index,
                Bookmark = (string?)page.Attribute("Bookmark") ?? "",
                Key = (string?)page.Attribute("Key"),
            };
            info.SetType(((string?)page.Attribute("Type"))?.Trim());
            var dp = (string?)page.Attribute("DoublePage");
            if (!string.IsNullOrWhiteSpace(dp))
            {
                info.DoublePage = StrictNumbers.ParseYesNo(dp);
                if (info.DoublePage is null)
                {
                    warnings.Add($"<Page> #{position - 1} has an invalid DoublePage attribute '{Shorten(dp)}'; ignored.");
                }
            }

            info.Height = PageInt(page, "ImageHeight", position - 1, warnings);
            info.Width = PageInt(page, "ImageWidth", position - 1, warnings);
            info.ByteSize = PageLong(page, "ImageSize", position - 1, warnings);
            md.Pages.Add(info);
        }
    }

    private static int? PageInt(XElement page, string attribute, int position, List<string> warnings)
    {
        var text = ((string?)page.Attribute(attribute))?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var value = StrictNumbers.ParseOptionalInt(text);
        if (value is null && !IsNegativeNumber(text))
        {
            warnings.Add($"<Page> #{position} has an invalid {attribute} attribute '{Shorten(text)}'; ignored.");
        }

        return value;
    }

    private static long? PageLong(XElement page, string attribute, int position, List<string> warnings)
    {
        var text = ((string?)page.Attribute(attribute))?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var asInt = StrictNumbers.ParseOptionalInt(text);
        if (asInt is not null)
        {
            return asInt;
        }

        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        if (!IsNegativeNumber(text))
        {
            warnings.Add($"<Page> #{position} has an invalid {attribute} attribute '{Shorten(text)}'; ignored.");
        }

        return null;
    }

    private static bool IsNegativeNumber(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d < 0;

    private static string? Canonical(string? value, string[] allowed)
    {
        if (value is null)
        {
            return null;
        }

        foreach (var a in allowed)
        {
            if (string.Equals(a, value, StringComparison.OrdinalIgnoreCase))
            {
                return a;
            }
        }

        return value;
    }

    /// <summary>Comma separated list: trimmed items, empty items dropped, order kept (private port of Python <c>split</c>, B-14).</summary>
    internal static List<string> SplitList(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var part in text.Split(','))
        {
            var t = part.Trim();
            if (t.Length > 0)
            {
                result.Add(t);
            }
        }

        return result;
    }

    /// <summary>Like <see cref="SplitList"/> but empty items between values are kept so that StoryArcNumber stays parallel to StoryArc.</summary>
    private static List<string> SplitPositional(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var part in text.Split(','))
        {
            result.Add(part.Trim());
        }

        while (result.Count > 0 && result[^1].Length == 0)
        {
            result.RemoveAt(result.Count - 1);
        }

        return result;
    }

    /// <summary>Splits a <c>Web</c> value into links: separators are whitespace (and trailing ',' / ';'), never throws (private port of SplitUrls, U-03/U-04).</summary>
    internal static List<WebLink> SplitLinks(string? text)
    {
        var result = new List<WebLink>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var piece in WhiteSpace().Split(text))
        {
            var t = piece.Trim().TrimEnd(',', ';');
            if (t.Length > 0 && WebLink.TryParse(t) is { } link)
            {
                result.Add(link);
            }
        }

        return result;
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "...";

    [GeneratedRegex(@"(?<![^\s])sum:(\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex SumToken();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhiteSpace();
}
