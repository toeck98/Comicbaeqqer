using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.FilenameParsing;

public sealed class ComplicatedFilenameParserTests
{
    private static readonly LexerKeywords Keywords = LexerKeywords.WithPublishers(["fawcett"]);

    public static TheoryData<int> VectorIndexes()
    {
        using var doc = TestData.ReadJson("filename-complicated-parser.json");
        var data = new TheoryData<int>();
        for (var i = 0; i < doc.RootElement.GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    private static FilenameInfo Run(string name, FilenameParserOptions? options = null, bool firstIsAlt = false)
    {
        options ??= new FilenameParserOptions { Parser = FilenameParserKind.Complicated };
        var tokens = new List<LexItem>(FilenameLexer.Lex(name, options.AllowIssueStartWithLetter || options.ProtofoliusIssueNumberScheme, Keywords));
        return ComplicatedFilenameParser.Parse(tokens, options, firstIsAlt).Info;
    }

    private static string Sub(string s) => s.Replace("{current_year}", DateTime.Now.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(VectorIndexes))]
    public void MatchesVector(int index)
    {
        using var doc = TestData.ReadJson("filename-complicated-parser.json");
        var row = doc.RootElement[index];
        var o = row.GetProperty("options");
        var options = new FilenameParserOptions
        {
            Parser = FilenameParserKind.Complicated,
            AllowIssueStartWithLetter = o.GetProperty("allow_issue_start_with_letter").GetBoolean(),
            RemoveC2C = o.GetProperty("remove_c2c").GetBoolean(),
            RemoveFcbd = o.GetProperty("remove_fcbd").GetBoolean(),
            RemovePublisher = o.GetProperty("remove_publisher").GetBoolean(),
            ProtofoliusIssueNumberScheme = o.GetProperty("protofolius_issue_number_scheme").GetBoolean(),
        };
        var info = Run(Sub(row.GetProperty("filename").GetString()!), options, o.GetProperty("first_is_alt").GetBoolean());
        var xfail = row.TryGetProperty("xfail", out var x) && x.ValueKind == JsonValueKind.String;
        var expected = xfail ? row.GetProperty("python_actual") : row.GetProperty("expected");
        string S(string key) => Sub(expected.GetProperty(key).GetString()!);
        Assert.Equal(S("series"), info.Series);
        Assert.Equal(S("issue"), info.Issue);
        Assert.Equal(S("issue_count"), info.IssueCount);
        Assert.Equal(S("title"), info.Title);
        Assert.Equal(S("volume"), info.Volume);
        Assert.Equal(S("volume_count"), info.VolumeCount);
        Assert.Equal(S("year"), info.Year);
        Assert.Equal(S("alternate"), info.Alternate);
        Assert.Equal(S("publisher"), info.Publisher);
        Assert.Equal(S("archive"), info.Archive);
        Assert.Equal(S("remainder"), info.Remainder);
        Assert.Equal(S("format"), info.Format);
        Assert.Equal(expected.GetProperty("annual").GetBoolean(), info.Annual);
        Assert.Equal(expected.GetProperty("c2c").GetBoolean(), info.C2C);
        Assert.Equal(expected.GetProperty("fcbd").GetBoolean(), info.Fcbd);
    }

    [Theory]
    [InlineData("Batman #3 -- Part 1 of 2.cbz")]
    [InlineData("X-Men 5 c2c 1 of 2.cbz")]
    [InlineData("A (x) (y) (z) 1 of 2.cbz")]
    public void Fn05_SkipWithNOfMTerminates(string name) => Assert.NotNull(Run(name));

    [Theory]
    [InlineData("Batman #1 (1 of 1.5).cbz")]
    [InlineData("Batman #1 (1 of 1,000).cbz")]
    [InlineData("Batman #1 (1 of .5).cbz")]
    [InlineData("Batman #1 (1 of '89).cbz")]
    public void Fn06_NonIntegerCountsDoNotThrow(string name) => Assert.NotNull(Run(name));

    [Fact]
    public void Fn06_PlainCountStillWorks() => Assert.Equal("4", Run("Batman #1 (of 04).cbz").IssueCount);

    [Fact]
    public void Fn08_CalendarWordGluedToHashIssueKeepsIssue() => Assert.Equal("1", Run("Karl May#1.cbz").Issue);

    [Fact]
    public void Fn14_ProtofoliusFamilySpelledCorrectly()
    {
        var o = new FilenameParserOptions { Parser = FilenameParserKind.Complicated, ProtofoliusIssueNumberScheme = true };
        Assert.Equal("family book edition", Run("Batman #F01.cbz", o).Format);
    }

    [Fact]
    public void Fn07_SecondHashNumberOverwritesAlternateAsInReference()
    {
        var info = Run("Batman #1 #2 #3.cbz");
        Assert.Equal("1", info.Issue);
        Assert.Equal("#3", info.Alternate);
    }

    [Fact]
    public void Fn12_VolumeZeroIsDroppedAsInReference() => Assert.Equal("", Run("Batman v0 1.cbz").Volume);

    [Fact]
    public void Fn15_ParsesAreIndependent()
    {
        var a = Run("Batman #1 (2010).cbz");
        var b = Run("Batman #1 (2010).cbz");
        Assert.Equal(a, b);
    }

    [Fact]
    public void ParserMutatesTokenListLikePythonAndRemovesErrorToken()
    {
        var tokens = new List<LexItem>(FilenameLexer.Lex("batman 3 title (DC.cbz", false, Keywords));
        var result = ComplicatedFilenameParser.Parse(tokens, FilenameParserOptions.Default);
        Assert.NotNull(result.Error);
        Assert.DoesNotContain(tokens, t => t.Type == LexItemType.Error);
    }

    [Theory]
    [InlineData("three", true)]
    [InlineData("third", true)]
    [InlineData("Batman", false)]
    [InlineData("", false)]
    public void NumberWordsRecogniseWords(string word, bool numeric) => Assert.Equal(numeric, NumberWords.IsNumberWord(word));

    [Fact]
    public void NumberWordsConvertOrdinals()
    {
        Assert.Equal("3", NumberWords.Convert("Third", false));
        Assert.Equal("3rd", NumberWords.Convert("third", true));
        Assert.Equal("12th", NumberWords.Convert("twelfth", true));
        Assert.Equal("80th", NumberWords.Convert("80th", true));
        Assert.Equal("5", NumberWords.IntToString("05"));
        Assert.Null(NumberWords.IntToString("1.5"));
        Assert.Null(NumberWords.IntToString("3rd"));
    }

    [Fact]
    public void VolumeFromNumberWord() => Assert.Equal("3", Run("Batman Vol Three 5.cbz").Volume);

    // ---- dispatcher ----
    private static FilenameParser CreateParser(IPublisherRegistry? registry = null)
    {
        if (registry is null)
        {
            registry = Substitute.For<IPublisherRegistry>();
            registry.SingleWordPublisherKeywords.Returns(new HashSet<string> { "fawcett" });
        }

        return new FilenameParser(registry, NullLogger<FilenameParser>.Instance);
    }

    [Fact]
    public void DispatcherUsesOriginalByDefault()
    {
        var r = CreateParser().Parse("Batman 007 (2019).cbz", FilenameParserOptions.Default);
        Assert.Equal("Batman", r.Info.Series);
        Assert.Equal("7", r.Info.Issue);
        Assert.Equal("2019", r.Info.Year);
    }

    [Fact]
    public void DispatcherUsesComplicatedAndTreatsFn2DictAsComplicated()
    {
        foreach (var kind in new[] { FilenameParserKind.Complicated, FilenameParserKind.ComicFn2Dict })
        {
            var r = CreateParser().Parse("Batman 007 (2019).cbz", new FilenameParserOptions { Parser = kind });
            Assert.Equal("cbz", r.Info.Archive);
            Assert.Equal("Batman", r.Info.Series);
        }
    }

    [Fact]
    public void DispatcherReturnsEmptyForEmptyInput()
    {
        Assert.Equal(new FilenameInfo(), CreateParser().Parse("", FilenameParserOptions.Default).Info);
    }

    [Fact]
    public void KeywordTableIsRebuiltOnRegistryChange()
    {
        var registry = Substitute.For<IPublisherRegistry>();
        registry.SingleWordPublisherKeywords.Returns(new HashSet<string>());
        var parser = CreateParser(registry);
        var options = new FilenameParserOptions { Parser = FilenameParserKind.Complicated };
        Assert.Equal("", parser.Parse("Foo Zorbo 1.cbz", options).Info.Publisher);
        registry.SingleWordPublisherKeywords.Returns(new HashSet<string> { "zorbo" });
        registry.Changed += Raise.Event<EventHandler>(registry, EventArgs.Empty);
        Assert.Equal("Zorbo", parser.Parse("Foo Zorbo 1.cbz", options).Info.Publisher);
    }

    [Fact]
    public void ExtractMetadataMapsFields()
    {
        var o = new FilenameParserOptions { Parser = FilenameParserKind.Complicated };
        var md = CreateParser().ExtractMetadata("Batman Annual #3 (of 12) (2019) c2c.cbz", o);
        Assert.Equal("Batman Annual", md.Series);
        Assert.Equal("3", md.Issue);
        Assert.Equal(12, md.IssueCount);
        Assert.Equal(2019, md.Year);
        Assert.Equal("Annual", md.Format);
        Assert.Contains("c2c", md.Tags);
        Assert.False(md.IsEmpty);
    }

    [Fact]
    public void ExtractMetadataFcbdSetsFormatAndTag()
    {
        var o = new FilenameParserOptions { Parser = FilenameParserKind.Complicated };
        var md = CreateParser().ExtractMetadata("Batman FCBD 2019.cbz", o);
        Assert.Equal("FCBD", md.Format);
        Assert.Contains("FCBD", md.Tags);
    }

    [Fact]
    public void ExtractMetadataOfUnparsableNameIsEmpty()
    {
        var md = CreateParser().ExtractMetadata("", FilenameParserOptions.Default);
        Assert.True(md.IsEmpty);
    }

    [Fact]
    public void SplitWordsIsDocumentedNoOp()
    {
        var plain = CreateParser().Parse("Batman 7.cbz", FilenameParserOptions.Default);
        var split = CreateParser().Parse("Batman 7.cbz", new FilenameParserOptions { SplitWords = true });
        Assert.Equal(plain.Info, split.Info);
    }

    // ---- fuzz (GH #639, KI-REQ-08) ----
    [Fact]
    public void FuzzRandomUnicodeNamesNeverThrowOrHang()
    {
        var rnd = new Random(639);
        string[] pieces =
        [
            "½", " ", "é", "👨‍👩‍👧", "(", ")", "[", "]", "{", "}", "--", "__", "c2c", " of ", "1 of 2", "#", "#1", "vol", "v", "Part",
            "Annual", "FCBD", ".cbz", ".", ",", "'", "'89", "2020", "01", "-", ":", "&", "​", "﻿", "May", "Mon", "Mr", "of", " ", "x",
        ];
        var parser = CreateParser();
        var optionSets = new[]
        {
            FilenameParserOptions.Default,
            new FilenameParserOptions { Parser = FilenameParserKind.Complicated },
            new FilenameParserOptions { Parser = FilenameParserKind.Complicated, RemoveC2C = true, RemoveFcbd = true, RemovePublisher = true, ProtofoliusIssueNumberScheme = true },
        };
        for (var n = 0; n < 1500; n++)
        {
            var sb = new StringBuilder();
            var count = rnd.Next(1, 14);
            for (var k = 0; k < count; k++)
            {
                if (rnd.Next(5) == 0)
                {
                    sb.Append(char.ConvertFromUtf32(rnd.Next(0x20, 0x2FFF)));
                }
                else
                {
                    sb.Append(pieces[rnd.Next(pieces.Length)]);
                }
            }

            var name = sb.ToString();
            foreach (var options in optionSets)
            {
                var sw = Stopwatch.StartNew();
                var result = parser.Parse(name, options);
                Assert.NotNull(result.Info);
                Assert.True(sw.ElapsedMilliseconds < 1000, $"Too slow for '{name}'");
                _ = parser.ExtractMetadata(name, options);
            }
        }
    }

    [Fact]
    public void StepGuardAbortsRunawayParsesIntoEmptyResult()
    {
        // The public entry converts the guard into an empty result; exercised indirectly: huge input stays bounded.
        var name = string.Concat(Enumerable.Repeat("a 1 of 2 -- ", 400)) + ".cbz";
        var sw = Stopwatch.StartNew();
        var r = CreateParser().Parse(name, new FilenameParserOptions { Parser = FilenameParserKind.Complicated });
        Assert.NotNull(r.Info);
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }
}
