using System.Text.Json;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>UnicodeText (core-metadata, P1). Vectors: utils-casefold.json, talker-cv-role-titlecase.json.</summary>
public sealed class UnicodeTextTests
{
    [Fact]
    public void CaseFoldVectors()
    {
        using var doc = TestData.ReadJson("utils-casefold.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").GetString()!;
            Assert.Equal(e.GetProperty("casefold").GetString(), UnicodeText.CaseFold(input));
            Assert.Equal(e.GetProperty("normFold").GetString(), UnicodeText.NormFold(input));
            n++;
        }

        Assert.True(n >= 20);
    }

    [Theory]
    [InlineData("Straße", "strasse")]
    [InlineData("ẞ", "ss")]
    [InlineData("ς", "σ")]
    [InlineData("İstanbul", "i̇stanbul")]
    [InlineData("ﬁ", "fi")]
    [InlineData("\U00010400", "\U00010428")] // Deseret capital (astral)
    [InlineData("ABC abc", "abc abc")]
    [InlineData("", "")]
    public void CaseFold_Cases(string input, string expected) => Assert.Equal(expected, UnicodeText.CaseFold(input));

    [Fact]
    public void CaseFold_LoneSurrogatesPassThrough()
    {
        Assert.Equal("a\uD800b", UnicodeText.CaseFold("A\uD800B"));
        Assert.Equal("a\uDC00", UnicodeText.CaseFold("A\uDC00"));
        Assert.Equal("\uD800", UnicodeText.NormFold("\uD800").Replace("�", "\uD800"));
    }

    [Fact]
    public void CaseFold_AgreesWithToLowerForAsciiAndKeepsReferenceEquality()
    {
        const string plain = "already lower 123";
        Assert.Same(plain, UnicodeText.CaseFold(plain));
        for (var c = 'A'; c <= 'Z'; c++)
        {
            Assert.Equal(char.ToLowerInvariant(c).ToString(), UnicodeText.CaseFold(c.ToString()));
        }
    }

    [Fact]
    public void NormFold_DedupKeys()
    {
        Assert.Equal(UnicodeText.NormFold("Straße"), UnicodeText.NormFold("STRASSE"));
        Assert.Equal(UnicodeText.NormFold("ﬁre"), UnicodeText.NormFold("fire"));
        Assert.Equal(UnicodeText.NormFold("Café"), UnicodeText.NormFold("Café"));
        Assert.NotEqual(UnicodeText.NormFold("Søren"), UnicodeText.NormFold("Soren"));
        Assert.Equal(UnicodeText.NormFold("MacIntosh"), UnicodeText.NormFold("Macintosh"));
    }

    [Theory]
    [InlineData("Café", "cafe")]
    [InlineData("Søren Kierkegaard", "soren kierkegaard")]
    [InlineData("Æon Flux", "aeon flux")]
    [InlineData("œuvre", "oeuvre")]
    [InlineData("Łódź", "lodz")]
    [InlineData("Đ", "d")]
    [InlineData("Straße", "strasse")]
    [InlineData("  Spider-Man:  Homecoming!  ", "spider man homecoming")]
    [InlineData("Don't Panic", "dont panic")]
    [InlineData("Don’t Panic", "dont panic")]
    [InlineData("A.I.", "a i")]
    [InlineData("½", "1 2")]
    [InlineData("①", "1")]
    [InlineData("第1話", "第1話")]
    [InlineData("Маша", "маша")]
    [InlineData("Ｂａｔｍａｎ", "batman")]
    [InlineData("", "")]
    [InlineData("!!!", "")]
    public void NormalizeForSearch_Cases(string input, string expected) => Assert.Equal(expected, UnicodeText.NormalizeForSearch(input));

    [Fact]
    public void NormalizeForSearch_Idempotent_AndEquatesAccentVariants()
    {
        foreach (var s in new[] { "Café Æ", "Café", "İstanbul", "x̀y", "a\uD800b" })
        {
            var once = UnicodeText.NormalizeForSearch(s);
            Assert.Equal(once, UnicodeText.NormalizeForSearch(once));
        }

        Assert.Equal(UnicodeText.NormalizeForSearch("Café"), UnicodeText.NormalizeForSearch("CAFÉ"));
    }

    [Fact]
    public void RemoveInvalidXmlChars_B26()
    {
        Assert.Equal("ab", UnicodeText.RemoveInvalidXmlChars("a\u0001\u000bb\u001f"));
        Assert.Equal("a\tb\nc\rd", UnicodeText.RemoveInvalidXmlChars("a\tb\nc\rd"));
        Assert.Equal("ab", UnicodeText.RemoveInvalidXmlChars("a￾￿b"));
        Assert.Equal("ab", UnicodeText.RemoveInvalidXmlChars("a\uD800b\uDC00"));
        Assert.Equal("x\U0001F600y", UnicodeText.RemoveInvalidXmlChars("x\U0001F600y"));
        Assert.Equal("\u007f\u0085 ä", UnicodeText.RemoveInvalidXmlChars("\u007f\u0085 ä"));
        Assert.Equal("", UnicodeText.RemoveInvalidXmlChars(""));
        const string clean = "clean";
        Assert.Same(clean, UnicodeText.RemoveInvalidXmlChars(clean));

        // the result must be loadable by an XML parser
        var xml = "<r>" + UnicodeText.RemoveInvalidXmlChars("n\u0001o\u000bt\u001fes") + "</r>";
        Assert.Equal("notes", System.Xml.Linq.XDocument.Parse(xml).Root!.Value);
    }

    [Fact]
    public void PyTitle_RoleVectors()
    {
        using var doc = TestData.ReadJson("talker-cv-role-titlecase.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var field = e.GetProperty("role_field").GetString()!;
            var roles = field.Split(',').Select(r => r.Trim()).Where(r => r.Length > 0).Select(UnicodeText.PyTitle).ToList();
            var expected = e.GetProperty("expected_roles_port").EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.Equal(expected, roles);
            n++;
        }

        Assert.True(n >= 10);
    }

    [Theory]
    [InlineData("hello world", "Hello World")]
    [InlineData("HELLO", "Hello")]
    [InlineData("co-writer", "Co-Writer")]
    [InlineData("3d artist", "3D Artist")]
    [InlineData("inker's", "Inker's")]
    [InlineData("inker’s", "Inker’s")]
    [InlineData("l'artiste", "L'artiste")]
    [InlineData("'quoted'", "'Quoted'")]
    [InlineData("ÉDITEUR", "Éditeur")]
    [InlineData("straße", "Straße")]
    [InlineData("ßa", "Ssa")]
    [InlineData("ΣΑΣ", "Σας")]
    [InlineData("ǆ", "ǅ")]
    [InlineData("a1b", "A1B")]
    [InlineData("", "")]
    [InlineData("  ", "  ")]
    [InlineData("\U00010428x", "\U00010400x")]
    public void PyTitle_Cases(string input, string expected) => Assert.Equal(expected, UnicodeText.PyTitle(input));
}
