namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// ComicInfo <c>ComicPageType</c> values (docs/spec/01-metadata-and-tags.md §2.3). Page types are stored as STRINGS on
/// <see cref="PageInfo.Type"/> so unknown values read from files round-trip verbatim. Complete data class.
/// </summary>
public static class PageType
{
    /// <summary>Front cover.</summary>
    public const string FrontCover = "FrontCover";

    /// <summary>Inner cover.</summary>
    public const string InnerCover = "InnerCover";

    /// <summary>Roundup.</summary>
    public const string Roundup = "Roundup";

    /// <summary>Story.</summary>
    public const string Story = "Story";

    /// <summary>Advertisement – canonical in-memory value.</summary>
    /// <remarks>#232/#36 (spec 10 §2.2): the ComicInfo schema spells it "Advertisment". The reader accepts both spellings
    /// (canonicalised to this value), the ComicInfo writer emits the schema spelling <see cref="AdvertisementSchemaSpelling"/>.</remarks>
    public const string Advertisement = "Advertisement";

    /// <summary>Misspelled variant that occurs in files and older schema versions.</summary>
    public const string AdvertisementSchemaSpelling = "Advertisment";

    /// <summary>Editorial.</summary>
    public const string Editorial = "Editorial";

    /// <summary>Letters.</summary>
    public const string Letters = "Letters";

    /// <summary>Preview.</summary>
    public const string Preview = "Preview";

    /// <summary>Back cover.</summary>
    public const string BackCover = "BackCover";

    /// <summary>Other.</summary>
    public const string Other = "Other";

    /// <summary>Deleted (page should be hidden by readers).</summary>
    public const string Deleted = "Deleted";

    /// <summary>All known values in the original order (also the order of the page type drop-down, spec 08 §5.2).</summary>
    public static readonly IReadOnlyList<string> All =
        [FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview, BackCover, Other, Deleted];

    /// <summary>
    /// Canonicalises the casing of a known type (case-insensitive, also maps "Advertisment" to <see cref="Advertisement"/>).
    /// Returns false and leaves <paramref name="canonical"/> = <paramref name="value"/> for unknown values (kept verbatim, no trimming).
    /// </summary>
    public static bool TryCanonicalize(string? value, out string canonical)
    {
        canonical = value ?? "";
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (string.Equals(value, AdvertisementSchemaSpelling, StringComparison.OrdinalIgnoreCase))
        {
            canonical = Advertisement;
            return true;
        }

        foreach (var known in All)
        {
            if (string.Equals(value, known, StringComparison.OrdinalIgnoreCase))
            {
                canonical = known;
                return true;
            }
        }

        return false;
    }
}
