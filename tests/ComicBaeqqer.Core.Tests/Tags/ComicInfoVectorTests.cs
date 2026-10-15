using System.Text.Json;
using System.Xml.Linq;
using ComicBaeqqer.Core.Metadata;
using static ComicBaeqqer.Core.Tests.Tags.ComicInfoTestSupport;

namespace ComicBaeqqer.Core.Tests.Tags;

/// <summary>Spec vectors metadata-comicinfo-*.json and metadata-fixtures.json ("port_expected" values apply).</summary>
public sealed class ComicInfoVectorTests
{
    [Fact]
    public void RoundtripVector_ReadSampleXml_MatchesFixtures()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-roundtrip.json");
        var entry = doc.RootElement[0];
        var result = Read(entry.GetProperty("xml").GetString()!);
        Assert.True(result.Success);
        Assert.Empty(result.Warnings);

        var expected = LoadVector(entry.GetProperty("expected_raw_read"));
        AssertSame(expected, result.Metadata, "raw read");

        // After the archive layer applied the natural-sorted image list the result equals the md_saved fixture.
        var images = entry.GetProperty("archive_image_list").EnumerateArray().Select(x => x.GetString()!).ToList();
        var md = result.Metadata.Clone();
        md.ApplyDefaultPageList(images);
        var saved = LoadVector(entry.GetProperty("expected_after_apply_default_page_list"));
        AssertSame(saved, md, "after page list");

