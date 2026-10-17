using System.Globalization;
using System.Text.Json;

namespace ComicBaeqqer.Web.Services.Layout;

/// <summary>Limits and defaults of the resizable workspace (plan 08 section 8.5). All sizes are CSS pixels.</summary>
public static class LayoutLimits
{
    /// <summary>Current version of the stored layout document.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Minimum width of the left column (Freigaben + Projekte).</summary>
    public const int LeftMin = 200;

    /// <summary>Maximum width of the left column.</summary>
    public const int LeftMax = 640;

    /// <summary>Default width of the left column.</summary>
    public const int LeftDefault = 300;

    /// <summary>Minimum width of the right column (preview + editor).</summary>
    public const int RightMin = 260;

    /// <summary>Maximum width of the right column.</summary>
    public const int RightMax = 900;

    /// <summary>Default width of the right column.</summary>
    public const int RightDefault = 380;

    /// <summary>Width of a collapsed column (rail with icons).</summary>
    public const int RailWidth = 44;

    /// <summary>Width of a splitter handle.</summary>
    public const int SplitterWidth = 8;

    /// <summary>Minimum width of the center column (file list); side columns shrink before it does.</summary>
    public const int CenterMin = 360;

    /// <summary>Below this viewport width both side columns collapse automatically (overlay instead of a fixed column).</summary>
    public const int NarrowBreakpoint = 960;

    /// <summary>Clamps <paramref name="value"/> into [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public static int Clamp(int value, int min, int max) => Math.Min(Math.Max(value, min), max);
}

/// <summary>
/// Persisted workspace layout. Immutable; tolerant (<see cref="Sanitize"/>) so that no stored value can make the page unusable.
/// Fields added later (preview height, dialog sizes, list columns) are optional JSON properties, so the version only changes
/// for incompatible meaning changes.
/// </summary>
public sealed record LayoutState
{
    /// <summary>Document version (see <see cref="LayoutLimits.CurrentVersion"/>).</summary>
    public int Version { get; init; } = LayoutLimits.CurrentVersion;

    /// <summary>Width of the left column in pixels.</summary>
    public int LeftWidth { get; init; } = LayoutLimits.LeftDefault;

    /// <summary>Width of the right column in pixels.</summary>
    public int RightWidth { get; init; } = LayoutLimits.RightDefault;

    /// <summary>The left column is collapsed to a rail.</summary>
    public bool LeftCollapsed { get; init; }

    /// <summary>The right column is collapsed to a rail.</summary>
    public bool RightCollapsed { get; init; }

    /// <summary>The "Freigaben" section of the left column is collapsed.</summary>
    public bool RootsCollapsed { get; init; }

    /// <summary>The "Projekte" section of the left column is collapsed.</summary>
    public bool ProjectsCollapsed { get; init; }

    /// <summary>The default layout.</summary>
    public static LayoutState Default { get; } = new();

    /// <summary>Returns a copy with every value inside its limits and the current version.</summary>
    public LayoutState Sanitize() => this with
    {
        Version = LayoutLimits.CurrentVersion,
        LeftWidth = LayoutLimits.Clamp(LeftWidth, LayoutLimits.LeftMin, LayoutLimits.LeftMax),
        RightWidth = LayoutLimits.Clamp(RightWidth, LayoutLimits.RightMin, LayoutLimits.RightMax),
    };
}

