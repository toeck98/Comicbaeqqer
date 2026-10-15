using ComicBaeqqer.Core.Gtin;
using ComicBaeqqer.Core.Identifiers;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>GtinValidator (spec 07 §3, vectors gui-main-gtin.json, fix G-1) and ComicVineIdParser (plan 05).</summary>
public sealed class GtinAndIdTests
{
    public static TheoryData<int> GtinCases()
    {
        using var doc = TestData.ReadJson("gui-main-gtin.json");
        var data = new TheoryData<int>();
        for (var i = 0; i < doc.RootElement.GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(GtinCases))]
    public void GtinVectorsCorrectedResult(int index)
    {
        using var doc = TestData.ReadJson("gui-main-gtin.json");
        var c = doc.RootElement[index];
        var input = c.GetProperty("input").GetString()!;
        var expected = c.GetProperty("correctedResult").GetBoolean();
        var kind = GtinValidator.Classify(input);

        // Port extension (spec 07 §3 port recommendations): ISBN-10 is accepted although the Python-fixed vector says false.
        if (kind == GtinKind.Isbn10)
        {
            Assert.False(expected);
            Assert.True(GtinValidator.IsValid(input));
            return;
        }

        Assert.Equal(expected, GtinValidator.IsValid(input));
    }

    [Theory]
    [InlineData("036000291452", GtinKind.UpcA)]
    [InlineData("96385074", GtinKind.Ean8)]
    [InlineData("4006381333931", GtinKind.Ean13)]
    [InlineData("9780306406157", GtinKind.Ean13)]
    [InlineData("00012345600012", GtinKind.Gtin14)]
    [InlineData("0306406152", GtinKind.Isbn10)]
    [InlineData("080442957X", GtinKind.Isbn10)]
    [InlineData("080442957x", GtinKind.Isbn10)]
    [InlineData("0-306-40615-2", GtinKind.Isbn10)]
    [InlineData("03600029145200000", GtinKind.UpcWithAddOn)]
    [InlineData(" 036 000 291 452 ", GtinKind.UpcA)]
    [InlineData("036000291453", GtinKind.Invalid)]
    [InlineData("03600029145300000", GtinKind.Invalid)]
    [InlineData("0306406153", GtinKind.Invalid)]
    [InlineData("", GtinKind.Invalid)]
    [InlineData(null, GtinKind.Invalid)]
    [InlineData("12345", GtinKind.Invalid)]
    [InlineData("٠١٢٣٤٥٦٧", GtinKind.Invalid)] // Arabic-Indic digits are not ASCII
    public void ClassifyKinds(string? code, GtinKind expected) => Assert.Equal(expected, GtinValidator.Classify(code));

    [Fact]
    public void WeightsAreCountedFromTheRight_G1()
    {
        // Python (weights from the left) rejected every valid UPC-A / EAN-8 / GTIN-14.
        Assert.True(GtinValidator.IsValid("036000291452"));
        Assert.True(GtinValidator.IsValid("96385074"));
        Assert.True(GtinValidator.IsValid("10012345678902"));
        Assert.False(GtinValidator.IsValid("761234567890"));
    }

    // ---- ComicVineIdParser ----

    [Theory]
    [InlineData("4605", ComicVineIdKind.Volume, "4050-4605")]
    [InlineData("4605", ComicVineIdKind.Issue, "4000-4605")]
    [InlineData("4050-4605", ComicVineIdKind.Issue, "4050-4605")]
    [InlineData("4000-140529", ComicVineIdKind.Volume, "4000-140529")]
    [InlineData("  4050-4605\n", ComicVineIdKind.Issue, "4050-4605")]
    [InlineData("https://comicvine.gamespot.com/x-men/4050-4605/", ComicVineIdKind.Issue, "4050-4605")]
    [InlineData("https://comicvine.gamespot.com/cory/4000-140529/?x=1#f", ComicVineIdKind.Volume, "4000-140529")]
    [InlineData("https://comicvine.gamespot.com/api/volume/4050-23437/?api_key=x&format=json", ComicVineIdKind.Issue, "4050-23437")]
    [InlineData("comicvine.gamespot.com/a/4050-12", ComicVineIdKind.Issue, "4050-12")]
    [InlineData("007", ComicVineIdKind.Volume, "4050-7")]
    public void TryParseAccepts(string text, ComicVineIdKind defaultKind, string expected)
    {
        Assert.True(ComicVineIdParser.TryParse(text, defaultKind, out var id));
        Assert.Equal(expected, id!.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("4010-5")]
    [InlineData("4050-")]
    [InlineData("4050-12x")]
    [InlineData("-5")]
    [InlineData("1234567890123")]
    [InlineData("https://comicvine.gamespot.com/x-men/")]
    [InlineData("https://comicvine.gamespot.com/x-men/12345/")]
    [InlineData("not a url 4050-5")]
    [InlineData("ftp://comicvine.gamespot.com/a/4050-1/")]
    [InlineData("4050-4605 4050-4606")]
    public void TryParseRejects(string? text) => Assert.False(ComicVineIdParser.TryParse(text, ComicVineIdKind.Volume, out _));

    [Fact]
    public void ParseListSplitsOnCommasWhitespaceAndLinesAndReportsInvalidPieces()
    {
        var (ids, invalid) = ComicVineIdParser.ParseList("4605, 4050-12\n  https://comicvine.gamespot.com/a/4050-99/ ; x4 4605 foo", ComicVineIdKind.Volume);
        Assert.Equal(["4050-4605", "4050-12", "4050-99"], ids.Select(i => i.ToString()));
        Assert.Equal(["x4", "foo"], invalid);
    }

    [Fact]
    public void ParseListHandlesEmptyInput()
    {
        Assert.Empty(ComicVineIdParser.ParseList(null, ComicVineIdKind.Volume).Ids);
        var (ids, invalid) = ComicVineIdParser.ParseList(" , ,\n", ComicVineIdKind.Issue);
        Assert.Empty(ids);
        Assert.Empty(invalid);
    }

    [Fact]
    public void ParseListUsesDefaultKindForBareNumbers()
    {
        var (ids, _) = ComicVineIdParser.ParseList("5 6", ComicVineIdKind.Issue);
        Assert.All(ids, i => Assert.Equal(ComicVineIdKind.Issue, i.Kind));
    }
}
