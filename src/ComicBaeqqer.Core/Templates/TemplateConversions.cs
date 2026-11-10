using System.Collections;
using System.Globalization;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Templates;

/// <summary><c>convert_field</c> (spec 07 §1.7.3): Python conversions incl. the collection conversions !j !R !C !0..!9.</summary>
internal static class TemplateConversions
{
    /// <summary>Applies a conversion to a field value; <c>null</c> becomes "".</summary>
    /// <exception cref="TemplateException">Unknown conversion specifier (also !j/!R/!C on a scalar).</exception>
    public static object? Convert(object? value, string? conversion)
    {
        if (value is null)
        {
            return "";
        }

        if (value is IEnumerable enumerable and not string)
        {
            var items = enumerable.Cast<object?>().ToList();
            if (conversion == "C")
            {
                return items.Count.ToString(CultureInfo.InvariantCulture);
            }

            if (IsDigit(conversion))
            {
                var index = conversion![0] - '0';
                if (index < items.Count)
                {
                    return (TrySort(items, false) ?? items)[index];
                }

                return "";
            }

            var reverse = conversion == "R";
            if (reverse || conversion == "j")
            {
                conversion = "s";
            }

            var present = items.Where(v => v is not null).ToList();
            var ordered = TrySort(present, reverse) ?? present;
            return string.Join(", ", ordered.Select(v => PyFormat.Str(ConvertScalar(v, conversion))));
        }

        return ConvertScalar(value, conversion);
    }

    private static bool IsDigit(string? conversion) => conversion is { Length: 1 } && conversion[0] is >= '0' and <= '9';

    private static object? ConvertScalar(object? value, string? conversion)
    {
        if (value is null)
        {
            return "";
        }

        if (string.IsNullOrEmpty(conversion))
        {
            return value;
        }

        switch (conversion)
        {
            case "u":
                return PyText.Upper(PyFormat.Str(value));
            case "l":
                return PyText.Fold(PyFormat.Str(value));
            case "c":
                return PyText.Capitalize(PyFormat.Str(value));
            case "S":
                return PyText.SwapCase(PyFormat.Str(value));
            case "t":
                return PyText.Title(PyFormat.Str(value));
            case "s":
            case "r":
            case "a":
                return PyFormat.Str(value);
            default:
                return IsDigit(conversion) ? "" : throw new TemplateException(TemplateErrorCode.UnknownConversion, $"Unknown conversion specifier {conversion}", null, conversion);
        }
    }

    /// <summary>Python <c>sorted()</c>: null when the items are not mutually comparable (then the original order is kept).</summary>
    private static List<object?>? TrySort(List<object?> items, bool reverse)
    {
        if (items.Count == 0)
        {
            return items;
        }

        var present = items.Where(v => v is not null).ToList();
        if (present.Count != items.Count)
        {
            return null;
        }

        IComparer<object?>? comparer = null;
        if (present.All(v => v is string))
        {
            comparer = Comparer<object?>.Create((a, b) => PyText.CompareCodePoints((string)a!, (string)b!));
        }
        else if (present.All(v => v is int or long or short or double or float or decimal))
        {
            comparer = Comparer<object?>.Create((a, b) => System.Convert.ToDecimal(a, CultureInfo.InvariantCulture).CompareTo(System.Convert.ToDecimal(b, CultureInfo.InvariantCulture)));
        }
        else if (present.All(v => v is WebLink))
        {
            comparer = Comparer<object?>.Create((a, b) => PyText.CompareCodePoints(((WebLink)a!).Raw, ((WebLink)b!).Raw));
        }

        if (comparer is null)
        {
            return null;
        }

        return reverse ? [.. items.OrderByDescending(v => v, comparer)] : [.. items.OrderBy(v => v, comparer)];
    }
}
