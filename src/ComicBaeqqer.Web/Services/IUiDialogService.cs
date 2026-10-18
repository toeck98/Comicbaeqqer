using ComicBaeqqer.Web.Components.Editor;
using Microsoft.Extensions.Logging;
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

    /// <summary>Non-blocking toast with one action link (e.g. "Rückgängig"); implementations without links show a plain toast.</summary>
    void NotifyWithAction(string message, NotificationLevel level, string actionText, Func<Task> action) => Notify(message, level);
}

/// <summary>One button of a <see cref="UiDialogRequest"/>.</summary>
/// <param name="Text">German caption.</param>
/// <param name="Color">MudBlazor colour.</param>
/// <param name="Filled">Filled (primary action) instead of text style.</param>
public sealed record UiDialogButton(string Text, Color Color = Color.Default, bool Filled = false);

/// <summary>Content of the generic modal (internal protocol between UiDialogService and the UiDialog component).</summary>
/// <param name="Title">Title.</param>
/// <param name="Message">Plain text (rendered as text, never as markup).</param>
/// <param name="Buttons">Buttons in display order.</param>
/// <param name="CancelIndex">Button index returned by Esc/close.</param>
public sealed record UiDialogRequest(string Title, string Message, IReadOnlyList<UiDialogButton> Buttons, int CancelIndex)
{
    /// <summary>Severity icon/colour of the box.</summary>
    public Severity Severity { get; init; } = Severity.Normal;

    /// <summary>Text of the optional check box (null = none).</summary>
    public string? CheckText { get; init; }

    /// <summary>Expandable details (exception text, path), null = none.</summary>
    public string? Details { get; init; }
}

/// <summary>Answer of the generic modal.</summary>
/// <param name="Button">Index of the chosen button.</param>
/// <param name="Checked">State of the check box.</param>
public sealed record UiDialogOutcome(int Button, bool Checked);

/// <summary>Default <see cref="IUiDialogService"/> (module web-explorer-editor).</summary>
public sealed class UiDialogService : IUiDialogService, IDisposable
{
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly ILogger? _logger;

    /// <summary>Creates the service.</summary>
    public UiDialogService(IDialogService dialogs, ISnackbar snackbar, ILogger<UiDialogService>? logger = null)
    {
        Dialogs = dialogs;
        Snackbar = snackbar;
        _logger = logger;
    }

    /// <summary>MudBlazor dialogs.</summary>
    public IDialogService Dialogs { get; }

    /// <summary>MudBlazor snackbar.</summary>
    public ISnackbar Snackbar { get; }

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(string title, string message, string yesText = "Ja", string noText = "Nein", bool destructive = false)
    {
        var outcome = await ShowAsync(new UiDialogRequest(title, message,
            [new UiDialogButton(noText), new UiDialogButton(yesText, destructive ? Color.Error : Color.Primary, true)], CancelIndex: 0)
        {
            Severity = destructive ? Severity.Warning : Severity.Normal,
        }).ConfigureAwait(false);
        return outcome.Button == 1;
    }

    /// <inheritdoc />
    public async Task<(bool Confirmed, bool DontAskAgain)> ConfirmWithDontAskAgainAsync(string title, string message, string checkText = "Diese Meldung nicht mehr anzeigen")
    {
        var outcome = await ShowAsync(new UiDialogRequest(title, message,
            [new UiDialogButton("Abbrechen"), new UiDialogButton("OK", Color.Primary, true)], CancelIndex: 0)
        {
            CheckText = checkText,
        }).ConfigureAwait(false);
        var confirmed = outcome.Button == 1;
        return (confirmed, confirmed && outcome.Checked); // GM-02: "don't ask again" only together with a yes
    }

    /// <inheritdoc />
    public async Task<DirtyDecision> AskSaveDiscardCancelAsync(string title, string message)
    {
        var outcome = await ShowAsync(new UiDialogRequest(title, message,
            [new UiDialogButton("Speichern", Color.Primary, true), new UiDialogButton("Verwerfen", Color.Error), new UiDialogButton("Abbrechen")], CancelIndex: 2)
        {
            Severity = Severity.Warning,
        }).ConfigureAwait(false);
        return outcome.Button switch
        {
            0 => DirtyDecision.Save,
            1 => DirtyDecision.Discard,
            _ => DirtyDecision.Cancel,
        };
    }

    /// <inheritdoc />
    public Task ShowMessageAsync(string title, string message, Severity severity = Severity.Info) =>
        ShowAsync(new UiDialogRequest(title, message, [new UiDialogButton("OK", Color.Primary, true)], CancelIndex: 0) { Severity = severity });

    /// <inheritdoc />
    public Task ShowErrorAsync(string title, string message, string? details = null) =>
        ShowAsync(new UiDialogRequest(title, message, [new UiDialogButton("OK", Color.Primary, true)], CancelIndex: 0) { Severity = Severity.Error, Details = details });

