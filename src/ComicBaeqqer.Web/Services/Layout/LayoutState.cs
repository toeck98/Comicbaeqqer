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

    /// <summary>Minimum height of the "Freigaben" section when it is resizable (splitter towards "Projekte").</summary>
    public const int RootsMin = 80;

    /// <summary>Maximum height of the "Freigaben" section.</summary>
    public const int RootsMax = 800;

    /// <summary>Default height of the "Freigaben" section.</summary>
    public const int RootsDefault = 240;

    /// <summary>Width of a collapsed column (rail with icons).</summary>
    public const int RailWidth = 44;

    /// <summary>Width of a splitter handle.</summary>
    public const int SplitterWidth = 8;

    /// <summary>Minimum width of the center column (file list); side columns shrink before it does.</summary>
    public const int CenterMin = 360;

    /// <summary>Below this viewport width both side columns collapse automatically (overlay instead of a fixed column).</summary>
    public const int NarrowBreakpoint = 960;

    /// <summary>Minimum fixed height of the page preview (plan 08 8.3).</summary>
    public const int PreviewMin = 150;

    /// <summary>Maximum fixed height of the page preview.</summary>
    public const int PreviewMax = 900;

    /// <summary>Default fixed height of the page preview.</summary>
    public const int PreviewDefault = 400;

    /// <summary>Step of the +/- keys of the preview.</summary>
    public const int PreviewStep = 50;

    /// <summary>Minimum tile size (cover height) of the tile view.</summary>
    public const int TileMin = 100;

    /// <summary>Maximum tile size of the tile view.</summary>
    public const int TileMax = 400;

    /// <summary>Default tile size of the tile view.</summary>
    public const int TileDefault = 150;

    /// <summary>Minimum width of a resizable file list column.</summary>
    public const int ColumnMin = 40;

    /// <summary>Maximum width of a resizable file list column.</summary>
    public const int ColumnMax = 800;

    /// <summary>Minimum width/height of a resizable dialog.</summary>
    public const int DialogMin = 320;

    /// <summary>Maximum width/height of a resizable dialog.</summary>
    public const int DialogMax = 4000;

    /// <summary>Maximum number of stored entries per collection (columns, dialogs).</summary>
    public const int MaxEntries = 32;

    /// <summary>Maximum length of a stored key.</summary>
    public const int MaxKeyLength = 64;

    /// <summary>List view id.</summary>
    public const string ViewList = "list";

    /// <summary>Tile view id.</summary>
    public const string ViewTiles = "tiles";

    /// <summary>Clamps <paramref name="value"/> into [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public static int Clamp(int value, int min, int max) => Math.Min(Math.Max(value, min), max);
}

/// <summary>Stored size of a resizable dialog (CSS pixels).</summary>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
public sealed record DialogSize(int Width, int Height);

