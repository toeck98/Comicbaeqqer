using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>TextUtil (core-metadata, P2b). Vectors: utils-split*, utils-parse-*, *-combine-notes.</summary>
public sealed class TextUtilTests
{
    [Fact]
    public void Split_Vectors()
    {
        using var doc = TestData.ReadJson("utils-split.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").GetString();
            var expected = e.GetProperty("expected").EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.Equal(expected, TextUtil.Split(input, e.GetProperty("separator").GetString()!));
            n++;
        }

        Assert.True(n >= 5);
    }

    [Fact]
    public void Split_EmptySeparator_DoesNotThrow() => Assert.Equal(["a,b"], TextUtil.Split(" a,b ", ""));

    [Fact]
    public void SplitUrls_Vectors_WhereOriginalIsSane()
    {
        using var doc = TestData.ReadJson("utils-split-urls.json");
        var checkedCount = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("expected", out var expected) || e.GetProperty("input").ValueKind == JsonValueKindNull())
            {
                continue;
            }

            var input = e.GetProperty("input").GetString()!;
            // The original garbles newline/comma/leading-text input (U-03/U-04); those are covered by the tests below.
            if (input.Length == 0 || input.Contains('\n') || input.Contains(',') || input.StartsWith("x ") || input.StartsWith("see "))
            {
                continue;
            }

            var links = TextUtil.SplitUrls(input);
            var urls = expected.EnumerateArray().Select(x => x.GetProperty("url").GetString()).ToList();
            Assert.Equal(urls.Count, links.Count);
            for (var i = 0; i < urls.Count; i++)
            {
                if (urls[i]!.StartsWith("http", StringComparison.Ordinal) && !urls[i]!.Contains('%'))
                {
                    Assert.Equal(expected[i].GetProperty("host").GetString(), links[i].Uri?.Host);
                }
            }

            checkedCount++;
        }

        Assert.True(checkedCount >= 8);
    }

    private static System.Text.Json.JsonValueKind JsonValueKindNull() => System.Text.Json.JsonValueKind.Null;

    [Fact]
    public void SplitUrls_NullAndEmpty() => Assert.Empty(TextUtil.SplitUrls(null).Concat(TextUtil.SplitUrls("  ")));

    [Theory]
    [InlineData("http://a.com\nhttp://b.com")]
    [InlineData("http://a.com\thttp://b.com")]
    [InlineData("http://a.com, http://b.com")]
    [InlineData("http://a.com  http://b.com")]
    [InlineData("HTTP://a.com HTTP://b.com")]
    public void SplitUrls_AnySeparator_U04(string input)
    {
        var links = TextUtil.SplitUrls(input);
        Assert.Equal(2, links.Count);
        Assert.Equal("a.com", links[0].Uri?.Host);
        Assert.Equal("b.com", links[1].Uri?.Host);
    }

    [Fact]
    public void SplitUrls_NeverThrows_KeepsRawText_U03()
    {
        var links = TextUtil.SplitUrls("http://a.com:99999 http://ok.com");
        Assert.Equal(2, links.Count);
        Assert.False(links[0].IsValid);
        Assert.Equal("http://a.com:99999", links[0].Raw);
        Assert.Equal("ok.com", links[1].Uri?.Host);
        Assert.Equal("foo bar", TextUtil.SplitUrls("foo bar")[0].Raw);
    }

    [Fact]
    public void SplitUrls_UrlContainingHttpInQuery_NotSplit()
    {
        var links = TextUtil.SplitUrls("http://a.com/?u=http://b.com");
        Assert.Single(links);
    }

    [Fact]
    public void ParseDateStr_Vectors()
    {
        using var doc = TestData.ReadJson("utils-parse-date-str.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").GetString();
            var x = e.GetProperty("expected");
            var (day, month, year) = TextUtil.ParseDateStr(input);
            Assert.Equal(Opt(x, "year"), year);
            if (input == "1998-07-01 00:00:00")
            {
                Assert.Equal(1, day); // U-05 fix: the vector records the corrupted original (1000000)
            }
            else if (input == "2020-00-00")
            {
                Assert.Null(day); // T23 fix: 0 -> null (vector records the original 0)
                Assert.Null(month);
                continue;
            }
            else
            {
                Assert.Equal(Opt(x, "day"), day);
            }

            Assert.Equal(Opt(x, "month"), month);
        }
    }

    private static int? Opt(System.Text.Json.JsonElement e, string name) =>
        e.GetProperty(name) is { ValueKind: System.Text.Json.JsonValueKind.Number } v ? v.GetInt32() : null;

    [Theory]
    [InlineData("2007-10-00", null, 10, 2007)]
    [InlineData("1998-07-01T12:30:00", 1, 7, 1998)]
    [InlineData(" 2020-05-06 ", 6, 5, 2020)]
    [InlineData("2020-1-2", 2, 1, 2020)]
    [InlineData(null, null, null, null)]
    public void ParseDateStr_Regressions(string? input, int? day, int? month, int? year) =>
        Assert.Equal((day, month, year), TextUtil.ParseDateStr(input));

    [Fact]
    public void ParseVersion_Vectors()
    {
        using var doc = TestData.ReadJson("utils-parse-version.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("exception", out _))
            {
                continue; // original crashes (e.g. superscript digits); see ParseVersion_Edges
            }

            var a = e.GetProperty("expected").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            Assert.Equal((a[0], a[1], a[2]), TextUtil.ParseVersion(e.GetProperty("input").GetString()));
        }
    }

    [Theory]
    [InlineData(null, 0, 0, 0)]
    [InlineData("1.²", 1, 0, 0)] // superscript two: Python crashes, port yields 0
    [InlineData("99999999999.1", 0, 1, 0)] // overflow -> 0
    [InlineData("1..3", 1, 0, 3)]
    public void ParseVersion_Edges(string? v, int a, int b, int c) => Assert.Equal((a, b, c), TextUtil.ParseVersion(v));

    [Fact]
    public void CombineNotes_UtilsVectors()
    {
        foreach (var file in new[] { "utils-combine-notes.json", "metadata-combine-notes.json" })
        {
            using var doc = TestData.ReadJson(file);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.TryGetProperty("exception", out _))
                {
                    continue; // empty separator: Python raises, the port treats it as "not found" (see CombineNotes_KeepsTextAroundMarkerLine)
                }

                var existing = e.GetProperty("existing_notes").GetString();
                var expected = e.TryGetProperty("expected_port", out var port) ? port.GetString()! : e.GetProperty("expected").GetString()!;
                if (existing is not null && existing.EndsWith("User text after", StringComparison.Ordinal))
                {
                    expected += "\nUser text after"; // SRC-18: text after the marker line is kept (vector records the original)
                }

                Assert.Equal(
                    expected,
                    TextUtil.CombineNotes(existing, e.GetProperty("new_notes").GetString(), e.GetProperty("split").GetString()!));
            }
        }
    }

    [Fact]
    public void CombineNotes_IdentifyVectors_Fixed_SRC18()
    {
        using var doc = TestData.ReadJson("identify-combine-notes.json");
        var differing = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            Assert.Equal(
                e.GetProperty("expectedFixed").GetString(),
                TextUtil.CombineNotes(e.GetProperty("existing").GetString(), e.GetProperty("new").GetString(), e.GetProperty("split").GetString()!));
            if (e.GetProperty("expectedFixed").GetString() != e.GetProperty("expectedOriginal").GetString())
            {
                differing++;
            }
        }

        Assert.True(differing >= 1);
    }

    [Fact]
    public void CombineNotes_KeepsTextAroundMarkerLine()
    {
        const string marker = "Tagged with ComicTagger";
        var result = TextUtil.CombineNotes("before\nTagged with ComicTagger 1.0 old\nafter", marker + " 2.0 new", marker);
        Assert.Equal("before\nTagged with ComicTagger 2.0 new\nafter", result);
        Assert.Equal("a", TextUtil.CombineNotes("a", null, marker));
        Assert.Equal("a\nb", TextUtil.CombineNotes("a", "b", ""));
        Assert.Equal("b", TextUtil.CombineNotes(null, "b", marker));
    }
}
