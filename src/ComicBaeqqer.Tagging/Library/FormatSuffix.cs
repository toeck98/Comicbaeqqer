using System.Text.RegularExpressions;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

/// <summary>The format of a comic that may be appended to the series name when it is filed into the library (plan 15 15.5).</summary>
public enum FormatKind
{
    /// <summary>A regular single issue: no suffix.</summary>
    None,

    /// <summary>Trade paperback / collected edition.</summary>
    Tpb,

    /// <summary>A one-shot (a series with exactly one issue).</summary>
    OneShot,

    /// <summary>An annual.</summary>
    Annual,
}

/// <summary>The choice of the user per file in the filing preview.</summary>
public enum FormatChoiceKind
{
    /// <summary>Use the detection (default).</summary>
    Auto,

    /// <summary>No format suffix.</summary>
    None,

    /// <summary>TPB.</summary>
    Tpb,

    /// <summary>One-Shot.</summary>
    OneShot,

    /// <summary>Annual.</summary>
    Annual,
}

/// <summary>Where the detected format came from (order of the detection, first match wins).</summary>
public enum FormatSource
{
    /// <summary>Nothing detected.</summary>
    None,

    /// <summary>The Format field of the tags.</summary>
    FormatField,

    /// <summary>The word "Annual" in the series name or title.</summary>
    AnnualName,

    /// <summary>Comic Vine data in the cache (one issue in the volume, or the TPB logic of the identifier).</summary>
    ComicVine,

    /// <summary>The file name.</summary>
    Filename,
}

/// <summary>Result of the format detection of one file.</summary>
/// <param name="Kind">Detected format (<see cref="FormatKind.None"/> = a normal issue).</param>
/// <param name="Source">Where it was detected.</param>
/// <param name="Digital">True when "(Digital)" was detected (only when the setting "Digital automatisch erkennen" is on).</param>
public sealed record FormatDetection(FormatKind Kind, FormatSource Source, bool Digital)
{
    /// <summary>Nothing detected.</summary>
    public static FormatDetection Empty { get; } = new(FormatKind.None, FormatSource.None, false);
}

/// <summary>The choice of the user for one file: the format suffix (or auto) and the Digital check box (null = follow the detection).</summary>
/// <param name="Kind">Format choice.</param>
/// <param name="Digital">Digital check box; null = the detection decides.</param>
public sealed record FormatChoice(FormatChoiceKind Kind = FormatChoiceKind.Auto, bool? Digital = null);

