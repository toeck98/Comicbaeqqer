using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// Title sanitising and matching used by search, identification and the series ranking (module core-metadata).
/// </summary>
public static class TitleText
{
    /// <summary>Stop words removed by <see cref="RemoveArticles"/> (spec 02 §1.20, verbatim).</summary>
    public static readonly IReadOnlySet<string> Articles = new HashSet<string>(StringComparer.Ordinal)
    {
        "&", "a", "am", "an", "and", "as", "at", "be", "but", "by", "for", "if", "is", "issue", "it", "it's", "its",
        "itself", "of", "or", "so", "the", "with",
    };

    /// <summary>
    /// Python <c>sanitize_title(text, basic)</c> (spec 02 §1.21; vectors utils-sanitize-title.json): NFKD + casefold,
    /// remove ' and "; non-basic additionally keeps only categories L/Z/N/P (per code point), replaces P by '-', removes
    /// articles and strips. Fix U-10 (typographic quotes) is deliberately NOT applied: the result is also the query string
    /// sent to the sources and must stay identical to the original.
    /// </summary>
    public static string SanitizeTitle(string text, bool basic = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string normalized;
        try
        {
            normalized = text.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            // Lone surrogates make Normalize throw; keep the text as is rather than failing a search.
            normalized = text;
        }

        var folded = UnicodeText.CaseFold(normalized).Replace("'", "", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal);
        if (basic)
        {
            return folded;
        }

        var sb = new StringBuilder(folded.Length);
        foreach (var rune in folded.EnumerateRunes())
        {
            switch (CharUnicodeInfo.GetUnicodeCategory(rune.Value))
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.SpaceSeparator:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.OtherNumber:
                    sb.Append(rune.ToString());
                    break;
                case UnicodeCategory.ConnectorPunctuation:
                case UnicodeCategory.DashPunctuation:
                case UnicodeCategory.OpenPunctuation:
                case UnicodeCategory.ClosePunctuation:
                case UnicodeCategory.InitialQuotePunctuation:
                case UnicodeCategory.FinalQuotePunctuation:
                case UnicodeCategory.OtherPunctuation:
                    sb.Append('-');
                    break;
                default:
                    // M*, S*, C*: dropped (accents after NFKD, symbols, controls incl. tab/newline - U-11 kept for parity).
                    break;
            }
        }