/// <summary>
/// Persisted workspace layout. Immutable; tolerant (<see cref="Sanitize"/>) so that no stored value can make the page unusable.
/// Fields added later (preview height, dialog sizes, list columns) are optional JSON properties, so the version only changes
/// for incompatible meaning changes.
/// </summary>
public sealed record LayoutState : IEquatable<LayoutState>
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

    /// <summary>Height of the "Freigaben" section in pixels (splitter between "Freigaben" and "Projekte").</summary>
    public int RootsHeight { get; init; } = LayoutLimits.RootsDefault;

    /// <summary>Fixed height of the page preview in pixels (plan 08 8.3, also moved by the splitter below it).</summary>
    public int PreviewHeight { get; init; } = LayoutLimits.PreviewDefault;

    /// <summary>The preview fits the column width instead of the fixed height ("An Spalte anpassen").</summary>
    public bool PreviewFit { get; init; }

    /// <summary>Tile size (cover height in pixels) of the explorer tile view.</summary>
    public int TileSize { get; init; } = LayoutLimits.TileDefault;

    /// <summary>File list view: <see cref="LayoutLimits.ViewList"/> or <see cref="LayoutLimits.ViewTiles"/>.</summary>
    public string ListView { get; init; } = LayoutLimits.ViewList;

    /// <summary>Sorted file list column (enum name) or null for the default.</summary>
    public string? SortColumn { get; init; }

    /// <summary>The sort is descending.</summary>
    public bool SortDescending { get; init; }

    /// <summary>Widths of the file list columns by column name (missing = default).</summary>
    public IReadOnlyDictionary<string, int> ColumnWidths { get; init; } = EmptyWidths;

    /// <summary>Order of the file list columns (column names); null = default order.</summary>
    public IReadOnlyList<string>? ColumnOrder { get; init; }

    /// <summary>Visible file list columns (column names); null = default selection.</summary>
    public IReadOnlyList<string>? VisibleColumns { get; init; }

    /// <summary>Sizes of resizable dialogs by dialog key.</summary>
    public IReadOnlyDictionary<string, DialogSize> DialogSizes { get; init; } = EmptySizes;

    // declared before Default: static initializers run in textual order
    private static readonly IReadOnlyDictionary<string, int> EmptyWidths = new Dictionary<string, int>();

    private static readonly IReadOnlyDictionary<string, DialogSize> EmptySizes = new Dictionary<string, DialogSize>();

    /// <summary>The default layout.</summary>
    public static LayoutState Default { get; } = new();

    /// <summary>Value equality including the collections (compares the serialized form).</summary>
    public bool Equals(LayoutState? other) => other is not null && (ReferenceEquals(this, other) || LayoutJson.Serialize(this) == LayoutJson.Serialize(other));

    /// <inheritdoc />
    public override int GetHashCode() => LayoutJson.Serialize(this).GetHashCode(StringComparison.Ordinal);

    /// <summary>Returns a copy with every value inside its limits and the current version.</summary>
    public LayoutState Sanitize() => this with
    {
        Version = LayoutLimits.CurrentVersion,
        LeftWidth = LayoutLimits.Clamp(LeftWidth, LayoutLimits.LeftMin, LayoutLimits.LeftMax),
        RightWidth = LayoutLimits.Clamp(RightWidth, LayoutLimits.RightMin, LayoutLimits.RightMax),
        RootsHeight = LayoutLimits.Clamp(RootsHeight, LayoutLimits.RootsMin, LayoutLimits.RootsMax),
        PreviewHeight = LayoutLimits.Clamp(PreviewHeight, LayoutLimits.PreviewMin, LayoutLimits.PreviewMax),
        TileSize = LayoutLimits.Clamp(TileSize, LayoutLimits.TileMin, LayoutLimits.TileMax),
        ListView = ListView == LayoutLimits.ViewTiles ? LayoutLimits.ViewTiles : LayoutLimits.ViewList,
        SortColumn = ValidKey(SortColumn) ? SortColumn : null,
        ColumnWidths = (ColumnWidths ?? EmptyWidths)
            .Where(p => ValidKey(p.Key))
            .Take(LayoutLimits.MaxEntries)
            .ToDictionary(p => p.Key, p => LayoutLimits.Clamp(p.Value, LayoutLimits.ColumnMin, LayoutLimits.ColumnMax), StringComparer.Ordinal),
        ColumnOrder = SanitizeNames(ColumnOrder),
        VisibleColumns = SanitizeNames(VisibleColumns),
        DialogSizes = (DialogSizes ?? EmptySizes)
            .Where(p => ValidKey(p.Key) && p.Value is not null)
            .Take(LayoutLimits.MaxEntries)
            .ToDictionary(
                p => p.Key,
                p => new DialogSize(
                    LayoutLimits.Clamp(p.Value.Width, LayoutLimits.DialogMin, LayoutLimits.DialogMax),
                    LayoutLimits.Clamp(p.Value.Height, LayoutLimits.DialogMin, LayoutLimits.DialogMax)),
                StringComparer.Ordinal),
    };

    private static bool ValidKey(string? key) => !string.IsNullOrWhiteSpace(key) && key.Length <= LayoutLimits.MaxKeyLength;

    private static List<string>? SanitizeNames(IReadOnlyList<string>? names) =>
        names?.Where(ValidKey).Distinct(StringComparer.Ordinal).Take(LayoutLimits.MaxEntries).ToList();
}

