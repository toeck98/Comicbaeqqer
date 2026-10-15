using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Core.Tests.Metadata;

namespace ComicBaeqqer.Core.Tests.Templates;

/// <summary>TemplateEngine: parser grammar, Value mode (SRC-06), format specs, nested specs, metadata fields (R-1, R-2, GD-44).</summary>
public sealed class TemplateEngineTests
{
    private static readonly TemplateRenderOptions ValueMode = new() { Mode = TemplateMode.Value };

    private static TemplateValues Values() => new TemplateValues()
        .Set("title", "Anda's Game")
        .Set("series", "Series")
        .Set("empty", "")
        .Set("none", null)
        .Set("volume", 1)
        .Set("year", 2007)
        .Set("issue", "001")
        .Set("price", 2.99)
        .Set("rating", 3.0)
        .Set("flag", true)
        .Set("genres", new OrderedStringSet(["Sci-Fi", "Action", "drama"]))
        .Set("date", new DateTime(2007, 10, 1))
        .Set("origin", new MetadataOrigin("cv", "Comic Vine"));

    private static string Value(string template, TemplateValues? values = null) =>
        TemplateEngine.Render(TemplateEngine.Parse(template), values ?? Values(), ValueMode).Text;

    // ---- parser ----

    [Fact]
    public void ParseProducesLiteralAndFieldTokens()
    {
        var parsed = TemplateEngine.Parse("a {Title!u:>5} b{{x}}{year-0}");
        Assert.Equal("a ", parsed.Tokens[0].Literal);
        var field = parsed.Tokens[1];
        Assert.Equal("title", field.FieldName);
        Assert.Equal("u", field.Conversion);
        Assert.Equal(">5", field.FormatSpec);
        var withOp = parsed.Tokens.Single(t => t.FieldName == "year");
        Assert.Equal('-', withOp.ReplacementOperator);
        Assert.Equal("0", withOp.Replacement);
        Assert.Equal(["title", "year"], parsed.FieldNames);
        Assert.Equal(" b{x}", string.Concat(parsed.Tokens.Where(t => t.Literal is not null).Skip(1).Select(t => t.Literal)));
    }

    [Theory]
    [InlineData("{series", "expected '}' before end of string")]
    [InlineData("{series}}", "Single '}' encountered in format string")]
    [InlineData("}", "Single '}' encountered in format string")]
    [InlineData("abc{", "Single '{' encountered in format string")]
    [InlineData("{1}", "cannot use a number as a field name")]
    [InlineData("{0-x}", "cannot use a number as a field name")]
    [InlineData("{a!}", "end of string while looking for conversion specifier")]
    [InlineData("{a!xy}", "expected ':' after conversion specifier")]
    [InlineData("{a{b}c}", "unexpected '{' in field name")]
    public void ParseRejectsSyntaxErrors(string template, string message)
    {
        var ex = Assert.Throws<TemplateException>(() => TemplateEngine.Parse(template));
        Assert.Equal(message, ex.Message);
        Assert.NotNull(ex.Position);
    }

    [Fact]
    public void BracketsInFieldNamesHideColonAndBang()
    {
        var parsed = TemplateEngine.Parse("{title[a:b!c]:>3}");
        Assert.Equal("title[a:b!c]", parsed.Tokens[0].FieldName);
        Assert.Equal(">3", parsed.Tokens[0].FormatSpec);
    }

    [Fact]
    public void EmptyAndNoFieldTemplatesParse()
    {
        Assert.Empty(TemplateEngine.Parse("").Tokens);
        Assert.Equal("plain", Value("plain"));
        Assert.Equal("{}", Value("{{}}"));
    }

    // ---- value mode (plan 04, SRC-06) ----

    [Fact]
    public void ValueModeRejectsUnknownFields()
    {
        var ex = Assert.Throws<TemplateException>(() => Value("x {nope}"));
        Assert.Contains("nope", ex.Message);
        Assert.Throws<TemplateException>(() => Value("{title[99]}"));
        Assert.Throws<TemplateException>(() => Value("{title.upper}"));
    }

    [Fact]
    public void ValueModeDoesNoCleanupOrSanitising()
    {
        Assert.Equal("Series: a/b\\c  x (", Value("{series}: a/b\\c  x ("));
        Assert.Equal("Series - ", Value("{series} - {empty}"));
        Assert.Equal("Anda's Game / 001", Value("{title} / {issue}"));
        Assert.Equal("a-b", Value("{none-a-b}"));
    }

