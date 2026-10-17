using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tags;

/// <summary>
/// Order-preserving ComicInfo.xml writer (spec 01 §6.6, §6.7, §6.10): modifies the existing document in place (unknown
/// elements, comments, namespaces/prefixes and page attributes such as <c>Key</c> survive, #185), removes duplicate managed
/// elements (B-24), inserts new elements at their XSD sequence position (#525), writes 0/false values (SRC-15) and strips
/// characters that are invalid in XML 1.0 (B-26).
/// </summary>
internal sealed class ComicInfoWriter
{
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace Xsd = "http://www.w3.org/2001/XMLSchema";

    /// <summary>Attributes of &lt;Page&gt; that are rebuilt from <see cref="PageInfo"/> (everything else is carried over from the existing element).</summary>
    private static readonly HashSet<string> ManagedPageAttributes =
        new(["Image", "Bookmark", "Type", "DoublePage", "ImageSize", "ImageWidth", "ImageHeight", "Key"], StringComparer.Ordinal);

    private readonly List<string> _warnings = [];
    private readonly HashSet<string> _cleanedFields = new(StringComparer.Ordinal);
    private XElement _root = null!;
    private XNamespace _ns = XNamespace.None;

    private bool _v21 = true;

    /// <summary>Elements that only exist in ComicInfo 2.1 (not written, but also never removed, by the 2.0 profile).</summary>
    internal static readonly IReadOnlySet<string> Only21Elements = new HashSet<string>(["Translator", "Tags", "GTIN", "StoryArcNumber"], StringComparer.Ordinal);

