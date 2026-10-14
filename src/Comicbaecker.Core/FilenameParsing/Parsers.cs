namespace Comicbaecker.Core.FilenameParsing;

/// <summary>
/// The "original" regex/heuristic parser (Python <c>FileNameParser</c>, spec 04 §2) as a stateless function (FN-18).
/// Total: zero words / odd tokens never throw (FN-03, FN-04). Vectors: filename-original-parser.json (non-xfail rows ==
/// expected; xfail rows == python_actual + python_actual_remainder). Module core-filename-parser.
/// </summary>
public static class OriginalFilenameParser
{
    /// <summary>Parses a file name (basename incl. extension). Only series, issue, issue_count, volume, year, remainder are set.</summary>
    public static FilenameInfo Parse(string fileName) =>
        throw new NotImplementedException("core-filename-parser: see docs/spec/04-filename-parser.md §2, FN-03, FN-04, FN-18");

    /// <summary>Length preserving cleanup: '_' (and '-' when <paramref name="removeDashes"/>) -> ' ' (spec 04 §2.3). Used by the UI info box.</summary>
    public static string FixSpaces(string text, bool removeDashes = true) =>
        throw new NotImplementedException("core-filename-parser: see docs/spec/04-filename-parser.md §2.3");
}

/// <summary>
/// The "complicated" token parser (Python <c>Parser</c>/<c>Parse()</c>, spec 04 §3) with the fixes FN-02..FN-09, FN-12..FN-14
/// as specified (vector neutral) and a global step guard (FN-05: abort after 16 * (tokens + 1) transitions with
/// FilenameParseException). Vectors: filename-complicated-parser.json. Module core-filename-parser.
/// </summary>
public static class ComplicatedFilenameParser
{
    /// <summary>Runs the parser over lexer tokens (the list is mutated like in Python).</summary>
    public static FilenameParseResult Parse(IList<LexItem> tokens, FilenameParserOptions options, bool firstIsAlt = false) =>
        throw new NotImplementedException("core-filename-parser: see docs/spec/04-filename-parser.md §3, FN-02..FN-14");
}

/// <summary>Thrown internally when the parser exceeds its step budget (FN-05); the public entry converts it into an empty result + error.</summary>
public sealed class FilenameParseException : Exception
{
    /// <summary>Creates the exception.</summary>
    public FilenameParseException(string message)
        : base(message)
    {
    }
}