    /// <summary>
    /// Asks a question with free button captions (used for "neu laden / trotzdem speichern"). Esc/close returns
    /// <paramref name="cancelIndex"/>; one modal at a time (queue).
    /// </summary>
    public async Task<int> AskChoiceAsync(string title, string message, IReadOnlyList<UiDialogButton> buttons, int cancelIndex, Severity severity = Severity.Warning)
    {
        var outcome = await ShowAsync(new UiDialogRequest(title, message, buttons, cancelIndex) { Severity = severity }).ConfigureAwait(false);
        return outcome.Button;
    }

    /// <inheritdoc />
    public void Notify(string message, NotificationLevel level = NotificationLevel.Info) => Snackbar.Add(message, ToSeverity(level));

    /// <inheritdoc />
    public void NotifyWithAction(string message, NotificationLevel level, string actionText, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Snackbar.Add(message, ToSeverity(level), options =>
        {
            options.Action = actionText;
            options.ActionColor = Color.Primary;
            options.RequireInteraction = false;
            options.OnClick = async _ =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning(ex, "Toast action '{Action}' failed", actionText);
                }
            };
        });
    }

    private static Severity ToSeverity(NotificationLevel level) => level switch
    {
        NotificationLevel.Success => Severity.Success,
        NotificationLevel.Warning => Severity.Warning,
        NotificationLevel.Error => Severity.Error,
        _ => Severity.Info,
    };

    /// <summary>Releases the queue.</summary>
    public void Dispose() => _queue.Dispose();

    // One modal at a time per circuit (GH #819): a second question waits until the first one is answered.
    // Never throws: a failing dialog counts as "cancelled" so the caller keeps its data.
    private async Task<UiDialogOutcome> ShowAsync(UiDialogRequest request)
    {
        var cancelled = new UiDialogOutcome(request.CancelIndex, false);
        try
        {
            await _queue.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return cancelled;
        }

        try
        {
            var parameters = new DialogParameters<UiDialog> { { x => x.Request, request } };
            var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = false, CloseOnEscapeKey = true, BackdropClick = false };
            var reference = await Dialogs.ShowAsync<UiDialog>(request.Title, parameters, options).ConfigureAwait(false);
            var result = await reference.Result.ConfigureAwait(false);
            return result is { Canceled: false, Data: UiDialogOutcome outcome } ? outcome : cancelled;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Dialog '{Title}' failed", request.Title);
            return cancelled;
        }
        finally
        {
            try
            {
                _queue.Release();
            }
            catch (ObjectDisposedException)
            {
                // circuit gone
            }
        }
    }
}

/// <summary>Helpers for the "file changed meanwhile" question (module web-explorer-editor).</summary>
public static class UiDialogExtensions
{
    /// <summary>Answer of the concurrent-change question.</summary>
    public enum ConflictDecision
    {
        /// <summary>Re-read the file and drop the edits.</summary>
        Reload,

        /// <summary>Save anyway (overwrites the foreign change).</summary>
        Overwrite,

        /// <summary>Do nothing.</summary>
        Cancel,
    }

    /// <summary>Asks "Datei wurde zwischenzeitlich geändert – neu laden / trotzdem speichern" (plan 02); Esc = cancel.</summary>
    public static async Task<ConflictDecision> AskConflictAsync(this IUiDialogService ui, string fileName)
    {
        ArgumentNullException.ThrowIfNull(ui);
        var message = $"Die Datei '{fileName}' wurde seit dem Laden von jemand anderem geändert. Neu laden verwirft Ihre Änderungen, Trotzdem speichern überschreibt die fremde Änderung.";
        if (ui is UiDialogService concrete)
        {
            var index = await concrete.AskChoiceAsync("Datei wurde zwischenzeitlich geändert", message,
                [new UiDialogButton("Neu laden", Color.Primary), new UiDialogButton("Trotzdem speichern", Color.Error), new UiDialogButton("Abbrechen")], cancelIndex: 2).ConfigureAwait(false);
            return index switch
            {
                0 => ConflictDecision.Reload,
                1 => ConflictDecision.Overwrite,
                _ => ConflictDecision.Cancel,
            };
        }

        // generic fallback with the three standard buttons: Speichern = trotzdem speichern, Verwerfen = neu laden
        var decision = await ui.AskSaveDiscardCancelAsync("Datei wurde zwischenzeitlich geändert",
            message + " (Speichern = trotzdem speichern, Verwerfen = neu laden)").ConfigureAwait(false);
        return decision switch
        {
            DirtyDecision.Save => ConflictDecision.Overwrite,
            DirtyDecision.Discard => ConflictDecision.Reload,
            _ => ConflictDecision.Cancel,
        };
    }
}
