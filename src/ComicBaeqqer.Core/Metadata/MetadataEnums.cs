namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// ComicInfo <c>Manga</c> values (XSD: Unknown | No | Yes | YesAndRightToLeft, spec 01 §6.9).
/// <see cref="GenericMetadata.Manga"/> stays a string so unknown values round-trip; use <see cref="MetadataEnums"/> to convert.
/// </summary>
public enum MangaType
{
    /// <summary>Unknown (XSD default; not written).</summary>
    Unknown,

    /// <summary>No.</summary>
    No,

    /// <summary>Yes.</summary>
    Yes,

    /// <summary>Yes, read right to left.</summary>
    YesAndRightToLeft,
}

/// <summary>
/// ComicInfo <c>AgeRating</c> values (XSD enumeration, spec 01 §6.9). <see cref="GenericMetadata.MaturityRating"/> stays a
/// string (free text from sources is kept); use <see cref="MetadataEnums"/> to convert.
/// </summary>
public enum AgeRating
{
    /// <summary>"Unknown".</summary>
    Unknown,

    /// <summary>"Adults Only 18+".</summary>
    AdultsOnly18Plus,

    /// <summary>"Early Childhood".</summary>
    EarlyChildhood,

    /// <summary>"Everyone".</summary>
    Everyone,

    /// <summary>"Everyone 10+".</summary>
    Everyone10Plus,

    /// <summary>"G".</summary>
    G,

    /// <summary>"Kids to Adults".</summary>
    KidsToAdults,

    /// <summary>"M".</summary>
    M,

    /// <summary>"MA15+".</summary>
    MA15Plus,

    /// <summary>"Mature 17+".</summary>
    Mature17Plus,

    /// <summary>"PG".</summary>
    PG,

    /// <summary>"R18+".</summary>
    R18Plus,

    /// <summary>"Rating Pending".</summary>
    RatingPending,

    /// <summary>"Teen".</summary>
    Teen,

    /// <summary>"X18+".</summary>
    X18Plus,
}

/// <summary>
/// Mapping between the ComicInfo strings and the enums (complete data tables). BlackAndWhite is a tri-state
/// <c>bool?</c> on <see cref="GenericMetadata"/> (null = Unknown, B-20) and written as "Yes"/"No".
/// </summary>
public static class MetadataEnums
{
    private static readonly Dictionary<AgeRating, string> AgeRatingStrings = new()
    {
        [AgeRating.Unknown] = "Unknown",
        [AgeRating.AdultsOnly18Plus] = "Adults Only 18+",
        [AgeRating.EarlyChildhood] = "Early Childhood",
        [AgeRating.Everyone] = "Everyone",
        [AgeRating.Everyone10Plus] = "Everyone 10+",
        [AgeRating.G] = "G",
        [AgeRating.KidsToAdults] = "Kids to Adults",
        [AgeRating.M] = "M",
        [AgeRating.MA15Plus] = "MA15+",
        [AgeRating.Mature17Plus] = "Mature 17+",
        [AgeRating.PG] = "PG",
        [AgeRating.R18Plus] = "R18+",
        [AgeRating.RatingPending] = "Rating Pending",
        [AgeRating.Teen] = "Teen",
        [AgeRating.X18Plus] = "X18+",
    };

    /// <summary>All ComicInfo AgeRating strings in XSD order (editor drop-down).</summary>
    public static IReadOnlyList<string> AgeRatingValues { get; } = [.. AgeRatingStrings.Values];

    /// <summary>All ComicInfo Manga strings.</summary>
    public static IReadOnlyList<string> MangaValues { get; } = ["Unknown", "No", "Yes", "YesAndRightToLeft"];

    /// <summary>ComicInfo string of an age rating.</summary>
    public static string ToComicInfoString(this AgeRating rating) => AgeRatingStrings[rating];

    /// <summary>ComicInfo string of a manga value.</summary>
    public static string ToComicInfoString(this MangaType manga) => manga.ToString();

    /// <summary>Case-insensitive parse of a ComicInfo AgeRating string (exact XSD spelling ignoring case and surrounding whitespace).</summary>
    public static bool TryParseAgeRating(string? value, out AgeRating rating)
    {
        rating = AgeRating.Unknown;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var (key, text) in AgeRatingStrings)
        {
            if (string.Equals(text, value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                rating = key;
                return true;
            }
        }

        return false;
    }

    /// <summary>Case-insensitive parse of a ComicInfo Manga string.</summary>
    public static bool TryParseManga(string? value, out MangaType manga)
    {
        manga = MangaType.Unknown;
        return !string.IsNullOrWhiteSpace(value) && Enum.TryParse(value.Trim(), ignoreCase: true, out manga) && Enum.IsDefined(manga);
    }
}
