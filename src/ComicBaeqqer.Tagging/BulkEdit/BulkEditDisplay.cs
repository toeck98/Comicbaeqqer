using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Tagging.BulkEdit;

/// <summary>Helper: current metadata snapshot type used by the bulk editor UI ("‹verschiedene›" detection).</summary>
public static class BulkEditDisplay
{
    private const int MaxTopValues = 5;

    /// <summary>
    /// Summarises the values of a field over many files: the common value, or null + the most frequent values with counts
    /// (tooltip "häufigste Werte"). Module bulk-edit.
    /// </summary>
    /// <remarks>
    /// Values are the display texts of <see cref="BulkEditEvaluator.DisplayText"/>; an empty field is the empty string. All files
    /// equal (also all empty) -> CommonValue is that value (possibly ""); otherwise null. TopValues is ordered by count descending,
    /// then by value (ordinal), limited to five entries. Fields that are not bulk-editable and an empty file list yield ("", []).
    /// </remarks>
    public static (string? CommonValue, IReadOnlyList<(string Value, int Count)> TopValues) Summarize(IReadOnlyList<GenericMetadata> files, MetadataField field)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0 || FieldEditModes.For(field).Count == 0)
        {
            return ("", []);
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = BulkEditEvaluator.DisplayText(file, field) ?? "";
            counts[text] = counts.GetValueOrDefault(text) + 1;
        }

        var top = counts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(MaxTopValues)
            .Select(pair => (pair.Key, pair.Value))
            .ToList();
        return (counts.Count == 1 ? top[0].Key : null, top);
    }
}
