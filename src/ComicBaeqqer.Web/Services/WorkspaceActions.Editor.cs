using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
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
        var run = await StartSaveAsync(askConfirmation: true).ConfigureAwait(false);
        if (run is null)
        {
            return; // nothing was started (question declined, invalid form): stay on the file
        }

        // the write runs in the foreground lane: moving on does not wait for it. Its completion (notifications, questions, restoring the form
        // after a failure) is handled only after the selection moved, so a fast failure can never complete before the file was left.
        entries = Workspace.FileSet?.Entries;
        try
        {
            if (entries is null || position < 0 || position + 1 >= entries.Count)
            {
                if (entries is not null)
                {
                    Ui.Notify("Das war die letzte Datei.", NotificationLevel.Info);
                }

                return;
            }

            await Workspace.SetSelectionAsync([entries[position + 1]], CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            BackgroundSaveCompletion = FinishSaveAsync(run);
        }
    }

    /// <summary>The last save that "Speichern und weiter" left running in the foreground lane (tests wait for it).</summary>
    internal Task BackgroundSaveCompletion { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    public async Task<bool> ConfirmLeaveCurrentAsync()
    {
        if (!Workspace.IsDirty || Workspace.IsCurrentSaving)
        {
            return true; // a file that is being saved keeps its form state until the write is done (restored if it fails)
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
    /// Saves the current form: optional "Save Tags" confirmation (remembered only together with a yes, GM-02), the combined rename preview,
    /// then the write through the foreground lane (plan 15 15.3) and the questions the result may raise (concurrent change, conversion ...).
    /// Returns true only when the file was written.
    /// </summary>
    internal async Task<bool> SaveCoreAsync(bool askConfirmation)
    {
        try
        {
            var run = await StartSaveAsync(askConfirmation).ConfigureAwait(false);
            return run is not null && await FinishSaveAsync(run).ConfigureAwait(false);
        }
        finally
        {
            Workspace.OverwriteForeignComment = false; // the confirmation of a foreign archive comment never outlives one save
        }
    }

    /// <summary>State of a save that runs in the foreground lane: the form snapshot, the question answers so far and the current write.</summary>
    private sealed record SaveRun(SaveSnapshot Snapshot, string EntryName, ConversionConfirmResult? Conversion, bool OverwriteForeignComment, ForegroundWrite Write);

    /// <summary>
    /// First half of a save: the questions before the write, the snapshot of the form and the first write enqueued in the foreground lane.
    /// The file counts as being saved (read-only form, "wird gespeichert ...") until <see cref="FinishSaveAsync"/> ends. Null = nothing was started.
    /// </summary>
    private async Task<SaveRun?> StartSaveAsync(bool askConfirmation)
    {
        var entry = Workspace.Current;
        if (entry is null)
        {
            Ui.Notify("Keine Datei zum Speichern ausgewählt.", NotificationLevel.Warning);
            return null;
        }

        var settings = Services.GetService<ISettingsStore>();
        if (askConfirmation && settings?.Current.General.PromptOnSave == true)
        {
            var (confirmed, dontAskAgain) = await Ui.ConfirmWithDontAskAgainAsync("Tags speichern",
                $"Sollen die Tags ({string.Join(", ", Workspace.WriteFormats)}) in '{entry.Name}' gespeichert werden?").ConfigureAwait(false);
            if (!confirmed)
            {
                return null;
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
                return null;
            }
        }

        var preparation = Workspace.PrepareSave(force: false);
        var snapshot = preparation.Snapshot;
        if (preparation.Failure is { } rejected)
        {
            if (rejected.Detail == "unreadable-tags" && snapshot is not null)
            {
                if (!await Ui.ConfirmAsync(
                        "Vorhandene Tags nicht lesbar",
                        $"Die vorhandenen Tags in '{entry.Name}' sind beschädigt und konnten nicht gelesen werden. Beim Speichern werden sie durch den Inhalt des Formulars ersetzt. Trotzdem speichern?",
                        "Trotzdem speichern",
                        "Abbrechen",
                        destructive: true).ConfigureAwait(false))
                {
                    return null;
                }

                snapshot = snapshot with { Force = true, Expected = null };
            }
            else
            {
                await Ui.ShowMessageAsync("Speichern nicht möglich", Describe(rejected), Severity.Warning).ConfigureAwait(false);
                return null;
            }
        }

        if (snapshot is null)
        {
            return null;
        }

        if (!Workspace.BeginSaving(snapshot))
        {
            await Ui.ShowMessageAsync("Speichern nicht möglich", Describe(FileResult.Fail(snapshot.Path, OperationStatus.Skipped, "busy") with { Detail = "busy" }), Severity.Warning).ConfigureAwait(false);
            return null;
        }

        var run = new SaveRun(snapshot, entry.Name, null, Workspace.OverwriteForeignComment, null!);
        try
        {
            return await EnqueueSaveAsync(run).ConfigureAwait(false);
        }
        catch
        {
            await Workspace.CompleteSaveAsync(snapshot, FileResult.Fail(snapshot.Path, OperationStatus.WriteFailed, "The save could not be started"), true, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<SaveRun> EnqueueSaveAsync(SaveRun run)
    {
        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var snapshot = run.Snapshot;
        var conversion = run.Conversion;
        var overwrite = run.OverwriteForeignComment;
        var write = ForegroundJobs.EnqueueWrite(Jobs, $"Tags speichern: {run.EntryName}", BatchKind.SaveTags, snapshot.Path, owner,
            (progress, ct) => Workspace.WriteSnapshotAsync(snapshot, conversion, overwrite, ct));
        return run with { Write = write };
    }

    /// <summary>
    /// Second half of a save: waits for the write of the foreground lane and asks the questions its result raises (concurrent change,
    /// foreign comment, conversion); each answer that means "try again" enqueues the next write. A failure keeps the form state (restored
    /// now or when the file is selected again). Returns true only when the file was written.
    /// </summary>
    private async Task<bool> FinishSaveAsync(SaveRun run)
    {
        var settings = Services.GetService<ISettingsStore>();
        var snapshot = run.Snapshot;
        var name = run.EntryName;
        FileResult result = FileResult.Fail(snapshot.Path, OperationStatus.Cancelled, "Not saved");
        try
        {
            for (var attempt = 0; attempt < MaxSaveAttempts; attempt++)
            {
                result = await run.Write.Completion.ConfigureAwait(false);
                if (result.Status == OperationStatus.Success)
                {
                    await Workspace.CompleteSaveAsync(snapshot, result, true, CancellationToken.None).ConfigureAwait(false);
                    var shown = string.IsNullOrEmpty(result.NewPath) ? name : System.IO.Path.GetFileName(result.NewPath);
                    var text = result.Detail == "converted" ? $"Konvertiert und gespeichert: {shown}" : $"Gespeichert: {shown}";
                    Ui.Notify(result.Warnings.Count > 0 ? text + " (" + string.Join("; ", result.Warnings) + ")" : text,
                        result.Warnings.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
                    return true;
                }

                // a write that only raised a question is not an error of its own: take its row out of the job list
                void DropQuestionJob() => _ = run.Write.Finished.ContinueWith(_ => Jobs.Remove(run.Write.JobId), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                var retry = false;
                switch (result.Detail)
                {
                    case "modified-externally":
                        DropQuestionJob();
                        switch (await Ui.AskConflictAsync(name).ConfigureAwait(false))
                        {
                            case UiDialogExtensions.ConflictDecision.Reload:
                                await Workspace.CompleteSaveAsync(snapshot, result, false, CancellationToken.None).ConfigureAwait(false);
                                if (Workspace.Current?.Key == snapshot.Entry.Key)
                                {
                                    await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                                }

                                return false;
                            case UiDialogExtensions.ConflictDecision.Overwrite:
                                snapshot = snapshot with { Force = true, Expected = null };
                                retry = true;
                                break;
                        }

                        break;

                    case "foreign-comment":
                        DropQuestionJob();
                        if (!run.OverwriteForeignComment && await Ui.ConfirmAsync(
                                "Vorhandener Archivkommentar",
                                $"'{name}' hat bereits einen Archivkommentar, der kein ComicBookLover-Tag ist. Beim Speichern im Format ComicBookLover würde er ersetzt. Trotzdem speichern?",
                                "Kommentar ersetzen",
                                "Abbrechen",
                                destructive: true).ConfigureAwait(false))
                        {
                            run = run with { OverwriteForeignComment = true };
                            retry = true;
                        }

                        break;

                    case "needs-conversion" when run.Conversion is null:
                        DropQuestionJob();
                        var app = settings?.Current.Archives;
                        var conversion = await Dialogs.ShowConversionConfirmAsync(new ConversionConfirmRequest(
                            [name], app?.ConversionTargetFormat ?? ComicBaeqqer.Core.Archives.ConversionTargetFormat.Cbz, app?.DeleteOriginalAfterConversion ?? false)).ConfigureAwait(false);
                        if (conversion is not null)
                        {
                            run = run with { Conversion = conversion };
                            retry = true;
                        }

                        break;

                    case "read-only":
                        // never show the absolute server path in the headline; the technical message stays in the details
                        await Ui.ShowErrorAsync("Speichern fehlgeschlagen",
                            $"'{name}' ist schreibgeschützt (Freigabe, Datei oder Ordner erlauben keine Änderungen).", result.Message).ConfigureAwait(false);
                        break;

                    default:
                        await Ui.ShowErrorAsync("Speichern fehlgeschlagen", $"'{name}' konnte nicht gespeichert werden ({result.Status}).", result.Message ?? $"'{name}': {result.Status}").ConfigureAwait(false);
                        break;
                }

                if (!retry || attempt == MaxSaveAttempts - 1)
                {
                    break;
                }

                run = await EnqueueSaveAsync(run with { Snapshot = snapshot }).ConfigureAwait(false);
            }

            // not written: the form state is kept (shown again now, or restored when the file is selected again)
            await Workspace.CompleteSaveAsync(snapshot, result, true, CancellationToken.None).ConfigureAwait(false);
            if (Workspace.Current?.Key != snapshot.Entry.Key && result.Status != OperationStatus.Cancelled)
            {
                Ui.Notify($"'{name}' wurde nicht gespeichert. Beim erneuten Öffnen sind die Änderungen wieder im Formular.", NotificationLevel.Warning);
            }

            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogError(ex, "Saving {File} failed", name);
            await Workspace.CompleteSaveAsync(snapshot, FileResult.Fail(snapshot.Path, OperationStatus.WriteFailed, ex.Message), true, CancellationToken.None).ConfigureAwait(false);
            await Ui.ShowErrorAsync("Speichern fehlgeschlagen", $"'{name}' konnte nicht gespeichert werden: {ex.Message}", ex.ToString()).ConfigureAwait(false);
            return false;
        }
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
