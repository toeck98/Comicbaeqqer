using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Issue "number" parser/formatter (Python <c>comicapi/issuestring.py</c>, docs/spec/02-utils-issuestring-publishers.md §3).
/// Splits text such as "12", "12.1", "-1", "5AU", "A22½" into <see cref="Prefix"/> (leading letters), <see cref="Num"/>
/// and <see cref="Suffix"/>. TOTAL: the constructor never throws (fixes U-21/SRC-17 crashes for "-", "+", ".", "A-").
/// Formatting uses the original digit text so long numbers/fractions are lossless (U-22).
/// Vectors: utils-issuestring.json, spec 02 §3.5. Module core-metadata.
/// </summary>
public sealed class IssueString
{
    // Original digit text of the numeric part (lossless formatting, U-22): ASCII digits, leading zeros of the integer part
    // and trailing zeros of the fraction already stripped.
    private string _intDigits = "0";
    private string _fracDigits = "";
    private bool _negative;

    /// <summary>Parses <paramref name="text"/> (null or "" yields an empty issue string). Algorithm spec 02 §3.1/§3.2 on code points; only Unicode Nd digits count as digits.</summary>
    public IssueString(string? text)
    {
        Original = text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // 3.1: prefix = leading letters. Quirk kept: if EVERY character is a letter the last one is excluded from the prefix.
        var idx = 0;
        var lastStart = 0;
        var allLetters = true;
        while (idx < text.Length)
        {
            Rune.DecodeFromUtf16(text.AsSpan(idx), out var rune, out var len);
            if (!Rune.IsLetter(rune))
            {
                allLetters = false;
                break;
            }

            lastStart = idx;
            idx += len;
        }

        if (allLetters)
        {
            idx = lastStart;
        }

        Prefix = text[..idx];
        ParseNumber(text[idx..]);
    }

    /// <summary>The input text.</summary>
    public string? Original { get; }

    /// <summary>Leading letters (note the all-letters quirk: "ABC" -> prefix "AB", suffix "C", spec 02 §3.1).</summary>
    public string Prefix { get; private set; } = "";

    /// <summary>Numeric part (sign included) or null.</summary>
    public double? Num { get; private set; }

    /// <summary>Rest after the number.</summary>
    public string Suffix { get; private set; } = "";

    private static bool IsDigitAt(string s, int index, out int len, out int value)
    {
        Rune.DecodeFromUtf16(s.AsSpan(index), out var rune, out len);
        if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber)
        {
            value = (int)Rune.GetNumericValue(rune);
            return true;
        }

