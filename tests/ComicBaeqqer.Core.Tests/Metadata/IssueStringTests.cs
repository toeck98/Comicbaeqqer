using System.Globalization;
using System.Text.Json;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tests.Metadata;

/// <summary>IssueString + IssueNumberComparer (core-metadata, P1). Vectors: utils-issuestring.json, gui-dialogs-issue-sort.json.</summary>
public sealed class IssueStringTests
{
    private static string? InputText(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetDouble().ToString("R", CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException(),
    };

    // Port deviations from the Python vectors: lossless digits (U-22) and the sign of fractions (U-23).
    private static readonly Dictionary<string, (string S, string S3, string S5)> LosslessOverrides = new()
    {
        ["123456789012345678901234567890"] = ("123456789012345678901234567890", "123456789012345678901234567890", "123456789012345678901234567890"),
        ["0.00001"] = ("0.00001", "000.00001", "00000.00001"),
        ["9999999999999999"] = ("9999999999999999", "9999999999999999", "9999999999999999"),
    };

    [Fact]
    public void Vectors_MatchReference()
    {
        using var doc = TestData.ReadJson("utils-issuestring.json");
        var checkedCount = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("exception", out _))
            {
                continue; // total in the port, covered by Python_CrashingInputs_AreTotal
            }

            var input = InputText(e.GetProperty("input"));
            var issue = new IssueString(input);
            var label = $"input={input}";
            Assert.True(e.GetProperty("prefix").GetString() == issue.Prefix, label + " prefix");
            Assert.True(e.GetProperty("suffix").GetString() == issue.Suffix, label + " suffix");
            var num = e.GetProperty("num");
            if (num.ValueKind == JsonValueKind.Null)
            {
                Assert.True(issue.Num is null, label + " num");
            }
            else
            {
                Assert.True(issue.Num is not null && num.GetDouble() == issue.Num.Value, label + " num");
            }

            var s = e.GetProperty("asString").GetString();
            var s3 = e.GetProperty("asStringPad3").GetString();
            var s5 = e.GetProperty("asStringPad5").GetString();
            if (input is not null && LosslessOverrides.TryGetValue(input, out var o))
            {
                (s, s3, s5) = (o.S, o.S3, o.S5);
            }

            Assert.Equal(s, issue.AsString());
            Assert.Equal(s3, issue.AsString(3));
            Assert.Equal(s5, issue.AsString(5));

            var f = e.GetProperty("asFloat");
            double? expectedFloat = f.ValueKind == JsonValueKind.Null ? null : f.GetDouble();
            if (input == "-1½")
            {
                expectedFloat = -1.5; // U-23
            }

            Assert.True(expectedFloat == issue.AsFloat(), $"{label} asFloat expected {expectedFloat} got {issue.AsFloat()}");
            checkedCount++;
        }

