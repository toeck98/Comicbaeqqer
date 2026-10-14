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
    /// articles and strips. Fix U-10 optional (typographic quotes) – keep vectors green.
    /// </summary>
    public static string SanitizeTitle(string text, bool basic = false) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.21");

    /// <summary>Removes whole-word stop words after casefolding and collapses whitespace (spec 02 §1.20; vectors utils-remove-articles.json).</summary>
    public static string RemoveArticles(string text) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.20");

    /// <summary>
    /// <c>SequenceMatcher(SanitizeTitle(search), SanitizeTitle(record)).Ratio() &gt;= threshold/100.0</c> (spec 02 §1.22).
    /// Fix U-14: two titles that sanitise to "" only match if the raw titles are equal ignoring case.
    /// </summary>
    public static bool TitlesMatch(string searchTitle, string recordTitle, int threshold = 90) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.22, U-14");
}

/// <summary>
/// Port of Python 3.13 <c>difflib.SequenceMatcher</c> with <c>isjunk=None, autojunk=True</c> over Unicode CODE POINTS
/// (spec 02 §1.22.1). Vectors: gui-dialogs-sequencematcher-ratio.json. Module core-metadata.
/// </summary>
public sealed class SequenceMatcher
{
    /// <summary>Prepares the matcher ("chain b" incl. the popular-element rule for len(b) &gt;= 200).</summary>
    public SequenceMatcher(string a, string b)
    {
        A = a ?? "";
        B = b ?? "";
    }

    /// <summary>First sequence.</summary>
    public string A { get; }

    /// <summary>Second sequence.</summary>
    public string B { get; }

    /// <summary><c>2.0 * matches / (len(a)+len(b))</c>, 1.0 when both empty.</summary>
    public double Ratio() =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.22.1");

    /// <summary>Upper bound of <see cref="Ratio"/> from the multiset intersection.</summary>
    public double QuickRatio() =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.22.1");

    /// <summary><c>2.0 * min(la, lb) / (la + lb)</c>, 1.0 when both empty.</summary>
    public double RealQuickRatio() =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.22.1");

    /// <summary>Matching blocks (i, j, size) incl. the final sentinel (la, lb, 0).</summary>
    public IReadOnlyList<(int A, int B, int Size)> GetMatchingBlocks() =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.22.1");
}