    [Fact]
    public void ValueModeWarnsAndEvaluatesConversions()
    {
        var values = Values().Set("writer", "W");
        var result = TemplateEngine.Render(TemplateEngine.Parse("{writer!u} {genres!R} {genres!0} {genres!C}"), values, ValueMode);
        Assert.Equal("W drama, Sci-Fi, Action Action 3", result.Text);
        Assert.Equal(["Please use {credit_writer} instead of {writer}"], result.Warnings);
    }

    [Fact]
    public void UnknownCreditRolesAreEmptyInEveryMode()
    {
        Assert.Equal("[]", Value("[{credit_nobody}]"));
        Assert.Equal("[x]", Value("[{credit_nobody-x}]"));
        Assert.Throws<TemplateException>(() => Value("[{credit_item_nobody.language}]")); // attribute of an empty value
    }

    [Theory]
    [InlineData("{none-fallback}", "fallback")]
    [InlineData("{empty-fallback}", "fallback")]
    [InlineData("{title-fallback}", "Anda's Game")]
    [InlineData("{none+x}", "")]
    [InlineData("{title+x}", "x")]
    [InlineData("{title+_year}", "year")]
    [InlineData("{title+year}", "2007")]
    [InlineData("{title+Year}", "Year")]
    [InlineData("{none-year!u}", "2007")]
    [InlineData("{empty+x}", "x")] // R-5: documented compatibility quirk
    [InlineData("{none-}", "")]
    public void IfNullIfNotNullReplacements(string template, string expected) => Assert.Equal(expected, Value(template));

    [Theory]
    [InlineData("{title!u}", "ANDA'S GAME")]
    [InlineData("{title!l}", "anda's game")]
    [InlineData("{title!S}", "aNDA'S gAME")]
    [InlineData("{title!t}", "Anda'S Game")]
    [InlineData("{series!c}", "Series")]
    [InlineData("{year!s}", "2007")]
    [InlineData("{title!5}", "")]
    [InlineData("{genres!2}", "drama")]
    [InlineData("{genres!9}", "")]
    [InlineData("{genres!j}", "Action, Sci-Fi, drama")]
    [InlineData("{genres!l}", "action, sci-fi, drama")]
    public void Conversions(string template, string expected) => Assert.Equal(expected, Value(template));

    [Theory]
    [InlineData("{title!x}")]
    [InlineData("{title!j}")]
    [InlineData("{title!R}")]
    [InlineData("{title!C}")]
    [InlineData("{genres!x}")]
    public void BadConversionsRaise(string template) => Assert.Throws<TemplateException>(() => Value(template));

    [Fact]
    public void FileNameModeKeepsUnknownFieldsLiteralAndCasefolded()
    {
        var result = TemplateEngine.Render(TemplateEngine.Parse("{Foo!u:>3} {FOO-x} {bar+y}"), Values(), new TemplateRenderOptions { Platform = RenamePlatform.Linux });
        Assert.Equal("{foo!u:>3} {foo-x} {bar+y}", result.Text);
    }

    [Fact]
    public void ItemAccessWarnsAndAttributeAccessWorks()
    {
        var result = TemplateEngine.Render(TemplateEngine.Parse("{title[0]}{date.year}{origin.id}{date.nope}"), Values(), new TemplateRenderOptions { Platform = RenamePlatform.Linux });
        Assert.Equal("A2007cv{date.nope}", result.Text);
        Assert.Single(result.Warnings);
    }

    // ---- format specs ----

