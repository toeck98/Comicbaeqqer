using System.Text;
using ComicBaeqqer.Core.Cbl;

namespace ComicBaeqqer.Core.Tests.Cbl;

public sealed class CblReadingListParserTests
{
    private static ReadingList Parse(string xml, Encoding? encoding = null, bool bom = false)
    {
        var enc = encoding ?? new UTF8Encoding(false);
        var body = enc.GetBytes(xml);
        var bytes = bom ? enc.GetPreamble().Concat(body).ToArray() : body;
        return CblReadingListParser.Parse(new MemoryStream(bytes));
    }

    private const string Standard = """
        <?xml version="1.0" encoding="utf-8"?>
        <ReadingList xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Name>Secret Wars (2015)</Name>
          <Books>
            <Book Series="Secret Wars" Number="1" Volume="2015" Year="2015">
              <Database Name="cv" Series="82733" Issue="491733" />
            </Book>
            <Book Series="Secret Wars" Number="2" Volume="2015" Year="2015" />
          </Books>
        </ReadingList>
        """;

    [Fact]
    public void ParsesStandardComicRackList()
    {
        var list = Parse(Standard);

        Assert.Equal("Secret Wars (2015)", list.Name);
        Assert.Equal(2, list.Books.Count);
        Assert.Equal("Secret Wars", list.Books[0].Series);
        Assert.Equal("1", list.Books[0].Number);
        Assert.Equal("2015", list.Books[0].Volume);
        Assert.Equal("2015", list.Books[0].Year);
        var database = Assert.Single(list.Books[0].Databases);
        Assert.Equal(new ReadingListDatabaseRef("cv", "82733", "491733"), database);
        Assert.Empty(list.Books[1].Databases);
        Assert.Empty(list.Warnings);
    }

    [Fact]
    public void KeepsReadingOrder()
    {
        var list = Parse("<ReadingList><Name>x</Name><Books><Book Series='B' Number='2'/><Book Series='A' Number='1'/><Book Series='B' Number='1'/></Books></ReadingList>");

        Assert.Equal(["2", "1", "1"], list.Books.Select(b => b.Number));
        Assert.Equal(["B", "A", "B"], list.Books.Select(b => b.Series));
    }

    [Fact]
    public void ToleratesUtf8Bom()
    {
        var list = Parse(Standard, new UTF8Encoding(true), bom: true);
        Assert.Equal(2, list.Books.Count);
    }

    [Fact]
    public void ToleratesUtf16WithBom()
    {
        var xml = Standard.Replace("encoding=\"utf-8\"", "encoding=\"utf-16\"");
        var list = Parse(xml, Encoding.Unicode, bom: true);
        Assert.Equal("Secret Wars (2015)", list.Name);
    }

    [Fact]
    public void ToleratesWrongDeclaredEncoding()
    {
        var xml = Standard.Replace("encoding=\"utf-8\"", "encoding=\"utf-16\"").Replace("Secret Wars (2015)", "Käpt'n Blaubär");
        var list = Parse(xml);
        Assert.Equal("Käpt'n Blaubär", list.Name);
        Assert.Equal(2, list.Books.Count);
    }

    [Fact]
    public void ToleratesLatin1WithoutMatchingDeclaration()
    {
        var xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><ReadingList><Name>Über</Name><Books><Book Series=\"Mädchen\" Number=\"1\"/></Books></ReadingList>";
        var list = Parse(xml, Encoding.Latin1);
        Assert.Equal("Mädchen", list.Books[0].Series);
    }

    [Fact]
    public void MissingAttributesBecomeNull()
    {
        var list = Parse("<ReadingList><Name>n</Name><Books><Book Series='X'/><Book Number='5'/><Book Series='  ' Number=''/></Books></ReadingList>");

        Assert.Equal("X", list.Books[0].Series);
        Assert.Null(list.Books[0].Number);
        Assert.Null(list.Books[1].Series);
        Assert.Equal("5", list.Books[1].Number);
        Assert.Null(list.Books[2].Series);
        Assert.Null(list.Books[2].Number);
        Assert.NotEmpty(list.Warnings);
    }

    [Fact]
    public void MissingNameGetsDefaultAndWarning()
    {
        var list = Parse("<ReadingList><Books><Book Series='X' Number='1'/></Books></ReadingList>");

        Assert.False(string.IsNullOrWhiteSpace(list.Name));
        Assert.Contains(list.Warnings, w => w.Contains("name", StringComparison.OrdinalIgnoreCase));
        Assert.Single(list.Books);
    }

    [Fact]
    public void UnknownElementsAreIgnoredWithWarning()
    {
        var list = Parse("<ReadingList><Name>n</Name><Matchers/><Matchers/><Books><Book Series='X' Number='1'><Unknown/></Book></Books></ReadingList>");

        Assert.Single(list.Books);
        Assert.Single(list.Warnings, w => w.Contains("Matchers", StringComparison.Ordinal));
    }

