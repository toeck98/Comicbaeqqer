using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Tests.Metadata;

namespace ComicBaeqqer.Core.Tests.Tags;

/// <summary>Helpers shared by the core-comicinfo tests.</summary>
internal static class ComicInfoTestSupport
{
    public static readonly ComicInfoFormat Format = new(ComicInfoProfile.V21);

    public static byte[] Utf8(string xml) => new UTF8Encoding(false).GetBytes(xml);

    public static TagReadResult Read(string xml) => Format.Read(Utf8(xml));

    public static GenericMetadata ReadMd(string xml)
    {
        var result = Read(xml);
        Assert.True(result.Success, result.Error);
        return result.Metadata;
    }

    public static TagWriteResult Write(GenericMetadata md, string? existing = null) =>
        Format.Write(md, existing is null ? [] : Utf8(existing));

    public static XDocument Parse(byte[] data) => XDocument.Parse(Encoding.UTF8.GetString(data));

    public static string TextOf(XDocument doc, string element) =>
        string.Concat(doc.Root!.Elements(element).Select(e => e.Value));

    public static XElement? El(XDocument doc, string element) => doc.Root!.Element(element);

    /// <summary>Loads a vector metadata object (supports $base md_test / md_saved and page double_page / key).</summary>
    public static GenericMetadata LoadVector(JsonElement obj)
    {
        var useSaved = obj.TryGetProperty("$base", out var b) && b.GetString() == "md_saved";
        var md = MetadataJson.Load(obj);
        if (useSaved)
        {
            md.DataOrigin = null;
            md.IssueId = null;
            md.SeriesId = null;
        }

        if (obj.TryGetProperty("pages", out var pages))
        {
            md.Pages = [.. pages.EnumerateArray().Select(LoadPage)];
        }

        return md;
    }

    public static PageInfo LoadPage(JsonElement e)
    {
        var p = MetadataJson.LoadPage(e);
        if (e.TryGetProperty("double_page", out var dp) && dp.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            p.DoublePage = dp.GetBoolean();
        }

        return p;
    }

    public static string Describe(GenericMetadata md) => md.ToDisplayString() + "\nPages: " + string.Join("; ", md.Pages.Select(p => $"{p.ArchiveIndex}/{p.DisplayIndex}/{p.Type}/{p.Bookmark}/{p.DoublePage}/{p.Width}x{p.Height}/{p.ByteSize}/{p.Key}"));

    public static void AssertSame(GenericMetadata expected, GenericMetadata actual, string label = "")
    {
        var diff = string.Join(",", MetadataFieldOps.All.Where(o => !o.Equal(expected, actual)).Select(o => o.Field));
        Assert.True(expected.ValueEquals(actual), $"{label} differing fields: {diff}\nEXPECTED:\n{Describe(expected)}\nACTUAL:\n{Describe(actual)}");
    }

    public static void AssertXsdValid(byte[] data, string version)
    {
        var messages = ValidateAgainstXsd(data, version);
        Assert.True(messages.Count == 0, string.Join(Environment.NewLine, messages) + Environment.NewLine + Encoding.UTF8.GetString(data));
    }

    /// <summary>Validates a document against the embedded ComicInfo XSD ("2.0" or "2.1"); returns the validation messages.</summary>
    public static List<string> ValidateAgainstXsd(byte[] data, string version)
    {
        var messages = new List<string>();
        var set = new XmlSchemaSet();
        var asm = typeof(ComicInfoFormat).Assembly;
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith($"ComicInfo-{version}.xsd", StringComparison.Ordinal));
        using (var s = asm.GetManifestResourceStream(name)!)
        using (var r = XmlReader.Create(s))
        {
            set.Add(null, r);
        }

        var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = set, DtdProcessing = DtdProcessing.Prohibit };
        settings.ValidationEventHandler += (_, e) => messages.Add(e.Severity + ": " + e.Message);
        using var ms = new MemoryStream(data);
        using var reader = XmlReader.Create(ms, settings);
        while (reader.Read())
        {
        }

        return messages;
    }
}
