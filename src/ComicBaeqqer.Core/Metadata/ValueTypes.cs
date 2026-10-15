namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Which metadata source produced the data (docs/spec/01-metadata-and-tags.md §2.6), e.g. <c>("comicvine", "Comic Vine")</c>.
/// Immutable. <see cref="ToString"/> returns <see cref="Name"/>.
/// </summary>
/// <param name="Id">Source id (talker id).</param>
/// <param name="Name">Display name.</param>
public sealed record MetadataOrigin(string Id, string Name)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// Image hash or image URL of a cover supplied by a metadata source (spec 01 §2.7). "A valid ImageHash requires at a
/// minimum a Hash and Kind or a URL." Kind is "", "ahash" or "phash". Never written to tags.
/// </summary>
/// <param name="Hash">Unsigned 64-bit perceptual hash (0 when only a URL is known).</param>
/// <param name="Kind">Hash kind ("" = no hash, use <paramref name="Url"/>).</param>
/// <param name="Url">Image URL (needed by the UI to display covers).</param>
public sealed record ImageHash(ulong Hash, string Kind, string Url);

/// <summary>
/// Original archive hash stored in ComicInfo <c>ScanInformation</c> as <c>sum:&lt;name&gt;:&lt;hash&gt;</c> (spec 01 §2.8).
/// </summary>
/// <param name="Name">Algorithm name, lowercase Python hashlib name (e.g. "sha256", "shake_256").</param>
/// <param name="Hash">Lowercase hex digest.</param>
public sealed record FileHash(string Name, string Hash)
{
    /// <summary>Algorithm names accepted by <see cref="Parse"/> (CPython 3.13/Windows hashlib.algorithms_available, ordinal case-sensitive).</summary>
    public static readonly IReadOnlySet<string> KnownAlgorithms = new HashSet<string>(StringComparer.Ordinal)
    {
        "blake2b", "blake2s", "md5", "md5-sha1", "ripemd160", "sha1", "sha224", "sha256", "sha384", "sha3_224",
        "sha3_256", "sha3_384", "sha3_512", "sha512", "sha512_224", "sha512_256", "shake_128", "shake_256", "sm3",
    };

    /// <summary>True if both name and hash are non-empty (Python <c>__bool__</c>).</summary>
    public bool IsValid => Name.Length > 0 && Hash.Length > 0;

    /// <summary>
    /// Parses <c>"name:hash"</c> splitting at the FIRST colon. Unknown algorithm (see <see cref="KnownAlgorithms"/>) yields
    /// <c>FileHash("", "")</c>. Vectors: docs/spec/testdata/metadata-filehash.json.
    /// </summary>
    public static FileHash Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var idx = value.IndexOf(':', StringComparison.Ordinal);
        var name = idx < 0 ? value : value[..idx];
        var hash = idx < 0 ? "" : value[(idx + 1)..];
        return KnownAlgorithms.Contains(name) ? new FileHash(name, hash) : new FileHash("", "");
    }

    /// <summary><c>"name:hash"</c>.</summary>
    public override string ToString() => Name + ":" + Hash;
}

/// <summary>
/// A web link as stored in ComicInfo <c>Web</c> (spec 02 §4 "Port recommendation"). Keeps the raw text so unedited links
/// are written back unchanged; <see cref="Uri"/> is set only for valid absolute http/https URLs. Invalid text never throws
/// while reading tags (U-03, SRC-14). Only http/https links may ever be rendered as clickable (spec 08 §1.12).
/// </summary>
/// <param name="Raw">Raw (trimmed) text.</param>
/// <param name="Uri">Parsed absolute http/https URI or null.</param>
public sealed record WebLink(string Raw, Uri? Uri)
{
    /// <summary>True if <see cref="Uri"/> is a valid http/https URI.</summary>
    public bool IsValid => Uri is not null;

    /// <summary>
    /// Parses a link: trims; a scheme-less "host.tld/..." is parsed as http:// for <see cref="Uri"/> while <see cref="Raw"/>
    /// keeps the input; only http/https accepted. Never throws; returns null only for null/whitespace input.
    /// Module core-metadata. Vectors: utils-split-urls.json.
    /// </summary>
    public static WebLink? TryParse(string? text)
    {
        var raw = text?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        Uri? uri = null;
        try
        {
            var hasScheme = raw.Contains("://", StringComparison.Ordinal);
            if (!hasScheme && raw.IndexOfAny([' ', '\t', '\r', '\n']) < 0 && LooksLikeHost(raw))
            {
                if (Uri.TryCreate("http://" + raw, UriKind.Absolute, out var prefixed))
                {
                    uri = prefixed;
                }
            }
            else if (hasScheme && Uri.TryCreate(raw, UriKind.Absolute, out var parsed) &&
                     (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps) && parsed.Host.Length > 0)
            {
                uri = parsed;
            }
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            uri = null;
        }

        return new WebLink(raw, uri);
    }

    private static bool LooksLikeHost(string s)
    {
        // "example.com", "example.com/path", "localhost:8080" - a dot (or port) in the authority part, nothing else odd.
        var end = s.IndexOfAny(['/', '?', '#']);
        var authority = end < 0 ? s : s[..end];
        return authority.Length > 0 && !authority.Contains('@', StringComparison.Ordinal) && (authority.Contains('.', StringComparison.Ordinal) || authority.Contains(':', StringComparison.Ordinal)) &&
               !authority.StartsWith('.') && !authority.EndsWith('.');
    }

    /// <summary>Text written to ComicInfo: <see cref="Raw"/> (keeps unedited links byte-identical).</summary>
    public override string ToString() => Raw;
}

/// <summary>
/// Series record returned by a metadata source search (spec 01 §2.5, spec 05 §7.13). Defined in Core because
/// identification and UI use it; filled by ComicBaeqqer.Online.
/// </summary>
public sealed class ComicSeries
{
    /// <summary>Source specific id (e.g. Comic Vine volume id as string).</summary>
    public string Id { get; set; } = "";

    /// <summary>Series name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Alternative names.</summary>
    public OrderedStringSet Aliases { get; set; } = new();

    /// <summary>Number of issues (may be stale for ongoing series, #846).</summary>
    public int? CountOfIssues { get; set; }

    /// <summary>Number of volumes (always null for Comic Vine).</summary>
    public int? CountOfVolumes { get; set; }

    /// <summary>Description (raw HTML from the source; render sanitized, convert with HtmlDescriptionCleaner).</summary>
    public string? Description { get; set; }

    /// <summary>Cover image URL ("" if none).</summary>
    public string ImageUrl { get; set; } = "";

    /// <summary>Publisher name ("" if unknown).</summary>
    public string Publisher { get; set; } = "";

    /// <summary>Start year (strictly parsed, T22).</summary>
    public int? StartYear { get; set; }

    /// <summary>Format (always null for Comic Vine).</summary>
    public string? Format { get; set; }

    /// <summary>Links (site detail URL).</summary>
    public List<WebLink> WebLinks { get; set; } = [];

    /// <summary>Deep copy.</summary>
    public ComicSeries Clone() => new()
    {
        Id = Id,
        Name = Name,
        Aliases = Aliases.Clone(),
        CountOfIssues = CountOfIssues,
        CountOfVolumes = CountOfVolumes,
        Description = Description,
        ImageUrl = ImageUrl,
        Publisher = Publisher,
        StartYear = StartYear,
        Format = Format,
        WebLinks = [.. WebLinks],
    };

    /// <inheritdoc />
    public override string ToString() => StartYear is null ? $"{Name} [{Id}]" : $"{Name} ({StartYear}) [{Id}]";
}
