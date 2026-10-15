using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.FilenameParsing;

/// <summary>
/// Replacement for the Python <c>text2digits</c> package on single lexer tokens (spec 04 §3.18): number words to digits,
/// everything else unchanged. Stateless.
/// </summary>
internal static class NumberWords
{
    private static readonly Dictionary<string, long> Cardinals = BuildCardinals();
    private static readonly Dictionary<string, long> Ordinals = BuildOrdinals();

    /// <summary>Converts a single word; <paramref name="addOrdinalEnding"/> adds st/nd/rd/th to ordinal words.</summary>
    public static string Convert(string word, bool addOrdinalEnding)
    {
        if (string.IsNullOrEmpty(word))
        {
            return word;
        }

        var key = word.ToLowerInvariant();
        if (Cardinals.TryGetValue(key, out var n))
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        if (Ordinals.TryGetValue(key, out n))
        {
            var text = n.ToString(CultureInfo.InvariantCulture);
            return addOrdinalEnding ? text + Ending(n) : text;
        }

        return word;
    }

    /// <summary>Python <c>str.isnumeric()</c>: non-empty and every code point has a Unicode numeric value.</summary>
    public static bool IsNumeric(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            if (CharUnicodeInfo.GetNumericValue(rune.ToString(), 0) < 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when <see cref="Convert"/> turns the word into something numeric (<c>t2d.convert(w).isnumeric()</c>).</summary>
    public static bool IsNumberWord(string word) => IsNumeric(Convert(word, false));

    /// <summary>
    /// Python <c>str(int(s))</c> for a plain decimal integer (any Unicode Nd digits, no sign/space/separators, FN-06);
    /// null when <paramref name="text"/> is not such a string. Big values are supported (leading zeros removed).
    /// </summary>
    public static string? IntToString(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var s = rune.ToString();
            if (CharUnicodeInfo.GetUnicodeCategory(s, 0) != UnicodeCategory.DecimalDigitNumber)
            {
                return null;
            }

            sb.Append((char)('0' + CharUnicodeInfo.GetDecimalDigitValue(s, 0)));
        }

        var digits = sb.ToString().TrimStart('0');
        return digits.Length == 0 ? "0" : digits;
    }

    private static string Ending(long n)
    {
        var mod100 = n % 100;
        if (mod100 is >= 11 and <= 13)
        {
            return "th";
        }

        return (n % 10) switch
        {
            1 => "st",
            2 => "nd",
            3 => "rd",
            _ => "th",
        };
    }

    private static Dictionary<string, long> BuildCardinals()
    {
        var d = new Dictionary<string, long>(StringComparer.Ordinal);
        string[] small =
        [
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
            "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
        ];
        for (var i = 0; i < small.Length; i++)
        {
            d[small[i]] = i;
        }

        string[] tens = ["twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
        for (var i = 0; i < tens.Length; i++)
        {
            d[tens[i]] = (i + 2) * 10L;
        }

        d["hundred"] = 100;
        d["thousand"] = 1_000;
        d["million"] = 1_000_000;
        d["billion"] = 1_000_000_000;
        d["trillion"] = 1_000_000_000_000;
        return d;
    }

    private static Dictionary<string, long> BuildOrdinals()
    {
        var d = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["first"] = 1,
            ["second"] = 2,
            ["third"] = 3,
            ["fourth"] = 4,
            ["fifth"] = 5,
            ["sixth"] = 6,
            ["seventh"] = 7,
            ["eighth"] = 8,
            ["ninth"] = 9,
            ["tenth"] = 10,
            ["eleventh"] = 11,
            ["twelfth"] = 12,
            ["thirteenth"] = 13,
            ["fourteenth"] = 14,
            ["fifteenth"] = 15,
            ["sixteenth"] = 16,
            ["seventeenth"] = 17,
            ["eighteenth"] = 18,
            ["nineteenth"] = 19,
            ["twentieth"] = 20,
            ["thirtieth"] = 30,
            ["fortieth"] = 40,
            ["fiftieth"] = 50,
            ["sixtieth"] = 60,
            ["seventieth"] = 70,
            ["eightieth"] = 80,
            ["ninetieth"] = 90,
            ["hundredth"] = 100,
            ["thousandth"] = 1_000,
            ["millionth"] = 1_000_000,
        };
        return d;
    }
}
