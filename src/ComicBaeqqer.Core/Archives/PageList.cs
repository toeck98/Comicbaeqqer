namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Page detection rules (Python <c>get_page_name_list</c>, docs/spec/02-utils-issuestring-publishers.md §1.12,
/// docs/spec/03-archives.md §4.7). Module core-archives.
/// </summary>
public static class PageList
{
    /// <summary>
    /// Fixed, documented image extension set (case-insensitive; must stay stable once released because ComicInfo page
    /// indices depend on it). Page counting does not depend on decoder availability (#752).
    /// </summary>
    public static readonly IReadOnlySet<string> DefaultImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff", ".jxl", ".heic", ".heif",
    };

    /// <summary>
    /// Filters and sorts archive entries into the page list: NaturalPathComparer order, extension in
    /// <paramref name="imageExtensions"/>, basename not starting with '.', no path component "__MACOSX" (documented deviation);
    /// both '/' and '\' are separators. Vectors: utils-page-name-list.json, archives-page-list.json.
    /// </summary>
    public static IReadOnlyList<string> FromEntries(IEnumerable<string> entryNames, IReadOnlySet<string>? imageExtensions = null) =>
        throw new NotImplementedException("core-archives: see docs/spec/02-utils-issuestring-publishers.md §1.12");

    /// <summary>
    /// Scanner page heuristic (spec 03 §4.8): index of the last page if it looks like a scanner credit, else null.
    /// Lengths in code points. Vectors: archives-scanner-page.json.
    /// </summary>
    public static int? GuessScannerPageIndex(IReadOnlyList<string> pageNames) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.8");
}

/// <summary>
/// Original-hash computation for <c>ScanInformation sum:</c> (docs/spec/03-archives.md §4.9 step 5 "Port"): file opened
/// read-only with FileShare.Read (SRC-12), streamed; algorithm names case-insensitive; SHAKE digests 16/32 bytes.
/// Module core-archives.
/// </summary>
public static class FileHashing
{
    /// <summary>Algorithms supported on this platform (lowercase Python names).</summary>
    public static IReadOnlyList<string> SupportedAlgorithms =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.9");

    /// <summary>Computes the hash; null + no exception if the algorithm is unsupported (caller reports a settings warning).</summary>
    public static Task<Metadata.FileHash?> ComputeAsync(string path, string algorithm, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/spec/03-archives.md §4.9, SRC-12");
}