    [Fact]
    public void ForeignDatabasesAreKept()
    {
        var list = Parse("<ReadingList><Name>n</Name><Books><Book Series='X' Number='1'><Database Name='metron' Series='9' Issue='10'/><Database Name='CV' Series='1' Issue='2'/><Database Series='3'/></Book></Books></ReadingList>");

        var databases = list.Books[0].Databases;
        Assert.Equal(3, databases.Count);
        Assert.Equal("metron", databases[0].Name);
        Assert.Equal("CV", databases[1].Name);
        Assert.Equal("", databases[2].Name);
        Assert.Null(databases[2].IssueId);
    }

    [Fact]
    public void ElementAndAttributeNamesAreCaseInsensitive()
    {
        var list = Parse("<readinglist><name>n</name><books><book series='X' number='1' year='2000'/></books></readinglist>");

        Assert.Equal("n", list.Name);
        Assert.Equal("2000", Assert.Single(list.Books).Year);
    }

    [Fact]
    public void BooksDirectlyUnderRootAreAccepted()
    {
        var list = Parse("<ReadingList><Name>n</Name><Book Series='X' Number='1'/></ReadingList>");
        Assert.Single(list.Books);
    }

    [Fact]
    public void EmptyBooksGivesEmptyList()
    {
        Assert.Empty(Parse("<ReadingList><Name>n</Name><Books/></ReadingList>").Books);
    }

    [Fact]
    public void TrimsValuesAndKeepsSpecialNumbers()
    {
        var list = Parse("<ReadingList><Name> n </Name><Books><Book Series=' X ' Number=' 1.5 ' Volume=' 2 '/><Book Series='Y' Number='½'/></Books></ReadingList>");

        Assert.Equal("n", list.Name);
        Assert.Equal("X", list.Books[0].Series);
        Assert.Equal("1.5", list.Books[0].Number);
        Assert.Equal("2", list.Books[0].Volume);
        Assert.Equal("½", list.Books[1].Number);
    }

    [Fact]
    public void WrongRootIsFormatException()
    {
        Assert.Throws<FormatException>(() => Parse("<ComicInfo><Series>x</Series></ComicInfo>"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml at all")]
    [InlineData("<ReadingList><Name>x</Name>")]
    public void NotXmlIsFormatException(string text)
    {
        Assert.Throws<FormatException>(() => Parse(text));
    }

    [Fact]
    public void DoctypeIsRejectedAndNoExternalEntityIsResolved()
    {
        var secret = Path.Combine(Path.GetTempPath(), "cb-xxe-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(secret, "TOP-SECRET");
        try
        {
            var uri = new Uri(secret).AbsoluteUri;
            var xml = $"<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY x SYSTEM \"{uri}\">]><ReadingList><Name>&x;</Name><Books/></ReadingList>";

            var ex = Assert.Throws<FormatException>(() => Parse(xml));
            Assert.DoesNotContain("TOP-SECRET", ex.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public void BillionLaughsIsRejected()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;\">]><ReadingList><Name>&b;</Name><Books/></ReadingList>";
        Assert.Throws<FormatException>(() => Parse(xml));
    }

    [Fact]
    public void HandlesLargeLists()
    {
        var sb = new StringBuilder("<ReadingList><Name>big</Name><Books>");
        for (var i = 1; i <= 5000; i++)
        {
            sb.Append("<Book Series=\"S\" Number=\"").Append(i).Append("\" Year=\"2000\"/>");
        }

        sb.Append("</Books></ReadingList>");
        var list = Parse(sb.ToString());
        Assert.Equal(5000, list.Books.Count);
        Assert.Equal("5000", list.Books[^1].Number);
    }

    [Fact]
    public void NullStreamThrows() => Assert.Throws<ArgumentNullException>(() => CblReadingListParser.Parse(null!));

    // Shaped like the output of other generators (comicreadinglists.com / CBL-Manager style with extra elements).
    [Fact]
    public void ComicReadingListsStyleWithIndexAndExtraElements()
    {
        const string xml = """
            <?xml version="1.0"?>
            <ReadingList xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <Name>[CBRO] Civil War</Name>
              <NumIssues>2</NumIssues>
              <Books>
                <Book Series="Civil War" Number="1" Volume="2006" Year="2006">
                  <Id>3f2a</Id>
                  <Database Name="cv" Series="18805" Issue="105905" />
                </Book>
                <Book Series="Amazing Spider-Man" Number="529" Volume="1999" Year="2006">
                  <Id>aa11</Id>
                  <Database Name="cv" Series="2127" Issue="109267" />
                </Book>
              </Books>
              <Matchers />
            </ReadingList>
            """;

        var list = Parse(xml);

        Assert.Equal("[CBRO] Civil War", list.Name);
        Assert.Equal("109267", list.Books[1].Databases[0].IssueId);
        Assert.Equal("1999", list.Books[1].Volume);
        Assert.Contains(list.Warnings, w => w.Contains("NumIssues", StringComparison.Ordinal));
    }

    [Fact]
    public void NamespacedElementsAreAccepted()
    {
        const string xml = "<ReadingList xmlns=\"urn:comicrack\"><Name>ns</Name><Books><Book Series=\"A\" Number=\"1\"/></Books></ReadingList>";
        Assert.Single(Parse(xml).Books);
    }
}
