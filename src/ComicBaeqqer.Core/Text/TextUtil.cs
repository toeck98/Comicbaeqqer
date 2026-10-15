using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// Python <c>comicapi/utils.py</c> string helpers (docs/spec/02-utils-issuestring-publishers.md §1). The <c>Xlate*</c>
/// functions reproduce the ORIGINAL lenient behaviour (needed for compatibility vectors only); new code parses numbers with
/// <see cref="StrictNumbers"/> (SRC-16, B-18, B-19). Module core-metadata.
/// </summary>
public static partial class TextUtil
{
    /// <summary>null or whitespace-only -> null, else trimmed text (spec 02 §1.17).</summary>
    public static string? Xlate(string? data) => string.IsNullOrWhiteSpace(data) ? null : data.Trim();

    /// <summary>LEGACY Python <c>xlate_float</c>: keeps only ASCII 0-9 and '.', invariant parse (spec 02 §1.15). Compatibility only.</summary>
    public static double? XlateFloat(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            return null;
        }

        var sb = new StringBuilder(data.Length);
        foreach (var c in data)
        {
            if (c is >= '0' and <= '9' or '.')
            {
                sb.Append(c);
            }
        }

        if (sb.Length == 0)
        {
            return null;
        }

        return double.TryParse(sb.ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>LEGACY Python <c>xlate_int</c> = truncated <see cref="XlateFloat"/> (spec 02 §1.16). Compatibility only.</summary>
    public static int? XlateInt(string? data)
    {
        var f = XlateFloat(data);
        if (f is null || double.IsNaN(f.Value) || double.IsInfinity(f.Value))
        {
            return null;
        }

        var t = Math.Truncate(f.Value);
        return t is > int.MaxValue or < int.MinValue ? null : (int)t;
    }

    /// <summary>Python <c>split(s, sep)</c>: trim, split on the literal separator, trim items, drop empty items (spec 02 §1.18; vectors utils-split.json).</summary>
    public static List<string> Split(string? text, string separator)
    {
        var t = Xlate(text);
        if (t is null)
        {
            return [];
        }

        if (string.IsNullOrEmpty(separator))
        {
            // Python raises ValueError for an empty separator; the port returns the trimmed text as the only item.
            return [t];
        }

        return [.. t.Split(separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>
    /// Splits a ComicInfo <c>Web</c> value into links on any whitespace run followed by http(s):// (fixes U-04); never
    /// throws; unparsable pieces are kept as raw <see cref="WebLink"/> (U-03). Spec 02 §1.19; vectors utils-split-urls.json.
    /// </summary>
    public static List<WebLink> SplitUrls(string? text)
    {
        var result = new List<WebLink>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        // Separator: whitespace (and commas) directly before the next http(s):// - never inside a URL (U-04).
        foreach (var piece in UrlSeparator().Split(text))
        {
            var link = WebLink.TryParse(piece.Trim().Trim(','));
            if (link is not null)
            {
                result.Add(link);
            }
        }

        return result;
    }

    [GeneratedRegex(@"[\s,]+(?=https?://)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlSeparator();

    [GeneratedRegex(@"^\s*(\d{1,4})(?:-(\d{1,2})(?:-(\d{1,2}))?)?(?=$|[^\d-])", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();

    /// <summary>
    /// Parses "YYYY[-MM[-DD]]" (regex first, U-05 fix: a time component does not corrupt the day); 0 day/month -> null (T23).
    /// Returns (Day, Month, Year). Spec 02 §1.9; vectors utils-parse-date-str.json.
    /// </summary>
    public static (int? Day, int? Month, int? Year) ParseDateStr(string? date)
    {
        if (string.IsNullOrEmpty(date))
        {
            return (null, null, null);
        }

        int? year, month = null, day = null;
        var m = DatePattern().Match(date);
        if (m.Success)
        {
            year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            month = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null;
            day = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : null;
        }
        else
        {
            // Original behaviour (lenient xlate_int per part) for unusual input such as "2020--15" or "July 2020".
            var parts = date.Split('-');
            year = XlateInt(parts[0]);
            if (parts.Length > 1)
            {
                month = XlateInt(parts[1]);
            }

            if (parts.Length > 2)
            {
                day = XlateInt(parts[2]);
            }
        }

        // T23: a 00 day/month ("2007-10-00") is "unknown", not 0.
        return (day is 0 ? null : day, month is 0 ? null : month, year);
    }

    /// <summary>
    /// FIXED <c>combine_notes</c> (SRC-18, spec 06 §5.1 "Fixed combine_notes algorithm"): replaces only the line starting at
    /// the last occurrence of <paramref name="marker"/> (up to the next '\n') with <paramref name="newNotes"/>, keeps all other
    /// user text; marker not found -> append on a new line; result trimmed; empty marker = not found.
    /// Vectors: identify-combine-notes.json (<c>expectedFixed</c>), utils-combine-notes.json, metadata-combine-notes.json.
    /// </summary>
    public static string CombineNotes(string? existingNotes, string? newNotes, string marker)
    {
        var existing = existingNotes ?? "";
        var add = newNotes ?? "";
        var idx = string.IsNullOrEmpty(marker) ? -1 : existing.LastIndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
        {
            return (existing + "\n" + add).Trim();
        }

        // Replace only the marker line (up to the next '\n'); user text before and after stays (SRC-18).
        var lineEnd = existing.IndexOf('\n', idx);
        var after = lineEnd < 0 ? "" : existing[lineEnd..];
        return (existing[..idx] + add + after).Trim();
    }

    /// <summary>Python <c>parse_version</c> ("1.3.2a5" -> (1,3,0)); spec 02 §1.24, vectors utils-parse-version.json.</summary>
    public static (int Major, int Minor, int Patch) ParseVersion(string? version)
    {
        var parts = (version ?? "").Split('.');
        var n = new int[3];
        for (var i = 0; i < 3 && i < parts.Length; i++)
        {
            // Only ASCII digits count (Python isdigit() also accepts superscripts and then crashes in int()); overflow -> 0.
            var p = parts[i];
            n[i] = p.Length > 0 && p.All(c => c is >= '0' and <= '9') && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        return (n[0], n[1], n[2]);
    }
}

/// <summary>
/// Strict, culture-invariant number/boolean parsing for tag values (SRC-16, B-18, B-19, KI-REQ-08). Invalid input yields
/// null (callers record a warning); never deletes signs or digits silently. Module core-metadata.
/// </summary>
public static class StrictNumbers
{
    /// <summary>
    /// Integer field (Count, Volume, Year, Month, Day, AlternateCount, PageCount): trims, accepts "12" and "12.0";
    /// any negative value (XSD default -1) -> null; anything else invalid -> null.
    /// </summary>
    public static int? ParseOptionalInt(string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t))
        {
            return null;
        }

        var i = 0;
        var negative = false;
        if (t[0] is '+' or '-')
        {
            negative = t[0] == '-';
            i = 1;
        }

        var digitsStart = i;
        long value = 0;
        while (i < t.Length && t[i] is >= '0' and <= '9')
        {
            value = (value * 10) + (t[i] - '0');
            if (value > int.MaxValue)
            {
                return null;
            }

            i++;
        }

        if (i == digitsStart)
        {
            return null;
        }

        if (i < t.Length)
        {
            // Only a fraction consisting of zeros ("12.0") is accepted.
            if (t[i] != '.')
            {
                return null;
            }

            for (i++; i < t.Length; i++)
            {
                if (t[i] != '0')
                {
                    return null;
                }
            }
        }

        return negative && value != 0 ? null : (int)value;
    }

    /// <summary>CommunityRating: '.' or a single ',' as decimal separator, 0..5 inclusive, rounded to 1 fraction digit; out of range/invalid -> null (B-19).</summary>
    public static decimal? ParseRating(string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t) || t.Length > 32)
        {
            return null;
        }

        var commas = t.Count(c => c == ',');
        if (commas > 1 || (commas == 1 && t.Contains('.')))
        {
            return null;
        }

        t = t.Replace(',', '.');
        foreach (var c in t)
        {
            if (c is not (>= '0' and <= '9' or '.'))
            {
                return null;
            }
        }

        if (!decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) || d < 0 || d > 5)
        {
            return null;
        }

        return Math.Round(d, 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>Formats a rating invariantly with at most one fraction digit ("4", "3.5").</summary>
    public static string FormatRating(decimal rating) =>
        Math.Round(rating, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>yes/true/1 -> true, no/false/0 -> false, unknown/empty/other -> null (case-insensitive, trimmed).</summary>
    public static bool? ParseYesNo(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "yes" or "true" or "1" => true,
        "no" or "false" or "0" => false,
        _ => null,
    };
}
