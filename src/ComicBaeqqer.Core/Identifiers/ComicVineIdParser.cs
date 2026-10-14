namespace ComicBaeqqer.Core.Identifiers;

/// <summary>Kind of a Comic Vine id.</summary>
public enum ComicVineIdKind
{
    /// <summary>Volume (= series), type prefix 4050.</summary>
    Volume,

    /// <summary>Issue, type prefix 4000.</summary>
    Issue,
}

/// <summary>A parsed Comic Vine id.</summary>
/// <param name="Kind">Kind.</param>
/// <param name="Id">Numeric id text without prefix (e.g. "4605").</param>
public sealed record ComicVineId(ComicVineIdKind Kind, string Id)
{
    /// <summary>"4050-4605" / "4000-140529".</summary>
    public override string ToString() => (Kind == ComicVineIdKind.Volume ? "4050-" : "4000-") + Id;
}

/// <summary>
/// Parser for Comic Vine ids and URLs (docs/plans/05-autotag-volume-id.md "Parser für IDs/URLs"): accepts <c>n</c> (kind =
/// <c>defaultKind</c>), <c>4050-n</c>, <c>4000-n</c> and URLs ending in <c>/4050-n/</c> or <c>/4000-n/</c> (also with query or
/// fragment, also api URLs). Everything else is rejected. Pure. Module core-templates-renamer.
/// </summary>
public static class ComicVineIdParser
{
    /// <summary>Parses one id/URL.</summary>
    public static bool TryParse(string? text, ComicVineIdKind defaultKind, out ComicVineId? id) =>
        throw new NotImplementedException("core-templates-renamer: see docs/plans/05-autotag-volume-id.md (Technische Umsetzung)");

    /// <summary>Parses a list separated by commas, whitespace or line breaks; invalid pieces are returned separately (red marker in the dialog).</summary>
    public static (IReadOnlyList<ComicVineId> Ids, IReadOnlyList<string> Invalid) ParseList(string? text, ComicVineIdKind defaultKind) =>
        throw new NotImplementedException("core-templates-renamer: see docs/plans/05-autotag-volume-id.md (Auto-Tag-Dialog)");
}