    [Theory]
    [InlineData("{volume:03}", "001")]
    [InlineData("{year:>6}", "  2007")]
    [InlineData("{year:<6}|", "2007  |")]
    [InlineData("{year:^7}|", " 2007  |")]
    [InlineData("{year:*^8}", "**2007**")]
    [InlineData("{year:,}", "2,007")]
    [InlineData("{year:_}", "2_007")]
    [InlineData("{year:+d}", "+2007")]
    [InlineData("{year:x}", "7d7")]
    [InlineData("{year:#X}", "0X7D7")]
    [InlineData("{year:b}", "11111010111")]
    [InlineData("{year:e}", "2.007000e+03")]
    [InlineData("{year:.1f}", "2007.0")]
    [InlineData("{year:%}", "200700.000000%")]
    [InlineData("{volume:+05d}", "+0001")]
    [InlineData("{title:.4}", "Anda")]
    [InlineData("{title:>12}", " Anda's Game")]
    [InlineData("{title:*<13}", "Anda's Game**")]
    [InlineData("{title:^15}|", "  Anda's Game  |")]
    [InlineData("{title:s}", "Anda's Game")]
    [InlineData("{issue:03}", "001")]
    [InlineData("{rating}", "3.0")]
    [InlineData("{price}", "2.99")]
    [InlineData("{price:.1f}", "3.0")]
    [InlineData("{price:8.3f}", "   2.990")]
    [InlineData("{price:08.3f}", "0002.990")]
    [InlineData("{price:g}", "2.99")]
    [InlineData("{price:.1}", "3.0")]
    [InlineData("{flag}", "True")]
    [InlineData("{flag:d}", "1")]
    [InlineData("{date}", "2007-10-01 00:00:00")]
    [InlineData("{date:%Y-%m-%d}", "2007-10-01")]
    [InlineData("{date:%B %b %A %a %j %y}", "October Oct Monday Mon 274 07")]
    [InlineData("{date:%d.%m.%Y %%}", "01.10.2007 %")]
    [InlineData("{origin}", "Comic Vine")]
    [InlineData("{origin.name:.5}", "Comic")]
    [InlineData("{title:{volume}}", "Anda's Game")]
    [InlineData("{title:.{volume}}", "A")]
    [InlineData("{empty:>5}|", "|")]
    [InlineData("{none:>5}|", "|")]
    public void FormatSpecs(string template, string expected) => Assert.Equal(expected, Value(template));

    [Theory]
    [InlineData("{title:d}")]
    [InlineData("{title:=5}")]
    [InlineData("{title:+}")]
    [InlineData("{title:,}")]
    [InlineData("{title:#}")]
    [InlineData("{year:s}")]
    [InlineData("{year:.2}")]
    [InlineData("{year:q}")]
    [InlineData("{price:d}")]
    [InlineData("{title:5.}")]
    [InlineData("{title:ab}")]
    [InlineData("{origin:5}")]
    public void InvalidFormatSpecsRaise(string template) => Assert.Throws<TemplateException>(() => Value(template));

    [Fact]
    public void ZeroFlagOnStringsKeepsLeftAlignmentLikePython()
    {
        // Python >= 3.10: format("7", "03") == "700"; only the issue field gets the numeric treatment (R-7).
        Assert.Equal("700", Value("{x:03}", new TemplateValues().Set("x", "7")));
        Assert.Equal("0001", Value("{issue:>04}", new TemplateValues().Set("issue", "1")));
    }

    [Fact]
    public void IssueFieldWithNumericSpecPadsOnTheLeft_R7()
    {
        var values = new TemplateValues().Set("issue", "001").Set("alt", "001");
        Assert.Equal("0001", Value("{issue:04}", values));
        Assert.Equal("-0001", Value("{issue:05}", new TemplateValues().Set("issue", "-001")));
        Assert.Equal("001.5", Value("{issue:03}", new TemplateValues().Set("issue", "001.5")));
        Assert.Equal("12AU", Value("{issue:04}", new TemplateValues().Set("issue", "12AU")));
        Assert.Equal("0010", Value("{alt:04}", values)); // other string fields keep Python behaviour
    }

    [Theory]
    [InlineData(3.0, "3.0")]
    [InlineData(0.1, "0.1")]
    [InlineData(2.99, "2.99")]
    [InlineData(1e-05, "1e-05")]
    [InlineData(1e16, "1e+16")]
    [InlineData(123456789012345.0, "123456789012345.0")]
    [InlineData(1.5e300, "1.5e+300")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(0.0, "0.0")]
    public void FloatReprFollowsPython(double value, string expected) => Assert.Equal(expected, PyFormat.Repr(value));

    [Fact]
    public void NestedSpecRecursionIsLimited()
    {
        Assert.Equal("SSSAnda's Game", Value("{title:{series:.1}>14}"));
        var ex = Assert.Throws<TemplateException>(() => Value("{title:{title:{title:x}}}"));
        Assert.Equal("Max string recursion exceeded", ex.Message);
    }

    // ---- BuildMetadataFields ----

    [Fact]
    public void BuildMetadataFieldsNeverMutatesTheMetadata_R1()
    {
        var md = MetadataJson.MdTest();
        var before = md.Clone();
        var fields = TemplateEngine.BuildMetadataFields(md, 3, "");
        Assert.True(md.ValueEquals(before));
        Assert.Equal("1", md.Issue);
        Assert.Equal("001", fields["issue"]);
        Assert.Equal(before.Credits.Count, md.Credits.Count);
        Assert.Equal(before.Genres.ToList(), md.Genres.ToList());
        // mutating the returned collections does not leak into the source either
        ((OrderedStringSet)fields["genres"]!).Add("zzz");
        Assert.DoesNotContain("zzz", md.Genres);
    }

