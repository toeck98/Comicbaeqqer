using System.Collections.Frozen;
using System.Globalization;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// Language (ISO 639 alpha-2/alpha-3) and country (ISO 3166-1) lookups - docs/spec/02-utils-issuestring-publishers.md §1.25.
/// <para>
/// DECISION: the data comes from the platform (<see cref="CultureInfo"/> / <see cref="RegionInfo"/>, ICU/NLS) instead of
/// the embedded Debian iso-codes JSON that the spec recommends (no downloads / new data files allowed in this work package).
/// Consequences: display names are the platform's English names ("Greek" instead of "Modern Greek (1453-)") and languages
/// without a .NET culture (e.g. ISO 639-3 "aaa", "tlh") are unknown (lookups then yield null, or the case-folded input for
/// <see cref="GetLanguageIso"/>, exactly like the original does for unknown names). ISO 639-2/B codes ("ger", "fre", ...)
/// are not exposed by .NET and are covered by a small built-in table. All lookups are case-insensitive, never throw (U-07)
/// and are backed by thread-safe lazily built frozen tables. Vectors: utils-language-iso.json.
/// </para>
/// </summary>
public static class IsoCodes
{
    // ISO 639-2/B (bibliographic) -> ISO 639-2/T (terminologic) for the 20 languages where they differ.
    private static readonly FrozenDictionary<string, string> BibliographicToTerminologic = new Dictionary<string, string>
    {
        ["alb"] = "sqi", ["arm"] = "hye", ["baq"] = "eus", ["bur"] = "mya", ["chi"] = "zho", ["cze"] = "ces", ["dut"] = "nld",
        ["fre"] = "fra", ["geo"] = "kat", ["ger"] = "deu", ["gre"] = "ell", ["ice"] = "isl", ["mac"] = "mkd", ["mao"] = "mri",
        ["may"] = "msa", ["per"] = "fas", ["rum"] = "ron", ["slo"] = "slk", ["tib"] = "bod", ["wel"] = "cym",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly Lazy<LanguageTable> LanguageData = new(BuildLanguages);
    private static readonly Lazy<CountryTable> CountryData = new(BuildCountries);

    /// <summary>alpha-2 language code -> English language name (only entries with alpha-2), e.g. "en" -> "English".</summary>
    public static IReadOnlyDictionary<string, string> Languages => LanguageData.Value.ByAlpha2;

    /// <summary>alpha-2 country code (upper case) -> English short name, e.g. "DE" -> "Germany".</summary>
    public static IReadOnlyDictionary<string, string> Countries => CountryData.Value.ByAlpha2;

    /// <summary>
    /// Language name for a code: case-insensitive, accepts alpha-2, alpha-3 and BCP-47 tags ("pt-BR" -> name of "pt" + region);
    /// unknown -> null (intentional improvement, GM-03).
    /// </summary>
    public static string? GetLanguageFromIso(string? code)
    {
        var c = code?.Trim();
        if (string.IsNullOrEmpty(c))
        {
            return null;
        }

        var parts = c.Split('-', '_');
        var lang = LookupLanguage(parts[0]);
        if (lang is null)
        {
            return null;
        }

        if (parts.Length > 1)
        {
            var region = parts[^1];
            if (region.Length == 2 && GetCountryFromIso(region) is { } country)
            {
                return $"{lang.Name} ({country})";
            }
        }

        return lang.Name;
    }

    /// <summary>
    /// Code for a name or code (match order alpha_2, alpha_3, bibliographic, common_name, name; case folded). Returns alpha-2,
    /// or alpha-3 when the language has none (fix U-6); no match -> case-folded input; null -> null.
    /// </summary>
    public static string? GetLanguageIso(string? nameOrCode)
    {
        if (nameOrCode is null)
        {
            return null;
        }

        var folded = UnicodeText.CaseFold(nameOrCode);
        var table = LanguageData.Value;
        var hit = table.Find(folded);
        return hit is null ? folded : hit.Code;
    }

    /// <summary>Country name for an alpha-2 code (case-insensitive); unknown -> null.</summary>
    public static string? GetCountryFromIso(string? code)
    {
        var c = code?.Trim();
        return string.IsNullOrEmpty(c) ? null : CountryData.Value.ByAlpha2.GetValueOrDefault(c.ToUpperInvariant());
    }

    /// <summary>Country alpha-2 code for a name or code (case-insensitive); unknown -> null.</summary>
    public static string? GetCountryIso(string? nameOrCode)
    {
        var c = nameOrCode?.Trim();
        if (string.IsNullOrEmpty(c))
        {
            return null;
        }

        var folded = UnicodeText.CaseFold(c);
        var table = CountryData.Value;
        return table.Records.FirstOrDefault(r => r.A2Folded == folded)?.A2
            ?? table.Records.FirstOrDefault(r => r.A3Folded == folded)?.A2
            ?? table.Records.FirstOrDefault(r => r.NameFolded == folded)?.A2;
    }

    private static LanguageRecord? LookupLanguage(string code)
    {
        var folded = UnicodeText.CaseFold(code);
        return folded.Length is 2 or 3 ? LanguageData.Value.Find(folded) : null;
    }

    private static LanguageTable BuildLanguages()
    {
        var records = new List<LanguageRecord>();
        try
        {
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
            {
                // Only plain language cultures ("de"), not script variants ("zh-Hans") and not the invariant culture.
                if (culture.Name.Length is < 2 or > 3 || culture.Name.Contains('-') ||
                    !culture.Name.All(char.IsAsciiLetterLower))
                {
                    continue;
                }

                var a2 = culture.TwoLetterISOLanguageName;
                var a3 = culture.ThreeLetterISOLanguageName;
                var name = culture.EnglishName;
                if (string.IsNullOrEmpty(name) || records.Any(r => r.Code == (a2.Length == 2 ? a2 : a3)))
                {
                    continue;
                }

                records.Add(new LanguageRecord(a2.Length == 2 ? a2 : a3, a2.Length == 2 ? a2 : null, a3, name));
            }
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException or InvalidOperationException)
        {
            // Platform data unavailable: stay empty, lookups return null.
        }

        records.Sort((x, y) => string.CompareOrdinal(x.Code, y.Code));
        return new LanguageTable(records);
    }

    private static CountryTable BuildCountries()
    {
        var map = new SortedDictionary<string, CountryRecord>(StringComparer.Ordinal);
        try
        {
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
            {
                RegionInfo region;
                try
                {
                    region = new RegionInfo(culture.Name);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                var a2 = region.TwoLetterISORegionName.ToUpperInvariant();
                if (a2.Length != 2 || !a2.All(char.IsAsciiLetterUpper) || map.ContainsKey(a2))
                {
                    continue;
                }

                map[a2] = new CountryRecord(a2, region.ThreeLetterISORegionName.ToUpperInvariant(), region.EnglishName);
            }
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException or InvalidOperationException)
        {
            // Platform data unavailable: stay empty.
        }

        return new CountryTable([.. map.Values]);
    }

    private sealed record LanguageRecord(string Code, string? Alpha2, string Alpha3, string Name);

    private sealed record CountryRecord(string A2, string A3, string Name)
    {
        public string A2Folded { get; } = A2.ToLowerInvariant();

        public string A3Folded { get; } = A3.ToLowerInvariant();

        public string NameFolded { get; } = UnicodeText.CaseFold(Name);
    }

    private sealed class LanguageTable
    {
        private readonly List<LanguageRecord> _records;

        public LanguageTable(List<LanguageRecord> records)
        {
            _records = records;
            ByAlpha2 = records.Where(r => r.Alpha2 is not null).ToFrozenDictionary(r => r.Alpha2!, r => r.Name, StringComparer.Ordinal);
        }

        public FrozenDictionary<string, string> ByAlpha2 { get; }

        /// <summary>Match order: alpha-2, alpha-3 (639-2/T), bibliographic (639-2/B), name.</summary>
        public LanguageRecord? Find(string folded)
        {
            var terminologic = BibliographicToTerminologic.GetValueOrDefault(folded);
            return _records.FirstOrDefault(r => r.Alpha2 == folded)
                ?? _records.FirstOrDefault(r => r.Alpha3 == folded)
                ?? (terminologic is null ? null : _records.FirstOrDefault(r => r.Alpha3 == terminologic))
                ?? _records.FirstOrDefault(r => UnicodeText.CaseFold(r.Name) == folded);
        }
    }

    private sealed class CountryTable
    {
        public CountryTable(List<CountryRecord> records)
        {
            Records = records;
            ByAlpha2 = records.ToFrozenDictionary(r => r.A2, r => r.Name, StringComparer.Ordinal);
        }

        public List<CountryRecord> Records { get; }

        public FrozenDictionary<string, string> ByAlpha2 { get; }
    }
}