/// <summary>Tolerant (de)serialization of <see cref="LayoutState"/>: bad input yields defaults, never an exception.</summary>
public static class LayoutJson
{
    /// <summary>Serializes the (sanitized) state.</summary>
    public static string Serialize(LayoutState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var s = state.Sanitize();
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["version"] = s.Version,
            ["leftWidth"] = s.LeftWidth,
            ["rightWidth"] = s.RightWidth,
            ["leftCollapsed"] = s.LeftCollapsed,
            ["rightCollapsed"] = s.RightCollapsed,
            ["rootsCollapsed"] = s.RootsCollapsed,
            ["projectsCollapsed"] = s.ProjectsCollapsed,
        });
    }

    /// <summary>
    /// Parses a stored document. Unknown properties are ignored, properties of the wrong type fall back to the default,
    /// numbers are clamped into their limits, invalid JSON gives the default state.
    /// </summary>
    public static LayoutState Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return LayoutState.Default;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return LayoutState.Default;
            }

            var d = LayoutState.Default;
            return new LayoutState
            {
                LeftWidth = ReadInt(root, "leftWidth", d.LeftWidth),
                RightWidth = ReadInt(root, "rightWidth", d.RightWidth),
                LeftCollapsed = ReadBool(root, "leftCollapsed", d.LeftCollapsed),
                RightCollapsed = ReadBool(root, "rightCollapsed", d.RightCollapsed),
                RootsCollapsed = ReadBool(root, "rootsCollapsed", d.RootsCollapsed),
                ProjectsCollapsed = ReadBool(root, "projectsCollapsed", d.ProjectsCollapsed),
            }.Sanitize();
        }
        catch (JsonException)
        {
            return LayoutState.Default;
        }
    }

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return fallback;
        }

        if (value.TryGetInt32(out var i))
        {
            return i;
        }

        return value.TryGetDouble(out var dbl) && double.IsFinite(dbl)
            ? (int)Math.Clamp(dbl, int.MinValue, int.MaxValue)
            : fallback;
    }

    private static bool ReadBool(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var value) && (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            ? value.GetBoolean()
            : fallback;
}

/// <summary>The layout that is really applied for a viewport width (stored values stay untouched).</summary>
/// <param name="LeftWidth">Width of the expanded left column.</param>
/// <param name="RightWidth">Width of the expanded right column.</param>
/// <param name="LeftCollapsed">Left column shown as rail (stored flag or narrow window).</param>
/// <param name="RightCollapsed">Right column shown as rail (stored flag or narrow window).</param>
/// <param name="Narrow">The window is below <see cref="LayoutLimits.NarrowBreakpoint"/>.</param>
public sealed record EffectiveLayout(int LeftWidth, int RightWidth, bool LeftCollapsed, bool RightCollapsed, bool Narrow)
{
    /// <summary>Computes the applied layout; an unknown viewport (null/0) counts as wide.</summary>
    public static EffectiveLayout Compute(LayoutState state, int? viewportWidth)
    {
        ArgumentNullException.ThrowIfNull(state);
        var s = state.Sanitize();
        var narrow = viewportWidth is > 0 && viewportWidth < LayoutLimits.NarrowBreakpoint;
        var leftCollapsed = s.LeftCollapsed || narrow;
        var rightCollapsed = s.RightCollapsed || narrow;
        var left = s.LeftWidth;
        var right = s.RightWidth;

        if (viewportWidth is > 0 && !narrow)
        {
            var available = viewportWidth.Value - LayoutLimits.CenterMin - (2 * LayoutLimits.SplitterWidth) - 32;
            var wanted = (leftCollapsed ? 0 : left) + (rightCollapsed ? 0 : right);
            if (wanted > available && wanted > 0)
            {
                // proportional shrink, never below the minimum widths
                var factor = Math.Max(available, 0) / (double)wanted;
                left = LayoutLimits.Clamp((int)Math.Floor(left * factor), LayoutLimits.LeftMin, left);
                right = LayoutLimits.Clamp((int)Math.Floor(right * factor), LayoutLimits.RightMin, right);
            }
        }

        return new EffectiveLayout(left, right, leftCollapsed, rightCollapsed, narrow);
    }

    /// <summary>Value of the CSS custom properties the grid uses for the expanded columns.</summary>
    public string Variables() => string.Create(CultureInfo.InvariantCulture, $"--cb-left:{LeftWidth}px;--cb-right:{RightWidth}px;");

    /// <summary>CSS value of grid-template-columns for the five tracks (left, splitter, center, splitter, right).</summary>
    public string GridColumns() => string.Create(CultureInfo.InvariantCulture,
        $"{(LeftCollapsed ? $"{LayoutLimits.RailWidth}px" : "var(--cb-left)")} {(LeftCollapsed ? 0 : LayoutLimits.SplitterWidth)}px minmax(0,1fr) {(RightCollapsed ? 0 : LayoutLimits.SplitterWidth)}px {(RightCollapsed ? $"{LayoutLimits.RailWidth}px" : "var(--cb-right)")}");
}
