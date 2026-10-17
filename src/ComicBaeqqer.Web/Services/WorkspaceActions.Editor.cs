using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>Editor actions of the workspace: save (conflict + conversion question), save and next, dirty guard, delete tags.</summary>
public sealed partial class WorkspaceActions
{
    private const int MaxSaveAttempts = 3;

    /// <inheritdoc />
    public async Task SaveAsync() => await SaveCoreAsync(askConfirmation: true).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task SaveAndNextAsync()
    {
        var before = Workspace.Current;
        if (before is null)
        {
            Ui.Notify("Keine Datei ausgewählt.", NotificationLevel.Warning);
            return;
        }

        var entries = Workspace.FileSet?.Entries;
        var position = entries is null ? -1 : IndexOfKey(entries, before.Key);
        if (!await SaveCoreAsync(askConfirmation: true).ConfigureAwait(false))
        {
            return; // never move on after a failed or cancelled save
        }

        // the row may have been replaced (conversion, index refresh): look the position up again, else keep the old one
        entries = Workspace.FileSet?.Entries;
        if (entries is null)
        {
            return;
        }

        var now = Workspace.Current is { } current ? IndexOfKey(entries, current.Key) : -1;
        var index = now >= 0 ? now : position;
        if (index < 0 || index + 1 >= entries.Count)
        {
            Ui.Notify("Das war die letzte Datei.", NotificationLevel.Info);
            return;
        }

        await Workspace.SetSelectionAsync([entries[index + 1]], CancellationToken.None).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> ConfirmLeaveCurrentAsync()
    {
        if (!Workspace.IsDirty)
        {
            return true;
        }

        var name = Workspace.Current?.Name ?? "";
        var decision = await Ui.AskSaveDiscardCancelAsync("Ungespeicherte Änderungen",
            $"Die Datei '{name}' hat ungespeicherte Änderungen. Jetzt speichern?").ConfigureAwait(false);
        return decision switch
        {
            DirtyDecision.Discard => true,
            DirtyDecision.Save => await SaveCoreAsync(askConfirmation: false).ConfigureAwait(false), // GM-01: continue only after a successful save
            _ => false,
        };
    }

    /// <inheritdoc />
    public async Task RemoveTagsAsync()
    {
        if (Workspace.Selection.Count != 1 || Workspace.Current is not { } entry)
        {
            await Ui.ShowMessageAsync("Tags löschen", "Bitte genau eine Datei auswählen. Das Löschen für mehrere Dateien folgt über die Jobs.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var formats = Workspace.WriteFormats.ToList(); // copy (GM-06: never alias the user's list)
        if (formats.Count == 0)
        {
            await Ui.ShowMessageAsync("Kein Schreibformat gewählt", "Bitte mindestens ein Schreibformat wählen, dessen Tags gelöscht werden sollen.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var path = PathOf(entry);
        if (path is null)
        {
            await Ui.ShowErrorAsync("Tags löschen", $"Der Pfad von '{entry.Name}' ist nicht zugänglich.").ConfigureAwait(false);
            return;
        }

        var lost = Workspace.IsDirty ? " Ungespeicherte Änderungen im Formular gehen verloren." : "";
        if (!await Ui.ConfirmAsync("Tags löschen", $"Die Tags ({string.Join(", ", formats)}) werden aus '{entry.Name}' gelöscht.{lost} Fortfahren?", "Löschen", "Abbrechen", destructive: true).ConfigureAwait(false))
        {
            return;
        }

        FileResult result;
        try
        {
            var tagging = Services.GetRequiredService<ITaggingService>();
            result = await tagging.RemoveTagsAsync(path, formats, Workspace.CreateContext(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.LogError(ex, "Removing tags of {Path} failed", path);
            await Ui.ShowErrorAsync("Tags löschen fehlgeschlagen", $"Die Tags von '{entry.Name}' konnten nicht gelöscht werden: {ex.Message}", ex.ToString()).ConfigureAwait(false);
            return;
        }

        switch (result.Status)
        {
            case OperationStatus.Success:
                Ui.Notify(result.Detail == "unchanged" ? $"'{entry.Name}' enthält keine der gewählten Tags." : $"Tags gelöscht: {entry.Name}", result.Detail == "unchanged" ? NotificationLevel.Info : NotificationLevel.Success);
                await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                break;
            default:
                // GM-17: skipped (read-only) and failed files are always reported
                await Ui.ShowErrorAsync("Tags löschen fehlgeschlagen", result.Message ?? $"'{entry.Name}': {result.Status}").ConfigureAwait(false);
                break;
        }
    }

    private ILogger? Log => Services.GetService<ILoggerFactory>()?.CreateLogger<WorkspaceActions>();

    private static int IndexOfKey(IReadOnlyList<FileEntry> entries, string key)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].Key == key)
            {
                return i;
            }
        }

        return -1;
    }

    private string? PathOf(FileEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.FullPath))
        {
            return entry.FullPath;
        }

        var policy = Services.GetService<IFileAccessPolicy>();
        return entry.Location is { } location && policy?.Resolve(location, FileAccessKind.Read) is { Allowed: true, FullPath: { } full } ? full : null;
    }

    /// <summary>
    /// Saves the current form: optional "Save Tags" confirmation (remembered only together with a yes, GM-02), concurrent-change
    /// question "neu laden / trotzdem speichern" and the conversion question for RAR/CBR. Returns true only when the file was written.
    /// </summary>
    internal async Task<bool> SaveCoreAsync(bool askConfirmation)
    {
        try
        {
            return await SaveCoreCoreAsync(askConfirmation).ConfigureAwait(false);
        }
        finally
        {
            Workspace.OverwriteForeignComment = false; // the confirmation of a foreign archive comment never outlives one save
        }
    }

    private async Task<bool> SaveCoreCoreAsync(bool askConfirmation)
    {
        var entry = Workspace.Current;
        if (entry is null)
        {
            Ui.Notify("Keine Datei zum Speichern ausgewählt.", NotificationLevel.Warning);
            return false;
        }

        var settings = Services.GetService<ISettingsStore>();
        if (askConfirmation && settings?.Current.General.PromptOnSave == true)
        {
            var (confirmed, dontAskAgain) = await Ui.ConfirmWithDontAskAgainAsync("Tags speichern",
                $"Sollen die Tags ({string.Join(", ", Workspace.WriteFormats)}) in '{entry.Name}' gespeichert werden?").ConfigureAwait(false);
            if (!confirmed)
            {
                return false;
            }

            if (dontAskAgain)
            {
                await RememberNoPromptAsync(settings).ConfigureAwait(false);
            }
        }

        // plan 07 §7.6: with "Nach dem Speichern umbenennen" the combined preview (tag changes + new name + warnings) comes first
        var renameOptions = CurrentTagRenameOptions();
        if (renameOptions.Enabled && Workspace.EditedMetadata is { } editedForPreview && PathOf(entry) is { } previewPath)
        {
            var inputs = new[] { new TagRenameInput(previewPath, editedForPreview.Clone()) };
            if (!await ConfirmTagRenameAsync(inputs, Workspace.CreateContext(), renameOptions).ConfigureAwait(false))
            {
                return false;
            }
        }

        ConversionConfirmResult? conversion = null;
        var force = false;
        for (var attempt = 0; attempt < MaxSaveAttempts; attempt++)
        {
            var result = await Workspace.SaveCurrentAsync(force, conversion, CancellationToken.None).ConfigureAwait(false);
            if (result.Status == OperationStatus.Success)
            {
                var name = string.IsNullOrEmpty(result.NewPath) ? entry.Name : System.IO.Path.GetFileName(result.NewPath);
                var text = result.Detail == "converted" ? $"Konvertiert und gespeichert: {name}" : $"Gespeichert: {name}";
                Ui.Notify(result.Warnings.Count > 0 ? text + " (" + string.Join("; ", result.Warnings) + ")" : text,
                    result.Warnings.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
                return true;
            }

            switch (result.Detail)
            {
                case "modified-externally":
                    switch (await Ui.AskConflictAsync(entry.Name).ConfigureAwait(false))
                    {
                        case UiDialogExtensions.ConflictDecision.Reload:
                            await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                            return false;
                        case UiDialogExtensions.ConflictDecision.Overwrite:
                            force = true;
                            continue;
                        default:
                            return false;
                    }

                case "unreadable-tags":
                    if (!await Ui.ConfirmAsync(
                            "Vorhandene Tags nicht lesbar",
                            $"Die vorhandenen Tags in '{entry.Name}' sind beschädigt und konnten nicht gelesen werden. Beim Speichern werden sie durch den Inhalt des Formulars ersetzt. Trotzdem speichern?",
                            "Trotzdem speichern",
                            "Abbrechen",
                            destructive: true).ConfigureAwait(false))
                    {
                        return false;
                    }

                    force = true;
                    continue;

                case "foreign-comment":
                    if (Workspace.OverwriteForeignComment || !await Ui.ConfirmAsync(
                            "Vorhandener Archivkommentar",
                            $"'{entry.Name}' hat bereits einen Archivkommentar, der kein ComicBookLover-Tag ist. Beim Speichern im Format ComicBookLover würde er ersetzt. Trotzdem speichern?",
                            "Kommentar ersetzen",
                            "Abbrechen",
                            destructive: true).ConfigureAwait(false))
                    {
                        return false;
                    }

                    Workspace.OverwriteForeignComment = true;
                    continue;

                case "needs-conversion" when conversion is null:
                    var app = settings?.Current.Archives;
                    conversion = await Dialogs.ShowConversionConfirmAsync(new ConversionConfirmRequest(
                        [entry.Name], app?.ConversionTargetFormat ?? ComicBaeqqer.Core.Archives.ConversionTargetFormat.Cbz, app?.DeleteOriginalAfterConversion ?? false)).ConfigureAwait(false);
                    if (conversion is null)
                    {
                        return false;
                    }

                    continue;

                case "no-file" or "no-write-formats" or "invalid" or "busy":
                    await Ui.ShowMessageAsync("Speichern nicht möglich", Describe(result), Severity.Warning).ConfigureAwait(false);
                    return false;

                case "read-only":
                    // never show the absolute server path in the headline; the technical message stays in the details
                    await Ui.ShowErrorAsync("Speichern fehlgeschlagen",
                        $"'{entry.Name}' ist schreibgeschützt (Freigabe, Datei oder Ordner erlauben keine Änderungen).", result.Message).ConfigureAwait(false);
                    return false;

                default:
                    await Ui.ShowErrorAsync("Speichern fehlgeschlagen", $"'{entry.Name}' konnte nicht gespeichert werden ({result.Status}).", result.Message ?? $"'{entry.Name}': {result.Status}").ConfigureAwait(false);
                    return false;
            }
        }

        return false;
    }

    private static string Describe(FileResult result) => result.Detail switch
    {
        "no-write-formats" => "Es ist kein Schreibformat gewählt. Bitte mindestens ein Schreibformat wählen.",
        "busy" => "Es läuft bereits ein Speichervorgang.",
        "no-file" => "Es ist keine Datei geladen.",
        _ => result.Message ?? "Die Eingaben sind ungültig.",
    };

    private async Task RememberNoPromptAsync(ISettingsStore settings)
    {
        try
        {
            var copy = settings.Current.Clone();
            copy.General.PromptOnSave = false;
            await settings.SaveAsync(copy, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.LogWarning(ex, "Could not persist 'do not ask before saving'");
        }
    }
}