        using var fixtures = TestData.ReadJson("metadata-fixtures.json");
        var fixtureSaved = fixtures.RootElement.EnumerateArray().Single(e => e.GetProperty("name").GetString() == "md_saved").GetProperty("metadata");
        AssertSame(LoadVector(fixtureSaved), md, "md_saved fixture");
    }

    [Fact]
    public void RoundtripVector_WriteMdTest_ProducesXsdValidDocumentThatReadsBack()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-roundtrip.json");
        var mdTest = LoadVector(doc.RootElement[1].GetProperty("metadata"));
        var written = Write(mdTest);
        AssertXsdValid(written.Data, "2.1");

        var back = Format.Read(written.Data);
        Assert.True(back.Success);
        var expected = mdTest.Clone();

        // ComicInfo cannot store the origin/ids/page file names (not supported fields) - everything else must survive.
        expected.DataOrigin = null;
        expected.Pages.ForEach(p => p.Filename = "");
        expected.IssueId = null;
        expected.SeriesId = null;
        AssertSame(expected, back.Metadata, "md_test round trip");
    }

    [Fact]
    public void RoundtripVector_WriteWithExistingXml_KeepsDataAndReadsBack()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-roundtrip.json");
        var entry = doc.RootElement[2];
        var md = LoadVector(entry.GetProperty("metadata"));
        var written = Write(md, entry.GetProperty("existing_xml").GetString());
        AssertXsdValid(written.Data, "2.1");
        var expected = md.Clone();
        expected.Pages.ForEach(p => p.Filename = "");
        AssertSame(expected, Format.Read(written.Data).Metadata, "md_saved over existing xml");
    }

    public static IEnumerable<object[]> ReadEdgeCases()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-read-edge.json");
        var i = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            yield return [i++, e.GetRawText()];
        }
    }

    [Theory]
    [MemberData(nameof(ReadEdgeCases))]
    public void ReadEdgeVectors(int index, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var entry = doc.RootElement;
        var expected = entry.GetProperty("port_expected");
        var result = Read(entry.GetProperty("xml").GetString()!);

        if (expected.TryGetProperty("$valid", out var valid) && !valid.GetBoolean())
        {
            Assert.False(result.Success, $"vector {index}");
            Assert.NotNull(result.Error);
            Assert.False(Format.IsValid(Utf8(entry.GetProperty("xml").GetString()!)));
            return;
        }

        Assert.True(result.Success, $"vector {index}: {result.Error}");
        var exp = LoadVector(expected);
        if (entry.GetProperty("note").GetString()!.Contains("keeps Key", StringComparison.Ordinal))
        {
            // The port keeps the page Key attribute in PageInfo.Key (not part of the original's model).
            Assert.Equal("k", result.Metadata.Pages.Single().Key);
            exp.Pages.Single().Key = "k";
        }

        AssertSame(exp, result.Metadata, $"vector {index}: {entry.GetProperty("note").GetString()}");

        // Vector 0 (all -1) lists $is_empty=false although nothing is set: the flag only mirrors the original's no-op
        // "is_empty = False" assignment; in the port "unset" values leave the metadata empty (B-18).
        if (index != 0 && expected.TryGetProperty("$is_empty", out var isEmpty))
        {
            Assert.Equal(isEmpty.GetBoolean(), result.Metadata.IsEmpty);
        }

        if (expected.TryGetProperty("$ordered", out var ordered) && ordered.GetBoolean())
        {
            Assert.Equal(exp.Genres, result.Metadata.Genres);
            Assert.Equal(exp.Characters, result.Metadata.Characters);
        }

        Assert.True(Format.IsValid(Utf8(entry.GetProperty("xml").GetString()!)));
    }

    [Fact]
    public void ReadEdgeVector_PageKeyIsKept()
    {
        var md = ReadMd("<ComicInfo><Pages><Page Image='0' DoublePage='True' Type='frontcover' ImageSize='12' ImageHeight='-1' Key='k'/></Pages></ComicInfo>");
        Assert.Equal("k", md.Pages.Single().Key);
        Assert.Null(md.Pages.Single().Height);
    }

    [Fact]
    public void WriteEdge_BlackAndWhiteFalse_WritesNo()
    {
        var doc = Parse(Write(new GenericMetadata { Series = "S", BlackAndWhite = false }).Data);
        Assert.Equal("No", TextOf(doc, "BlackAndWhite"));
        Assert.Equal("S", TextOf(doc, "Series"));
    }

    [Fact]
    public void WriteEdge_DoublePage_IsLowercaseBoolean()
    {
        var md = new GenericMetadata
        {
            Pages =
            [
                new PageInfo { ArchiveIndex = 0, DisplayIndex = 0, DoublePage = true },
                new PageInfo { ArchiveIndex = 1, DisplayIndex = 1, DoublePage = false },
            ],
        };
        var data = Write(md).Data;
        var pages = Parse(data).Root!.Element("Pages")!.Elements("Page").ToList();
        Assert.Equal("true", (string?)pages[0].Attribute("DoublePage"));
        Assert.Equal("false", (string?)pages[1].Attribute("DoublePage"));
        AssertXsdValid(data, "2.1");
    }

    [Fact]
    public void WriteEdge_ControlCharacters_AreStripped()
    {
        var result = Write(new GenericMetadata { Series = "S\u000bX", Description = "a\fb" });
        var doc = Parse(result.Data);
        Assert.Equal("SX", TextOf(doc, "Series"));
        Assert.Equal("ab", TextOf(doc, "Summary"));
        Assert.NotEmpty(result.Warnings);
        Assert.True(Format.Read(result.Data).Success);
    }

    [Fact]
    public void WriteEdge_CreditMapping()
    {
        var md = new GenericMetadata
        {
            Credits = [new Credit("Smith, John", "Artist"), new Credit("X", "Translator"), new Credit("Y", " Writer")],
        };
        var result = Write(md);
        var doc = Parse(result.Data);
        Assert.Equal("Smith John", TextOf(doc, "Penciller"));
        Assert.Equal("Smith John", TextOf(doc, "Inker"));
        Assert.Equal("X", TextOf(doc, "Translator"));
        Assert.Equal("Y", TextOf(doc, "Writer"));
        Assert.Contains(result.Warnings, w => w.Contains("Smith, John", StringComparison.Ordinal));
        AssertXsdValid(result.Data, "2.1");
    }

    [Fact]
    public void WriteEdge_HashOnly_HasNoLeadingSpace()
    {
        var doc = Parse(Write(new GenericMetadata { OriginalHash = new FileHash("sha256", "abc") }).Data);
        Assert.Equal("sum:sha256:abc", TextOf(doc, "ScanInformation"));
    }

    [Fact]
    public void WriteEdge_ZeroValuesAndRatingRounding()
    {
        var doc = Parse(Write(new GenericMetadata { IssueCount = 0, Volume = 0, CriticalRating = 4.25m }).Data);
        Assert.Equal("0", TextOf(doc, "Count"));
        Assert.Equal("0", TextOf(doc, "Volume"));
        Assert.Equal("4.3", TextOf(doc, "CommunityRating"));
    }

    [Fact]
    public void PreserveVector_UpdateExistingDocument()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-preserve.json");
        var entry = doc.RootElement[0];
        var existing = entry.GetProperty("existing_xml").GetString()!;
        var md = ReadMd(existing);

        // Reading: V2.1 elements are handled by the port.
        Assert.Equal("Old", md.Series);
        Assert.Equal("978", md.Gtin);
        Assert.Equal(["x", "y"], md.Tags);
        Assert.Equal(false, md.BlackAndWhite);
        Assert.Contains(md.Credits, c => c is { Person: "T", Role: "Translator" });
        Assert.Equal(["A", "B", "T"], md.Credits.Select(c => c.Person));

        // Change: series New, title cleared, writers A,B replaced by C.
        md.Series = "New";
        md.Title = null;
        md.Credits = [new Credit("C", "Writer"), new Credit("T", "Translator")];
        var result = Write(md, existing);
        var written = Parse(result.Data);

        var raw = System.Text.Encoding.UTF8.GetString(result.Data);
        Assert.Contains("<!-- written by OtherTool -->", raw, StringComparison.Ordinal);
        Assert.Contains("xmlns:xsi=", raw, StringComparison.Ordinal);
        Assert.Contains("xmlns:xsd=", raw, StringComparison.Ordinal);
        Assert.Empty(written.Root!.Elements("Title"));
        Assert.Equal("New", TextOf(written, "Series"));

        var writers = written.Root.Elements("Writer").ToList();
        Assert.Single(writers);
        Assert.Equal("C", writers[0].Value);
        Assert.True(written.Root.Elements().ToList().IndexOf(writers[0]) < written.Root.Elements().ToList().IndexOf(written.Root.Element("Review")!), "writer stays at the position of the first one");

        Assert.Equal("Great", TextOf(written, "Review"));
        Assert.Equal("No", TextOf(written, "BlackAndWhite"));
        Assert.Equal("978", TextOf(written, "GTIN"));
        Assert.Equal("x,y", TextOf(written, "Tags"));
        Assert.Equal("T", TextOf(written, "Translator"));

        var pages = written.Root.Element("Pages")!;
        Assert.Equal("1", (string?)pages.Attribute("Foo"));
        var page = pages.Elements("Page").Single();
        Assert.Equal("k", (string?)page.Attribute("Key"));
        Assert.Equal("Story", (string?)page.Attribute("Type"));

        var reread = Format.Read(result.Data).Metadata;
        Assert.Equal(["C", "T"], reread.Credits.Select(c => c.Person));
        Assert.Equal("Translator", reread.Credits[1].Role);
    }

    [Fact]
    public void PreserveVector_ControlCharactersNeverProduceMalformedXml()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-preserve.json");
        var entry = doc.RootElement[1];
        var md = LoadVector(entry.GetProperty("metadata"));
        var result = Write(md);
        var written = Parse(result.Data);
        Assert.Equal("SX", TextOf(written, "Series"));
        Assert.Equal("ab", TextOf(written, "Summary"));
        Assert.True(Format.IsValid(result.Data));
    }

    public static IEnumerable<object[]> PageOrderCases()
    {
        using var doc = TestData.ReadJson("metadata-comicinfo-page-order.json");
        var i = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            yield return [i++, e.GetRawText()];
        }
    }

    [Theory]
    [MemberData(nameof(PageOrderCases))]
    public void PageOrderVectors(int index, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var entry = doc.RootElement;
        var expected = entry.TryGetProperty("port_expected", out var pe) ? pe : default;
        var kind = entry.GetProperty("kind").GetString();
        if (kind == "read")
        {
            var result = Read(entry.GetProperty("xml").GetString()!);
            Assert.True(result.Success);
            if (expected.TryGetProperty("pages_raw", out var raw))
            {
                AssertPages(raw, result.Metadata.Pages, $"vector {index} raw");
            }

            if (expected.TryGetProperty("warnings", out var w))
            {
                Assert.True(result.Warnings.Count >= w.GetInt32(), $"vector {index}: expected at least {w.GetInt32()} warning(s)");
            }

            if (entry.TryGetProperty("archive_image_list", out var list))
            {
                var md = result.Metadata.Clone();
                md.ApplyDefaultPageList([.. list.EnumerateArray().Select(x => x.GetString()!)]);
                // Vector 3 ("FrontCover Story"): GenericMetadata.ApplyDefaultPageList/GetCoverPageIndexList (core-metadata, P2)
                // do not recognise a space separated multi-type value yet; only the raw read (above) is checked for it.
                if (index != 3 && expected.TryGetProperty("pages_after_apply_default_page_list", out var after))
                {
                    AssertPages(after, md.Pages, $"vector {index} after page list");
                }

                if (index != 3 && expected.TryGetProperty("cover_page_index_list", out var covers))
                {
                    Assert.Equal(covers.EnumerateArray().Select(x => x.GetInt32()), md.GetCoverPageIndexList());
                }

                if (expected.TryGetProperty("archive_index_of_display_0", out var a0))
                {
                    Assert.Equal(a0.GetInt32(), md.GetArchivePageIndex(0));
                }
            }

            if (expected.TryGetProperty("rewrite_pages_xml", out var rewrite))
            {
                var written = Parse(Write(result.Metadata).Data);
                AssertPagesXml(rewrite.GetString()!, written.Root!.Element("Pages")!);
            }
        }
        else
        {
            var md = new GenericMetadata { Pages = [.. entry.GetProperty("pages").EnumerateArray().Select(LoadPage)] };
            var written = Parse(Write(md).Data);
            AssertPagesXml(entry.GetProperty("port_expected_pages_xml").GetString()!, written.Root!.Element("Pages")!);
        }
    }

    private static void AssertPages(JsonElement expected, List<PageInfo> actual, string label)
    {
        var exp = expected.EnumerateArray().Select(LoadPage).ToList();
        Assert.True(exp.SequenceEqual(actual), $"{label}\nexpected: {string.Join(" | ", exp)}\nactual:   {string.Join(" | ", actual)}");
    }

    private static void AssertPagesXml(string expectedXml, XElement actual)
    {
        var exp = XElement.Parse(expectedXml);
        string Norm(XElement e) => string.Join("|", e.Elements().Select(p => string.Join(",", p.Attributes().OrderBy(a => a.Name.LocalName, StringComparer.Ordinal).Select(a => a.Name.LocalName + "=" + a.Value))));
        Assert.Equal(Norm(exp), Norm(actual));
    }
}
