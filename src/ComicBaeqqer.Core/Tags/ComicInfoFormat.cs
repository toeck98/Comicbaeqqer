using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tags;

/// <summary>
/// ComicInfo.xml (ComicRack / Anansi ComicInfo 2.1) format, id <c>"cr"</c> – docs/spec/01-metadata-and-tags.md §6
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
    /// <summary>Format id.</summary>
    public const string FormatId = "cr";

    /// <summary>Archive entry name.</summary>
    public const string FileName = "ComicInfo.xml";

    /// <inheritdoc />
    public string Id => FormatId;

    /// <inheritdoc />
    public string DisplayName => "ComicInfo (ComicRack)";

    /// <inheritdoc />
    public string ShortName => "CR";

    /// <inheritdoc />
    public bool Enabled => true;

    /// <inheritdoc />
    public string EntryName => FileName;

    /// <inheritdoc />
    public IReadOnlySet<MetadataField> SupportedFields { get; } = new HashSet<MetadataField>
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
    public bool SupportsCreditRole(string role) => role is not null && ComicInfoWriter.ElementsForRole(role).Any();

    /// <inheritdoc />
    public bool IsValid(ReadOnlySpan<byte> data) => ComicInfoDocument.TryLoad(data, out _) is not null;

    /// <inheritdoc />
    public TagReadResult Read(ReadOnlySpan<byte> data) => ComicInfoReader.Read(data);

    /// <inheritdoc />
    public TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing) => ComicInfoWriter.Write(metadata, existing);

    /// <inheritdoc />
    public string ReadRaw(ReadOnlySpan<byte> data) => data.IsEmpty ? "" : ComicInfoDocument.DecodeText(data.ToArray());
}