        value = 0;
        return false;
    }

    // Spec 02 §3.2 get_number, made total (never throws, no crash for "-", "+", "." etc.).
    private void ParseNumber(string text)
    {
        var start = text[0] is '-' or '+' ? 1 : 0;
        if (start >= text.Length)
        {
            Suffix = text; // lone sign: Python raises IndexError (U-21)
            return;
        }

        var startsNumeric = text[start] == '.' || IsDigitAt(text, start, out _, out _);
        if (!startsNumeric)
        {
            Suffix = text;
            return;
        }

        var decimalCount = 0;
        var idx = start;
        var intDigits = new StringBuilder();
        var fracDigits = new StringBuilder();
        var seenDot = false;
        while (idx < text.Length)
        {
            if (text[idx] == '.')
            {
                decimalCount++;
                if (decimalCount > 1)
                {
                    break;
                }

                seenDot = true;
                idx++;
            }
            else if (IsDigitAt(text, idx, out var len, out var value))
            {
                (seenDot ? fracDigits : intDigits).Append((char)('0' + value));
                idx += len;
            }
            else
            {
                break;
            }
        }

        // A trailing "." belongs to the suffix, but only if something follows it.
        if (text[idx - 1] == '.' && text.Length != idx)
        {
            idx--;
        }

        // A sign without digits after it belongs to the suffix.
        if (idx == 1 && start == 1)
        {
            idx = 0;
        }

        if (idx == 0 || (intDigits.Length == 0 && fracDigits.Length == 0))
        {
            // Nothing numeric left ("-.", ".", ".A"): everything is suffix (Python raised ValueError or lost the dot).
            Suffix = text;
            return;
        }

        _negative = text[0] == '-';
        var ints = intDigits.ToString().TrimStart('0');
        _intDigits = ints.Length == 0 ? "0" : ints;
        _fracDigits = fracDigits.ToString().TrimEnd('0');
        var numText = (_negative ? "-" : "") + _intDigits + (_fracDigits.Length > 0 ? "." + _fracDigits : "");
        Num = double.Parse(numText, NumberStyles.Float, CultureInfo.InvariantCulture);
        Suffix = text[idx..];
    }

    /// <summary>
    /// Formats with the integer part zero-padded to <paramref name="pad"/> digits (spec 02 §3.3): "1" pad 3 -> "001",
    /// "0.5" -> "000.5", "-1" -> "-001", "001" -> "1", "1.10" -> "1.1", ".5" -> "0.5". Invariant culture.
    /// </summary>
    public string AsString(int pad = 0)
    {
        if (Num is null)
        {
            return Prefix + Suffix;
        }

        var sb = new StringBuilder(Prefix.Length + Suffix.Length + _intDigits.Length + _fracDigits.Length + 4);
        sb.Append(Prefix);
        var isZero = _intDigits == "0" && _fracDigits.Length == 0;
        if (_negative && !isZero)
        {
            sb.Append('-');
        }

        if (pad > _intDigits.Length)
        {
            sb.Append('0', pad - _intDigits.Length);
        }

        sb.Append(_intDigits);
        if (_fracDigits.Length > 0)
        {
            sb.Append('.').Append(_fracDigits);
        }

        return sb.Append(Suffix).ToString();
    }

    /// <summary>
    /// Numeric value incl. a single vulgar-fraction suffix ("1½" -> 1.5, "½" -> 0.5); null when there is no number.
    /// Fix U-23: "-1½" -> -1.5 (sign applied to the fraction). Superscript/subscript/circled digits are not fractions (never added).
    /// </summary>
    public double? AsFloat()
    {
        if (TryGetSuffixNumericValue(out var extra))
        {
            if (Num is null)
            {
                return extra;
            }

            return _negative ? Num.Value - extra : Num.Value + extra;
        }

        return Num;
    }

    private bool TryGetSuffixNumericValue(out double value)
    {
        value = 0;
        if (Suffix.Length is 0 or > 2)
        {
            return false;
        }

        Rune.DecodeFromUtf16(Suffix.AsSpan(), out var rune, out var len);
        if (len != Suffix.Length)
        {
            return false; // more than one code point
        }

        var numeric = Rune.GetNumericValue(rune);
        if (numeric < 0)
        {
            return false;
        }

        // "²", "₃", "①" are digits in disguise (NFKD gives an ASCII digit): not fractions.
        var decomposed = rune.ToString().Normalize(NormalizationForm.FormKD);
        if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber || (decomposed.Length == 1 && char.IsAsciiDigit(decomposed[0])))
        {
            return false;
        }

        value = numeric;
        return true;
    }

    /// <summary>Normalises an issue string: <c>new IssueString(text).AsString()</c>, null/blank -> null.</summary>
    public static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : new IssueString(text.Trim()).AsString();

    /// <inheritdoc />
    public override string ToString() => AsString();
}

/// <summary>
/// Natural issue-number order (#475, spec 09 §2.3): by <c>IssueString.AsFloat() ?? 0</c> (issue strings without a number sort as 0).
/// Equal keys compare equal, so use a stable sort (<c>OrderBy</c>) to keep the API order (vector gui-dialogs-issue-sort.json).
/// Used by every issue list (issue selection dialog sort). Module core-metadata.
/// </summary>
public sealed class IssueNumberComparer : IComparer<string?>
{
    /// <summary>Shared instance.</summary>
    public static readonly IssueNumberComparer Instance = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y) => SortKey(x).CompareTo(SortKey(y));

    private static double SortKey(string? text)
    {
        var key = new IssueString(text).AsFloat() ?? 0;
        return double.IsNaN(key) ? 0 : key;
    }
}
