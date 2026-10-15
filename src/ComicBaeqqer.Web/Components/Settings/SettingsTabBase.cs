using System.Globalization;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.AspNetCore.Components;

namespace ComicBaeqqer.Web.Components.Settings;

/// <summary>
/// Base class of all settings tabs (module web-dialogs-projects). Carries the frozen parameters <see cref="Settings"/> (editable clone of
/// the settings, bind directly) and <see cref="Validation"/> (errors keyed by property path, as returned by ISettingsStore).
/// </summary>
public abstract class SettingsTabBase : ComponentBase
{
    /// <summary>Editable settings clone owned by the settings page.</summary>
    [Parameter]
    public AppSettings Settings { get; set; } = new();

    /// <summary>Validation result of the last save attempt (null = not validated yet).</summary>
    [Parameter]
    public SettingsValidationResult? Validation { get; set; }

    /// <summary>German error text of a property path (null = valid).</summary>
    protected string? Err(string path) => SettingsValidationText.ErrorFor(Validation, path);

    /// <summary>Parses a number from an input event (invariant culture); null for invalid input.</summary>
    protected static int? ParseInt(object? value) =>
        int.TryParse(value?.ToString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
}
