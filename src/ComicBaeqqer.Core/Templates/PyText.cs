using System.Globalization;
using System.Text;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Templates;

/// <summary>Python string semantics needed by the template language (str.split, upper, capitalize, swapcase, title, sorting by code point).</summary>
internal static class PyText
{
    /// <summary>Characters stripped from the start of literal text after an empty value (spec 07 §1.7 step 1).</summary>
    public const string LeadingCleanupChars = "-_)}]#";

    /// <summary>Comparer by code point (Python ordering, not UTF-16 unit order).</summary>
    public static IComparer<string> CodePointComparer { get; } = Comparer<string>.Create(CompareCodePoints);

    /// <summary>Python <c>str.isspace()</c> for one code point.</summary>
    public static bool IsSpace(int cp) =>
        cp is (>= 0x09 and <= 0x0D) or (>= 0x1C and <= 0x20) or 0x85 or 0xA0 or 0x1680 or (>= 0x2000 and <= 0x200A) or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000;

    /// <summary>Python <c>str.split()</c> (no arguments).</summary>
    public static List<string> SplitWhitespace(string text)
    {
        var parts = new List<string>();
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (IsSpace(text[i]))
            {
                if (start >= 0)
                {
                    parts.Add(text[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0)
        {
            parts.Add(text[start..]);
        }

        return parts;
    }

    /// <summary>Python <c>str.strip()</c>.</summary>
    public static string Strip(string text)
    {
        var s = 0;
        var e = text.Length;
        while (s < e && IsSpace(text[s]))
        {
            s++;
        }

        while (e > s && IsSpace(text[e - 1]))
        {
            e--;
        }

        return text[s..e];
    }

    /// <summary>Smart cleanup helper <c>rstrip</c> (spec 07 §1.7.5): strips trailing Po/Ps/Pd/Zl/Zp/Zs characters.</summary>
    public static string RStripPunctuation(string text)
    {
        var end = text.Length;
        while (end > 0)
        {
            int len;
            UnicodeCategory cat;
            if (end >= 2 && char.IsLowSurrogate(text[end - 1]) && char.IsHighSurrogate(text[end - 2]))
            {
                len = 2;
                cat = CharUnicodeInfo.GetUnicodeCategory(text, end - 2);
            }
            else
            {
                len = 1;
                cat = CharUnicodeInfo.GetUnicodeCategory(text[end - 1]);
            }

            if (cat is UnicodeCategory.OtherPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.DashPunctuation
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator)
            {
                end -= len;
            }
            else
            {
                break;
            }
        }

        return text[..end];
    }

    /// <summary>Smart cleanup helper <c>strip_internal</c> (spec 07 §1.7.6): every whitespace run collapses to its LAST character.</summary>
    public static string StripInternal(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (IsSpace(text[i]) && i + 1 < text.Length && IsSpace(text[i + 1]))
            {
                continue;
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }

    /// <summary>Python <c>" ".join(text.split())</c>.</summary>
    public static string CollapseWhitespace(string text) => string.Join(' ', SplitWhitespace(text));

    /// <summary>Python <c>str.upper()</c> (full mapping for sharp s and ligatures).</summary>
    public static string Upper(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes())
        {
            sb.Append(SpecialUpper(r));
        }

        return sb.ToString();
    }

    /// <summary>Python <c>str.lower()</c>.</summary>
    public static string Lower(string s)
    {
        var runes = s.EnumerateRunes().ToArray();
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < runes.Length; i++)
        {
            var r = runes[i];
            if (r.Value == 0x0130)
            {
                sb.Append("i̇");
            }
            else if (r.Value == 0x03A3)
            {
                var prevCased = i > 0 && IsCased(runes[i - 1]);
                var nextCased = i + 1 < runes.Length && IsCased(runes[i + 1]);
                sb.Append(prevCased && !nextCased ? 'ς' : 'σ');
            }
            else
            {
                sb.Append(Rune.ToLowerInvariant(r).ToString());
            }
        }

        return sb.ToString();
    }

    /// <summary>Python <c>str.capitalize()</c>: first character title case, the rest lower case.</summary>
    public static string Capitalize(string s)
    {
        if (s.Length == 0)
        {
            return s;
        }

        var first = Rune.GetRuneAt(s, 0);
        return ToTitle(first) + Lower(s[first.Utf16SequenceLength..]);
    }

    /// <summary>Python <c>str.swapcase()</c>.</summary>
    public static string SwapCase(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(r);
            if (cat == UnicodeCategory.LowercaseLetter)
            {
                sb.Append(SpecialUpper(r));
            }
            else if (cat is UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter)
            {
                sb.Append(Lower(r.ToString()));
            }
            else
            {
                sb.Append(r.ToString());
            }
        }

        return sb.ToString();
    }

    /// <summary>Python <c>str.title()</c> (apostrophes and digits are not cased: "they're 1st" -> "They'Re 1St").</summary>
    public static string Title(string s)
    {
        var sb = new StringBuilder(s.Length);
        var prevCased = false;
        foreach (var r in s.EnumerateRunes())
        {
            var cased = IsCased(r);
            if (cased)
            {
                sb.Append(prevCased ? Lower(r.ToString()) : ToTitle(r));
            }
            else
            {
                sb.Append(r.ToString());
            }

            prevCased = cased;
        }

        return sb.ToString();
    }

    /// <summary>Compares strings by code point.</summary>
    public static int CompareCodePoints(string a, string b)
    {
        var ia = 0;
        var ib = 0;
        while (ia < a.Length && ib < b.Length)
        {
            var ca = CodePointAt(a, ia, out var la);
            var cb = CodePointAt(b, ib, out var lb);
            if (ca != cb)
            {
                return ca < cb ? -1 : 1;
            }

            ia += la;
            ib += lb;
        }

        return (a.Length - ia).CompareTo(b.Length - ib);
    }

    /// <summary>Number of code points.</summary>
    public static int CodePointCount(string s)
    {
        var n = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
            }

            n++;
        }

        return n;
    }

    /// <summary>Python <c>str.casefold()</c>.</summary>
    public static string Fold(string s) => UnicodeText.CaseFold(s);

    private static int CodePointAt(string s, int index, out int length)
    {
        if (char.IsHighSurrogate(s[index]) && index + 1 < s.Length && char.IsLowSurrogate(s[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(s[index], s[index + 1]);
        }

        length = 1;
        return s[index];
    }

    private static bool IsCased(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter;

    private static string SpecialUpper(Rune r) => r.Value switch
    {
        0x00DF => "SS",
        0x0149 => "ʼN",
        0xFB00 => "FF",
        0xFB01 => "FI",
        0xFB02 => "FL",
        0xFB03 => "FFI",
        0xFB04 => "FFL",
        0xFB05 or 0xFB06 => "ST",
        _ => Rune.ToUpperInvariant(r).ToString(),
    };

    private static string ToTitle(Rune r) => r.Value switch
    {
        0x00DF => "Ss",
        0x01C4 or 0x01C5 or 0x01C6 => "ǅ",
        0x01C7 or 0x01C8 or 0x01C9 => "ǈ",
        0x01CA or 0x01CB or 0x01CC => "ǋ",
        0x01F1 or 0x01F2 or 0x01F3 => "ǲ",
        0xFB00 => "Ff",
        0xFB01 => "Fi",
        0xFB02 => "Fl",
        0xFB03 => "Ffi",
        0xFB04 => "Ffl",
        0xFB05 or 0xFB06 => "St",
        _ => Rune.ToUpperInvariant(r).ToString(),
    };
}
