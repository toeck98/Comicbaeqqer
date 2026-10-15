namespace ComicBaeqqer.Core.Identifiers;

/// <summary>Kind of a Comic Vine id.</summary>
public enum ComicVineIdKind
{
    /// <summary>Volume (= series), type prefix 4050.</summary>
    Volume,

    /// <summary>Issue, type prefix 4000.</summary>
    Issue,
}

/// <summary>A parsed Comic Vine id.</summary>
/// <param name="Kind">Kind.</param>
/// <param name="Id">Numeric id text without prefix (e.g. "4605").</param>
public sealed record ComicVineId(ComicVineIdKind Kind, string Id)
{
    /// <summary>"4050-4605" / "4000-140529".</summary>
    public override string ToString() => (Kind == ComicVineIdKind.Volume ? "4050-" : "4000-") + Id;
}

/// <summary>
/// Parser for Comic Vine ids and URLs (docs/plans/05-autotag-volume-id.md "Parser für IDs/URLs"): accepts <c>n</c> (kind =
/// <c>defaultKind</c>), <c>4050-n</c>, <c>4000-n</c> and URLs ending in <c>/4050-n/</c> or <c>/4000-n/</c> (also with query or
/// fragment, also api URLs). Everything else is rejected. Pure. Module core-templates-renamer.
/// </summary>
public static class ComicVineIdParser
{
    private const int MaxDigits = 12;

    /// <summary>Parses one id/URL.</summary>
    public static bool TryParse(string? text, ComicVineIdKind defaultKind, out ComicVineId? id)
    {
        id = null;
        var s = text?.Trim();
        if (string.IsNullOrEmpty(s) || s.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (TryParseBare(s, defaultKind, out id))
        {
            return true;
        }

        if (!s.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = s.Contains("://", StringComparison.Ordinal) ? s : "https://" + s;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        // Only a typed id ("4050-n" / "4000-n") counts inside a URL; a bare number there is never an id.
        return TryParseTyped(segments[^1], out id);
    }

    /// <summary>Parses a list separated by commas, whitespace or line breaks; invalid pieces are returned separately (red marker in the dialog).</summary>
    public static (IReadOnlyList<ComicVineId> Ids, IReadOnlyList<string> Invalid) ParseList(string? text, ComicVineIdKind defaultKind)
    {
        var ids = new List<ComicVineId>();
        var invalid = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return (ids, invalid);
        }

        var pieces = text.Split([',', ';', ' ', '\t', '\r', '\n', '\u00A0'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var piece in pieces)
        {
            if (TryParse(piece, defaultKind, out var id) && id is not null)
            {
                if (!ids.Contains(id))
                {
                    ids.Add(id); // duplicates are dropped, order of first occurrence kept
                }
            }
            else if (!invalid.Contains(piece))
            {
                invalid.Add(piece);
            }
        }

        return (ids, invalid);
    }

    private static bool TryParseBare(string s, ComicVineIdKind defaultKind, out ComicVineId? id)
    {
        id = null;
        if (TryParseTyped(s, out id))
        {
            return true;
        }

        if (IsPositiveNumber(s))
        {
            id = new ComicVineId(defaultKind, Normalize(s));
            return true;
        }

        return false;
    }

    private static bool TryParseTyped(string s, out ComicVineId? id)
    {
        id = null;
        if (s.Length < 6 || s[4] != '-')
        {
            return false;
        }

        var kind = s.StartsWith("4050", StringComparison.Ordinal) ? ComicVineIdKind.Volume
            : s.StartsWith("4000", StringComparison.Ordinal) ? ComicVineIdKind.Issue
            : (ComicVineIdKind?)null;
        var number = s[5..];
        if (kind is null || !IsPositiveNumber(number))
        {
            return false;
        }

        id = new ComicVineId(kind.Value, Normalize(number));
        return true;
    }

    private static bool IsPositiveNumber(string s) =>
        s.Length is > 0 and <= MaxDigits && s.All(char.IsAsciiDigit) && s.Any(c => c != '0');

    private static string Normalize(string digits) => digits.TrimStart('0');
}