    [Fact]
    public void InvalidDatesBecomeEmpty_R2()
    {
        Assert.Null(TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 2007, Month = 13 }, 3, "")["date"]);
        Assert.Null(TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 2007, Month = 2, Day = 30 }, 3, "")["date"]);
        Assert.Null(TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 0, Month = 1 }, 3, "")["date"]);
        Assert.Null(TemplateEngine.BuildMetadataFields(new GenericMetadata { Month = 1, Day = 1 }, 3, "")["date"]);
        Assert.Equal(new DateTime(2007, 1, 1), TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 2007 }, 3, "")["date"]);
        Assert.Equal(new DateTime(2008, 2, 29), TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 2008, Month = 2, Day = 29 }, 3, "")["date"]);
        Assert.Null(TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 2007, Month = 2, Day = 29 }, 3, "")["date"]);
        Assert.Null(TemplateEngine.BuildMetadataFields(new GenericMetadata { Year = 2007, Month = 13 }, 3, "")["month_name"]);
    }

    [Fact]
    public void MonthNamesFollowTheCulture()
    {
        var md = new GenericMetadata { Year = 2007, Month = 3 };
        Assert.Equal("March", TemplateEngine.BuildMetadataFields(md, 3, "")["month_name"]);
        Assert.Equal("Mar", TemplateEngine.BuildMetadataFields(md, 3, "")["month_abbr"]);
        Assert.Equal("März", TemplateEngine.BuildMetadataFields(md, 3, "de-DE")["month_name"]);
        Assert.Equal("March", TemplateEngine.BuildMetadataFields(md, 3, "no-such-culture")["month_name"]);
    }

    [Fact]
    public void AliasesAndComputedSingulars_GD44()
    {
        var md = MetadataJson.MdTest();
        var fields = TemplateEngine.BuildMetadataFields(md, 3, "");
        Assert.Equal(md.Description, fields["comments"]);
        Assert.Equal(md.DataOrigin, fields["tag_origin"]);
        Assert.Equal(md.Description, fields["description"]);
        Assert.Equal(md.DataOrigin, fields["data_origin"]);
        Assert.Equal(md.StoryArcs[0], fields["story_arc"]);
        Assert.Equal(md.Genres.Order(StringComparer.Ordinal).First(), fields["genre"]);
    }

    [Fact]
    public void CreditFieldsUsePrimaryAndProvideAliases()
    {
        var md = new GenericMetadata();
        md.AddCredit("First", "Writer");
        md.AddCredit("Second", "writer", true);
        md.AddCredit("Third", "Cover Artist");
        var fields = TemplateEngine.BuildMetadataFields(md, 3, "");
        Assert.Equal("Second", fields["credit_writer"]);
        Assert.Equal("Second", fields["writer"]);
        Assert.Equal("Third", fields["credit_cover artist"]);
        Assert.Equal("Third", fields["cover artist"]);
        Assert.IsType<Credit>(fields["credit_item_writer"]);
        Assert.Null(fields["credit_penciller"]);
        Assert.Null(fields["penciller"]);
        Assert.Null(fields["credit_item_editor"]);
    }

    [Fact]
    public void KnownFieldNamesAreCompleteAndConsistent()
    {
        var names = TemplateEngine.KnownFieldNames;
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var expected in new[] { "series", "issue", "title", "volume", "year", "month_name", "date", "genre", "story_arc", "web_link", "credit_writer", "credit_item_writer", "writer", "comments", "tag_origin", "data_origin", "description", "price", "black_and_white", "critical_rating" })
        {
            Assert.Contains(expected, names);
        }

        Assert.DoesNotContain("pages", names);
        var fields = TemplateEngine.BuildMetadataFields(new GenericMetadata(), 3, "");
        foreach (var name in names)
        {
            Assert.True(fields.ContainsKey(name), name);
        }
    }

    [Fact]
    public void CaseInsensitiveLookupThroughMetadataFields()
    {
        var values = new TemplateValues().SetAll(TemplateEngine.BuildMetadataFields(MetadataJson.MdTest(), 3, ""));
        var result = TemplateEngine.Render(TemplateEngine.Parse("{SERIES!u}|{Issue}|{Credit_Writer}"), values, new TemplateRenderOptions { Platform = RenamePlatform.Linux });
        Assert.StartsWith("CORY DOCTOROW", result.Text);
        Assert.Contains("|001|", result.Text);
    }
}
