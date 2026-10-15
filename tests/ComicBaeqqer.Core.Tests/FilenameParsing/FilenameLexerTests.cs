using System.Text.Json;
using ComicBaeqqer.Core.FilenameParsing;

namespace ComicBaeqqer.Core.Tests.FilenameParsing;

public sealed class FilenameLexerTests
{
    private static readonly LexerKeywords Keywords = LexerKeywords.WithPublishers(["fawcett"]);

    public static TheoryData<int> VectorIndexes()
    {
        using var doc = TestData.ReadJson("filename-lexer-tokens.json");
        var data = new TheoryData<int>();
        for (var i = 0; i < doc.RootElement.GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(VectorIndexes))]
    public void MatchesVector(int index)
    {
        using var doc = TestData.ReadJson("filename-lexer-tokens.json");
        var row = doc.RootElement[index];
        var year = DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        const string Placeholder = "{current_year}";
        var name = row.GetProperty("filename").GetString()!.Replace(Placeholder, year, StringComparison.Ordinal);
        var allow = row.GetProperty("allow_issue_start_with_letter").GetBoolean();
        var expected = row.GetProperty("tokens").EnumerateArray()
            .Select(t =>
            {
                var val = t.GetProperty("val").GetString()!;
                var pos = t.GetProperty("pos").GetInt32();
                return $"{t.GetProperty("type").GetString()}|{pos}|{val.Replace(Placeholder, year, StringComparison.Ordinal)}";
            })
            .ToList();
        var actual = FilenameLexer.Lex(name, allow, Keywords).Select(t => $"{t.Type}|{t.Pos}|{t.Value}").ToList();
        Assert.Equal(expected, actual);
    }

    private static List<string> Lex(string name, bool allow = false) =>
        FilenameLexer.Lex(name, allow, Keywords).Select(t => $"{t.Type}:{t.Value}").ToList();

    [Fact]
    public void Fn01_NfdAccentIsNormalisedAndLexingContinues()
    {
        var tokens = Lex("Amélie 01.cbz");
        Assert.Equal(["Text:Amélie", "Space: ", "Number:01", "Dot:.", "ArchiveType:cbz", "EOF:"], tokens);
    }

    [Fact]
    public void Fn01_UnrecognisedCharactersRecover()
    {
        var tokens = Lex("Batman 1​.cbz");
        Assert.Equal(["Text:Batman", "Space: ", "Number:1", "Dot:.", "ArchiveType:cbz", "EOF:"], tokens);
    }

    [Fact]
    public void Fn01_LoneCombiningMarkBecomesText()
    {
        var tokens = Lex("a ́ b");
        Assert.Equal("EOF:", tokens[^1]);
        Assert.DoesNotContain(tokens, t => t.StartsWith("Error", StringComparison.Ordinal));
    }

    [Fact]
    public void Fn01_PrivateUseBecomesSymbol()
    {
        Assert.Equal(["Text:a", "Symbol:", "Text:b", "EOF:"], Lex("ab"));
    }

    [Fact]
    public void Fn01_BracketErrorsKeepNoEof()
    {
        var items = FilenameLexer.Lex("batman 3 title (DC.cbz", false, Keywords);
        Assert.Equal(LexItemType.Error, items[^1].Type);
        Assert.Equal("unclosed left paren", items[^1].Value);
        Assert.DoesNotContain(items, i => i.Type == LexItemType.EOF);
    }

    [Fact]
    public void UnexpectedRightParenEmitsTokenThenError()
    {
        var items = FilenameLexer.Lex("a)", false, Keywords);
        Assert.Equal(LexItemType.RightParen, items[^2].Type);
        Assert.Equal(LexItemType.Error, items[^1].Type);
        Assert.Equal("unexpected right paren )", items[^1].Value);
    }

    [Fact]
    public void UnclosedSquareBracketIsAccepted()
    {
        Assert.Equal("EOF:", Lex("a [b")[^1]);
    }

    [Fact]
    public void Fn10_SymbolRunStopsBeforeBrackets()
    {
        Assert.Equal(
            ["Text:Wow", "Symbol:!", "LeftParen:(", "Number:2020", "RightParen:)", "Dot:.", "ArchiveType:cbz", "EOF:"],
            Lex("Wow!(2020).cbz"));
    }

    [Fact]
    public void Fn10_ApostropheBeforeBracket()
    {
        Assert.Equal(
            ["Text:Batman", "Space: ", "Text:'", "LeftParen:(", "Number:2020", "RightParen:)", "Dot:.", "ArchiveType:cbz", "EOF:"],
            Lex("Batman '(2020).cbz"));
    }

    [Fact]
    public void Fn15_KeywordTablesAreIndependent()
    {
        Assert.Equal(LexItemType.Text, FilenameLexer.Lex("Fawcett", false, LexerKeywords.Default)[0].Type);
        Assert.Equal(LexItemType.Publisher, FilenameLexer.Lex("Fawcett", false, Keywords)[0].Type);
    }

    [Fact]
    public void EmptyNameYieldsEof()
    {
        Assert.Equal(["EOF:"], Lex(""));
    }

    [Fact]
    public void BasenameOnly()
    {
        Assert.Equal("Text:a", Lex("dir/sub/a")[0]);
    }

    [Fact]
    public void AstralCharactersCountAsOnePosition()
    {
        var items = FilenameLexer.Lex("\U0001F600 a", false, Keywords);
        Assert.Equal(LexItemType.Symbol, items[0].Type);
        Assert.Equal(2, items[2].Pos);
    }

    [Fact]
    public void CalendarIsEnglishAndCaseInsensitive()
    {
        Assert.Equal(["Calendar:MAY", "EOF:"], Lex("MAY"));
        Assert.Equal(["Text:Sept", "EOF:"], Lex("Sept"));
    }

    [Fact]
    public void LetterIssueOption()
    {
        Assert.Equal(["IssueNumber:#A12", "EOF:"], Lex("#A12", true));
        Assert.Equal(["Symbol:#", "Text:A12", "EOF:"], Lex("#A12", false));
    }

    [Theory]
    [InlineData("a_b_c")]
    [InlineData("\0\0")]
    [InlineData("#-+.")]
    [InlineData("$ $ $5 5$ 5 $ 6")]
    [InlineData("'")]
    [InlineData("1..")]
    public void OddInputsTerminate(string name)
    {
        var items = FilenameLexer.Lex(name, true, Keywords);
        Assert.NotEmpty(items);
    }

    [Fact]
    public void FuzzTerminatesQuickly()
    {
        var rng = new Random(12345);
        string[] pieces = ["a", "B", "1", "7", " ", "_", "__", "--", "-", ".", "'", "#", "(", ")", "[", "]", "{", "}", "$", "!", " ", "́", "‍", "\U0001F600", "½", "vol", "of", "c2c", "", "一"];
        for (var i = 0; i < 3000; i++)
        {
            var len = rng.Next(0, 25);
            var s = string.Concat(Enumerable.Range(0, len).Select(_ => pieces[rng.Next(pieces.Length)]));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            FilenameLexer.Lex(s, rng.Next(2) == 0, Keywords);
            Assert.True(sw.ElapsedMilliseconds < 1000, s);
        }
    }
}