    public static TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing, ComicInfoProfile profile = ComicInfoProfile.V21) =>
        new ComicInfoWriter { _v21 = profile == ComicInfoProfile.V21 }.WriteCore(metadata, existing);

    /// <summary>Credit element names a role maps to (case-folded, trimmed; may be several, e.g. artist -> Penciller + Inker).</summary>
    public static IEnumerable<string> ElementsForRole(string role)
    {
        var folded = UnicodeText.CaseFold((role ?? "").Trim());
        if (CreditRoles.WriterSynonyms.Contains(folded))
        {
            yield return "Writer";
        }

        if (CreditRoles.PencillerSynonyms.Contains(folded))
        {
            yield return "Penciller";
        }

        if (CreditRoles.InkerSynonyms.Contains(folded))
        {
            yield return "Inker";
        }

        if (CreditRoles.ColoristSynonyms.Contains(folded))
        {
            yield return "Colorist";
        }

        if (CreditRoles.LettererSynonyms.Contains(folded))
        {
            yield return "Letterer";
        }

        if (CreditRoles.CoverSynonyms.Contains(folded))
        {
            yield return "CoverArtist";
        }

        if (CreditRoles.EditorSynonyms.Contains(folded))
        {
            yield return "Editor";
        }

        if (CreditRoles.TranslatorSynonyms.Contains(folded))
        {
            yield return "Translator";
        }
    }

    private TagWriteResult WriteCore(GenericMetadata md, ReadOnlySpan<byte> existing)
    {
        ArgumentNullException.ThrowIfNull(md);

        XDocument? doc = existing.IsEmpty ? null : ComicInfoDocument.TryLoad(existing, out _);
        if (doc?.Root is null)
        {
            doc = new XDocument(new XElement(
                ComicInfoDocument.RootName,
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "xsd", Xsd.NamespaceName)));
        }
        else
        {
            SanitizeExisting(doc);
        }

        _root = doc.Root!;
        _ns = _root.Name.Namespace;

        Text("Series", md.Series);
        Text("Number", md.Issue);
        Number("Count", md.IssueCount);
        Text("Title", md.Title);
        Number("Volume", md.Volume);
        List("Genre", md.Genres);
        Text("Summary", md.Description);
        Text("Notes", md.Notes);
        Text("AlternateSeries", md.AlternateSeries);
        Text("AlternateNumber", md.AlternateNumber);
        Number("AlternateCount", md.AlternateCount);
        List("StoryArc", md.StoryArcs);
        if (_v21)
        {
            StoryArcNumbers(md.StoryArcNumbers);
        }
        else if (md.StoryArcNumbers.Any(n => !string.IsNullOrWhiteSpace(n)))
        {
            _warnings.Add("StoryArcNumber is not part of the Comic Rack schema (ComicInfo 2.0) and was not written.");
        }

        List("SeriesGroup", md.SeriesGroups);
        Text("Publisher", md.Publisher);
        Text("Imprint", md.Imprint);
        Number("Day", md.Day);
        Number("Month", md.Month);
        Number("Year", md.Year);
        Text("LanguageISO", md.Language);
        Text("Web", string.Join(' ', md.WebLinks.Select(w => w.Raw).Where(r => !string.IsNullOrWhiteSpace(r))), "Web");
        Text("Format", md.Format);
        Enum("Manga", md.Manga, ComicInfoReader.MangaValues);
        Assign("BlackAndWhite", md.BlackAndWhite is { } bw ? (bw ? "Yes" : "No") : null);
        Enum("AgeRating", md.MaturityRating, ComicInfoReader.AgeRatingValues);
        Rating(md.CriticalRating);
        ScanInformation(md);
        Number("PageCount", md.PageCount);
        List("Characters", md.Characters);
        List("Teams", md.Teams);
        List("Locations", md.Locations);
        Credits(md.Credits);
        if (_v21)
        {
            List("Tags", md.Tags);
            Text("GTIN", md.Gtin);
        }
        else
        {
            if (md.Tags.Any(t => !string.IsNullOrWhiteSpace(t)))
            {
                _warnings.Add("Tags are not part of the Comic Rack schema (ComicInfo 2.0) and were not written.");
            }

            if (!string.IsNullOrWhiteSpace(md.Gtin))
            {
                _warnings.Add("GTIN is not part of the Comic Rack schema (ComicInfo 2.0) and was not written.");
            }
        }

        Text("Review", md.Review);
        Text("MainCharacterOrTeam", md.MainCharacterOrTeam);
        Pages(md.Pages);
        NormalizeOrder();

        return new TagWriteResult(Serialize(doc), _warnings);
    }

    // ---- element helpers -------------------------------------------------------------------------------------------

    private void Text(string element, string? value, string? field = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Assign(element, null);
            return;
        }

        Assign(element, Clean(value, field ?? element));
    }

    private void Number(string element, int? value) =>
        Assign(element, value is >= 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : null);

    private void Enum(string element, string? value, string[] allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Assign(element, null);
            return;
        }

        if (!allowed.Contains(value, StringComparer.Ordinal))
        {
            _warnings.Add($"<{element}> value '{value}' is not defined by the ComicInfo schema; it is written as is.");
        }

        Assign(element, Clean(value, element));
    }

    private void Rating(decimal? rating)
    {
        if (rating is null)
        {
            Assign("CommunityRating", null);
            return;
        }

        var value = rating.Value;
        if (value is < 0 or > 5)
        {
            _warnings.Add($"CommunityRating {value.ToString(CultureInfo.InvariantCulture)} is outside 0..5 and was clamped.");
            value = Math.Clamp(value, 0m, 5m);
        }

        Assign("CommunityRating", Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture));
    }

    private void ScanInformation(GenericMetadata md)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(md.ScanInfo))
        {
            parts.Add(md.ScanInfo.Trim());
        }

        if (md.OriginalHash is { IsValid: true } hash)
        {
            parts.Add("sum:" + hash);
        }

        Assign("ScanInformation", parts.Count == 0 ? null : Clean(string.Join(' ', parts), "ScanInformation"));
    }

    private void List(string element, IEnumerable<string> items)
    {
        var values = items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).ToList();
        foreach (var item in values.Where(i => i.Contains(',', StringComparison.Ordinal)))
        {
            _warnings.Add($"<{element}> item '{item}' contains a comma and will be split into several items when the file is read again.");
        }

        Assign(element, values.Count == 0 ? null : Clean(string.Join(',', values), element));
    }

    private void StoryArcNumbers(IReadOnlyList<string> numbers)
    {
        // Parallel to StoryArc: inner empty items are kept so the positions stay aligned, trailing ones are dropped.
        var values = numbers.Select(n => (n ?? "").Trim()).ToList();
        while (values.Count > 0 && values[^1].Length == 0)
        {
            values.RemoveAt(values.Count - 1);
        }

        Assign("StoryArcNumber", values.Count == 0 ? null : Clean(string.Join(',', values), "StoryArcNumber"));
    }

    private void Credits(IEnumerable<Credit> credits)
    {
        var byElement = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var credit in credits)
        {
            var person = (credit.Person ?? "").Trim();
            if (person.Length == 0)
            {
                continue;
            }

            var targets = ElementsForRole(credit.Role).Where(e => _v21 || !Only21Elements.Contains(e)).ToList();
            if (targets.Count == 0)
            {
                _warnings.Add($"Credit role '{credit.Role}' ({person}) cannot be stored in ComicInfo and was skipped.");
                continue;
            }

            if (person.Contains(',', StringComparison.Ordinal))
            {
                var cleaned = person.Replace(",", "", StringComparison.Ordinal).Trim();
                _warnings.Add($"The comma in the credit name '{person}' was removed ('{cleaned}').");
                person = cleaned;
                if (person.Length == 0)
                {
                    continue;
                }
            }

            foreach (var target in targets)
            {
                if (!byElement.TryGetValue(target, out var names))
                {
                    byElement[target] = names = [];
                }

                if (!names.Contains(person, StringComparer.Ordinal))
                {
                    names.Add(person);
                }
            }
        }

        foreach (var element in new[] { "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator" })
        {
            if (!_v21 && Only21Elements.Contains(element))
            {
                continue;
            }

            Assign(element, byElement.TryGetValue(element, out var names) ? Clean(string.Join(", ", names), element) : null);
        }
    }

    private void Pages(List<PageInfo> pages)
    {
        var existing = _root.Elements(_ns + "Pages").ToList();
        if (pages.Count == 0)
        {
            existing.ForEach(e => e.Remove());
            return;
        }

        // Unknown attributes of the existing <Page> elements (e.g. xsi:*, foreign attributes) follow the page with the same Image.
        var oldPages = new Dictionary<int, XElement>();
        XElement pagesElement;
        if (existing.Count > 0)
        {
            pagesElement = existing[0];
            existing.Skip(1).ToList().ForEach(e => e.Remove());
            var position = 0;
            foreach (var old in pagesElement.Elements())
            {
                var parsed = StrictNumbers.ParseOptionalInt((string?)old.Attribute("Image"));
                oldPages.TryAdd(parsed ?? position, old);
                position++;
            }

            pagesElement.RemoveNodes();
        }
        else
        {
            pagesElement = new XElement(_ns + "Pages");
            Insert(pagesElement, ComicInfoDocument.IndexOf("Pages"));
        }

        // Reading order = element order, Image = archive index (ComicRack semantics, B-22).
        foreach (var page in pages.OrderBy(p => p.DisplayIndex).ThenBy(p => p.ArchiveIndex))
        {
            oldPages.TryGetValue(page.ArchiveIndex, out var old);
            var attributes = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["Image"] = page.ArchiveIndex.ToString(CultureInfo.InvariantCulture),
            };
            if (!string.IsNullOrEmpty(page.Bookmark))
            {
                attributes["Bookmark"] = Clean(page.Bookmark, "Page Bookmark");
            }

            if (!string.IsNullOrEmpty(page.Type))
            {
                attributes["Type"] = Clean(page.Type, "Page Type");
            }

            if (page.DoublePage is { } dp)
            {
                attributes["DoublePage"] = dp ? "true" : "false";
            }

            if (page.Height is >= 0)
            {
                attributes["ImageHeight"] = page.Height.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (page.Width is >= 0)
            {
                attributes["ImageWidth"] = page.Width.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (page.ByteSize is >= 0)
            {
                attributes["ImageSize"] = page.ByteSize.Value.ToString(CultureInfo.InvariantCulture);
            }

            var key = page.Key ?? (string?)old?.Attribute("Key");
            if (!string.IsNullOrEmpty(key))
            {
                attributes["Key"] = Clean(key, "Page Key");
            }

            var element = new XElement(_ns + "Page");
            foreach (var (name, value) in attributes)
            {
                element.Add(new XAttribute(name, value));
            }

            if (old is not null)
            {
                foreach (var attribute in old.Attributes().Where(a => !a.IsNamespaceDeclaration && !(a.Name.Namespace == XNamespace.None && ManagedPageAttributes.Contains(a.Name.LocalName))))
                {
                    element.Add(new XAttribute(attribute));
                }
            }

            pagesElement.Add(element);
        }
    }

    // ---- low level -------------------------------------------------------------------------------------------------

    /// <summary>Sets the managed element to <paramref name="text"/>, or removes it when null; duplicates are removed (B-24).</summary>
    private void Assign(string element, string? text)
    {
        var name = _ns + element;
        var matches = _root.Elements(name).ToList();
        if (text is null)
        {
            matches.ForEach(m => m.Remove());
            return;
        }

        if (matches.Count == 0)
        {
            Insert(new XElement(name, text), ComicInfoDocument.IndexOf(element));
            return;
        }

        matches[0].Value = text;
        matches.Skip(1).ToList().ForEach(m => m.Remove());
    }

    /// <summary>Inserts a new managed element at its XSD sequence position relative to the known elements already present (#525).</summary>
    private void Insert(XElement element, int index)
    {
        XElement? before = null;
        XElement? after = null;
        foreach (var child in _root.Elements())
        {
            if (child.Name.Namespace != _ns)
            {
                continue;
            }

            var i = ComicInfoDocument.IndexOf(child.Name.LocalName);
            if (i < 0)
            {
                continue;
            }

            if (i > index)
            {
                before ??= child;
            }
            else if (i < index)
            {
                after = child;
            }
        }

        if (after is not null && (before is null || XNode.CompareDocumentOrder(after, before) < 0))
        {
            after.AddAfterSelf(element);
        }
        else if (before is not null)
        {
            before.AddBeforeSelf(element);
        }
        else
        {
            _root.Add(element);
        }
    }

    /// <summary>
    /// Brings the managed elements into XSD sequence order (#525) without moving unknown elements or comments: the managed
    /// elements are re-distributed over the slots they occupied, sorted by schema position (stable).
    /// </summary>
    private void NormalizeOrder()
    {
        var slots = _root.Elements().Where(e => e.Name.Namespace == _ns && ComicInfoDocument.IndexOf(e.Name.LocalName) >= 0).ToList();
        var sorted = slots.OrderBy(e => ComicInfoDocument.IndexOf(e.Name.LocalName)).ToList();
        if (slots.SequenceEqual(sorted))
        {
            return;
        }

        var markers = new List<XComment>(slots.Count);
        foreach (var slot in slots)
        {
            var marker = new XComment("slot");
            slot.ReplaceWith(marker);
            markers.Add(marker);
        }

        for (var i = 0; i < markers.Count; i++)
        {
            markers[i].ReplaceWith(sorted[i]);
        }
    }

    private string Clean(string value, string field)
    {
        var cleaned = UnicodeText.RemoveInvalidXmlChars(value);
        if (cleaned.Length != value.Length && _cleanedFields.Add(field))
        {
            _warnings.Add($"Characters that are not allowed in XML were removed from '{field}'.");
        }

        return cleaned;
    }

    private static void SanitizeExisting(XDocument doc)
    {
        foreach (var node in doc.DescendantNodes().ToList())
        {
            switch (node)
            {
                case XText t when t.Value.Length > 0:
                    t.Value = UnicodeText.RemoveInvalidXmlChars(t.Value);
                    break;
                case XComment c:
                    c.Value = UnicodeText.RemoveInvalidXmlChars(c.Value).Replace("--", "- -", StringComparison.Ordinal);
                    break;
                case XElement e:
                    foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList())
                    {
                        a.Value = UnicodeText.RemoveInvalidXmlChars(a.Value);
                    }

                    break;
            }
        }
    }

    private static byte[] Serialize(XDocument doc)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = false,
            CheckCharacters = true,
        };

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            doc.Save(writer);
        }

        return stream.ToArray();
    }
}
