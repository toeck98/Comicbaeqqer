using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Online.ComicVine;

/// <summary>
/// Null-tolerant accessors over Comic Vine JSON (KI-REQ-08, SRC-21, T19): a missing property, an explicit <c>null</c>, or a value
/// of an unexpected JSON type never throws; strings, numbers and arrays are coerced where that is unambiguous.
/// </summary>
internal static partial class CvJson
{
    /// <summary>Gets a property of an object element; false if <paramref name="element"/> is not an object or the property is absent.</summary>
    public static bool TryProp(this JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>String value; numbers are returned as their text; null/missing/other kinds -> null.</summary>
    public static string? Str(this JsonElement element, string name) =>
        element.TryProp(name, out var v) ? v.AsString() : null;

    /// <summary>Text of a string or number element, else null.</summary>
    public static string? AsString(this JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    };

    /// <summary>Integer value of a number or a digits-only string, else null.</summary>
    public static int? Int(this JsonElement element, string name) =>
        element.TryProp(name, out var v) ? v.AsInt() : null;

    /// <summary>Integer value of a number element (fractions are truncated) or digits-only string, else null.</summary>
    public static int? AsInt(this JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                if (v.TryGetInt32(out var i))
                {
                    return i;
                }

                return v.TryGetDouble(out var d) && Math.Abs(d) < int.MaxValue ? (int)d : null;
            case JsonValueKind.String:
                return int.TryParse(v.GetString()?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : null;
            default:
                return null;
        }
    }

    /// <summary>Object-valued property, else a default (ValueKind Undefined) element.</summary>
    public static JsonElement Obj(this JsonElement element, string name) =>
        element.TryProp(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    /// <summary>Array-valued property as a list of elements; null/missing/other kinds -> empty (T19).</summary>
    public static IReadOnlyList<JsonElement> Arr(this JsonElement element, string name) =>
        element.TryProp(name, out var v) ? v.AsList() : [];

    /// <summary>Elements of an array element, else empty.</summary>
    public static IReadOnlyList<JsonElement> AsList(this JsonElement v) =>
        v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];

    /// <summary>True if the element is an object.</summary>
    public static bool IsObject(this JsonElement v) => v.ValueKind == JsonValueKind.Object;

    /// <summary>Splits on a separator, trims, drops empty items (Python <c>utils.split</c>).</summary>
    public static IEnumerable<string> SplitItems(string? text, char separator)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        foreach (var part in text.Split(separator))
        {
            var t = part.Trim();
            if (t.Length > 0)
            {
                yield return t;
            }
        }
    }

    /// <summary>Strict start-year parse (T22): the first standalone 4-digit number, else null.</summary>
    public static int? StrictYear(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var m = FourDigits().Match(text);
        return m.Success && int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y > 0 ? y : null;
    }

    /// <summary>
    /// Parses "YYYY-MM-DD" (also "YYYY-MM" / "YYYY"); zero or out-of-range parts become null (T23); anything unparsable -> all null.
    /// </summary>
    public static (int? Year, int? Month, int? Day) ParseCoverDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null, null);
        }

        var parts = text.Trim().Split('-');
        int? year = Part(parts, 0, 1, 9999);
        int? month = Part(parts, 1, 1, 12);
        int? day = Part(parts, 2, 1, 31);
        return (year, month, day);

        static int? Part(string[] p, int index, int min, int max) =>
            index < p.Length && int.TryParse(p[index].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max ? v : null;
    }

    [GeneratedRegex(@"(?<!\d)\d{4}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex FourDigits();
}
