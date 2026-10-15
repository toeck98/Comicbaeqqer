using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Tagging.Settings;

/// <summary>Validation outcome of a settings object.</summary>
/// <param name="Errors">Property path (e.g. "FileRename.Template", "IssueIdentifier.SeriesMatchSearchThreshold") -> English message.</param>
public sealed record SettingsValidationResult(IReadOnlyDictionary<string, string> Errors)
{
    /// <summary>True if there are no errors.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// User settings persistence (docs/ARCHITECTURE.md "Configuration" level 2; spec 07 §7.6, spec 09 §11.10, KI-REQ-13):
/// <list type="bullet">
/// <item>Load TOLERANT: missing file = defaults; corrupt file = defaults + warning (file kept as settings.json.corrupt-&lt;ts&gt;); unknown keys ignored with warning; invalid values (wrong type, out of range, unknown enum such as "Overlay " or "foo") replaced by the default + warning; never throws at startup (CLI-20, #687, #32, #567).</item>
/// <item>Normalisation on load and save: publisher filter (CLI-22), protofolius => allow letter, only_move => move, thresholds clamped, padding 0..10.</item>
/// <item>Save ATOMIC: validate first (template via IMetadataTemplateFormatter.Validate, rename dir inside roots, source id registered), write temp + flush + replace, keep settings.json.bak (CLI-16); errors returned, never "saved" on failure (CLI-15).</item>
/// <item>Secrets (API keys) encrypted with <see cref="ISecretProtector"/>; <see cref="Current"/> holds plaintext in memory only.</item>
/// <item>Change notification after a successful save; running jobs keep their snapshot (KI-REQ-12).</item>
/// </list>
/// Thread-safe singleton. Module tagging-services.
/// </summary>
public interface ISettingsStore
{
    /// <summary>Current settings snapshot. Treat as READ-ONLY; edit a <see cref="AppSettings.Clone"/> and call <see cref="SaveAsync"/>.</summary>
    AppSettings Current { get; }

    /// <summary>Warnings produced by the last load (shown to admins on the settings page).</summary>
    IReadOnlyList<string> LoadWarnings { get; }

    /// <summary>Loads (or reloads) the settings file. Never throws for file content problems.</summary>
    Task LoadAsync(CancellationToken cancellationToken);

    /// <summary>Validates without saving.</summary>
    SettingsValidationResult Validate(AppSettings settings);

    /// <summary>Validates, normalises and atomically saves; on success replaces <see cref="Current"/> and raises <see cref="Changed"/>.</summary>
    Task<SettingsValidationResult> SaveAsync(AppSettings settings, CancellationToken cancellationToken);

    /// <summary>Raised after a successful save/reload with the new snapshot (handlers must not block; UI marshals with InvokeAsync).</summary>
    event EventHandler<AppSettings>? Changed;
}

/// <summary>Encrypts secrets in settings.json (implemented in Web with ASP.NET Data Protection; default = plain text).</summary>
public interface ISecretProtector
{
    /// <summary>Protects a secret (null stays null).</summary>
    string? Protect(string? plaintext);

    /// <summary>Unprotects a secret; returns null (and the store logs a warning) when it cannot be decrypted.</summary>
    string? Unprotect(string? protectedText);
}

/// <summary>Pass-through <see cref="ISecretProtector"/> (complete; replaced by the Web project).</summary>
public sealed class PlainTextSecretProtector : ISecretProtector
{
    /// <inheritdoc />
    public string? Protect(string? plaintext) => plaintext;

    /// <inheritdoc />
    public string? Unprotect(string? protectedText) => protectedText;
}

/// <summary>Adapter exposing the online parts of <see cref="AppSettings"/> to ComicBaeqqer.Online (complete).</summary>
public sealed class SettingsOnlineSettingsProvider : IOnlineSettingsProvider
{
    private readonly ISettingsStore _store;

    /// <summary>Creates the adapter.</summary>
    public SettingsOnlineSettingsProvider(ISettingsStore store)
    {
        _store = store;
    }

    /// <inheritdoc />
    public OnlineSettingsSnapshot Current
    {
        get
        {
            var sources = _store.Current.Sources;
            return new OnlineSettingsSnapshot(sources.ComicVine, sources.Cache, sources.Images);
        }
    }
}
