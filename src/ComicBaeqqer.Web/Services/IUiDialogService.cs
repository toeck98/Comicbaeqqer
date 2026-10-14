using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>Answer of the "unsaved changes" question (spec 08 §1.7 dirty_flag_verification: Speichern | Abbrechen | Verwerfen).</summary>
public enum DirtyDecision
{
    /// <summary>Save first (the caller awaits the full save and continues only on success, GM-01).</summary>
    Save,

    /// <summary>Discard the changes.</summary>
    Discard,

    /// <summary>Cancel the action.</summary>
    Cancel,
}

/// <summary>Toast level.</summary>
public enum NotificationLevel
{
    /// <summary>Info.</summary>
    Info,

    /// <summary>Success.</summary>
    Success,

    /// <summary>Warning.</summary>
    Warning,

    /// <summary>Error.</summary>
    Error,
}

/// <summary>
/// Generic modal / toast wrapper over MudBlazor IDialogService + ISnackbar (spec 09 §0 "Web-UI architecture mapping", spec 08
/// §2.2/§2.3/§12): one modal at a time (queue, #819), German texts supplied by the caller, never blocks the circuit, "don't ask
/// again" only persisted together with an affirmative answer (GM-02, GM-20). Scoped. Module web-explorer-editor.
/// </summary>
public interface IUiDialogService
{
    /// <summary>Yes/No question; true = yes.</summary>
    Task<bool> ConfirmAsync(string title, string message, string yesText = "Ja", string noText = "Nein", bool destructive = false);

    /// <summary>Yes/No question with a "Nicht mehr fragen" checkbox; DontAskAgain is only true together with Confirmed (GM-02).</summary>
    Task<(bool Confirmed, bool DontAskAgain)> ConfirmWithDontAskAgainAsync(string title, string message, string checkText = "Diese Meldung nicht mehr anzeigen");

    /// <summary>Speichern / Verwerfen / Abbrechen (default Abbrechen).</summary>
    Task<DirtyDecision> AskSaveDiscardCancelAsync(string title, string message);

    /// <summary>Information / warning box with OK.</summary>
    Task ShowMessageAsync(string title, string message, Severity severity = Severity.Info);

    /// <summary>Error box with optional expandable details (exception text, file path).</summary>
    Task ShowErrorAsync(string title, string message, string? details = null);

    /// <summary>Non-blocking toast.</summary>
    void Notify(string message, NotificationLevel level = NotificationLevel.Info);
}

/// <summary>Default <see cref="IUiDialogService"/> (module web-explorer-editor).</summary>
public sealed class UiDialogService : IUiDialogService
{
    /// <summary>Creates the service.</summary>
    public UiDialogService(IDialogService dialogs, ISnackbar snackbar)
    {
        Dialogs = dialogs;
        Snackbar = snackbar;
    }

    /// <summary>MudBlazor dialogs.</summary>
    public IDialogService Dialogs { get; }

    /// <summary>MudBlazor snackbar.</summary>
    public ISnackbar Snackbar { get; }

    /// <inheritdoc />
    public Task<bool> ConfirmAsync(string title, string message, string yesText = "Ja", string noText = "Nein", bool destructive = false) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §2.2, §12");

    /// <inheritdoc />
    public Task<(bool Confirmed, bool DontAskAgain)> ConfirmWithDontAskAgainAsync(string title, string message, string checkText = "Diese Meldung nicht mehr anzeigen") =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §12, GM-02, GM-20");

    /// <inheritdoc />
    public Task<DirtyDecision> AskSaveDiscardCancelAsync(string title, string message) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.7, GM-01");

    /// <inheritdoc />
    public Task ShowMessageAsync(string title, string message, Severity severity = Severity.Info) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §2.2");

    /// <inheritdoc />
    public Task ShowErrorAsync(string title, string message, string? details = null) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.21, KI-REQ-11");

    /// <inheritdoc />
    public void Notify(string message, NotificationLevel level = NotificationLevel.Info) =>
        Snackbar.Add(message, level switch
        {
            NotificationLevel.Success => Severity.Success,
            NotificationLevel.Warning => Severity.Warning,
            NotificationLevel.Error => Severity.Error,
            _ => Severity.Info,
        });
}
