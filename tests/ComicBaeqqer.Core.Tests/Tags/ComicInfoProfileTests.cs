using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;

namespace ComicBaeqqer.Core.Tests.Tags;

/// <summary>Plan 09 section 9.3: the Comic Rack (2.0) and Comic Info XML (2.1) profiles of ComicInfo.xml.</summary>
public sealed class ComicInfoProfileTests
{
    private static readonly ComicInfoFormat Cr = new(ComicInfoProfile.V20);
    private static readonly ComicInfoFormat Cix = new(ComicInfoProfile.V21);
    private static readonly string[] Only21 = ["Tags", "GTIN", "StoryArcNumber", "Translator"];

    [Fact]
    public void IdsAndNamesAreStable()
    {
        Assert.Equal("cr", Cr.Id);
        Assert.Equal("Comic Rack", Cr.DisplayName);
        Assert.Equal("cix", Cix.Id);
        Assert.Equal("Comic Info XML", Cix.DisplayName);
        Assert.Equal(Cr.EntryName, Cix.EntryName);
        Assert.True(Cix.SchemaRank > Cr.SchemaRank);
        Assert.Equal("cr", new ComicInfoFormat().Id);
    }

    [Fact]
    public void ComicRackProfile_WritesOnlyElementsOfSchema20_AndIsXsdValid()
    {
        var result = Cr.Write(ComicInfoFormatTests.FullMetadata(), []);
        ComicInfoTestSupport.AssertXsdValid(result.Data, "2.0");
        var doc = ComicInfoTestSupport.Parse(result.Data);
        foreach (var name in Only21)
        {
            Assert.Null(doc.Root!.Element(name));
        }

        Assert.Contains(result.Warnings, w => w.Contains("Tags"));
        Assert.Contains(result.Warnings, w => w.Contains("GTIN"));
        Assert.Contains(result.Warnings, w => w.Contains("StoryArcNumber"));
    }

    [Fact]
    public void ComicInfoXmlProfile_WritesAllElements_AndIsXsdValid()
    {
        var result = Cix.Write(ComicInfoFormatTests.FullMetadata(), []);
        ComicInfoTestSupport.AssertXsdValid(result.Data, "2.1");
        var doc = ComicInfoTestSupport.Parse(result.Data);
        foreach (var name in Only21)
        {
            Assert.NotNull(doc.Root!.Element(name));
        }
    }

    [Fact]
    public void ComicRackProfile_KeepsExisting21Elements()
    {
        var existing = Cix.Write(ComicInfoFormatTests.FullMetadata(), []).Data;
        var edited = ComicInfoFormatTests.FullMetadata();
        edited.Series = "Changed";
        edited.Tags.Clear();
        edited.Tags.Add("different");
        edited.Gtin = "000";
        var result = Cr.Write(edited, existing);
        var doc = ComicInfoTestSupport.Parse(result.Data);
        Assert.Equal("Changed", doc.Root!.Element("Series")!.Value);
        Assert.Equal("tag one,tag2", doc.Root.Element("Tags")!.Value);
        Assert.Equal("9781234567897", doc.Root.Element("GTIN")!.Value);
        Assert.Equal("T", doc.Root.Element("Translator")!.Value);
        Assert.Equal("1,2", doc.Root.Element("StoryArcNumber")!.Value);
    }

    [Fact]
    public void BothProfilesReadTheSameContent()
    {
        var data = Cix.Write(ComicInfoFormatTests.FullMetadata(), []).Data;
        ComicInfoTestSupport.AssertSame(Cix.Read(data).Metadata, Cr.Read(data).Metadata, "profiles read identically");
        Assert.Equal(Cix.ReadRaw(data), Cr.ReadRaw(data));
    }

    [Fact]
    public void ComicRackRoundTrip_OfSchema20Fields()
    {
        var md = ComicInfoFormatTests.FullMetadata();
        md.Tags.Clear();
        md.Gtin = null;
        md.StoryArcNumbers = [];
        md.Credits.RemoveAll(c => c.Role == CreditRoles.Translator);
        var back = Cr.Read(Cr.Write(md, []).Data).Metadata;
        Assert.Equal(md.Series, back.Series);
        Assert.Equal(md.Genres, back.Genres);
        Assert.Equal(md.Credits.Count, back.Credits.Count);
    }

    [Fact]
    public void SupportedFields_ComicRackLacks21Fields()
    {
        foreach (var f in new[] { MetadataField.Tags, MetadataField.Gtin, MetadataField.StoryArcNumbers })
        {
            Assert.DoesNotContain(f, Cr.SupportedFields);
            Assert.Contains(f, Cix.SupportedFields);
        }

        Assert.Contains(MetadataField.Series, Cr.SupportedFields);
        Assert.False(Cr.SupportsCreditRole(CreditRoles.Translator));
        Assert.True(Cix.SupportsCreditRole(CreditRoles.Translator));
        Assert.True(Cr.SupportsCreditRole(CreditRoles.Writer));
    }

    [Fact]
    public void Registry_AcceptsBothProfiles()
    {
        var registry = new MetadataFormatRegistry([Cix, Cr]);
        Assert.Same(Cix, registry.Get("cix"));
        Assert.Same(Cr, registry.Get("cr"));
        Assert.DoesNotContain(MetadataField.Tags, registry.SupportedFieldsOf(["cr"]));
        Assert.Contains(MetadataField.Tags, registry.SupportedFieldsOf(["cr", "cix"]));
    }
}
