namespace ComicBaeqqer.Core.Gtin;

/// <summary>Kind of a valid GTIN-like code.</summary>
public enum GtinKind
{
    /// <summary>Invalid / not recognised.</summary>
    Invalid,

    /// <summary>EAN-8.</summary>
    Ean8,

    /// <summary>UPC-A (12 digits).</summary>
    UpcA,

    /// <summary>EAN-13 / ISBN-13.</summary>
    Ean13,

    /// <summary>GTIN-14.</summary>
    Gtin14,

    /// <summary>ISBN-10 (mod 11, 'X' allowed).</summary>
    Isbn10,

    /// <summary>US direct market UPC with 5-digit add-on (17 digits; first 12 validated as UPC-A).</summary>
    UpcWithAddOn,
}

/// <summary>
/// GTIN validation for the editor field colouring (spec 07 §3, spec 08 §1.2). Fix G-1: GS1 weights counted from the RIGHT;
/// only ASCII digits; '-' and ' ' ignored; additionally ISBN-10 and UPC+5 accepted. Empty input is "valid" for the UI
/// (nothing to colour) – use <see cref="IsValid"/> only on non-empty text. Vectors: gui-main-gtin.json
/// (<c>correctedResult</c>). Module core-templates-renamer.
/// </summary>
public static class GtinValidator
{
    /// <summary>Validates and classifies a code.</summary>
    public static GtinKind Classify(string? code)
    {
        if (code is null)
        {
            return GtinKind.Invalid;
        }

        var s = code.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (s.Length == 0)
        {
            return GtinKind.Invalid;
        }

        if (s.Length == 10)
        {
            return IsValidIsbn10(s) ? GtinKind.Isbn10 : GtinKind.Invalid;
        }

        if (!s.All(char.IsAsciiDigit))
        {
            return GtinKind.Invalid;
        }

        return s.Length switch
        {
            8 => HasValidCheckDigit(s) ? GtinKind.Ean8 : GtinKind.Invalid,
            12 => HasValidCheckDigit(s) ? GtinKind.UpcA : GtinKind.Invalid,
            13 => HasValidCheckDigit(s) ? GtinKind.Ean13 : GtinKind.Invalid,
            14 => HasValidCheckDigit(s) ? GtinKind.Gtin14 : GtinKind.Invalid,
            17 => HasValidCheckDigit(s[..12]) ? GtinKind.UpcWithAddOn : GtinKind.Invalid,
            _ => GtinKind.Invalid,
        };
    }

    /// <summary><c>Classify(code) != Invalid</c>.</summary>
    public static bool IsValid(string? code) => Classify(code) != GtinKind.Invalid;

    /// <summary>GS1 check digit: weights 3,1,3,1,... counted from the RIGHT starting left of the check digit (fix G-1).</summary>
    private static bool HasValidCheckDigit(string digits)
    {
        var sum = 0;
        var weight = 3;
        for (var i = digits.Length - 2; i >= 0; i--)
        {
            sum += (digits[i] - '0') * weight;
            weight = 4 - weight;
        }

        return (10 - (sum % 10)) % 10 == digits[^1] - '0';
    }

    private static bool IsValidIsbn10(string s)
    {
        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            var c = s[i];
            int value;
            if (char.IsAsciiDigit(c))
            {
                value = c - '0';
            }
            else if (i == 9 && c is 'X' or 'x')
            {
                value = 10;
            }
            else
            {
                return false;
            }

            sum += value * (10 - i);
        }

        return sum % 11 == 0;
    }
}
