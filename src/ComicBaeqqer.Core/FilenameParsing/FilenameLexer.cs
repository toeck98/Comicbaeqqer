using System.Collections.Frozen;

namespace ComicBaeqqer.Core.FilenameParsing;

/// <summary>Lexer token types (Python <c>ItemType</c>, spec 04 §1.3) – names are used verbatim in filename-lexer-tokens.json.</summary>
public enum LexItemType
{
    /// <summary>Error; value is the message. Lexing stops (no EOF follows).</summary>
    Error = 1,

    /// <summary>End of input.</summary>
    EOF,

    /// <summary>Generic word.</summary>
    Text,

    /// <summary>(</summary>
    LeftParen,

    /// <summary>Simple number.</summary>
    Number,

    /// <summary>Number preceded by '#', value includes '#'.</summary>
    IssueNumber,

    /// <summary>)</summary>
    RightParen,

    /// <summary>Run of ' ', '_' or '\t'.</summary>
    Space,

    /// <summary>.</summary>
    Dot,

    /// <summary>{</summary>
    LeftBrace,

    /// <summary>}</summary>
    RightBrace,

    /// <summary>[</summary>
    LeftSBrace,

    /// <summary>]</summary>
    RightSBrace,

    /// <summary>Punctuation / symbol.</summary>
    Symbol,

    /// <summary>"__" or "--".</summary>
    Skip,

    /// <summary>- | : ; / \</summary>
    Operator,

    /// <summary>Month / weekday name.</summary>
    Calendar,

    /// <summary>volume, vol, v, of, covers.</summary>
    InfoSpecifier,

    /// <summary>cbr, cbz, ...</summary>
    ArchiveType,

    /// <summary>mr, ms, mrs, dr.</summary>
    Honorific,

    /// <summary>Publisher keyword.</summary>
    Publisher,

    /// <summary>Declared, never produced.</summary>
    Keywords,

    /// <summary>fcbd.</summary>
    FCBD,

    /// <summary>annual.</summary>
    ComicType,

    /// <summary>c2c.</summary>
    C2C,
}

/// <summary>
/// One lexer token (spec 04 §1.5). <see cref="Pos"/> is a CODE POINT index (spec 04 §1.2). Reference type with identity
/// semantics – the parser relies on object identity (spec 04 §3.3); <see cref="NoSpace"/> is mutated by the parser.
/// </summary>
public sealed class LexItem
{
    /// <summary>Creates a token.</summary>
    public LexItem(LexItemType type, int pos, string value)
    {
        Type = type;
        Pos = pos;
        Value = value;
    }

    /// <summary>Token type (mutable: the parser re-types tokens in place).</summary>
    public LexItemType Type { get; set; }

    /// <summary>Code point position of the first character.</summary>
    public int Pos { get; set; }

    /// <summary>Token text (mutable: the parser rewrites values in place).</summary>
    public string Value { get; set; }

    /// <summary>Parser flag.</summary>
    public bool NoSpace { get; set; }

    /// <summary>Python repr <c>"{val}: index: {pos}: {typ}"</c>.</summary>
    public override string ToString() => $"{Value}: index: {Pos}: {Type}";
}

/// <summary>
/// Immutable lexer keyword table (spec 04 §1.4, FN-15): static entries + single-word publisher names (static entries win).
/// Complete data class.
/// </summary>
public sealed class LexerKeywords
{
    private static readonly Dictionary<string, LexItemType> StaticEntries = new(StringComparer.Ordinal)
    {
        ["fcbd"] = LexItemType.FCBD,
        ["freecomicbookday"] = LexItemType.FCBD,
        ["cbr"] = LexItemType.ArchiveType,
        ["cbz"] = LexItemType.ArchiveType,
        ["cbt"] = LexItemType.ArchiveType,
        ["cb7"] = LexItemType.ArchiveType,
        ["rar"] = LexItemType.ArchiveType,
        ["zip"] = LexItemType.ArchiveType,
        ["tar"] = LexItemType.ArchiveType,
        ["7z"] = LexItemType.ArchiveType,
        ["annual"] = LexItemType.ComicType,
        ["volume"] = LexItemType.InfoSpecifier,
        ["vol."] = LexItemType.InfoSpecifier,
        ["vol"] = LexItemType.InfoSpecifier,
        ["v"] = LexItemType.InfoSpecifier,
        ["of"] = LexItemType.InfoSpecifier,
        ["dc"] = LexItemType.Publisher,
        ["marvel"] = LexItemType.Publisher,
        ["covers"] = LexItemType.InfoSpecifier,
        ["c2c"] = LexItemType.C2C,
        ["mr"] = LexItemType.Honorific,
        ["ms"] = LexItemType.Honorific,
        ["mrs"] = LexItemType.Honorific,
        ["dr"] = LexItemType.Honorific,
    };

    private LexerKeywords(FrozenDictionary<string, LexItemType> entries)
    {
        Entries = entries;
    }

    /// <summary>Table with only the static entries.</summary>
    public static LexerKeywords Default { get; } = new(StaticEntries.ToFrozenDictionary(StringComparer.Ordinal));

    /// <summary>All entries (keys are case-folded words).</summary>
    public FrozenDictionary<string, LexItemType> Entries { get; }

    /// <summary>Adds single-word publisher names (case-folded, no spaces) as <see cref="LexItemType.Publisher"/> unless the key exists.</summary>
    public static LexerKeywords WithPublishers(IEnumerable<string> caseFoldedPublisherNames)
    {
        var dict = new Dictionary<string, LexItemType>(StaticEntries, StringComparer.Ordinal);
        foreach (var name in caseFoldedPublisherNames)
        {
            if (!string.IsNullOrEmpty(name) && !name.Contains(' ', StringComparison.Ordinal))
            {
                dict.TryAdd(name, LexItemType.Publisher);
            }
        }

        return new LexerKeywords(dict.ToFrozenDictionary(StringComparer.Ordinal));
    }
}

/// <summary>
/// The filename lexer (spec 04 §1) over code points; NFC-normalises the basename first and recovers from unrecognised
/// characters instead of aborting (FN-01 a/b); bracket error paths stay byte-identical; symbol runs stop before brackets
/// (FN-10). Vectors: filename-lexer-tokens.json (exact type/pos/val). Module core-filename-parser.
/// </summary>
public static class FilenameLexer
{
    /// <summary>Tokenises the basename of <paramref name="fileName"/> (extension included).</summary>
    public static IReadOnlyList<LexItem> Lex(string fileName, bool allowIssueStartWithLetter, LexerKeywords keywords)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(keywords);
        var baseName = Path.GetFileName(fileName);
        try
        {
            baseName = baseName.Normalize(System.Text.NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Invalid code unit sequences cannot be normalised; lex the text as it is.
        }

        return new LexerImpl(baseName, allowIssueStartWithLetter, keywords).Run();
    }
}
