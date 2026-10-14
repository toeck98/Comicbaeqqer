namespace Comicbaecker.Core.Text;

/// <summary>
/// Language (ISO 639-3 with alpha-2) and country (ISO 3166-1) lookups backed by the Debian iso-codes JSON databases
/// embedded as <c>Text/Resources/iso_639-3.json</c> and <c>Text/Resources/iso_3166-1.json</c> (LGPL-2.1 data, ship the
/// license text too) – docs/spec/02-utils-issuestring-publishers.md §1.25. The data files are NOT in the repository yet:
/// module core-metadata adds them (https://salsa.debian.org/iso-codes-team/iso-codes, data/*.json) – the csproj embeds
/// everything below a "Resources" folder automatically. Lookups never throw (U-07); thread-safe lazy init.
/// Vectors: utils-language-iso.json.
/// </summary>
public static class IsoCodes
{
    /// <summary>alpha-2 language code -> ISO 639-3 reference name (only entries with alpha-2), e.g. "en" -> "English".</summary>
    public static IReadOnlyDictionary<string, string> Languages =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.25");

    /// <summary>alpha-2 country code (upper case) -> English short name, e.g. "DE" -> "Germany".</summary>
    public static IReadOnlyDictionary<string, string> Countries =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.25");

    /// <summary>
    /// Language name for a code: case-insensitive, accepts alpha-2, alpha-3 and BCP-47 tags ("pt-BR" -> name of "pt" + region);
    /// unknown -> null (intentional improvement, GM-03).
    /// </summary>
    public static string? GetLanguageFromIso(string? code) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.25");

    /// <summary>
    /// Code for a name or code (match order alpha_2, alpha_3, bibliographic, common_name, name; case folded). Returns alpha-2,
    /// or alpha-3 when the language has none (fix U-6); no match -> case-folded input; null -> null.
    /// </summary>
    public static string? GetLanguageIso(string? nameOrCode) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.25, U-06");

    /// <summary>Country name for an alpha-2 code (case-insensitive); unknown -> null.</summary>
    public static string? GetCountryFromIso(string? code) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.25");

    /// <summary>Country alpha-2 code for a name or code (case-insensitive); unknown -> null.</summary>
    public static string? GetCountryIso(string? nameOrCode) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.25, U-19");
}
