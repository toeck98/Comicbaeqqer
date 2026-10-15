using System.Text.Json;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>TitleText + SequenceMatcher (core-metadata, P2b). Vectors: utils-sanitize-title/-remove-articles/-titles-match, gui-dialogs-*.</summary>
public sealed class TitleTextTests
{
    [Fact]
    public void SanitizeTitle_Vectors()
    {
        using var doc = TestData.ReadJson("utils-sanitize-title.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").GetString()!;
            Assert.Equal(e.GetProperty("full").GetString(), TitleText.SanitizeTitle(input));
            Assert.Equal(e.GetProperty("basic").GetString(), TitleText.SanitizeTitle(input, basic: true));
            n++;
        }

        Assert.True(n >= 30);
    }

    [Fact]
    public void SanitizeTitle_GuiVectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-sanitize-title.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var input = e.GetProperty("input").GetString()!;
            Assert.Equal(e.GetProperty("full").GetString(), TitleText.SanitizeTitle(input));
            Assert.Equal(e.GetProperty("basic").GetString(), TitleText.SanitizeTitle(input, basic: true));
        }
    }

    [Fact]
    public void RemoveArticles_Vectors()
    {
        using var doc = TestData.ReadJson("utils-remove-articles.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            Assert.Equal(e.GetProperty("expected").GetString(), TitleText.RemoveArticles(e.GetProperty("input").GetString()!));
        }
    }

    [Fact]
    public void SanitizeTitle_AstralAndLoneSurrogates_DoNotThrow()
    {
        Assert.Equal("\U00020000", TitleText.SanitizeTitle("\U00020000")); // CJK Ext-B is one letter code point
        Assert.Equal("ab", TitleText.SanitizeTitle("a\uD800b").Replace("-", ""));
        Assert.Equal("", TitleText.SanitizeTitle(null!));
    }

    [Fact]
    public void TitlesMatch_Vectors()
    {
        using var doc = TestData.ReadJson("utils-titles-match.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var search = e.GetProperty("search").GetString()!;
            var record = e.GetProperty("record").GetString()!;
            if (e.TryGetProperty("rawSequenceMatcherOnly", out var raw) && raw.GetBoolean())
            {
                AssertMatcher(e, search, record);
                continue;
            }

            Assert.Equal(e.GetProperty("sanitizedSearch").GetString(), TitleText.SanitizeTitle(search));
            Assert.Equal(e.GetProperty("sanitizedRecord").GetString(), TitleText.SanitizeTitle(record));
            AssertMatcher(e, e.GetProperty("sanitizedSearch").GetString()!, e.GetProperty("sanitizedRecord").GetString()!);

            var expected = e.GetProperty("expected").GetBoolean();
            if (TitleText.SanitizeTitle(search).Length == 0 && TitleText.SanitizeTitle(record).Length == 0 &&
                !string.Equals(search, record, StringComparison.OrdinalIgnoreCase))
            {
                expected = false; // U-14 fix, see TitlesMatch_OnlyStopWords_DoNotMatch (vector records the original)
            }

            Assert.Equal(expected, TitleText.TitlesMatch(search, record, e.GetProperty("threshold").GetInt32()));
            n++;
        }

        Assert.True(n >= 25);
    }

    [Fact]
    public void TitlesMatch_OnlyStopWords_DoNotMatch_U14()
    {
        Assert.False(TitleText.TitlesMatch("It", "The"));
        Assert.False(TitleText.TitlesMatch("It", "The", 70));
        Assert.True(TitleText.TitlesMatch("The", "the"));
        Assert.True(TitleText.TitlesMatch("", ""));
    }

    [Fact]
    public void TitlesMatch_ThresholdIsFloatingPoint()
    {
        // ratio("saga","sagas") = 2*4/9 = 0.888..: 88 matches, 89 does not (no integer division of the threshold).
        Assert.True(TitleText.TitlesMatch("Saga", "Sagas", 88));
        Assert.False(TitleText.TitlesMatch("Saga", "Sagas", 89));
    }

    [Fact]
    public void SequenceMatcher_Vectors()
    {
        using var doc = TestData.ReadJson("gui-dialogs-sequencematcher-ratio.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            AssertMatcher(e, e.GetProperty("a").GetString()!, e.GetProperty("b").GetString()!);
            n++;
        }

        Assert.True(n >= 10);
    }

    [Fact]
    public void SequenceMatcher_EdgeCases()
    {
        Assert.Equal(1.0, new SequenceMatcher("", "").Ratio());
        Assert.Equal(1.0, new SequenceMatcher("", "").QuickRatio());
        Assert.Equal(0.0, new SequenceMatcher("abc", "").Ratio());
        var blocks = new SequenceMatcher("", "").GetMatchingBlocks();
        Assert.Equal([(0, 0, 0)], blocks);
    }

    [Fact]
    public void SequenceMatcher_WorksOnCodePoints()
    {
        // Two astral characters count as 2 elements (not 4 UTF-16 units).
        var m = new SequenceMatcher("\U00020000\U00020001", "\U00020000x");
        Assert.Equal(0.5, m.Ratio());
    }

    private static void AssertMatcher(JsonElement e, string a, string b)
    {
        var m = new SequenceMatcher(a, b);
        Assert.Equal(e.GetProperty("ratio").GetDouble(), m.Ratio(), 12);
        Assert.Equal(e.GetProperty("quickRatio").GetDouble(), m.QuickRatio(), 12);
        Assert.Equal(e.GetProperty("realQuickRatio").GetDouble(), m.RealQuickRatio(), 12);
        var expected = e.GetProperty("matchingBlocks").EnumerateArray()
            .Select(x => (x[0].GetInt32(), x[1].GetInt32(), x[2].GetInt32())).ToList();
        Assert.Equal(expected, m.GetMatchingBlocks().Select(x => (x.A, x.B, x.Size)).ToList());
    }
}