/// <summary>Pure helpers of the format suffix (plan 15 15.5): detection from fields and names, appending without doubling, stripping for searches.</summary>
public static class FormatSuffix
{
    private static readonly Regex TpbWord = new(@"\b(tpb|trade\s+paper(back)?|hardcover|hard-cover)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex OneShotWord = new(@"\bone[\s_-]?shot\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex AnnualWord = new(@"\bannuals?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex DigitalWord = new(@"\bdigital\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // The word of the TPB suffix itself (a series "Batman TPB" or "Batman (TPB)" must not get a second one).
    private static readonly Regex TpbSuffixWord = new(@"\btpb\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // "(Digital)" / "[Digital]" anywhere, or a trailing "Digital": the series "Digital Devil Story" is not meant.
    private static readonly Regex DigitalSuffixShape = new(@"[\(\[]\s*digital\s*[\)\]]|\sdigital\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Default text of the TPB suffix.</summary>
    public const string DefaultTpb = "(TPB)";

    /// <summary>Default text of the One-Shot suffix.</summary>
    public const string DefaultOneShot = "(One-Shot)";

    /// <summary>Default text of the Annual suffix.</summary>
    public const string DefaultAnnual = "(Annual)";

    /// <summary>Default text of the Digital suffix.</summary>
    public const string DefaultDigital = "(Digital)";

    /// <summary>The suffix text of a format (settings text, default when blank); empty for <see cref="FormatKind.None"/>.</summary>
    public static string TextFor(LibrarySettings? library, FormatKind kind) => kind switch
    {
        FormatKind.Tpb => Pick(library?.SuffixTpb, DefaultTpb),
        FormatKind.OneShot => Pick(library?.SuffixOneShot, DefaultOneShot),
        FormatKind.Annual => Pick(library?.SuffixAnnual, DefaultAnnual),
        _ => "",
    };

    /// <summary>The Digital suffix text (settings text, default when blank).</summary>
    public static string DigitalText(LibrarySettings? library) => Pick(library?.SuffixDigital, DefaultDigital);

    /// <summary>German name of a format (UI).</summary>
    public static string DisplayName(FormatKind kind) => kind switch
    {
        FormatKind.Tpb => "TPB",
        FormatKind.OneShot => "One-Shot",
        FormatKind.Annual => "Annual",
        _ => "keiner",
    };

    /// <summary>Format of the Format tag field (normalised comparison); <see cref="FormatKind.None"/> for anything else.</summary>
    public static FormatKind FromFormatField(string? format)
    {
        var key = Normalize(format);
        if (key.Length == 0)
        {
            return FormatKind.None;
        }

        return key switch
        {
            "tpb" or "tradepaperback" or "tradepaper" or "tradepaperbacks" or "hardcover" or "hardcovers" => FormatKind.Tpb,
            "oneshot" or "1shot" => FormatKind.OneShot,
            "annual" or "annuals" => FormatKind.Annual,
            _ => FormatKind.None,
        };
    }

    /// <summary>True when the text contains the word "Annual" (series name or title).</summary>
    public static bool HasAnnualWord(string? text) => !string.IsNullOrWhiteSpace(text) && SafeMatch(AnnualWord, text);

    /// <summary>
    /// Format from a file name (without extension): <c>TPB</c> / <c>Trade Paperback</c>, <c>One-Shot</c>, <c>Annual</c>.
    /// "Vol. / Volume" without an issue number is a TPB (<paramref name="volumeWithoutIssue"/>, decided by the file name parser).
    /// </summary>
    public static FormatKind FromFileName(string? fileName, bool volumeWithoutIssue = false)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return FormatKind.None;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        if (SafeMatch(TpbWord, name))
        {
            return FormatKind.Tpb;
        }

        if (SafeMatch(OneShotWord, name))
        {
            return FormatKind.OneShot;
        }

        if (SafeMatch(AnnualWord, name))
        {
            return FormatKind.Annual;
        }

        return volumeWithoutIssue ? FormatKind.Tpb : FormatKind.None;
    }

    /// <summary>True when the text carries a Digital hint: "(Digital)" / "[Digital]", or the word as a field value ("Digital").</summary>
    public static bool HasDigitalHint(string? text) => !string.IsNullOrWhiteSpace(text) && SafeMatch(DigitalWord, text);

    /// <summary>
    /// Appends the suffix of the format and of Digital to a series name. Never twice: a name that already carries the suffix text
    /// or the word of the format ("Batman Annual", "Batman (TPB)", "Batman TPB") stays as it is for that part. Returns the name
    /// unchanged when there is nothing to append.
    /// </summary>
    public static string Apply(string? series, FormatKind kind, bool digital, LibrarySettings? library)
    {
        var name = (series ?? "").Trim();
        if (name.Length == 0)
        {
            return name;
        }

        if (kind != FormatKind.None && !HasFormat(name, kind, library))
        {
            name = Join(name, TextFor(library, kind));
        }

        if (digital && !HasDigital(name, library))
        {
            name = Join(name, DigitalText(library));
        }

        return name;
    }

    /// <summary>True when the name already carries the format (suffix text or the word of the format).</summary>
    public static bool HasFormat(string name, FormatKind kind, LibrarySettings? library)
    {
        var text = TextFor(library, kind);
        if (EndsWithText(name, text))
        {
            return true;
        }

        return kind switch
        {
            FormatKind.Tpb => SafeMatch(TpbSuffixWord, name),
            FormatKind.OneShot => SafeMatch(OneShotWord, name),
            FormatKind.Annual => SafeMatch(AnnualWord, name),
            _ => false,
        };
    }

    /// <summary>True when the name already carries the Digital suffix.</summary>
    public static bool HasDigital(string name, LibrarySettings? library) => EndsWithText(name, DigitalText(library)) || SafeMatch(DigitalSuffixShape, name);

    /// <summary>
    /// Removes the format suffixes (the configured texts and the defaults) from the end of a series name, also several in a row
    /// ("Batman (TPB) (Digital)" -> "Batman"). Used so the Comic Vine search is not distorted by an earlier filing (plan 09 9.2).
    /// A name that would become empty is returned unchanged.
    /// </summary>
    public static string Strip(string? series, LibrarySettings? library)
    {
        var name = (series ?? "").Trim();
        var texts = new[]
        {
            TextFor(library, FormatKind.Tpb), TextFor(library, FormatKind.OneShot), TextFor(library, FormatKind.Annual), DigitalText(library),
            DefaultTpb, DefaultOneShot, DefaultAnnual, DefaultDigital,
        }.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var current = name;
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var text in texts)
            {
                if (EndsWithText(current, text) && current.Length > text.Length)
                {
                    var rest = current[..^text.Length].TrimEnd();
                    if (rest.Length > 0)
                    {
                        current = rest;
                        changed = true;
                    }
                }
            }
        }

        return current.Length > 0 ? current : name;
    }

    /// <summary>Removes characters from a suffix text that cannot be part of a folder name; blank texts become <paramref name="fallback"/>.</summary>
    public static string CleanText(string? text, string fallback)
    {
        var chars = (text ?? "").Where(c => !char.IsControl(c) && c is not ('/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')).ToArray();
        var cleaned = new string(chars).Trim();
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static string Pick(string? configured, string fallback) => string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();

    private static string Join(string name, string text) => text.Length == 0 ? name : name + " " + text;

    private static bool EndsWithText(string name, string text) =>
        text.Length > 0 && name.TrimEnd().EndsWith(text, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? value) =>
        new string((value ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static bool SafeMatch(Regex regex, string text)
    {
        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
