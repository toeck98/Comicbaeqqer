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
    /// <summary>Parses <paramref name="text"/> (null or "" yields an empty issue string). Algorithm spec 02 §3.1/§3.2 on code points; only Unicode Nd digits count as digits.</summary>
    public IssueString(string? text)
    {
        Original = text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §3.1-§3.2, U-21, U-22");
    }

    /// <summary>The input text.</summary>
    public string? Original { get; }

    /// <summary>Leading letters (note the all-letters quirk: "ABC" -> prefix "AB", suffix "C", spec 02 §3.1).</summary>
    public string Prefix { get; private set; } = "";

    /// <summary>Numeric part (sign included) or null.</summary>
    public double? Num { get; private set; }

    /// <summary>Rest after the number.</summary>
    public string Suffix { get; private set; } = "";

    /// <summary>
    /// Formats with the integer part zero-padded to <paramref name="pad"/> digits (spec 02 §3.3): "1" pad 3 -> "001",
    /// "0.5" -> "000.5", "-1" -> "-001", "001" -> "1", "1.10" -> "1.1", ".5" -> "0.5". Invariant culture.
    /// </summary>
    public string AsString(int pad = 0) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §3.3");

    /// <summary>
    /// Numeric value incl. a single vulgar-fraction suffix ("1½" -> 1.5, "½" -> 0.5); null when there is no number.
    /// Fix U-23: "-1½" -> -1.5 (sign applied to the fraction).
    /// </summary>
    public double? AsFloat() =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §3.4, U-23");

    /// <summary>Normalises an issue string: <c>new IssueString(text).AsString()</c>, null/blank -> null.</summary>
    public static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : new IssueString(text.Trim()).AsString();

    /// <inheritdoc />
    public override string ToString() => AsString();
}

/// <summary>
/// Natural issue-number order (#475): by <see cref="IssueString.AsFloat"/> (null last), then suffix ordinal-ignore-case,
/// then the raw text. Used by every issue list (issue selection dialog sort, spec 09 §2.3). Module core-metadata.
/// </summary>
public sealed class IssueNumberComparer : IComparer<string?>
{
    /// <summary>Shared instance.</summary>
    public static readonly IssueNumberComparer Instance = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y) =>
        throw new NotImplementedException("core-metadata: see docs/spec/09-gui-dialogs.md §2.3, #475");
}
