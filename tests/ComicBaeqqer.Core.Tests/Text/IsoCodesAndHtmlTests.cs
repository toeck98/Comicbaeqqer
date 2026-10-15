using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>IsoCodes + HtmlDescriptionCleaner (core-metadata, P2b). Vectors: utils-language-iso.json, talker-cleanup_html.json.</summary>
public sealed class IsoCodesAndHtmlTests
{
    [Fact]
    public void LanguageIso_Vectors()
    {
        using var doc = TestData.ReadJson("utils-language-iso.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var expected = e.TryGetProperty("expectedFixed", out var f) ? f : e.GetProperty("expected");
            Assert.Equal(expected.GetString(), IsoCodes.GetLanguageIso(e.GetProperty("input").GetString()));
        }
    }

    [Fact]
    public void Languages_AndCountries_Tables()
    {
        Assert.Equal("English", IsoCodes.Languages["en"]);
        Assert.Equal("German", IsoCodes.Languages["de"]);
        Assert.Equal("Germany", IsoCodes.Countries["DE"]);
        Assert.True(IsoCodes.Languages.Count > 50);
        Assert.True(IsoCodes.Countries.Count > 100);
    }

    [Theory]
    [InlineData("en", "English")]
    [InlineData("EN", "English")]
    [InlineData("eng", "English")]
    [InlineData("ger", "German")]
    [InlineData("deu", "German")]
    public void GetLanguageFromIso_Accepts_Alpha2_Alpha3_AnyCase(string code, string name) =>
        Assert.Equal(name, IsoCodes.GetLanguageFromIso(code));

    [Fact]
    public void GetLanguageFromIso_Bcp47_AndUnknown_NeverThrow()
    {
        Assert.StartsWith("Portuguese (", IsoCodes.GetLanguageFromIso("pt-BR"));
        Assert.Null(IsoCodes.GetLanguageFromIso("zz"));
        Assert.Null(IsoCodes.GetLanguageFromIso(null));
        Assert.Null(IsoCodes.GetLanguageFromIso(""));
        Assert.Null(IsoCodes.GetLanguageFromIso("not a code"));
    }

    [Fact]
    public void GetLanguageIso_ReturnsAlpha3WhenNoAlpha2_U06()
    {
        // "aaa" has no culture here: the case-folded input (= alpha-3) is returned, never null for non-null input.
        Assert.Equal("aaa", IsoCodes.GetLanguageIso("AAA"));
        Assert.Equal("de", IsoCodes.GetLanguageIso("Ger"));
        Assert.Equal("de", IsoCodes.GetLanguageIso("deu"));
        Assert.Null(IsoCodes.GetLanguageIso(null));
    }

    [Fact]
    public void Countries_Lookups()
    {
        Assert.Equal("Germany", IsoCodes.GetCountryFromIso("de"));
        Assert.Equal("DE", IsoCodes.GetCountryIso("Germany"));
        Assert.Equal("DE", IsoCodes.GetCountryIso("deu"));
        Assert.Equal("DE", IsoCodes.GetCountryIso("de"));
        Assert.Null(IsoCodes.GetCountryIso("Atlantis"));
        Assert.Null(IsoCodes.GetCountryFromIso("ZZ"));
        Assert.Null(IsoCodes.GetCountryFromIso(null));
        Assert.Null(IsoCodes.GetCountryIso(null));
    }

    [Fact]
    public void Cleanup_Vectors_ExpectedPort()
    {
        using var doc = TestData.ReadJson("talker-cleanup_html.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").GetString();
            var removeTables = e.GetProperty("remove_html_tables").GetBoolean();
            Assert.True(
                e.GetProperty("expected_port").GetString() == HtmlDescriptionCleaner.Cleanup(input, removeTables),
                $"vector '{e.GetProperty("name").GetString()}' (removeTables={removeTables})");
            n++;
        }

        Assert.True(n >= 40);
    }

    [Fact]
    public void Cleanup_IsIdempotent_ForVectors()
    {
        using var doc = TestData.ReadJson("talker-cleanup_html.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var once = HtmlDescriptionCleaner.Cleanup(e.GetProperty("input").GetString(), e.GetProperty("remove_html_tables").GetBoolean());
            if (once.Contains('&') || once.Contains('<'))
            {
                continue; // decoded entities may look like markup; idempotence only holds for plain results
            }

            Assert.Equal(once, HtmlDescriptionCleaner.Cleanup(once, false));
        }
    }

    [Fact]
    public void Cleanup_Regressions_T30_T31_T34()
    {
        // T30: <br/> and <li class> keep their breaks/markers.
        Assert.Equal("a\nb", HtmlDescriptionCleaner.Cleanup("a<br/>b", false));
        Assert.Equal("* x", HtmlDescriptionCleaner.Cleanup("<ul><li class=\"c\">x</li></ul>", false));
        // T31: multi-line / upper-case tables are removed.
        Assert.Equal("t", HtmlDescriptionCleaner.Cleanup("t\n<TABLE>\n<tr><td>1</td></tr>\n</TABLE>", true));
        // T34: a nested tag in a cell, ragged rows and literal braces neither crash nor leave "{}".
        var table = HtmlDescriptionCleaner.Cleanup("<table><tr><th>A</th></tr><tr><td><a href=\"u\">x</a></td><td>y</td></tr></table>", false);
        Assert.DoesNotContain("{}", table);
        Assert.Contains("| x ", table);
        Assert.Equal("{} and {0}", HtmlDescriptionCleaner.Cleanup("<p>{} and {0}</p>", false));
    }

    [Fact]
    public void Cleanup_UserTextWithoutMarkup_IsUntouched_T32() =>
        Assert.Equal("a &amp; b", HtmlDescriptionCleaner.Cleanup("a &amp; b", true));

    [Fact]
    public void Cleanup_ScriptsAndComments_AreDropped()
    {
        Assert.Equal("x", HtmlDescriptionCleaner.Cleanup("<script>alert(1)</script><!-- c --><p>x</p><style>p{}</style>", false));
    }
}
