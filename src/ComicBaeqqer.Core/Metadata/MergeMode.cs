namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// Merge mode (Python <c>merge.Mode</c>, docs/spec/01-metadata-and-tags.md §4.1). Persisted as <c>"overlay"</c> /
/// <c>"add_missing"</c> (snake_case lower). Unknown values are rejected at settings load (replaced by the default + warning,
/// KI-REQ-13) instead of silently falling back.
/// </summary>
public enum MergeMode
{
    /// <summary>New non-empty values overwrite existing ones (default). <c>0</c>, <c>false</c> from new DO overwrite; <c>null</c>/<c>""</c>/empty collections never do.</summary>
    Overlay = 0,

    /// <summary>Existing values are kept; only missing (null/""/empty) fields are filled from new.</summary>
    AddMissing = 1,
}

/// <summary>String conversion for <see cref="MergeMode"/> (complete).</summary>
public static class MergeModeExtensions
{
    /// <summary>Settings/JSON value: "overlay" or "add_missing".</summary>
    public static string ToSettingValue(this MergeMode mode) => mode == MergeMode.AddMissing ? "add_missing" : "overlay";

    /// <summary>Case-insensitive parse of "overlay"/"add_missing" (also "AddMissing"/"add missing").</summary>
    public static bool TryParse(string? value, out MergeMode mode)
    {
        mode = MergeMode.Overlay;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var v = value.Trim().Replace(" ", "_", StringComparison.Ordinal);
        if (v.Equals("overlay", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (v.Equals("add_missing", StringComparison.OrdinalIgnoreCase) || v.Equals("addmissing", StringComparison.OrdinalIgnoreCase))
        {
            mode = MergeMode.AddMissing;
            return true;
        }

        return false;
    }
}