        return RemoveArticles(sb.ToString()).Trim();
    }

    /// <summary>Removes whole-word stop words after casefolding and collapses whitespace (spec 02 §1.20; vectors utils-remove-articles.json).</summary>
    public static string RemoveArticles(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var words = UnicodeText.CaseFold(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Where(w => !Articles.Contains(w)));
    }

    /// <summary>
    /// <c>SequenceMatcher(SanitizeTitle(search), SanitizeTitle(record)).Ratio() &gt;= threshold/100.0</c> (spec 02 §1.22).
    /// Fix U-14: two titles that sanitise to "" only match if the raw titles are equal ignoring case.
    /// </summary>
    public static bool TitlesMatch(string searchTitle, string recordTitle, int threshold = 90)
    {
        searchTitle ??= "";
        recordTitle ??= "";
        var a = SanitizeTitle(searchTitle);
        var b = SanitizeTitle(recordTitle);
        if (a.Length == 0 && b.Length == 0)
        {
            // U-14: "It" vs "The" (only stop words) must not match each other.
            return string.Equals(searchTitle.Trim(), recordTitle.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        var thresh = threshold / 100.0;
        var s = new SequenceMatcher(a, b);
        if (s.RealQuickRatio() < thresh || s.QuickRatio() < thresh)
        {
            return false;
        }

        return s.Ratio() >= thresh;
    }
}

/// <summary>
/// Port of Python 3.13 <c>difflib.SequenceMatcher</c> with <c>isjunk=None, autojunk=True</c> over Unicode CODE POINTS
/// (spec 02 §1.22.1). Vectors: gui-dialogs-sequencematcher-ratio.json. Module core-metadata.
/// </summary>
public sealed class SequenceMatcher
{
    private readonly int[] _a;
    private readonly int[] _b;
    private readonly Dictionary<int, List<int>> _b2j = [];
    private List<(int A, int B, int Size)>? _blocks;

    /// <summary>Prepares the matcher ("chain b" incl. the popular-element rule for len(b) &gt;= 200).</summary>
    public SequenceMatcher(string a, string b)
    {
        A = a ?? "";
        B = b ?? "";
        _a = ToCodePoints(A);
        _b = ToCodePoints(B);
        for (var i = 0; i < _b.Length; i++)
        {
            if (!_b2j.TryGetValue(_b[i], out var list))
            {
                list = [];
                _b2j[_b[i]] = list;
            }

            list.Add(i);
        }

        if (_b.Length >= 200)
        {
            var ntest = (_b.Length / 100) + 1;
            foreach (var popular in _b2j.Where(kv => kv.Value.Count > ntest).Select(kv => kv.Key).ToList())
            {
                _b2j.Remove(popular);
            }
        }
    }

    /// <summary>First sequence.</summary>
    public string A { get; }

    /// <summary>Second sequence.</summary>
    public string B { get; }

    /// <summary><c>2.0 * matches / (len(a)+len(b))</c>, 1.0 when both empty.</summary>
    public double Ratio()
    {
        var matches = GetMatchingBlocks().Sum(x => x.Size);
        return Calc(matches, _a.Length + _b.Length);
    }

    /// <summary>Upper bound of <see cref="Ratio"/> from the multiset intersection.</summary>
    public double QuickRatio()
    {
        var avail = new Dictionary<int, int>();
        foreach (var e in _b)
        {
            avail[e] = avail.GetValueOrDefault(e) + 1;
        }

        var matches = 0;
        foreach (var e in _a)
        {
            var n = avail.GetValueOrDefault(e);
            avail[e] = n - 1;
            if (n > 0)
            {
                matches++;
            }
        }

        return Calc(matches, _a.Length + _b.Length);
    }

    /// <summary><c>2.0 * min(la, lb) / (la + lb)</c>, 1.0 when both empty.</summary>
    public double RealQuickRatio() => Calc(Math.Min(_a.Length, _b.Length), _a.Length + _b.Length);

    /// <summary>Matching blocks (i, j, size) incl. the final sentinel (la, lb, 0).</summary>
    public IReadOnlyList<(int A, int B, int Size)> GetMatchingBlocks()
    {
        if (_blocks is not null)
        {
            return _blocks;
        }

        var la = _a.Length;
        var lb = _b.Length;
        var queue = new Stack<(int Alo, int Ahi, int Blo, int Bhi)>();
        queue.Push((0, la, 0, lb));
        var found = new List<(int A, int B, int Size)>();
        while (queue.Count > 0)
        {
            var (alo, ahi, blo, bhi) = queue.Pop();
            var (i, j, k) = FindLongestMatch(alo, ahi, blo, bhi);
            if (k > 0)
            {
                found.Add((i, j, k));
                if (alo < i && blo < j)
                {
                    queue.Push((alo, i, blo, j));
                }

                if (i + k < ahi && j + k < bhi)
                {
                    queue.Push((i + k, ahi, j + k, bhi));
                }
            }
        }

        found.Sort((x, y) => x.A != y.A ? x.A.CompareTo(y.A) : x.B != y.B ? x.B.CompareTo(y.B) : x.Size.CompareTo(y.Size));
        var result = new List<(int A, int B, int Size)>();
        int i1 = 0, j1 = 0, k1 = 0;
        foreach (var (i2, j2, k2) in found)
        {
            if (i1 + k1 == i2 && j1 + k1 == j2)
            {
                k1 += k2;
            }
            else
            {
                if (k1 > 0)
                {
                    result.Add((i1, j1, k1));
                }

                (i1, j1, k1) = (i2, j2, k2);
            }
        }

        if (k1 > 0)
        {
            result.Add((i1, j1, k1));
        }

        result.Add((la, lb, 0));
        _blocks = result;
        return result;
    }

    private static double Calc(int matches, int length) => length == 0 ? 1.0 : 2.0 * matches / length;

    private static int[] ToCodePoints(string s)
    {
        var list = new List<int>(s.Length);
        foreach (var r in s.EnumerateRunes())
        {
            list.Add(r.Value);
        }

        return [.. list];
    }

    private (int I, int J, int K) FindLongestMatch(int alo, int ahi, int blo, int bhi)
    {
        int besti = alo, bestj = blo, bestsize = 0;
        var j2len = new Dictionary<int, int>();
        for (var i = alo; i < ahi; i++)
        {
            var newj2len = new Dictionary<int, int>();
            if (_b2j.TryGetValue(_a[i], out var js))
            {
                foreach (var j in js)
                {
                    if (j < blo)
                    {
                        continue;
                    }

                    if (j >= bhi)
                    {
                        break;
                    }

                    var k = j2len.GetValueOrDefault(j - 1) + 1;
                    newj2len[j] = k;
                    if (k > bestsize)
                    {
                        besti = i - k + 1;
                        bestj = j - k + 1;
                        bestsize = k;
                    }
                }
            }

            j2len = newj2len;
        }

        // Extend over equal elements (popular elements are not junk, so they are extended over here).
        while (besti > alo && bestj > blo && _a[besti - 1] == _b[bestj - 1])
        {
            besti--;
            bestj--;
            bestsize++;
        }

        while (besti + bestsize < ahi && bestj + bestsize < bhi && _a[besti + bestsize] == _b[bestj + bestsize])
        {
            bestsize++;
        }

        return (besti, bestj, bestsize);
    }
}
