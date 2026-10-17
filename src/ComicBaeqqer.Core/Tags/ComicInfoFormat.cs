using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tags;

/// <summary>Schema profile of <c>ComicInfo.xml</c> (plan 09 section 9.3).</summary>
public enum ComicInfoProfile
{
    /// <summary>Classic ComicRack schema (ComicInfo 2.0), format id "cr", display name "Comic Rack".</summary>
    V20,

    /// <summary>Anansi schema ComicInfo 2.1, format id "cix", display name "Comic Info XML".</summary>
    V21,
}

/// <summary>
/// ComicInfo.xml format in two profiles: Comic Rack (id <c>"cr"</c>, ComicInfo 2.0, writes only 2.0 elements, keeps foreign
/// elements) and Comic Info XML (id <c>"cix"</c>, ComicInfo 2.1). Both read identically and share the entry
/// <c>ComicInfo.xml</c>; when both are selected for writing the archive layer writes 2.1 once. Original description: – docs/spec/01-metadata-and-tags.md §6
/// ("Port notes" §6.10 are binding). Summary of the required behaviour:
/// <list type="bullet">
/// <item>Reader: XmlReader with DtdProcessing.Ignore and no resolver, encoding from BOM/declaration, root by local name "ComicInfo" (namespace accepted with warning), child elements by local name; per-field tolerant parsing (StrictNumbers; -1 = unset; rating with ',' ; Yes/No/Unknown tri-state) – never discard the document for one bad field (SRC-14, B-16, B-18..B-23). Reads Tags, GTIN, Translator, StoryArcNumber, MainCharacterOrTeam, Review (#805/#761/#261/#621). Credits from all repeated elements; CoverArtist -> role "Cover". Pages: <c>Image</c> = archive index (B-22), Key preserved.</item>
/// <item>Writer: starts from the existing document (keeps unknown elements/comments/namespaces/prefixes, #185), removes duplicate managed elements (B-24), inserts new elements at XSD 2.1 sequence position (#525), writes 0/false values (SRC-15), BlackAndWhite Yes/No (null omitted), DoublePage true/false (B-27), invariant numbers, CommunityRating 1 fraction digit, strips invalid XML chars (B-26), UTF-8 without BOM, 2-space indent. Lists joined with "," ; credits ", " and commas in names removed with a warning.</item>
/// <item>Round-trip test for EVERY field (write -> read -> equal) and validation against the official XSD files (ship them under Tags/Resources).</item>
/// </list>
/// Vectors: metadata-comicinfo-*.json, metadata-fixtures.json. Module core-comicinfo.
/// </summary>
public sealed class ComicInfoFormat : IMetadataFormat
{
    /// <summary>Format id of the Comic Rack profile (ComicInfo 2.0).</summary>
    public const string FormatId = "cr";

    /// <summary>Format id of the Comic Info XML profile (ComicInfo 2.1).</summary>
    public const string ComicInfoXmlId = "cix";

    private readonly ComicInfoProfile _profile;

    /// <summary>Creates the Comic Rack (2.0) profile.</summary>
    public ComicInfoFormat()
        : this(ComicInfoProfile.V20)
    {
    }

    /// <summary>Creates the given profile.</summary>
    public ComicInfoFormat(ComicInfoProfile profile)
    {
        _profile = profile;
        SupportedFields = profile == ComicInfoProfile.V21
            ? Fields21
            : new HashSet<MetadataField>(Fields21.Except(Only21Fields));
    }

    /// <summary>The profile of this instance.</summary>
    public ComicInfoProfile Profile => _profile;

    /// <summary>Fields only ComicInfo 2.1 can store.</summary>
    internal static readonly IReadOnlySet<MetadataField> Only21Fields = new HashSet<MetadataField> { MetadataField.Tags, MetadataField.Gtin, MetadataField.StoryArcNumbers };

    /// <summary>Archive entry name.</summary>
    public const string FileName = "ComicInfo.xml";

    /// <inheritdoc />
    public string Id => _profile == ComicInfoProfile.V21 ? ComicInfoXmlId : FormatId;

    /// <inheritdoc />
    public string DisplayName => _profile == ComicInfoProfile.V21 ? "Comic Info XML" : "Comic Rack";

    /// <inheritdoc />
    public string ShortName => _profile == ComicInfoProfile.V21 ? "CIX" : "CR";

    /// <inheritdoc />
    public int SchemaRank => _profile == ComicInfoProfile.V21 ? 21 : 20;

    /// <inheritdoc />
    public bool Enabled => true;

    /// <inheritdoc />
    public string EntryName => FileName;

    /// <inheritdoc />
    public IReadOnlySet<MetadataField> SupportedFields { get; }

    private static readonly HashSet<MetadataField> Fields21 = new()
    {
        MetadataField.OriginalHash, MetadataField.Series, MetadataField.Issue, MetadataField.IssueCount, MetadataField.Title,
        MetadataField.Volume, MetadataField.Genres, MetadataField.Description, MetadataField.Notes, MetadataField.AlternateSeries,
        MetadataField.AlternateNumber, MetadataField.AlternateCount, MetadataField.StoryArcs, MetadataField.StoryArcNumbers,
        MetadataField.SeriesGroups, MetadataField.Gtin, MetadataField.Publisher, MetadataField.Imprint, MetadataField.Day,
        MetadataField.Month, MetadataField.Year, MetadataField.Language, MetadataField.WebLinks, MetadataField.Format,
        MetadataField.Manga, MetadataField.BlackAndWhite, MetadataField.MaturityRating, MetadataField.CriticalRating,
        MetadataField.Review, MetadataField.MainCharacterOrTeam, MetadataField.ScanInfo, MetadataField.Tags, MetadataField.Pages,
        MetadataField.PageType, MetadataField.PageBookmark, MetadataField.PageDoublePage, MetadataField.PageImageIndex,
        MetadataField.PageSize, MetadataField.PageHeight, MetadataField.PageWidth, MetadataField.PageKey, MetadataField.PageCount,
        MetadataField.Characters, MetadataField.Teams, MetadataField.Locations, MetadataField.Credits, MetadataField.CreditPerson,
        MetadataField.CreditRole,
    };

    /// <inheritdoc />
    public bool SupportsCreditRole(string role) =>
        role is not null && ComicInfoWriter.ElementsForRole(role).Any(e => _profile == ComicInfoProfile.V21 || !ComicInfoWriter.Only21Elements.Contains(e));

    /// <inheritdoc />
    public bool IsValid(ReadOnlySpan<byte> data) => ComicInfoDocument.TryLoad(data, out _) is not null;

    /// <inheritdoc />
    public TagReadResult Read(ReadOnlySpan<byte> data) => ComicInfoReader.Read(data);

    /// <inheritdoc />
    public TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing) => ComicInfoWriter.Write(metadata, existing, _profile);

    /// <inheritdoc />
    public string ReadRaw(ReadOnlySpan<byte> data) => data.IsEmpty ? "" : ComicInfoDocument.DecodeText(data.ToArray());
}
