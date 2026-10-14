namespace Comicbaecker.Core.FilenameParsing;

/// <summary>Which filename parser to use (Python <c>utils.Parser</c>, spec 02 §1.3). Persisted lower-case.</summary>
public enum FilenameParserKind
{
    /// <summary>"original" – the default regex/heuristic parser (spec 04 §2).</summary>
    Original,

    /// <summary>"complicated" – token based lexer + state machine (spec 04 §1, §3).</summary>
    Complicated,

    /// <summary>
    /// "comicfn2dict" – third-party Python parser with no .NET port (spec 02 §1.6 open question). DECISION (lead review):
    /// accepted when loading settings for compatibility but treated as <see cref="Complicated"/> with a logged warning.
    /// </summary>
    ComicFn2Dict,
}

/// <summary>Filename parsing options (settings group "Filename Parsing", spec 07 §7.3.6, spec 09 §11.4).</summary>
public sealed record FilenameParserOptions
{
    /// <summary>Parser implementation.</summary>
    public FilenameParserKind Parser { get; init; } = FilenameParserKind.Original;

    /// <summary>Complicated parser: drop "c2c" from the remainder.</summary>
    public bool RemoveC2C { get; init; }

    /// <summary>Complicated parser: drop FCBD / free comic book day from the remainder.</summary>
    public bool RemoveFcbd { get; init; }

    /// <summary>Complicated parser: drop publisher names.</summary>
    public bool RemovePublisher { get; init; }

    /// <summary>Split concatenated words before parsing ("judgedredd" -> "judge dredd"); per job only, not persisted. Port: implementer decides on a wordninja replacement or leaves it as documented no-op (U-15).</summary>
    public bool SplitWords { get; init; }

    /// <summary>Allow issue numbers like "#X01".</summary>
    public bool AllowIssueStartWithLetter { get; init; }

    /// <summary>Protofolius scheme (leading letter encodes the format; implies <see cref="AllowIssueStartWithLetter"/>).</summary>
    public bool ProtofoliusIssueNumberScheme { get; init; }

    /// <summary>Default options (original parser, nothing removed).</summary>
    public static FilenameParserOptions Default { get; } = new();
}

/// <summary>
/// Parser output (Python <c>FilenameInfo</c> TypedDict, spec 04 §3.1) – all 15 keys always present, strings never null.
/// Value equality for tests (record).
/// </summary>
public sealed record FilenameInfo
{
    /// <summary>Alternate issue number.</summary>
    public string Alternate { get; set; } = "";

    /// <summary>"annual" keyword seen.</summary>
    public bool Annual { get; set; }

    /// <summary>Case-folded archive extension token ("cbz", "cbr", ...).</summary>
    public string Archive { get; set; } = "";

    /// <summary>"c2c" seen.</summary>
    public bool C2C { get; set; }

    /// <summary>Free Comic Book Day.</summary>
    public bool Fcbd { get; set; }

    /// <summary>Issue number (IssueString-normalised unless it came from alternate/volume).</summary>
    public string Issue { get; set; } = "";

    /// <summary>"of N" count.</summary>
    public string IssueCount { get; set; } = "";

    /// <summary>Publisher token (original case).</summary>
    public string Publisher { get; set; } = "";

    /// <summary>Unparsed rest (becomes ScanInfo).</summary>
    public string Remainder { get; set; } = "";

    /// <summary>Series name.</summary>
    public string Series { get; set; } = "";

    /// <summary>Story title.</summary>
    public string Title { get; set; } = "";

    /// <summary>Volume (leading '#' and '0' stripped).</summary>
    public string Volume { get; set; } = "";

    /// <summary>"vol N of M" count.</summary>
    public string VolumeCount { get; set; } = "";

    /// <summary>Year.</summary>
    public string Year { get; set; } = "";

    /// <summary>Protofolius format text.</summary>
    public string Format { get; set; } = "";
}

/// <summary>Result of a parse; never contains exceptions (the public entry is total, KI-REQ-03/08, GH #639).</summary>
/// <param name="Info">Parsed values (empty on failure).</param>
/// <param name="Error">Lexer/parser error message (logged at Debug/Info) or failure reason (e.g. step guard hit, FN-05).</param>
public sealed record FilenameParseResult(FilenameInfo Info, string? Error = null);
