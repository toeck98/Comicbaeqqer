using System.Globalization;
using System.Text.Json;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Tests.Text;

/// <summary>TextUtil.Xlate* (legacy, vectors) and StrictNumbers (SRC-16, B-18..B-20), core-metadata P1.</summary>
public sealed class NumberParsingTests
{
    // Vector inputs of type int/float become their invariant text; bool, negative numbers and NaN/Infinity cannot be expressed as string input.
    private static bool TryInput(JsonElement e, out string? text)
    {
        text = null;
        switch (e.GetProperty("inputType").GetString())
        {
            case "NoneType":
                return true;
            case "str":
                text = e.GetProperty("input").GetString();
                return true;
            case "int" or "float" when e.GetProperty("input").ValueKind == JsonValueKind.Number:
                var d = e.GetProperty("input").GetDouble();
                if (d < 0)
                {
                    return false;
                }

                text = d.ToString("R", CultureInfo.InvariantCulture);
                return true;
            default:
                return false;
        }
    }

    [Fact]
    public void XlateFloat_Vectors()
    {
        using var doc = TestData.ReadJson("utils-xlate-float.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!TryInput(e, out var text))
            {
                continue;
            }

            var exp = e.GetProperty("expected");
            double? expected = exp.ValueKind == JsonValueKind.Null ? null : exp.GetDouble();
            Assert.True(expected == TextUtil.XlateFloat(text), $"'{text}' expected {expected} got {TextUtil.XlateFloat(text)}");
            n++;
        }

        Assert.True(n >= 20);
    }

    [Fact]
    public void XlateInt_Vectors()
    {
        using var doc = TestData.ReadJson("utils-xlate-int.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var exp = e.GetProperty("expected");
            if (exp.ValueKind == JsonValueKind.String || !TryInput(e, out var text))
            {
                continue; // 99999999999999999999 is a Python bigint (documented below)
            }

            int? expected = exp.ValueKind == JsonValueKind.Null ? null : exp.GetInt32();
            Assert.True(expected == TextUtil.XlateInt(text), $"'{text}' expected {expected} got {TextUtil.XlateInt(text)}");
            n++;
        }

        Assert.True(n >= 25);
    }

    [Fact]
    public void Xlate_Vectors()
    {
        using var doc = TestData.ReadJson("utils-xlate.json");
        var n = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.GetProperty("inputType").GetString() is not ("str" or "NoneType"))
            {
                continue;
            }

            var exp = e.GetProperty("expected");
            Assert.Equal(exp.ValueKind == JsonValueKind.Null ? null : exp.GetString(), TextUtil.Xlate(e.GetProperty("input").GetString()));
            n++;
        }

        Assert.True(n >= 8);
    }

    [Fact]
    public void XlateInt_OutOfRangeAndHuge_ReturnNull()
    {
        Assert.Null(TextUtil.XlateInt("99999999999999999999"));
        Assert.Null(TextUtil.XlateInt("2147483648"));
        Assert.Equal(int.MaxValue, TextUtil.XlateInt("2147483647"));
        Assert.Null(TextUtil.XlateInt(new string('9', 400))); // double overflow
    }

    [Fact]
    public void XlateFloat_IsCultureInvariant()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(9.3, TextUtil.XlateFloat("9.3"));
            Assert.Equal(15, TextUtil.XlateFloat("1,5"));
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData(" 12 ", 12)]
    [InlineData("12.0", 12)]
    [InlineData("12.00", 12)]
    [InlineData("+7", 7)]
    [InlineData("0", 0)]
    [InlineData("007", 7)]
    [InlineData("-0", 0)]
    [InlineData("-1", null)]
    [InlineData("-5", null)]
    [InlineData("12.5", null)]
    [InlineData("1,5", null)]
    [InlineData("1e5", null)]
    [InlineData("1/2", null)]
    [InlineData("12 issues", null)]
    [InlineData("١٢", null)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("2147483648", null)]
    [InlineData("99999999999999999999", null)]
    [InlineData(".5", null)]
    [InlineData(".", null)]
    [InlineData("-", null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void ParseOptionalInt_B18(string? text, int? expected) => Assert.Equal(expected, StrictNumbers.ParseOptionalInt(text));

    [Theory]
    [InlineData("4", "4")]
    [InlineData("4.5", "4.5")]
    [InlineData("4,5", "4.5")]
    [InlineData(" 3.5 ", "3.5")]
    [InlineData("0", "0")]
    [InlineData("5", "5")]
    [InlineData("5.0", "5")]
    [InlineData("3.75", "3.8")]
    [InlineData("4.25", "4.3")]
    [InlineData("45", null)]
    [InlineData("5.1", null)]
    [InlineData("-1", null)]
    [InlineData("1,2,3", null)]
    [InlineData("1,234.5", null)]
    [InlineData("abc", null)]
    [InlineData("3.75/5", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseRating_B19(string? text, string? expected)
    {
        var actual = StrictNumbers.ParseRating(text);
        Assert.Equal(expected is null ? null : decimal.Parse(expected, CultureInfo.InvariantCulture), actual);
    }

    [Fact]
    public void ParseRating_AndFormatRating_AreCultureInvariant()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(3.5m, StrictNumbers.ParseRating("3.5"));
            Assert.Equal("3.5", StrictNumbers.FormatRating(3.5m));
            Assert.Equal("4", StrictNumbers.FormatRating(4m));
            Assert.Equal("4", StrictNumbers.FormatRating(4.0m));
            Assert.Equal("3.8", StrictNumbers.FormatRating(3.75m));
            Assert.Equal("0", StrictNumbers.FormatRating(0m));
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Theory]
    [InlineData("Yes", true)]
    [InlineData("yes", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("1", true)]
    [InlineData("No", false)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData("Unknown", null)]
    [InlineData("", null)]
    [InlineData("maybe", null)]
    [InlineData(null, null)]
    public void ParseYesNo_B20(string? text, bool? expected) => Assert.Equal(expected, StrictNumbers.ParseYesNo(text));
}
