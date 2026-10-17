using System.Text;
using System.Xml.Linq;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using static ComicBaeqqer.Core.Tests.Tags.ComicInfoTestSupport;

namespace ComicBaeqqer.Core.Tests.Tags;

/// <summary>Behaviour, regression (B-16, B-18..B-27, SRC-14, SRC-15, KI-REQ-08/11) and XSD tests of <see cref="ComicInfoFormat"/>.</summary>
public sealed class ComicInfoFormatTests
{
    internal static GenericMetadata FullMetadata()
    {
        var md = new GenericMetadata
        {
            Series = "Series & <Co>",
            Issue = "1a",
            IssueCount = 12,
            Title = "Title \"quoted\"",
            Volume = 2,
            Description = "Line1\nLine2 ünï ☃ 😀",
            Notes = "Notes",
            AlternateSeries = "Alt",
            AlternateNumber = "3",
            AlternateCount = 4,
            StoryArcs = ["Arc A", "Arc B"],
            StoryArcNumbers = ["1", "2"],
            SeriesGroups = ["Group"],
            Gtin = "9781234567897",
            Publisher = "Pub",
            Imprint = "Imp",
            Day = 5,
            Month = 6,
            Year = 2020,
            Language = "de",
            WebLinks = [WebLink.TryParse("https://a.example/x")!, WebLink.TryParse("https://b.example/y")!],
            Format = "Annual",
            Manga = "YesAndRightToLeft",
            BlackAndWhite = true,
            MaturityRating = "Teen",
            CriticalRating = 3.5m,
            Review = "Nice",
            MainCharacterOrTeam = "Hero",
            ScanInfo = "scan  info\nline2",
            OriginalHash = new FileHash("sha256", "abcdef"),
            PageCount = 3,
            Pages =
            [
                new PageInfo { ArchiveIndex = 0, DisplayIndex = 0, Type = PageType.FrontCover, Bookmark = "Start", DoublePage = false, ByteSize = 100, Width = 800, Height = 1200, Key = "k0" },
                new PageInfo { ArchiveIndex = 1, DisplayIndex = 1, Type = PageType.Advertisement, DoublePage = true, ByteSize = 0 },
                new PageInfo { ArchiveIndex = 2, DisplayIndex = 2, Type = "Story Letters" },
            ],
            Credits =
            [
                new Credit("W", CreditRoles.Writer), new Credit("P", CreditRoles.Penciller), new Credit("I", CreditRoles.Inker),
                new Credit("C", CreditRoles.Colorist), new Credit("L", CreditRoles.Letterer), new Credit("CA", CreditRoles.Cover),
                new Credit("E", CreditRoles.Editor), new Credit("T", CreditRoles.Translator),
            ],
        };
        md.Genres.AddRange(["Horror", "Sci-Fi", "Zeta"]);
        md.Tags.AddRange(["tag one", "tag2"]);
        md.Characters.AddRange(["Zed", "Alpha"]);
        md.Teams.AddRange(["Team B", "Team A"]);
        md.Locations.AddRange(["Place  one", "Place two"]);
        return md;
    }

    // ---- round trips / XSD ------------------------------------------------------------------------------------------

    [Fact]
    public void FullMetadata_RoundTripsEveryField_AndIsXsdValid()
    {
        var md = FullMetadata();
        var result = Write(md);
        Assert.Empty(result.Warnings);
        AssertXsdValid(result.Data, "2.1");

        var back = Format.Read(result.Data);
        Assert.True(back.Success);
        Assert.Empty(back.Warnings);
        var expected = md.Clone();
        expected.Pages[1].Type = PageType.Advertisement;
        AssertSame(expected, back.Metadata, "full round trip");
        Assert.Equal(md.Genres, back.Metadata.Genres);
        Assert.Equal(md.Characters, back.Metadata.Characters);
    }

    [Fact]
    public void WriteIsIdempotent()
    {
        var first = Write(FullMetadata()).Data;
        var second = Format.Write(Format.Read(first).Metadata, first).Data;
        Assert.Equal(Encoding.UTF8.GetString(first), Encoding.UTF8.GetString(second));
    }

