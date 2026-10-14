namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Input of the complete KI-REQ-01 merge pipeline (docs/spec/10-known-github-issues.md §4, #845/#524/#780, SRC-01/02):
/// <code>
/// existing tags (in read order, TagMergeMode/TagMergeLists)
///   -> filename data (AddMissing, or Overlay when PreferFilename)          [only fields the tags lack, by default]
///   -> online match (OnlineMergeMode/OnlineMergeLists; ClearExistingOnOnline applies ONLY to this step and ONLY when Online != null)
///   -> explicit user edits / bulk values (UserEdits, always last, always win)
/// </code>
/// Search-term transformations (ignore leading numbers, year suppression, assumed issue 1, series override) never appear
/// here – they only affect identification (GD-26).
/// </summary>
public sealed record MetadataMergeInput
{
    /// <summary>Metadata read from each tag format, in read order (later overlays earlier). May be empty.</summary>
    public IReadOnlyList<GenericMetadata> TagsInReadOrder { get; init; } = [];

    /// <summary>Merge mode between tag formats (setting Metadata_Options.tag_merge, default Overlay).</summary>
    public MergeMode TagMergeMode { get; init; } = MergeMode.Overlay;

    /// <summary>Merge lists between tag formats (default true).</summary>
    public bool TagMergeLists { get; init; } = true;

    /// <summary>Metadata parsed from the file name, or null when filename parsing is off.</summary>
    public GenericMetadata? FromFilename { get; init; }

    /// <summary>True: filename data overlays tags; false (default): filename only fills missing fields.</summary>
    public bool PreferFilename { get; init; }

    /// <summary>Online match metadata (already post-processed by the caller, e.g. CBL transform, HTML cleanup), or null.</summary>
    public GenericMetadata? Online { get; init; }

    /// <summary>Merge mode for online data (Metadata_Options.metadata_merge, default Overlay).</summary>
    public MergeMode OnlineMergeMode { get; init; } = MergeMode.Overlay;

    /// <summary>Merge lists for online data (default true).</summary>
    public bool OnlineMergeLists { get; init; } = true;

    /// <summary>"Clear existing tags when applying downloaded metadata" (Auto_Tag.clear_tags). Ignored when <see cref="Online"/> is null (#845).</summary>
    public bool ClearExistingOnOnline { get; init; }

    /// <summary>Explicit user edits / bulk values, applied last.</summary>
    public MetadataPatch? UserEdits { get; init; }
}

/// <summary>
/// Pure merge functions (KI-REQ-01 API). Inputs are never mutated; results are new instances that share no objects with
/// the inputs (B-11). Module core-metadata.
/// </summary>
public static class MetadataMerger
{
    /// <summary>
    /// Returns a deep copy of <paramref name="target"/> with <paramref name="source"/> overlaid (see
    /// <see cref="GenericMetadata.Overlay"/> for the semantics).
    /// </summary>
    public static GenericMetadata Overlay(GenericMetadata target, GenericMetadata source, MergeMode mode, bool mergeLists) =>
        throw new NotImplementedException("core-metadata: see docs/spec/01-metadata-and-tags.md §3.5");

    /// <summary>
    /// List merge (Python <c>merge_lists</c>, spec 01 §4.2) de-duplicating by <paramref name="key"/> (normally
    /// NormFold(item.ToString())). Overlay: old positions kept, new spelling wins, new-only items appended in new order.
    /// AddMissing (fixed B-12): old items first in original order with old spelling, then new-only items.
    /// Duplicates inside one side collapse. Vectors: metadata-merge-lists.json (<c>overlay</c>, <c>add_missing_port</c>).
    /// </summary>
    public static List<T> MergeLists<T>(IEnumerable<T> oldItems, IEnumerable<T> newItems, Func<T, string> key, MergeMode mode) =>
        throw new NotImplementedException("core-metadata: see docs/spec/01-metadata-and-tags.md §4.2, B-12");

    /// <summary>Applies explicit edits to a copy of <paramref name="target"/> (see <see cref="MetadataPatch"/>).</summary>
    /// <exception cref="ArgumentException">A field is listed in more than one patch set.</exception>
    public static GenericMetadata ApplyPatch(GenericMetadata target, MetadataPatch patch) =>
        throw new NotImplementedException("core-metadata: see docs/spec/10-known-github-issues.md KI-REQ-01, #853");

    /// <summary>Runs the full pipeline described on <see cref="MetadataMergeInput"/> and returns the merged result.</summary>
    public static GenericMetadata Compose(MetadataMergeInput input) =>
        throw new NotImplementedException("core-metadata: see docs/spec/10-known-github-issues.md KI-REQ-01; docs/spec/07-renamer-cbl-cli-settings.md §6.5");

    /// <summary>
    /// The "empty" test of the merge (spec 01 §4.3): null, "" and empty collections are empty; numbers and booleans never are.
    /// Whitespace-only strings are NOT empty (UI input must be trimmed before it reaches the model).
    /// </summary>
    public static bool IsEmptyValue(object? value) => value switch
    {
        null => true,
        string s => s.Length == 0,
        System.Collections.ICollection c => c.Count == 0,
        _ => false,
    };
}
