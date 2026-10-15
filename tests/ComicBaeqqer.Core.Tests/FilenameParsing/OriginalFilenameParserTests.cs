using System.Text.Json;
using ComicBaeqqer.Core.FilenameParsing;

namespace ComicBaeqqer.Core.Tests.FilenameParsing;

public sealed class OriginalFilenameParserTests
{
    public static TheoryData<int> VectorIndexes()
    {
        using var doc = TestData.ReadJson("filename-original-parser.json");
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
        using var doc = TestData.ReadJson("filename-original-parser.json");
        var row = doc.RootElement[index];
        var year = DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var name = row.GetProperty("filename").GetString()!.Replace("{current_year}", year, StringComparison.Ordinal);
        var xfail = row.TryGetProperty("xfail", out var x) && x.ValueKind == JsonValueKind.String;
        var expected = xfail ? row.GetProperty("python_actual") : row.GetProperty("expected");
        var info = OriginalFilenameParser.Parse(name);
        var actual = new Dictionary<string, string>
        {
            ["series"] = info.Series,
            ["issue"] = info.Issue,
            ["issue_count"] = info.IssueCount,
            ["volume"] = info.Volume,
            ["year"] = info.Year,
        };
        foreach (var key in row.GetProperty("compared_keys").EnumerateArray().Select(k => k.GetString()!))
        {
            Assert.Equal(expected.GetProperty(key).GetString()!.Replace("{current_year}", year, StringComparison.Ordinal), actual[key]);
        }

        if (xfail && row.TryGetProperty("python_actual_remainder", out var rem) && rem.ValueKind == JsonValueKind.String)
        {
            Assert.Equal(rem.GetString(), info.Remainder);
        }
    }

    [Theory]
    [InlineData("(2010).cbz")]
    [InlineData("[Scan].cbz")]
    [InlineData("--.cbz")]
    [InlineData("__Batman.cbz")]
    [InlineData("+.cbz")]
    [InlineData("")]
    [InlineData(".cbz")]
    public void Fn03_ZeroWordsDoNotThrow(string name)
    {
        Assert.NotNull(OriginalFilenameParser.Parse(name));
    }

    [Fact]
    public void Fn04_HashDotIsNotAnIssue()
    {
        var info = OriginalFilenameParser.Parse("Batman #. (2010).cbz");
        Assert.Equal("Batman #", info.Series);
        Assert.NotEqual(".", info.Issue);
    }

    [Theory]
    [InlineData("Batman #1 (1 of 1.5).cbz")]
    [InlineData("Batman #1 (1 of 1,000).cbz")]
    [InlineData("Batman #1 (1 of '89).cbz")]
    [InlineData("Batman #1 (1 of .5).cbz")]
    public void Fn06_OddCountsDoNotThrow(string name)
    {
        var info = OriginalFilenameParser.Parse(name);
        Assert.Equal("Batman", info.Series);
        Assert.Equal("1", info.Issue);
    }

    [Fact]
    public void Fn18_NoStateLeaksBetweenCalls()
    {
        var first = OriginalFilenameParser.Parse("Batman v3 001.cbz");
        Assert.Equal("3", first.Volume);
        var second = OriginalFilenameParser.Parse("Superman 002.cbz");
        Assert.Equal("", second.Volume);
        Assert.Equal("2", second.Issue);
    }

    [Fact]
    public void BasicParse()
    {
        var info = OriginalFilenameParser.Parse("Batman #012 (of 12) (2010).cbz");
        Assert.Equal("Batman", info.Series);
        Assert.Equal("12", info.Issue);
        Assert.Equal("12", info.IssueCount);
        Assert.Equal("2010", info.Year);
    }

    [Fact]
    public void UrlEncodedNameIsDecoded()
    {
        var info = OriginalFilenameParser.Parse("Bat%20man%20001.cbz");
        Assert.Equal("Bat man", info.Series);
        Assert.Equal("1", info.Issue);
    }

    [Fact]
    public void BrokenDoubleEncodedParensAreRepaired()
    {
        var info = OriginalFilenameParser.Parse("Batman 001 _282010_29 _28x_29.cbz");
        Assert.Equal("2010", info.Year);
    }

    [Theory]
    [InlineData("a_b-c", true, "a b c")]
    [InlineData("a_b-c", false, "a b-c")]
    [InlineData("a__b", true, "a  b")]
    public void FixSpacesPreservesLength(string input, bool dashes, string expected)
    {
        Assert.Equal(expected, OriginalFilenameParser.FixSpaces(input, dashes));
    }

    [Theory]
    [InlineData("a.b.cbz", "a.b")]
    [InlineData(".cbz", ".cbz")]
    [InlineData("Series v1.5", "Series v1")]
    [InlineData("noext", "noext")]
    [InlineData("..x", "..x")]
    public void PySplitExt(string name, string root)
    {
        Assert.Equal(root, OriginalParserImpl.PySplitExt(name).Root);
    }

    [Theory]
    [InlineData("a%20b", "a b")]
    [InlineData("a+b", "a+b")]
    [InlineData("%zz%4", "%zz%4")]
    [InlineData("%C3%A4", "ä")]
    [InlineData("%FF", "�")]
    public void Unquote(string input, string expected)
    {
        Assert.Equal(expected, OriginalParserImpl.Unquote(input));
    }

    [Fact]
    public void FuzzNeverThrowsOrHangs()
    {
        var rng = new Random(777);
        string[] pieces = ["a", "B", "1", "07", " ", "_", "__", "--", "-", ".", "#", "(", ")", "[", "]", "+", "of ", "vol", "v", "(of 5)", "½", " ", "́", "\U0001F600", "c2c", "%", "%20", "_28", "_29", "tpb"];
        for (var i = 0; i < 3000; i++)
        {
            var len = rng.Next(0, 20);
            var s = string.Concat(Enumerable.Range(0, len).Select(_ => pieces[rng.Next(pieces.Length)]));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var info = OriginalFilenameParser.Parse(s);
            Assert.NotNull(info);
            Assert.True(sw.ElapsedMilliseconds < 1000, s);
        }
    }
}
