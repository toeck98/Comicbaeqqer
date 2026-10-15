using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// The ONE deterministic natural sort used for archive page order, file lists and CLI-like file expansion - identical on
/// every OS (fixes SRC-19/U-12; spec 02 §1.4 "Port specification", spec 03 §4.12). Components are split on '/' and '\',
/// the last component into stem + up to two short extensions; components compared with a chunked, case-insensitive,
/// numeric-aware compare that reproduces the Windows Explorer order (<c>StrCmpLogicalW</c>): punctuation before digits before
/// letters, digit runs by value (more leading zeros first), accents and the "soft" characters '-' and apostrophe only break ties;
/// final tie-breaker ordinal. Total and stable. Vectors: utils-os-sorted.json, archives-natural-sort-*.json.
/// Module core-metadata (text utils). Keep stable once released: ComicInfo <c>Page/@Image</c> depends on it.
/// </summary>
public sealed class NaturalPathComparer : IComparer<string>
{
    // Windows sort order of ASCII punctuation (space first, math symbols last); '-' and '\'' are "soft" (ignorable) characters.
    private const string PunctuationOrder = " !\"#$%&()*,./:;?@[\\]^_`{|}~+<=>";
    private const int MaxExtensionLength = 5;
    private const int MaxExtensions = 2;

    /// <summary>Shared instance.</summary>
    public static readonly NaturalPathComparer Instance = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var c = CompareNatural(x, y);
        return c != 0 ? c : Math.Sign(string.CompareOrdinal(x, y));
    }

    /// <summary>
    /// Natural comparison WITHOUT the final ordinal tie-breaker: returns 0 for strings that differ only in case
    /// ("a" / "A") or in invisible characters. Used by the vectors; <see cref="Compare"/> adds the ordinal tie-breaker.
    /// </summary>
    public static int CompareNatural(string? x, string? y)
    {
        var cx = SplitComponents(x ?? "");
        var cy = SplitComponents(y ?? "");
        var n = Math.Min(cx.Count, cy.Count);
        for (var i = 0; i < n; i++)
        {
            var c = CompareComponent(cx[i], cy[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return cx.Count.CompareTo(cy.Count);
    }

    // Directory parts, then the stem, then up to two short extensions (".tar.gz"); python os.path.splitext semantics (leading dots are no extension).
    private static List<string> SplitComponents(string path)
    {
        var parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count == 0)
        {
            return parts;
        }

        var last = parts[^1];
        parts.RemoveAt(parts.Count - 1);
        var exts = new List<string>(MaxExtensions);
        while (exts.Count < MaxExtensions)
        {
            var dot = ExtensionIndex(last);
            if (dot < 0 || last.Length - dot > MaxExtensionLength)
            {
                break;
            }

            exts.Insert(0, last[dot..]);
            last = last[..dot];
        }

        parts.Add(last);
        parts.AddRange(exts);
        return parts;
    }

    private static int ExtensionIndex(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0)
        {
            return -1;
        }

        for (var i = 0; i < dot; i++)
        {
            if (name[i] != '.')
            {
                return dot;
            }
        }

        return -1;
    }

    private enum Kind
    {
        Punctuation = 0,
        Digits = 1,
        Letter = 2,
    }

    private sealed class Token
    {
        public Kind Kind;
        public int Weight;          // punctuation rank or upper-cased base letter
        public string Digits = "";  // digit run without leading zeros ("0" for zero)
        public int Zeros;           // leading zeros of the digit run
        public string Marks = "";   // combining marks following a letter
        public string Soft = "";    // soft characters ('-', apostrophe, dashes) directly before this token
    }

    private static int CompareComponent(string a, string b)
    {
        var ta = Tokenize(a, out var trailA);
        var tb = Tokenize(b, out var trailB);
        var n = Math.Min(ta.Count, tb.Count);
        for (var i = 0; i < n; i++)
        {
            var c = ComparePrimary(ta[i], tb[i]);
            if (c != 0)
            {
                return c;
            }
        }

        if (ta.Count != tb.Count)
        {
            return ta.Count.CompareTo(tb.Count);
        }

        // Secondary: accents, then soft characters.
        for (var i = 0; i < n; i++)
        {
            var c = Math.Sign(string.CompareOrdinal(ta[i].Marks, tb[i].Marks));
            if (c != 0)
            {
                return c;
            }
        }

        for (var i = 0; i < n; i++)
        {
            var c = Math.Sign(string.CompareOrdinal(ta[i].Soft, tb[i].Soft));
            if (c != 0)
            {
                return c;
            }
        }

        return Math.Sign(string.CompareOrdinal(trailA, trailB));
    }

    private static int ComparePrimary(Token a, Token b)
    {
        if (a.Kind != b.Kind)
        {
            return a.Kind.CompareTo(b.Kind);
        }

        if (a.Kind == Kind.Digits)
        {
            if (a.Digits.Length != b.Digits.Length)
            {
                return a.Digits.Length.CompareTo(b.Digits.Length);
            }

            var c = Math.Sign(string.CompareOrdinal(a.Digits, b.Digits));
            return c != 0 ? c : b.Zeros.CompareTo(a.Zeros); // more leading zeros sort first
        }

        return a.Weight.CompareTo(b.Weight);
    }

    private static bool IsSoft(Rune r) =>
        r.Value is '-' or '\'' or 0x2019 or 0x2018 or 0x02BC || Rune.GetUnicodeCategory(r) == UnicodeCategory.DashPunctuation;

    private static List<Token> Tokenize(string text, out string trailing)
    {
        string norm;
        try
        {
            norm = text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            norm = text;
        }

        var tokens = new List<Token>(norm.Length);
        var soft = new StringBuilder();
        var runes = norm.EnumerateRunes().ToArray();
        for (var i = 0; i < runes.Length; i++)
        {
            var r = runes[i];
            var cat = Rune.GetUnicodeCategory(r);
            if (cat == UnicodeCategory.Format)
            {
                continue; // soft hyphen, zero width characters: invisible
            }

            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
            {
                if (tokens.Count > 0 && tokens[^1].Kind == Kind.Letter)
                {
                    tokens[^1].Marks += r.ToString();
                }

                continue;
            }

            if (IsSoft(r))
            {
                soft.Append(r.ToString());
                continue;
            }

            var token = new Token { Soft = soft.ToString() };
            soft.Clear();
            if (cat == UnicodeCategory.DecimalDigitNumber)
            {
                var digits = new StringBuilder();
                digits.Append((char)('0' + (int)Rune.GetNumericValue(r)));
                while (i + 1 < runes.Length && Rune.GetUnicodeCategory(runes[i + 1]) == UnicodeCategory.DecimalDigitNumber)
                {
                    i++;
                    digits.Append((char)('0' + (int)Rune.GetNumericValue(runes[i])));
                }

                var all = digits.ToString();
                var stripped = all.TrimStart('0');
                token.Kind = Kind.Digits;
                token.Zeros = all.Length - stripped.Length;
                token.Digits = stripped.Length == 0 ? "0" : stripped;
            }
            else if (Rune.IsLetter(r))
            {
                token.Kind = Kind.Letter;
                token.Weight = Rune.ToUpperInvariant(r).Value;
            }
            else
            {
                token.Kind = Kind.Punctuation;
                var idx = r.Value < 128 ? PunctuationOrder.IndexOf((char)r.Value) : -1;
                token.Weight = idx >= 0 ? idx : 1000 + r.Value;
            }

            tokens.Add(token);
        }

        trailing = soft.ToString();
        return tokens;
    }
}
