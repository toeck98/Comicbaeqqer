namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Identifies one field (or sub-field) of <see cref="GenericMetadata"/>. Used for
/// <list type="bullet">
/// <item>metadata format capabilities (<c>IMetadataFormat.SupportedFields</c>, replaces Python <c>supported_attributes</c> with correct names, spec 01 §5.1/§6.2),</item>
/// <item>UI enablement of editor widgets by the selected write formats (spec 08 §1.2/§1.10),</item>
/// <item>bulk edit / "clear field" patches (<see cref="MetadataPatch"/>, replaces the <c>REMOVE</c> sentinel, spec 01 §2.1).</item>
/// </list>
/// The order follows the field order of <see cref="GenericMetadata"/>. Complete enum (FROZEN).
/// </summary>
public enum MetadataField
{
    /// <summary><see cref="GenericMetadata.DataOrigin"/>.</summary>
    DataOrigin,

    /// <summary><see cref="GenericMetadata.IssueId"/>.</summary>
    IssueId,

    /// <summary><see cref="GenericMetadata.SeriesId"/>.</summary>
    SeriesId,

    /// <summary><see cref="GenericMetadata.OriginalHash"/>.</summary>
    OriginalHash,

    /// <summary><see cref="GenericMetadata.Series"/>.</summary>
    Series,

    /// <summary><see cref="GenericMetadata.SeriesAliases"/>.</summary>
    SeriesAliases,

    /// <summary><see cref="GenericMetadata.Issue"/>.</summary>
    Issue,

    /// <summary><see cref="GenericMetadata.IssueCount"/>.</summary>
    IssueCount,

    /// <summary><see cref="GenericMetadata.Title"/>.</summary>
    Title,

    /// <summary><see cref="GenericMetadata.TitleAliases"/>.</summary>
    TitleAliases,

    /// <summary><see cref="GenericMetadata.Volume"/>.</summary>
    Volume,

    /// <summary><see cref="GenericMetadata.VolumeCount"/>.</summary>
    VolumeCount,

    /// <summary><see cref="GenericMetadata.Genres"/>.</summary>
    Genres,

    /// <summary><see cref="GenericMetadata.Description"/> (ComicInfo Summary).</summary>
    Description,

    /// <summary><see cref="GenericMetadata.Notes"/>.</summary>
    Notes,

    /// <summary><see cref="GenericMetadata.AlternateSeries"/>.</summary>
    AlternateSeries,

    /// <summary><see cref="GenericMetadata.AlternateNumber"/>.</summary>
    AlternateNumber,

    /// <summary><see cref="GenericMetadata.AlternateCount"/>.</summary>
    AlternateCount,

    /// <summary><see cref="GenericMetadata.StoryArcs"/>.</summary>
    StoryArcs,

    /// <summary><see cref="GenericMetadata.StoryArcNumbers"/> (ComicInfo 2.1).</summary>
    StoryArcNumbers,

    /// <summary><see cref="GenericMetadata.SeriesGroups"/>.</summary>
    SeriesGroups,

    /// <summary><see cref="GenericMetadata.Gtin"/> (ComicInfo 2.1).</summary>
    Gtin,

    /// <summary><see cref="GenericMetadata.Publisher"/>.</summary>
    Publisher,

    /// <summary><see cref="GenericMetadata.Imprint"/>.</summary>
    Imprint,

    /// <summary><see cref="GenericMetadata.Day"/>.</summary>
    Day,

    /// <summary><see cref="GenericMetadata.Month"/>.</summary>
    Month,

    /// <summary><see cref="GenericMetadata.Year"/>.</summary>
    Year,

    /// <summary><see cref="GenericMetadata.Language"/>.</summary>
    Language,

    /// <summary><see cref="GenericMetadata.Country"/>.</summary>
    Country,

    /// <summary><see cref="GenericMetadata.WebLinks"/>.</summary>
    WebLinks,

    /// <summary><see cref="GenericMetadata.Format"/>.</summary>
    Format,

    /// <summary><see cref="GenericMetadata.Manga"/>.</summary>
    Manga,

    /// <summary><see cref="GenericMetadata.BlackAndWhite"/>.</summary>
    BlackAndWhite,

    /// <summary><see cref="GenericMetadata.MaturityRating"/> (ComicInfo AgeRating).</summary>
    MaturityRating,

    /// <summary><see cref="GenericMetadata.CriticalRating"/> (ComicInfo CommunityRating).</summary>
    CriticalRating,

    /// <summary><see cref="GenericMetadata.Review"/> (ComicInfo 2.0 Review).</summary>
    Review,

    /// <summary><see cref="GenericMetadata.MainCharacterOrTeam"/> (ComicInfo 2.0).</summary>
    MainCharacterOrTeam,

    /// <summary><see cref="GenericMetadata.ScanInfo"/>.</summary>
    ScanInfo,

    /// <summary><see cref="GenericMetadata.Tags"/> (ComicInfo 2.1 Tags).</summary>
    Tags,

    /// <summary><see cref="GenericMetadata.Pages"/> (the page list as a whole).</summary>
    Pages,

    /// <summary>Page type attribute.</summary>
    PageType,

    /// <summary>Page bookmark attribute.</summary>
    PageBookmark,

    /// <summary>Page double-page flag.</summary>
    PageDoublePage,

    /// <summary>Page image index / reading order (reordering possible).</summary>
    PageImageIndex,

    /// <summary>Page byte size.</summary>
    PageSize,

    /// <summary>Page height.</summary>
    PageHeight,

    /// <summary>Page width.</summary>
    PageWidth,

    /// <summary>Page key attribute.</summary>
    PageKey,

    /// <summary><see cref="GenericMetadata.PageCount"/>.</summary>
    PageCount,

    /// <summary><see cref="GenericMetadata.Characters"/>.</summary>
    Characters,

    /// <summary><see cref="GenericMetadata.Teams"/>.</summary>
    Teams,

    /// <summary><see cref="GenericMetadata.Locations"/>.</summary>
    Locations,

    /// <summary><see cref="GenericMetadata.Credits"/> (the list as a whole).</summary>
    Credits,

    /// <summary>Credit person.</summary>
    CreditPerson,

    /// <summary>Credit role.</summary>
    CreditRole,

    /// <summary>Credit primary flag.</summary>
    CreditPrimary,

    /// <summary>Credit language.</summary>
    CreditLanguage,

    /// <summary><see cref="GenericMetadata.Price"/> (CoMet only).</summary>
    Price,

    /// <summary><see cref="GenericMetadata.IsVersionOf"/> (CoMet only).</summary>
    IsVersionOf,

    /// <summary><see cref="GenericMetadata.Rights"/> (CoMet only).</summary>
    Rights,

    /// <summary><see cref="GenericMetadata.Identifier"/> (CoMet only).</summary>
    Identifier,

    /// <summary><see cref="GenericMetadata.LastMark"/> (CoMet only).</summary>
    LastMark,

    /// <summary><see cref="GenericMetadata.CoverImage"/> (source data, never written to tags).</summary>
    CoverImage,

    /// <summary><see cref="GenericMetadata.AlternateImages"/> (source data, never written to tags).</summary>
    AlternateImages,
}
