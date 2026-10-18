using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Level of a setup hint: the missing download folder is only an info, everything else a warning.</summary>
public enum SetupHintLevel
{
    /// <summary>Low level (information).</summary>
    Info,

    /// <summary>Something is missing that blocks filing.</summary>
    Warning,
}

/// <summary>One setup hint of plan 11 section 11.2.</summary>
/// <param name="StateKey">Identifies the state the hint describes; hiding the hint for good is bound to it.</param>
/// <param name="Text">German text of the banner.</param>
/// <param name="Level">Info or warning.</param>
public sealed record SetupHint(string StateKey, string Text, SetupHintLevel Level);

/// <summary>Pure logic of the setup hint (plan 11 11.2): the first matching case wins; null = the library is set up completely.</summary>
public static class SetupHintLogic
{
    /// <summary>State key of "nothing set up".</summary>
    public const string NothingKey = "nothing";

    /// <summary>State key of "no target folder".</summary>
    public const string NoTargetKey = "no-target";

    /// <summary>State key of "no download folder".</summary>
    public const string NoDownloadKey = "no-download";

    /// <summary>Prefix of the state key of "comic/manga download folder without its target".</summary>
    public const string MissingTargetKeyPrefix = "missing-target:";

    /// <summary>Computes the hint. Without shares there is no hint (the "no shares" banner wins).</summary>
    public static SetupHint? Compute(int shareCount, LibrarySettings? library)
    {
        if (shareCount <= 0)
        {
            return null;
        }

        var downloads = (library?.DownloadFolders ?? []).Count(d => d is not null && d.Root.Length > 0);
        var targets = (library?.Targets ?? []).Count(t => t is not null && t.Root.Length > 0);
        if (downloads == 0 && targets == 0)
        {
            return new SetupHint(NothingKey,
                "Die Ablage ist noch nicht eingerichtet. Lege Download-Ordner und Zielordner fest, dann kannst du fertige Serien per Knopfdruck in die richtige Bibliothek verschieben.",
                SetupHintLevel.Warning);
        }

        if (targets == 0)
        {
            return new SetupHint(NoTargetKey, "Es ist kein Zielordner (Bibliothek) festgelegt. Das Verschieben ist erst möglich, wenn du einen festlegst.", SetupHintLevel.Warning);
        }

        if (downloads == 0)
        {
            return new SetupHint(NoDownloadKey,
                "Es ist kein Download-Ordner festgelegt. Du kannst trotzdem Dateien auswählen und verschieben; Download-Ordner erleichtern das Einsortieren.",
                SetupHintLevel.Info);
        }

        var missing = LibrarySetupRules.MissingTargets(library);
        if (missing.Count > 0)
        {
            var first = missing[0];
            var more = missing.Count > 1 ? $" (und {missing.Count - 1} weitere Ordner)" : "";
            var key = MissingTargetKeyPrefix + string.Join(';', missing.Select(m => m.Category + "@" + m.Folder.ToLocation()).Order(StringComparer.Ordinal));
            return new SetupHint(key,
                $"Für die Kategorie {LibraryText.CategoryLabel(first.Category)} ist kein Zielordner festgelegt, deshalb kann aus dem Ordner „{first.Folder.ToLocation()}“{more} nicht automatisch verschoben werden.",
                SetupHintLevel.Warning);
        }

        return null;
    }
}

/// <summary>
/// Setup hint of the library configuration (plan 11 11.2), scoped per circuit: computes the current hint from the shares and
/// <see cref="LibrarySettings"/>, remembers "Später" for the session and stores "Nicht mehr anzeigen" in the settings
/// (<see cref="LibrarySettings.HintDismissed"/>). A hidden hint returns when the state key changes. The settings store is optional.
/// </summary>
public sealed class SetupHintService : IDisposable
{
    private readonly IFileBrowserService _browser;
    private readonly ISettingsStore? _store;
    private readonly HashSet<string> _sessionHidden = new(StringComparer.Ordinal);

    /// <summary>Creates the service.</summary>
    public SetupHintService(IFileBrowserService browser, IServiceProvider services)
    {
        _browser = browser;
        _store = services.GetService(typeof(ISettingsStore)) as ISettingsStore;
        if (_store is not null)
        {
            _store.Changed += OnStoreChanged;
        }
    }

    /// <summary>Raised when the hint may have changed (settings saved, hidden).</summary>
    public event Action? Changed;

    /// <summary>The hint of the current state regardless of hiding (null = set up completely or no shares).</summary>
    public SetupHint? Current => SetupHintLogic.Compute(_browser.GetRoots().Count, _store?.Current.Library);

    /// <summary>The hint for the banner: the current hint unless hidden for this session or for good.</summary>
    public SetupHint? Banner
    {
        get
        {
            var hint = Current;
            if (hint is null || _sessionHidden.Contains(hint.StateKey))
            {
                return null;
            }

            return string.Equals(_store?.Current.Library.HintDismissed, hint.StateKey, StringComparison.Ordinal) ? null : hint;
        }
    }

    /// <summary>The one-line hint of the roots tree (stays after "Später" and "Nicht mehr anzeigen").</summary>
    public SetupHint? TreeLine => Current;

    /// <summary>"Später": hides the banner of the current state for this session.</summary>
    public void HideForSession()
    {
        if (Current is { } hint)
        {
            _sessionHidden.Add(hint.StateKey);
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// "Nicht mehr anzeigen": stores the state key in the settings. If saving fails (invalid unrelated settings), the hint is hidden for
    /// the session instead. Returns true if it was stored.
    /// </summary>
    public async Task<bool> DismissAsync(CancellationToken cancellationToken = default)
    {
        if (Current is not { } hint)
        {
            return false;
        }

        _sessionHidden.Add(hint.StateKey);
        var stored = false;
        if (_store is not null)
        {
            try
            {
                var clone = _store.Current.Clone();
                clone.Library.HintDismissed = hint.StateKey;
                var result = await _store.SaveAsync(clone, cancellationToken).ConfigureAwait(false);
                stored = result?.IsValid == true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                stored = false; // the session hiding above still applies
            }
        }

        Changed?.Invoke();
        return stored;
    }

    private void OnStoreChanged(object? sender, AppSettings settings) => Changed?.Invoke();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_store is not null)
        {
            _store.Changed -= OnStoreChanged;
        }
    }
}
