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
    public static GtinKind Classify(string? code) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §3, G-1");

    /// <summary><c>Classify(code) != Invalid</c>.</summary>
    public static bool IsValid(string? code) => Classify(code) != GtinKind.Invalid;
}