    [Theory]
    [InlineData("Series")]
    [InlineData("Number")]
    [InlineData("Title")]
    [InlineData("Summary")]
    [InlineData("Notes")]
    [InlineData("AlternateSeries")]
    [InlineData("AlternateNumber")]
    [InlineData("Publisher")]
    [InlineData("Imprint")]
    [InlineData("LanguageISO")]
    [InlineData("Format")]
    [InlineData("GTIN")]
    [InlineData("Review")]
    [InlineData("MainCharacterOrTeam")]
    public void EachTextField_WritesItsElement_AndReadsBackAlone(string element)
    {
        var md = new GenericMetadata();
        switch (element)
        {
            case "Series": md.Series = "v"; break;
            case "Number": md.Issue = "v"; break;
            case "Title": md.Title = "v"; break;
            case "Summary": md.Description = "v"; break;
            case "Notes": md.Notes = "v"; break;
            case "AlternateSeries": md.AlternateSeries = "v"; break;
            case "AlternateNumber": md.AlternateNumber = "v"; break;
            case "Publisher": md.Publisher = "v"; break;
            case "Imprint": md.Imprint = "v"; break;
            case "LanguageISO": md.Language = "v"; break;
            case "Format": md.Format = "v"; break;
            case "GTIN": md.Gtin = "v"; break;
            case "Review": md.Review = "v"; break;
            default: md.MainCharacterOrTeam = "v"; break;
        }

        var data = Write(md).Data;
        var doc = Parse(data);
        Assert.Equal([element], doc.Root!.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("v", doc.Root.Elements().Single().Value);
        AssertSame(md, Format.Read(data).Metadata, element);
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("Volume")]
    [InlineData("AlternateCount")]
    [InlineData("Day")]
    [InlineData("Month")]
    [InlineData("Year")]
    [InlineData("PageCount")]
    public void EachNumberField_RoundTrips_IncludingZero(string element)
    {
        foreach (var value in new[] { 0, 7 })
        {
            var md = new GenericMetadata();
            switch (element)
            {
                case "Count": md.IssueCount = value; break;
                case "Volume": md.Volume = value; break;
                case "AlternateCount": md.AlternateCount = value; break;
                case "Day": md.Day = value; break;
                case "Month": md.Month = value; break;
                case "Year": md.Year = value; break;
                default: md.PageCount = value; break;
            }

            var data = Write(md).Data;
            Assert.Equal(value.ToString(System.Globalization.CultureInfo.InvariantCulture), TextOf(Parse(data), element));
            var back = Format.Read(data).Metadata;
            Assert.Equal(value, element switch
            {
                "Count" => back.IssueCount,
                "Volume" => back.Volume,
                "AlternateCount" => back.AlternateCount,
                "Day" => back.Day,
                "Month" => back.Month,
                "Year" => back.Year,
                _ => back.PageCount,
            });
        }
    }

    [Fact]
    public void ListFields_KeepInsertionOrder_AndTagsStoryArcNumberRoundTrip()
    {
        var md = new GenericMetadata { StoryArcs = ["B", "A"], StoryArcNumbers = ["2", "", "3"], SeriesGroups = ["Z", "Y"] };
        md.Tags.AddRange(["t2", "t1"]);
        md.Genres.AddRange(["g2", "g1"]);
        var data = Write(md).Data;
        var doc = Parse(data);
        Assert.Equal("B,A", TextOf(doc, "StoryArc"));
        Assert.Equal("2,,3", TextOf(doc, "StoryArcNumber"));
        Assert.Equal("Z,Y", TextOf(doc, "SeriesGroup"));
        Assert.Equal("t2,t1", TextOf(doc, "Tags"));
        Assert.Equal("g2,g1", TextOf(doc, "Genre"));
        var back = Format.Read(data).Metadata;
        Assert.Equal(["B", "A"], back.StoryArcs);
        Assert.Equal(["2", "", "3"], back.StoryArcNumbers);
        Assert.Equal(["t2", "t1"], back.Tags);
    }

    [Theory]
    [InlineData(true, "Yes")]
    [InlineData(false, "No")]
    public void BlackAndWhite_IsTriState_B20(bool value, string xml)
    {
        var data = Write(new GenericMetadata { BlackAndWhite = value }).Data;
        Assert.Equal(xml, TextOf(Parse(data), "BlackAndWhite"));
        Assert.Equal(value, Format.Read(data).Metadata.BlackAndWhite);
    }

    [Fact]
    public void BlackAndWhite_NullOmitsElement_AndUnknownReadsAsNull()
    {
        Assert.Empty(Parse(Write(new GenericMetadata { Series = "S" }).Data).Root!.Elements("BlackAndWhite"));
        Assert.Null(ReadMd("<ComicInfo><BlackAndWhite>Unknown</BlackAndWhite></ComicInfo>").BlackAndWhite);
        Assert.True(ReadMd("<ComicInfo><BlackAndWhite>true</BlackAndWhite></ComicInfo>").BlackAndWhite);
        Assert.False(ReadMd("<ComicInfo><BlackAndWhite> no </BlackAndWhite></ComicInfo>").BlackAndWhite);
    }

    [Fact]
    public void OutputIsUtf8WithoutBom_TwoSpaceIndent_Xsd21()
    {
        var data = Write(new GenericMetadata { Series = "S", Pages = [new PageInfo()] }).Data;
        Assert.False(data.Length >= 3 && data[0] == 0xEF);
        var text = Encoding.UTF8.GetString(data);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", text, StringComparison.Ordinal);
        Assert.Contains("\n  <Series>S</Series>", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', text);
        AssertXsdValid(data, "2.1");
    }

    [Fact]
    public void WrittenDocument_WithoutVersion21Elements_IsValidAgainstXsd20()
    {
        var md = FullMetadata();
        md.Tags.Clear();
        md.Gtin = null;
        md.StoryArcNumbers = [];
        md.Credits.RemoveAll(c => c.Role == CreditRoles.Translator);
        AssertXsdValid(Write(md).Data, "2.0");
    }

    [Fact]
    public void ElementsAreWrittenInXsdSequenceOrder_Kc525()
    {
        var data = Write(FullMetadata()).Data;
        var names = Parse(data).Root!.Elements().Select(e => e.Name.LocalName).ToList();
        var indices = names.Select(n => ComicInfoDocument.IndexOf(n)).ToList();
        Assert.DoesNotContain(-1, indices);
        Assert.Equal(indices.OrderBy(i => i), indices);
    }

    [Fact]
    public void NewElementsAreInsertedAtTheirSequencePosition_AndUnknownElementsStay()
    {
        const string existing = "<ComicInfo><Title>T</Title><Foo>keep</Foo><Publisher>P</Publisher><Pages><Page Image='0'/></Pages></ComicInfo>";
        var md = ReadMd(existing);
        md.Series = "S";
        md.Year = 2001;
        md.Genres.Add("G");
        var names = Parse(Write(md, existing).Data).Root!.Elements().Select(e => e.Name.LocalName).ToList();
        Assert.Equal(["Title", "Series", "Year", "Foo", "Publisher", "Genre", "Pages"], names);
    }

    [Fact]
    public void Pages_AreWrittenInDisplayOrder_WithArchiveIndexAsImage_B22()
    {
        var md = new GenericMetadata
        {
            Pages =
            [
                new PageInfo { ArchiveIndex = 0, DisplayIndex = 2 },
                new PageInfo { ArchiveIndex = 1, DisplayIndex = 0, Type = PageType.FrontCover },
                new PageInfo { ArchiveIndex = 2, DisplayIndex = 1 },
            ],
        };
        var data = Write(md).Data;
        var images = Parse(data).Root!.Element("Pages")!.Elements("Page").Select(p => (string?)p.Attribute("Image")).ToList();
        Assert.Equal(["1", "2", "0"], images);
        var back = Format.Read(data).Metadata.Pages;
        Assert.Equal([1, 2, 0], back.Select(p => p.ArchiveIndex));
        Assert.Equal([0, 1, 2], back.Select(p => p.DisplayIndex));
        Assert.Equal(PageType.FrontCover, back[0].Type);
    }

    [Fact]
    public void EmptyPages_RemoveThePagesElement()
    {
        const string existing = "<ComicInfo><Series>S</Series><Pages><Page Image='0'/></Pages></ComicInfo>";
        var md = ReadMd(existing);
        md.Pages.Clear();
        Assert.Null(Parse(Write(md, existing).Data).Root!.Element("Pages"));
    }

    [Fact]
    public void AdvertisementIsWrittenWithTheSchemaSpelling_AndBothSpellingsAreRead_232()
    {
        var data = Write(new GenericMetadata { Pages = [new PageInfo { Type = PageType.Advertisement }] }).Data;
        AssertXsdValid(data, "2.1");
        Assert.Equal(PageType.Advertisement, Format.Read(data).Metadata.Pages[0].Type);
        Assert.Equal(PageType.Advertisement, ReadMd("<ComicInfo><Pages><Page Image='0' Type='Advertisment'/></Pages></ComicInfo>").Pages[0].Type);
        Assert.Equal("Unknown Type", ReadMd("<ComicInfo><Pages><Page Image='0' Type='Unknown Type'/></Pages></ComicInfo>").Pages[0].Type);
    }

    // ---- bug regressions ---------------------------------------------------------------------------------------------

    [Fact]
    public void B16_SRC14_OneBadFieldNeverDiscardsTheDocument()
    {
        var result = Read("<ComicInfo><Series>S</Series><Count>x</Count><Year>-1</Year><Month>1e5</Month><CommunityRating>abc</CommunityRating>" +
                          "<BlackAndWhite>maybe</BlackAndWhite><Web>http://host:99999/ not a url [x</Web><Title>T</Title>" +
                          "<Pages><Page Image='x' ImageWidth='²' DoublePage='perhaps' ImageSize='1.5'/></Pages></ComicInfo>");
        Assert.True(result.Success);
        Assert.Equal("S", result.Metadata.Series);
        Assert.Equal("T", result.Metadata.Title);
        Assert.Null(result.Metadata.IssueCount);
        Assert.Null(result.Metadata.Year);
        Assert.Null(result.Metadata.Month);
        Assert.Null(result.Metadata.CriticalRating);
        Assert.Null(result.Metadata.BlackAndWhite);
        Assert.Equal("http://host:99999/", result.Metadata.WebLinks[0].Raw);
        Assert.Equal(5, result.Metadata.WebLinks.Count);
        Assert.Single(result.Metadata.Pages);
        Assert.True(result.Warnings.Count >= 6, string.Join("\n", result.Warnings));
    }

    [Fact]
    public void KiReq11_FailureCarriesAReason()
    {
        var result = Read("<ComicInfo><Series>unterminated");
        Assert.False(result.Success);
        Assert.Contains("well-formed", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Metadata.Credits);
        Assert.Contains("NotComicInfo", Read("<NotComicInfo/>").Error, StringComparison.Ordinal);
        Assert.NotNull(Format.Read([]).Error);
    }

    [Theory]
    [InlineData("-1", null)]
    [InlineData("-5", null)]
    [InlineData("12", 12)]
    [InlineData("12.0", 12)]
    [InlineData(" 7 ", 7)]
    [InlineData("0", 0)]
    [InlineData("1e5", null)]
    [InlineData("2.9", null)]
    public void B18_IntegersAreParsedStrictly_MinusOneMeansUnset(string text, int? expected)
    {
        var result = Read($"<ComicInfo><Count>{text}</Count></ComicInfo>");
        Assert.Equal(expected, result.Metadata.IssueCount);
        if (text is "-1" or "-5")
        {
            Assert.Empty(result.Warnings);
        }
    }

    [Theory]
    [InlineData("4,5", 4.5)]
    [InlineData("4.5", 4.5)]
    [InlineData("3", 3.0)]
    [InlineData("0", 0.0)]
    public void B19_RatingAcceptsCommaDecimalSeparator(string text, double expected)
    {
        var md = ReadMd($"<ComicInfo><CommunityRating>{text}</CommunityRating></ComicInfo>");
        Assert.Equal((decimal)expected, md.CriticalRating);
    }

    [Fact]
    public void B19_RatingOutOfRangeIsRejectedOnRead_AndClampedOnWrite()
    {
        var read = Read("<ComicInfo><CommunityRating>45</CommunityRating></ComicInfo>");
        Assert.Null(read.Metadata.CriticalRating);
        Assert.NotEmpty(read.Warnings);

        var written = Write(new GenericMetadata { CriticalRating = 45m });
        Assert.Equal("5.0", TextOf(Parse(written.Data), "CommunityRating"));
        Assert.NotEmpty(written.Warnings);
    }

    [Fact]
    public void B21_ScanInformationWhitespaceIsKeptVerbatim_OnlyTheHashTokenIsRemoved()
    {
        var md = ReadMd("<ComicInfo><ScanInformation>  a  b\nc sum:sha256:abc d </ScanInformation></ComicInfo>");
        Assert.Equal("a  b\nc d", md.ScanInfo);
        Assert.Equal(new FileHash("sha256", "abc"), md.OriginalHash);

        var again = ReadMd(Encoding.UTF8.GetString(Write(md).Data));
        Assert.Equal(md.ScanInfo, again.ScanInfo);
        Assert.Equal(md.OriginalHash, again.OriginalHash);
    }

    [Fact]
    public void B21_OnlyTheFirstValidHashTokenIsConsumed()
    {
        var md = ReadMd("<ComicInfo><ScanInformation>sum:bogus:1 sum:md5:aa sum:md5:bb</ScanInformation></ComicInfo>");
        Assert.Equal(new FileHash("md5", "aa"), md.OriginalHash);
        Assert.Equal("sum:bogus:1 sum:md5:bb", md.ScanInfo);
    }

    [Fact]
    public void B22_ImageIsTheArchiveIndex_ElementOrderIsReadingOrder()
    {
        var pages = ReadMd("<ComicInfo><Pages><Page Image='2'/><Page Image='0'/><Page Image='1'/></Pages></ComicInfo>").Pages;
        Assert.Equal([2, 0, 1], pages.Select(p => p.ArchiveIndex));
        Assert.Equal([0, 1, 2], pages.Select(p => p.DisplayIndex));
    }

    [Fact]
    public void B23_PageAttributesAreParsedPerAttribute()
    {
        var result = Read("<ComicInfo><Pages><Page Image='0.0' ImageWidth='12.0' ImageHeight='-1' ImageSize='123456789012'/><Page Image='½'/></Pages></ComicInfo>");
        Assert.True(result.Success);
        var pages = result.Metadata.Pages;
        Assert.Equal(2, pages.Count);
        Assert.Equal(0, pages[0].ArchiveIndex);
        Assert.Equal(12, pages[0].Width);
        Assert.Null(pages[0].Height);
        Assert.Equal(123456789012L, pages[0].ByteSize);
        Assert.Equal(1, pages[1].ArchiveIndex);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void B24_DuplicateManagedElementsAreRemovedOnWrite()
    {
        const string existing = "<ComicInfo><Series>A</Series><Series>B</Series><Writer>X</Writer><Writer>Y</Writer><Genre>g</Genre><Genre>h</Genre></ComicInfo>";
        var read = Read(existing);
        Assert.Contains(read.Warnings, w => w.Contains("Duplicate", StringComparison.Ordinal));
        Assert.Equal("A", read.Metadata.Series);
        Assert.Equal(["X", "Y"], read.Metadata.Credits.Select(c => c.Person));

        var md = read.Metadata;
        md.Credits.RemoveAll(c => c.Person == "Y");
        md.Genres.Clear();
        var doc = Parse(Write(md, existing).Data);
        Assert.Single(doc.Root!.Elements("Series"));
        Assert.Single(doc.Root.Elements("Writer"));
        Assert.Equal("X", doc.Root.Element("Writer")!.Value);
        Assert.Empty(doc.Root.Elements("Genre"));
    }

    [Fact]
    public void B25_TranslatorIsSupported_UnsupportedRolesAreReported()
    {
        Assert.True(Format.SupportsCreditRole("Translator"));
        Assert.True(Format.SupportsCreditRole("translation"));
        Assert.True(Format.SupportsCreditRole("PAINTING"));
        Assert.True(Format.SupportsCreditRole(" Writer "));
        Assert.False(Format.SupportsCreditRole("Creator"));
        Assert.False(Format.SupportsCreditRole(""));

        var md = new GenericMetadata { Credits = [new Credit("A", "Creator"), new Credit("B", "Painting"), new Credit("C", "translator")] };
        var result = Write(md);
        Assert.Single(result.Warnings);
        Assert.Contains("Creator", result.Warnings[0], StringComparison.Ordinal);
        var doc = Parse(result.Data);
        Assert.Equal("B", TextOf(doc, "Penciller"));
        Assert.Equal("B", TextOf(doc, "Inker"));
        Assert.Equal("B", TextOf(doc, "Colorist"));
        Assert.Equal("C", TextOf(doc, "Translator"));
        Assert.Equal(["Translator"], Format.Read(result.Data).Metadata.Credits.Where(c => c.Person == "C").Select(c => c.Role));
    }

    [Fact]
    public void Credits_MultipleNamesAndDuplicateElementsAreRead_CoverArtistIsCover()
    {
        var md = ReadMd("<ComicInfo><Writer>A, B</Writer><Writer>C</Writer><CoverArtist>D</CoverArtist><Translator>E</Translator></ComicInfo>");
        Assert.Equal(["Writer:A", "Writer:B", "Writer:C", "Cover:D", "Translator:E"], md.Credits.Select(c => c.Role + ":" + c.Person));
        var written = Parse(Write(md).Data);
        Assert.Equal("A, B, C", TextOf(written, "Writer"));
        Assert.Equal("D", TextOf(written, "CoverArtist"));
    }

    [Fact]
    public void B26_InvalidXmlCharactersNeverBreakTheFile()
    {
        var md = new GenericMetadata { Series = "a\u0001b", Notes = "n\u001f", Title = "ok" };
        md.Characters.Add("x\u000bz");
        md.Credits = [new Credit("p\u0002q", "Writer")];
        md.Pages = [new PageInfo { Bookmark = "b\u0003" }];
        var result = Write(md);
        Assert.True(Format.IsValid(result.Data));
        var back = Format.Read(result.Data).Metadata;
        Assert.Equal("ab", back.Series);
        Assert.Equal("n", back.Notes);
        Assert.Equal("xz", back.Characters.Single());
        Assert.Equal("pq", back.Credits.Single().Person);
        Assert.Equal("b", back.Pages.Single().Bookmark);
        Assert.Contains(result.Warnings, w => w.Contains("not allowed in XML", StringComparison.Ordinal));
    }

    [Fact]
    public void B26_ExistingFileWithInvalidCharactersIsReadAndRepairedOnWrite()
    {
        var bytes = Encoding.UTF8.GetBytes("<ComicInfo><Series>a\u000bb</Series><Notes>keep</Notes></ComicInfo>");
        Assert.True(Format.Read(bytes).Success, Format.Read(bytes).Error);
        var md = Format.Read(bytes).Metadata;
        var written = Format.Write(md, bytes).Data;
        Assert.True(Format.IsValid(written));
        Assert.Equal("ab", Format.Read(written).Metadata.Series);
        Assert.Equal("keep", Format.Read(written).Metadata.Notes);
    }

    [Fact]
    public void B27_DoublePageIsLowercase_AndReadAcceptsAllSpellings()
    {
        foreach (var (text, expected) in new[] { ("True", true), ("true", true), ("1", true), ("Yes", true), ("False", false), ("0", false), ("no", false) })
        {
            Assert.Equal(expected, ReadMd($"<ComicInfo><Pages><Page Image='0' DoublePage='{text}'/></Pages></ComicInfo>").Pages[0].DoublePage);
        }

        var page = Parse(Write(new GenericMetadata { Pages = [new PageInfo { DoublePage = true }] }).Data).Root!.Element("Pages")!.Element("Page")!;
        Assert.Equal("true", (string?)page.Attribute("DoublePage"));
    }

    [Fact]
    public void Src15_ZeroValuesAreWritten_NullValuesAreOmitted()
    {
        var doc = Parse(Write(new GenericMetadata { IssueCount = 0, Day = 0, CriticalRating = 0m, BlackAndWhite = false, PageCount = 0 }).Data);
        Assert.Equal("0", TextOf(doc, "Count"));
        Assert.Equal("0", TextOf(doc, "Day"));
        Assert.Equal("0.0", TextOf(doc, "CommunityRating"));
        Assert.Equal("No", TextOf(doc, "BlackAndWhite"));
        Assert.Equal("0", TextOf(doc, "PageCount"));
        Assert.Empty(doc.Root!.Elements("Volume"));
        Assert.Empty(doc.Root.Elements("Year"));
    }

    [Fact]
    public void Src15_ClearedFieldsRemoveTheirElement_AndEmptyMetadataKeepsAValidRoot()
    {
        const string existing = "<ComicInfo><Series>S</Series><Count>3</Count></ComicInfo>";
        var doc = Parse(Write(new GenericMetadata(), existing).Data);
        Assert.Empty(doc.Root!.Elements());
        Assert.True(Format.IsValid(Write(new GenericMetadata()).Data));
    }

    [Fact]
    public void Kc617_CommasInListItemsAndCreditNamesProduceWarnings()
    {
        var md = new GenericMetadata { Credits = [new Credit("Doe, John", "Writer")] };
        md.Genres.Add("Sci, Fi");
        var result = Write(md);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Equal("Doe John", TextOf(Parse(result.Data), "Writer"));
    }

    [Fact]
    public void Kc261_StoryArcNumberMainCharacterReviewTagsGtinTranslator_AreRead()
    {
        var md = ReadMd("<ComicInfo><StoryArc>A,B</StoryArc><StoryArcNumber>1,2</StoryArcNumber><MainCharacterOrTeam>Hero</MainCharacterOrTeam>" +
                        "<Review>Good</Review><Tags>a, b</Tags><GTIN> 123 </GTIN><Translator>Tr</Translator></ComicInfo>");
        Assert.Equal(["A", "B"], md.StoryArcs);
        Assert.Equal(["1", "2"], md.StoryArcNumbers);
        Assert.Equal("Hero", md.MainCharacterOrTeam);
        Assert.Equal("Good", md.Review);
        Assert.Equal(["a", "b"], md.Tags);
        Assert.Equal("123", md.Gtin);
        Assert.Equal("Tr", md.Credits.Single().Person);
    }

    // ---- reader robustness / encodings / security ----------------------------------------------------------------------

    [Fact]
    public void Reader_AcceptsBomUtf16AndLeadingComment()
    {
        const string xml = "<?xml version=\"1.0\" encoding=\"utf-16\"?><!-- c --><ComicInfo><Series>Über</Series></ComicInfo>";
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
        Assert.True(Format.IsValid(utf16));
        Assert.Equal("Über", Format.Read(utf16).Metadata.Series);

        var utf8Bom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<ComicInfo><Series>Über</Series></ComicInfo>")).ToArray();
        Assert.Equal("Über", Format.Read(utf8Bom).Metadata.Series);

        var latin1 = Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><ComicInfo><Series>Über</Series></ComicInfo>");
        Assert.Equal("Über", Format.Read(latin1).Metadata.Series);
    }

    [Fact]
    public void Reader_UnknownEncodingDeclarationFallsBackToUtf8()
    {
        var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"x-nonexistent\"?><ComicInfo><Series>Über</Series></ComicInfo>");
        Assert.Equal("Über", Format.Read(bytes).Metadata.Series);
    }

    [Fact]
    public void Reader_NamespacedRootIsAcceptedWithWarning()
    {
        var result = Read("<ComicInfo xmlns=\"http://example\"><Series>S</Series></ComicInfo>");
        Assert.True(result.Success);
        Assert.Equal("S", result.Metadata.Series);
        Assert.Contains(result.Warnings, w => w.Contains("namespace", StringComparison.Ordinal));
        Assert.True(Format.IsValid(Utf8("<ComicInfo xmlns=\"http://example\"/>")));
    }

    [Fact]
    public void Writer_KeepsRootNamespaceAndCreatesChildrenInIt()
    {
        const string existing = "<ComicInfo xmlns=\"http://example\"><Series>S</Series></ComicInfo>";
        var md = ReadMd(existing);
        md.Title = "T";
        var doc = Parse(Write(md, existing).Data);
        XNamespace ns = "http://example";
        Assert.Equal("T", doc.Root!.Element(ns + "Title")!.Value);
        Assert.Equal("S", doc.Root.Element(ns + "Series")!.Value);
        Assert.Equal(["Title", "Series"], doc.Root.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void Reader_IgnoresDtdAndExternalEntities()
    {
        var path = Path.Combine(Path.GetTempPath(), "ci-xxe-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "SECRET");
        try
        {
            var xml = $"<?xml version=\"1.0\"?><!DOCTYPE ComicInfo [<!ENTITY x SYSTEM \"{new Uri(path).AbsoluteUri}\">]><ComicInfo><Series>S</Series><Title>ok</Title></ComicInfo>";
            var result = Read(xml);
            Assert.DoesNotContain("SECRET", result.Metadata.Series ?? "", StringComparison.Ordinal);
            if (result.Success)
            {
                Assert.Equal("S", result.Metadata.Series);
            }

            var withRef = Read(xml.Replace("<Title>ok</Title>", "<Title>&x;</Title>", StringComparison.Ordinal));
            Assert.DoesNotContain("SECRET", withRef.Metadata.Title ?? "", StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Reader_UsesAllTextOfTheElement_AndIgnoresForeignNamespaceElements()
    {
        var md = ReadMd("<ComicInfo xmlns:f=\"urn:f\"><Series>a<!--c-->b</Series><f:Title>foreign</f:Title><Title>own</Title></ComicInfo>");
        Assert.Equal("ab", md.Series);
        Assert.Equal("own", md.Title);
    }

    [Fact]
    public void Reader_EmptyAndWhitespaceElementsAreUnset()
    {
        var md = ReadMd("<ComicInfo><Series/><Title>   </Title><Genre></Genre><Pages/></ComicInfo>");
        Assert.True(md.IsEmpty);
    }

    [Fact]
    public void Reader_KeepsInnerListWhitespaceAndDropsEmptyItems()
    {
        var md = ReadMd("<ComicInfo><Locations> a  b , ,c </Locations></ComicInfo>");
        Assert.Equal(["a  b", "c"], md.Locations);
    }

    [Fact]
    public void Reader_PageDuplicateImageIsSkippedWithWarning()
    {
        var result = Read("<ComicInfo><Pages><Page Image='0'/><Page Image='0' Type='Story'/></Pages></ComicInfo>");
        Assert.Single(result.Metadata.Pages);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void Reader_ManagedEnumsAreCaseNormalised_UnknownValuesKept()
    {
        var md = ReadMd("<ComicInfo><Manga>yesandrighttoleft</Manga><AgeRating>mature 17+</AgeRating></ComicInfo>");
        Assert.Equal("YesAndRightToLeft", md.Manga);
        Assert.Equal("Mature 17+", md.MaturityRating);
        var custom = ReadMd("<ComicInfo><AgeRating>Custom</AgeRating></ComicInfo>");
        Assert.Equal("Custom", custom.MaturityRating);
        var written = Write(custom.Clone());
        Assert.Single(written.Warnings);
    }

    [Fact]
    public void Web_LinksAreSeparatedByWhitespace_AndWrittenSpaceSeparated()
    {
        var md = ReadMd("<ComicInfo><Web>http://a.com\nhttp://b.com,  http://c.com</Web></ComicInfo>");
        Assert.Equal(["http://a.com", "http://b.com", "http://c.com"], md.WebLinks.Select(w => w.Raw));
        Assert.Equal("http://a.com http://b.com http://c.com", TextOf(Parse(Write(md).Data), "Web"));
    }

    // ---- contract -----------------------------------------------------------------------------------------------------

    [Fact]
    public void SupportedFields_MatchTheSpec()
    {
        var fields = Format.SupportedFields;
        foreach (var f in new[]
                 {
                     MetadataField.Series, MetadataField.Tags, MetadataField.Gtin, MetadataField.StoryArcNumbers, MetadataField.Review,
                     MetadataField.MainCharacterOrTeam, MetadataField.PageKey, MetadataField.Credits, MetadataField.OriginalHash, MetadataField.CriticalRating,
                 })
        {
            Assert.Contains(f, fields);
        }

        foreach (var f in new[]
                 {
                     MetadataField.DataOrigin, MetadataField.IssueId, MetadataField.SeriesId, MetadataField.SeriesAliases, MetadataField.TitleAliases,
                     MetadataField.VolumeCount, MetadataField.Country, MetadataField.CreditPrimary, MetadataField.CreditLanguage, MetadataField.Price,
                     MetadataField.IsVersionOf, MetadataField.Rights, MetadataField.Identifier, MetadataField.LastMark,
                 })
        {
            Assert.DoesNotContain(f, fields);
        }
    }

    [Fact]
    public void IsValid_RejectsGarbage()
    {
        Assert.False(Format.IsValid([]));
        Assert.False(Format.IsValid(Utf8("hello")));
        Assert.False(Format.IsValid(Utf8("<Foo/>")));
        Assert.False(Format.IsValid(Utf8("<ComicInfo>")));
        Assert.True(Format.IsValid(Utf8("<ComicInfo/>")));
        Assert.True(Format.IsValid(Utf8("  \n<!-- c --><ComicInfo/>")));
    }

    [Fact]
    public void ReadRaw_ReturnsTheOriginalTextWithoutBom()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<!-- c --><ComicInfo><Series>Über</Series></ComicInfo>")).ToArray();
        Assert.Equal("<!-- c --><ComicInfo><Series>Über</Series></ComicInfo>", Format.ReadRaw(bytes));
        Assert.Equal("", Format.ReadRaw([]));
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<ComicInfo/>")).ToArray();
        Assert.Equal("<ComicInfo/>", Format.ReadRaw(utf16));
        Assert.Equal("<ComicInfo>", Format.ReadRaw(Utf8("<ComicInfo>")));
    }

    [Fact]
    public void Write_DoesNotModifyItsInput_AndIgnoresInvalidExisting()
    {
        var md = FullMetadata();
        var before = md.Clone();
        var result = Format.Write(md, Utf8("<not-comicinfo/>"));
        Assert.True(before.ValueEquals(md));
        Assert.True(Format.IsValid(result.Data));
        Assert.DoesNotContain("not-comicinfo", Encoding.UTF8.GetString(result.Data), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_PreservesCommentsUnknownElementsAndForeignPrefixes_Kc185()
    {
        const string existing = "<?xml version=\"1.0\"?>\n<!-- hi -->\n<ComicInfo xmlns:foo=\"urn:foo\"><foo:X a=\"1\">y</foo:X><Series>S</Series><Custom><Inner>1</Inner></Custom></ComicInfo>";
        var md = ReadMd(existing);
        md.Title = "T";
        var text = Encoding.UTF8.GetString(Write(md, existing).Data);
        Assert.Contains("<!-- hi -->", text, StringComparison.Ordinal);
        Assert.Contains("xmlns:foo=\"urn:foo\"", text, StringComparison.Ordinal);
        Assert.Contains("<foo:X a=\"1\">y</foo:X>", text, StringComparison.Ordinal);
        Assert.Contains("<Inner>1</Inner>", text, StringComparison.Ordinal);
        Assert.Contains("<Title>T</Title>", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ReUsesUnknownPageAttributesOfTheSameImage()
    {
        const string existing = "<ComicInfo><Pages Foo=\"1\"><Page Image=\"0\" Custom=\"c\" Key=\"k\"/><Page Image=\"1\" Other=\"o\"/></Pages></ComicInfo>";
        var md = new GenericMetadata { Pages = [new PageInfo { ArchiveIndex = 0, DisplayIndex = 0 }, new PageInfo { ArchiveIndex = 1, DisplayIndex = 1, Type = PageType.Story }] };
        var pages = Parse(Write(md, existing).Data).Root!.Element("Pages")!;
        Assert.Equal("1", (string?)pages.Attribute("Foo"));
        var list = pages.Elements("Page").ToList();
        Assert.Equal("c", (string?)list[0].Attribute("Custom"));
        Assert.Equal("k", (string?)list[0].Attribute("Key"));
        Assert.Equal("o", (string?)list[1].Attribute("Other"));
        Assert.Equal("Story", (string?)list[1].Attribute("Type"));
    }

    [Fact]
    public void Write_FreshDocumentHasSchemaInstanceNamespaces()
    {
        var text = Encoding.UTF8.GetString(Write(new GenericMetadata { Series = "S" }).Data);
        Assert.Contains("xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", text, StringComparison.Ordinal);
        Assert.Contains("xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatIsStateless_ConcurrentUseIsSafe()
    {
        var md = FullMetadata();
        Parallel.For(0, 32, _ =>
        {
            var data = Format.Write(md, []).Data;
            Assert.True(Format.Read(data).Success);
        });
    }
}
