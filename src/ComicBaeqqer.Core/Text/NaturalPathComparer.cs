namespace ComicBaeqqer.Core.Text;

/// <summary>
/// The ONE deterministic natural sort used for archive page order, file lists and CLI-like file expansion – identical on
/// every OS (fixes SRC-19/U-12; spec 02 §1.4 "Port specification", spec 03 §4.12). Components are split on '/' and '\',
/// the last component into stem + extension; components compared with a chunked, case-insensitive, numeric-aware compare;
/// final tie-breaker ordinal. Total and stable. Vectors: utils-os-sorted.json, archives-natural-sort-*.json.
/// Module core-metadata (text utils). Keep stable once released: ComicInfo <c>Page/@Image</c> depends on it.
/// </summary>
public sealed class NaturalPathComparer : IComparer<string>
{
    /// <summary>Shared instance.</summary>
    public static readonly NaturalPathComparer Instance = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.4, docs/spec/03-archives.md §4.12");
}
