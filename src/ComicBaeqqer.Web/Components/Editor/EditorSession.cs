using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>
/// What the editor tabs share: the form model, the field enabling of the write formats (spec 08 §1.10: unsupported fields are
/// greyed with a tooltip, never hidden), the validation findings of the last change and the push of a change to the workspace.
/// Created by MetadataEditor, one per rendered editor.
/// </summary>
public sealed class EditorSession
{
    /// <summary>Tooltip of greyed fields.</summary>
    public const string UnsupportedTip = "Von den gewählten Schreibformaten nicht unterstützt";

    private readonly Action _push;

    /// <summary>Creates the session.</summary>
    public EditorSession(IWorkspace workspace, IMetadataFormatRegistry formats, EditFormModel form, Action push)
    {
        Workspace = workspace;
        Formats = formats;
        Form = form;
        _push = push;
    }

    /// <summary>Workspace.</summary>
    public IWorkspace Workspace { get; }

    /// <summary>Metadata formats.</summary>
    public IMetadataFormatRegistry Formats { get; }

    /// <summary>The form model (tabs edit it and call <see cref="Changed"/>).</summary>
    public EditFormModel Form { get; set; }

    /// <summary>Findings of the last change (parse errors, ranges, warnings).</summary>
    public IReadOnlyList<FormIssue> Issues { get; set; } = [];

    /// <summary>
    /// Text of a plain text field as loaded from the file (Esc discards the edit of the focused field), or null when the field is
    /// not a plain text field of the form or nothing is loaded.
    /// </summary>
    public string? LoadedText(MetadataField field)
    {
        if (Workspace.LoadedMetadata is not { } loaded)
        {
            return null;
        }

        var property = typeof(EditFormModel).GetProperty(field.ToString());
        return property is { PropertyType.Name: nameof(String) } ? (string?)property.GetValue(EditFormModel.FromMetadata(loaded)) : null;
    }

    /// <summary>Pushes the form to the workspace (dirty tracking, validation) after every edit.</summary>
    public void Changed() => _push();

    /// <summary>True when one of the write formats stores the field.</summary>
    public bool IsEnabled(MetadataField field) => Workspace.EnabledFields.Contains(field);

    /// <summary>True when the input must be disabled (unsupported field or busy).</summary>
    public bool Disabled(MetadataField field) => Workspace.IsBusy || !IsEnabled(field);

    /// <summary>Tooltip for greyed fields, else null.</summary>
    public string? Tip(MetadataField field) => IsEnabled(field) ? null : UnsupportedTip;

    /// <summary>True when the field has a blocking finding.</summary>
    public bool HasError(MetadataField field) => Issues.Any(i => i.Field == field && i.IsError);

    /// <summary>Message of the first blocking finding of the field.</summary>
    public string? ErrorText(MetadataField field) => Issues.FirstOrDefault(i => i.Field == field && i.IsError)?.Message;

    /// <summary>Message of the first warning of the field.</summary>
    public string? WarningText(MetadataField field) => Issues.FirstOrDefault(i => i.Field == field && !i.IsError)?.Message;
}

/// <summary>Base class of the editor tabs: shared session and failure handling (an exception never ends the circuit).</summary>
public abstract class EditorTabBase : ComponentBase
{
    /// <summary>Shared editor session.</summary>
    [Parameter]
    [EditorRequired]
    public EditorSession Session { get; set; } = default!;

    /// <summary>Dialogs.</summary>
    [Inject]
    protected IUiDialogService Ui { get; set; } = default!;

    /// <summary>Logger.</summary>
    [Inject]
    protected ILogger<EditorTabBase> Logger { get; set; } = default!;

    /// <summary>Runs an event handler; failures are logged and shown, never rethrown.</summary>
    protected async Task SafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // superseded or circuit closed
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Editor action failed");
            try
            {
                await Ui.ShowErrorAsync("Fehler im Editor", ex.Message, ex.ToString());
            }
            catch (Exception)
            {
                // the dialog itself failed; nothing more to do
            }
        }
    }
}
