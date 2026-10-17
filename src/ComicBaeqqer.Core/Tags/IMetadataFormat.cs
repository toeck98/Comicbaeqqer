using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tags;

/// <summary>Result of parsing a tag block. <see cref="Metadata"/> is never null.</summary>
/// <param name="Metadata">Parsed metadata (page list NOT yet applied – the archive layer does that, B-10/B-15).</param>
/// <param name="Warnings">Per-field problems (invalid number, URL, page attribute, duplicate element, namespace...) – the document is never discarded because of one bad field (SRC-14, KI-REQ-08).</param>
/// <param name="Error">Set when the block could not be parsed at all (not well-formed XML, wrong root). Then <see cref="Metadata"/> is empty and callers must block writing until the user confirms (SRC-14).</param>
public sealed record TagReadResult(GenericMetadata Metadata, IReadOnlyList<string> Warnings, string? Error = null)
{
    /// <summary>True if <see cref="Error"/> is null.</summary>
    public bool Success => Error is null;

    /// <summary>Creates a failed result.</summary>
    public static TagReadResult Failed(string error) => new(new GenericMetadata(), [], error);
}

/// <summary>Result of serialising metadata into a tag block.</summary>
/// <param name="Data">Bytes to store (e.g. UTF-8 ComicInfo.xml without BOM).</param>
/// <param name="Warnings">Data that could not be represented (unsupported credit roles B-25, list values containing ',' KI #617, removed invalid XML chars B-26, ...).</param>
public sealed record TagWriteResult(byte[] Data, IReadOnlyList<string> Warnings);

/// <summary>
/// A metadata ("tag") format (Python <c>Tag</c> plugin, docs/spec/01-metadata-and-tags.md §5). Port design: formats are
/// PURE byte converters; all archive I/O, atomic writes, verification and page-list handling live in
/// <c>IComicArchive</c>. Implementations are stateless singletons (thread-safe), registered through DI and exposed by
/// <see cref="IMetadataFormatRegistry"/>. Only ComicInfo (id <c>"cr"</c>) ships.
/// </summary>
public interface IMetadataFormat
{
    /// <summary>Short id used in settings and selections, e.g. "cr" (ordinal).</summary>
    string Id { get; }

    /// <summary>Display name, e.g. "ComicInfo (ComicRack)".</summary>
    string DisplayName { get; }

    /// <summary>Short display name, e.g. "CR" (setting use_short_tag_names).</summary>
    string ShortName { get; }

    /// <summary>Whether the format is enabled (setting Metadata_Options.cr for ComicInfo).</summary>
    bool Enabled { get; }

    /// <summary>
    /// Rank among formats that share one <see cref="EntryName"/>: when several are written together only the highest rank is
    /// written (ComicInfo: 2.1 wins over 2.0). Default 0.
    /// </summary>
    int SchemaRank => 0;

    /// <summary>
    /// Archive entry name at the archive root (e.g. "ComicInfo.xml"). The archive layer matches it CASE-INSENSITIVELY at the
    /// root only, replaces all case variants/duplicates on write (B-07, B-29, SRC-08).
    /// </summary>
    string EntryName { get; }

    /// <summary>
    /// True when the block is stored in the archive comment instead of an archive entry (ComicBookInfo, id "cbl"); then
    /// <see cref="EntryName"/> is empty and the archive layer reads/writes the comment (ZIP write, ZIP/RAR read). Additive, default false.
    /// </summary>
    bool StoredInArchiveComment => false;

    /// <summary>Fields this format can store (drives editor enablement; spec 01 §6.2 with real field names + ComicInfo 2.1 additions).</summary>
    IReadOnlySet<MetadataField> SupportedFields { get; }

    /// <summary>Whether a credit role can be stored (ComicInfo: case-folded role in the synonym lists incl. translator; spec 01 §6.1).</summary>
    bool SupportsCreditRole(string role);

    /// <summary>Quick validity test of a stored block (e.g. well-formed XML with root ComicInfo; namespaced root accepted with warning).</summary>
    bool IsValid(ReadOnlySpan<byte> data);

    /// <summary>Parses a stored block. Never throws for bad content (returns <see cref="TagReadResult.Failed"/>).</summary>
    TagReadResult Read(ReadOnlySpan<byte> data);

    /// <summary>
    /// Serialises <paramref name="metadata"/>. When <paramref name="existing"/> is a valid block it is used as template:
    /// unknown elements, comments, namespaces, page <c>Key</c> attributes are preserved (#185, spec 01 §6.10).
    /// </summary>
    TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing);

    /// <summary>Human readable raw text of a block (original text decoded with its detected encoding, spec 01 §6.8 port).</summary>
    string ReadRaw(ReadOnlySpan<byte> data);
}

/// <summary>Registry of all metadata formats keyed by <see cref="IMetadataFormat.Id"/> (ordinal; duplicates rejected at startup).</summary>
public interface IMetadataFormatRegistry
{
    /// <summary>All registered formats in registration order.</summary>
    IReadOnlyList<IMetadataFormat> All { get; }

    /// <summary>Enabled formats in registration order.</summary>
    IReadOnlyList<IMetadataFormat> Enabled { get; }

    /// <summary>Gets a format by id; null if unknown.</summary>
    IMetadataFormat? Find(string id);

    /// <summary>Gets a format by id.</summary>
    /// <exception cref="KeyNotFoundException">Unknown id.</exception>
    IMetadataFormat Get(string id);

    /// <summary>Union of <see cref="IMetadataFormat.SupportedFields"/> of the given (enabled) formats – editor enablement (spec 08 §1.10).</summary>
    IReadOnlySet<MetadataField> SupportedFieldsOf(IEnumerable<string> formatIds);
}

/// <summary>Default <see cref="IMetadataFormatRegistry"/> over the DI-registered formats (complete implementation).</summary>
public sealed class MetadataFormatRegistry : IMetadataFormatRegistry
{
    private readonly Dictionary<string, IMetadataFormat> _byId = new(StringComparer.Ordinal);

    /// <summary>Creates the registry.</summary>
    /// <exception cref="InvalidOperationException">Two formats share an id.</exception>
    public MetadataFormatRegistry(IEnumerable<IMetadataFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        All = [.. formats];
        foreach (var format in All)
        {
            if (!_byId.TryAdd(format.Id, format))
            {
                throw new InvalidOperationException($"Duplicate metadata format id '{format.Id}'.");
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<IMetadataFormat> All { get; }

    /// <inheritdoc />
    public IReadOnlyList<IMetadataFormat> Enabled => [.. All.Where(f => f.Enabled)];

    /// <inheritdoc />
    public IMetadataFormat? Find(string id) =>
        _byId.TryGetValue(id, out var format) ? format
        : string.Equals(id, ComicBookInfoFormat.LegacyFormatId, StringComparison.Ordinal) ? _byId.GetValueOrDefault(ComicBookInfoFormat.FormatId) : null;

    /// <inheritdoc />
    public IMetadataFormat Get(string id) =>
        Find(id) ?? throw new KeyNotFoundException($"Unknown metadata format '{id}'.");

    /// <inheritdoc />
    public IReadOnlySet<MetadataField> SupportedFieldsOf(IEnumerable<string> formatIds)
    {
        var result = new HashSet<MetadataField>();
        foreach (var id in formatIds)
        {
            if (Find(id) is { Enabled: true } format)
            {
                result.UnionWith(format.SupportedFields);
            }
        }

        return result;
    }
}
