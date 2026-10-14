namespace Comicbaecker.Core.Metadata;

/// <summary>
/// Per-page metadata (Python <c>PageMetadata</c>, docs/spec/01-metadata-and-tags.md §2.4; ComicInfo <c>Pages/Page</c>).
/// Unlike the original, equality is FULL structural equality (never the archive-index-only <c>__eq__</c>); use
/// <see cref="SamePage"/> for "same image" semantics. Mutable; use <see cref="Clone"/> when passing on.
/// </summary>
/// <remarks>
/// Semantics of <see cref="ArchiveIndex"/> vs <see cref="DisplayIndex"/> follow ComicRack (B-22): ComicInfo
/// <c>Page/@Image</c> = archive image index, element order = reading (display) order. core-comicinfo documents the
/// compatibility handling for files written by ComicTagger.
/// </remarks>
public sealed class PageInfo : IEquatable<PageInfo>
{
    /// <summary>Entry name of the image inside the archive (from the page list, never stored in ComicInfo). "" if unknown.</summary>
    public string Filename { get; set; } = "";

    /// <summary>Page type string; normally a <see cref="PageType"/> value; "" = unset; unknown values kept verbatim.</summary>
    public string Type { get; set; } = "";

    /// <summary>Bookmark text; "" = none.</summary>
    public string Bookmark { get; set; } = "";

    /// <summary>0-based position in reading order.</summary>
    public int DisplayIndex { get; set; }

    /// <summary>0-based index of the image in the archive's natural-sorted page list (used to fetch the image).</summary>
    public int ArchiveIndex { get; set; }

    /// <summary>Double page flag; null = unknown.</summary>
    public bool? DoublePage { get; set; }

    /// <summary>Image file size in bytes (ComicInfo <c>ImageSize</c>); null = unknown.</summary>
    public long? ByteSize { get; set; }

    /// <summary>Pixel height; null = unknown.</summary>
    public int? Height { get; set; }

    /// <summary>Pixel width; null = unknown.</summary>
    public int? Width { get; set; }

    /// <summary>ComicInfo <c>Key</c> attribute, preserved on round trip (spec 01 §6.9). Null if absent.</summary>
    public string? Key { get; set; }

    /// <summary>Sets <see cref="Type"/> canonicalising the casing of known types; unknown values stored unchanged (spec 01 §2.4 set_type).</summary>
    public void SetType(string? value)
    {
        PageType.TryCanonicalize(value, out var canonical);
        Type = canonical;
    }

    /// <summary>
    /// <c>DoublePage == true || (w &gt;= h &amp;&amp; w &gt; 0 &amp;&amp; h &gt; 0)</c> – an explicit false does NOT override the
    /// dimension heuristic and square pages count as double (spec 01 §2.4 is_double_page).
    /// </summary>
    public bool IsDoublePage()
    {
        var w = Width ?? 0;
        var h = Height ?? 0;
        return DoublePage == true || (w >= h && w > 0 && h > 0);
    }

    /// <summary>Deep copy.</summary>
    public PageInfo Clone() => (PageInfo)MemberwiseClone();

    /// <summary>True if both describe the same archive image (archive index equality only).</summary>
    public static bool SamePage(PageInfo a, PageInfo b) => a.ArchiveIndex == b.ArchiveIndex;

    /// <inheritdoc />
    public bool Equals(PageInfo? other) =>
        other is not null &&
        string.Equals(Filename, other.Filename, StringComparison.Ordinal) &&
        string.Equals(Type, other.Type, StringComparison.Ordinal) &&
        string.Equals(Bookmark, other.Bookmark, StringComparison.Ordinal) &&
        DisplayIndex == other.DisplayIndex &&
        ArchiveIndex == other.ArchiveIndex &&
        DoublePage == other.DoublePage &&
        ByteSize == other.ByteSize &&
        Height == other.Height &&
        Width == other.Width &&
        string.Equals(Key, other.Key, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as PageInfo);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(ArchiveIndex, DisplayIndex, Type, Filename);

    /// <inheritdoc />
    public override string ToString() => $"#{ArchiveIndex} ({DisplayIndex}) {Type} {Filename}".TrimEnd();
}