        Assert.True(checkedCount >= 50);
    }

    [Theory]
    [InlineData("-", "", null, "-")]
    [InlineData("+", "", null, "+")]
    [InlineData("A-", "A", null, "-")]
    [InlineData(".", "", null, ".")]
    [InlineData("-.", "", null, "-.")]
    [InlineData("A.", "A", null, ".")]
    [InlineData(".A", "", null, ".A")]
    [InlineData("-.A", "", null, "-.A")]
    [InlineData("²", "", null, "²")]
    public void Python_CrashingInputs_AreTotal(string input, string prefix, double? num, string suffix)
    {
        var issue = new IssueString(input);
        Assert.Equal(prefix, issue.Prefix);
        Assert.Equal(num, issue.Num);
        Assert.Equal(suffix, issue.Suffix);
        Assert.Equal(input, issue.AsString()); // nothing is lost
        Assert.Null(issue.AsFloat());
    }

    [Fact]
    public void SuperscriptAfterDigit_IsSuffixNotFraction()
    {
        var issue = new IssueString("1²");
        Assert.Equal(1d, issue.Num);
        Assert.Equal("²", issue.Suffix);
        Assert.Equal("1²", issue.AsString());
        Assert.Equal(1d, issue.AsFloat()); // Python: ValueError
    }

    [Fact]
    public void NegativeFraction_AppliesSignToFraction_U23()
    {
        Assert.Equal(-1.5, new IssueString("-1½").AsFloat());
        Assert.Equal(-0.5, new IssueString("-0½").AsFloat());
        Assert.Equal(1.5, new IssueString("+1½").AsFloat());
        Assert.Equal("-001½", new IssueString("-1½").AsString(3));
    }

    [Fact]
    public void LongNumbers_AreLossless_U22()
    {
        var big = new string('9', 400);
        var issue = new IssueString(big);
        Assert.Equal(big, issue.AsString());
        Assert.True(double.IsPositiveInfinity(issue.Num!.Value));
        Assert.Equal("0.12345678901234567890123456789", new IssueString(".123456789012345678901234567890").AsString());
        Assert.Equal("1.000000000000000000001", new IssueString("1.000000000000000000001000").AsString());
        Assert.Equal("00012", new IssueString("12").AsString(5));
    }

    [Fact]
    public void AllLettersQuirk_IsKept()
    {
        var abc = new IssueString("ABC");
        Assert.Equal("AB", abc.Prefix);
        Assert.Equal("C", abc.Suffix);
        Assert.Equal("ABC", abc.AsString(7));
        Assert.Equal("", new IssueString("A").Prefix);
    }

    [Fact]
    public void NullAndEmpty_AreEmpty()
    {
        foreach (var t in new string?[] { null, "" })
        {
            var i = new IssueString(t);
            Assert.Equal("", i.AsString(3));
            Assert.Null(i.Num);
            Assert.Null(i.AsFloat());
        }

        Assert.Null(IssueString.Normalize(null));
        Assert.Null(IssueString.Normalize("  "));
        Assert.Equal("5", IssueString.Normalize(" 005 "));
        Assert.Equal("1.5", IssueString.Normalize("1.50"));
    }

    [Fact]
    public void SurrogatePairsAndInvalidSurrogates_DoNotThrow()
    {
        Assert.Equal("5\U0001F600", new IssueString("5\U0001F600").AsString());
        // mathematical bold digit one is Nd -> parsed as a number
        Assert.Equal("1", new IssueString("\U0001D7D9").AsString());
        _ = new IssueString("\uD800").AsString();
        _ = new IssueString("1\uD800").AsFloat();
    }

    [Theory]
    [InlineData("1½", 1.5)]
    [InlineData("¼", 0.25)]
    [InlineData("Ⅻ", 12.0)]
    [InlineData("A22½", 22.5)]
    [InlineData("22A", 22.0)]
    public void AsFloat_Fractions(string input, double expected) => Assert.Equal(expected, new IssueString(input).AsFloat());

    [Fact]
    public void ToString_IsAsString() => Assert.Equal("7", new IssueString("007").ToString());

    [Fact]
    public void IssueSortVector_StableOrderByKey()
    {
        using var doc = TestData.ReadJson("gui-dialogs-issue-sort.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var issues = e.GetProperty("issues").EnumerateArray().Select(x => x.GetString()).ToList();
            var expected = e.GetProperty("expectedAscending").EnumerateArray().Select(x => x.GetString()).ToList();
            var sorted = issues.OrderBy(x => x, IssueNumberComparer.Instance).ToList();
            Assert.Equal(expected, sorted);

            var keys = e.GetProperty("sortKeys").EnumerateArray().Select(x => x.GetDouble()).ToList();
            for (var i = 0; i < issues.Count; i++)
            {
                Assert.Equal(keys[i], new IssueString(issues[i]).AsFloat() ?? 0);
            }

            // reverse comparison (descending header click) is the exact reverse of the comparer
            var descending = issues.OrderByDescending(x => x, IssueNumberComparer.Instance).Select(x => new IssueString(x).AsFloat() ?? 0).ToList();
            Assert.Equal(keys.OrderByDescending(k => k).ToList(), descending);
        }
    }

    [Fact]
    public void Comparer_NumbersNotLexicographic_NullSafe()
    {
        var c = IssueNumberComparer.Instance;
        Assert.True(c.Compare("2", "10") < 0);
        Assert.True(c.Compare("10", "9") > 0);
        Assert.True(c.Compare("1½", "2") < 0);
        Assert.Equal(0, c.Compare(null, ""));
        Assert.Equal(0, c.Compare("A", null));
        Assert.True(c.Compare("-1", null) < 0);
        Assert.Equal(0, c.Compare("1", "1"));
    }
}