/// <summary>Tolerant (de)serialization of <see cref="LayoutState"/>: bad input yields defaults, never an exception.</summary>
public static class LayoutJson
{
    /// <summary>Serializes the (sanitized) state.</summary>
    public static string Serialize(LayoutState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var s = state.Sanitize();
        var document = new Dictionary<string, object>
        {
            ["version"] = s.Version,
            ["leftWidth"] = s.LeftWidth,
            ["rightWidth"] = s.RightWidth,
            ["leftCollapsed"] = s.LeftCollapsed,
            ["rightCollapsed"] = s.RightCollapsed,
            ["rootsCollapsed"] = s.RootsCollapsed,
            ["projectsCollapsed"] = s.ProjectsCollapsed,
            ["rootsHeight"] = s.RootsHeight,
            ["previewHeight"] = s.PreviewHeight,
            ["previewFit"] = s.PreviewFit,
            ["tileSize"] = s.TileSize,
            ["listView"] = s.ListView,
            ["sortDescending"] = s.SortDescending,
            ["columnWidths"] = new SortedDictionary<string, int>(s.ColumnWidths.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal),
            ["dialogSizes"] = new SortedDictionary<string, int[]>(s.DialogSizes.ToDictionary(p => p.Key, p => new[] { p.Value.Width, p.Value.Height }), StringComparer.Ordinal),
        };
        if (s.SortColumn is not null)
        {
            document["sortColumn"] = s.SortColumn;
        }

        if (s.ColumnOrder is not null)
        {
            document["columnOrder"] = s.ColumnOrder;
        }

        if (s.VisibleColumns is not null)
        {
            document["visibleColumns"] = s.VisibleColumns;
        }

        return JsonSerializer.Serialize(document);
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
                RootsHeight = ReadInt(root, "rootsHeight", d.RootsHeight),
                PreviewHeight = ReadInt(root, "previewHeight", d.PreviewHeight),
                PreviewFit = ReadBool(root, "previewFit", d.PreviewFit),
                TileSize = ReadInt(root, "tileSize", d.TileSize),
                ListView = ReadString(root, "listView") ?? d.ListView,
                SortColumn = ReadString(root, "sortColumn"),
                SortDescending = ReadBool(root, "sortDescending", d.SortDescending),
                ColumnWidths = ReadWidths(root, "columnWidths"),
                ColumnOrder = ReadNames(root, "columnOrder"),
                VisibleColumns = ReadNames(root, "visibleColumns"),
                DialogSizes = ReadSizes(root, "dialogSizes"),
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

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Dictionary<string, int> ReadWidths(JsonElement root, string name)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (root.TryGetProperty(name, out var obj) && obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in obj.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var d) && double.IsFinite(d))
                {
                    result[p.Name] = (int)Math.Clamp(d, int.MinValue, int.MaxValue);
                }
            }
        }

        return result;
    }

    private static Dictionary<string, DialogSize> ReadSizes(JsonElement root, string name)
    {
        var result = new Dictionary<string, DialogSize>(StringComparer.Ordinal);
        if (root.TryGetProperty(name, out var obj) && obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in obj.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 2
                    && p.Value[0].ValueKind == JsonValueKind.Number && p.Value[1].ValueKind == JsonValueKind.Number
                    && p.Value[0].TryGetDouble(out var w) && p.Value[1].TryGetDouble(out var h) && double.IsFinite(w) && double.IsFinite(h))
                {
                    result[p.Name] = new DialogSize((int)Math.Clamp(w, int.MinValue, int.MaxValue), (int)Math.Clamp(h, int.MinValue, int.MaxValue));
                }
            }
        }

        return result;
    }

    private static List<string>? ReadNames(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
    }

    private static bool ReadBool(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var value) && (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            ? value.GetBoolean()
            : fallback;
}

/// <summary>
/// The layout that is really applied for a viewport width (stored values stay untouched). Only expanded columns of a wide window
/// shrink to fit; collapsed columns and the narrow mode keep the stored widths, which the overlays use (plan 13 section 13.1).
/// </summary>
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
                // proportional shrink, never below the minimum widths; a collapsed column keeps its stored width for the overlay
                var factor = Math.Max(available, 0) / (double)wanted;
                left = leftCollapsed ? left : LayoutLimits.Clamp((int)Math.Floor(left * factor), LayoutLimits.LeftMin, left);
                right = rightCollapsed ? right : LayoutLimits.Clamp((int)Math.Floor(right * factor), LayoutLimits.RightMin, right);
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
