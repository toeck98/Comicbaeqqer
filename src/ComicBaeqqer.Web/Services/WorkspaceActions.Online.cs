using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

// Online search, auto-identify and auto-tag actions (module web-dialogs-projects, docs/spec/09-gui-dialogs.md §1, §5, §9, docs/plans/05).
// The dialogs are opened through IDialogLauncher; the batch runs as a job (IJobService) and never touches the UI (GD-24).
public sealed partial class WorkspaceActions
{
    /// <summary>Test hook: replaces the progress dialog; returns the finished job or null when it keeps running in the background.</summary>
    internal Func<Guid, Task<JobSnapshot?>>? FollowJobOverride { get; set; }

    /// <inheritdoc />
    public Task SearchOnlineAsync(bool literal) => RunOnlineSearchAsync(literal, autoIdentify: false);

    /// <inheritdoc />
    public Task AutoIdentifyAsync() => RunOnlineSearchAsync(literal: false, autoIdentify: true);

    private async Task RunOnlineSearchAsync(bool literal, bool autoIdentify)
    {
        if (Workspace.Selection.Count != 1 || Workspace.Current is not { } entry)
        {
            await Ui.ShowMessageAsync("Online suchen", "Bitte genau eine Datei auswählen. Für mehrere Dateien gibt es den Auto-Tag.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var form = (Workspace.EditedMetadata ?? Workspace.LoadedMetadata)?.Clone() ?? new GenericMetadata();
        var issue = (form.Issue ?? "").Trim();
        if (autoIdentify && issue.Length == 0)
        {
            await Ui.ShowMessageAsync("Automatisch identifizieren",
                "Ohne Heftnummer kann nicht automatisch identifiziert werden. Beim Auto-Tag gibt es die Option „Wenn keine Heftnummer, '1' annehmen“.", Severity.Info).ConfigureAwait(false);
            return;
        }

        // the dialog never searches with an empty name (KI-REQ-09) but accepts a volume/issue id instead
        var request = new OnlineSearchRequest((form.Series ?? "").Trim(), issue, form.Year, form.IssueCount, literal, autoIdentify, PathOf(entry), form);
        var chosen = await Dialogs.ShowOnlineSearchAsync(request).ConfigureAwait(false);
        if (chosen is null)
        {
            return;
        }

        await ApplyOnlineChoiceAsync(entry, form, chosen).ConfigureAwait(false);
    }

    /// <summary>Fetches the chosen issue and merges it into the form (spec 09 §1 step 6; errors are shown, never thrown from a worker, GD-24).</summary>
    private async Task ApplyOnlineChoiceAsync(FileEntry entry, GenericMetadata form, OnlineSearchResult chosen)
    {
        OnlineMergeResult merge;
        try
        {
            var tagging = Services.GetRequiredService<ITaggingService>();
            var options = new ApplyMatchOptions
            {
                RateLimitProgress = new Progress<RateLimitWait>(w => Ui.Notify(Components.Dialogs.OnlineDialogText.RateLimitMessageGerman(w), NotificationLevel.Warning)),
            };
            merge = await tagging.FetchAndMergeAsync(form, chosen.ToMatchRef(), Workspace.CreateContext(), options, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.LogError(ex, "Fetching the online issue for {File} failed", entry.Name);
            await Ui.ShowErrorAsync("Online-Abruf fehlgeschlagen", $"Die Daten für '{entry.Name}' konnten nicht abgerufen werden: {ex.Message}", ex.ToString()).ConfigureAwait(false);
            return;
        }

        if (merge.Status != OperationStatus.Success || merge.Metadata is null)
        {
            await Ui.ShowErrorAsync("Online-Abruf fehlgeschlagen", merge.Message ?? $"Die Daten für '{entry.Name}' konnten nicht abgerufen werden ({merge.Status}).").ConfigureAwait(false);
            return;
        }

        if (Workspace.Current?.Key != entry.Key)
        {
            Ui.Notify("Die Auswahl hat sich geändert; die Online-Daten wurden nicht übernommen.", NotificationLevel.Warning);
            return;
        }

        Workspace.UpdateEditedMetadata(merge.Metadata);
        Ui.Notify("Online-Daten übernommen. Mit „Speichern“ werden sie in die Datei geschrieben.", NotificationLevel.Success);
    }

    /// <inheritdoc />
    public async Task AutoTagAsync()
    {
        var paths = new List<string>();
        var folders = new List<FileLocation>();
        var skipped = 0;
        foreach (var entry in Workspace.Selection)
        {
            if (entry.State is FileEntryState.Missing or FileEntryState.RootUnavailable or FileEntryState.Placeholder || PathOf(entry) is not { } path)
            {
                skipped++;
                continue;
            }

            paths.Add(path);
            if (entry.Location?.Parent is { } folder && !folders.Contains(folder, FileLocation.Comparer))
            {
                folders.Add(folder);
            }
        }

        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync("Auto-Tag", skipped > 0 ? "Keine der ausgewählten Dateien ist verfügbar." : "Keine Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        var formats = Workspace.WriteFormats.ToList(); // copy (GM-06)
        if (formats.Count == 0)
        {
            await Ui.ShowMessageAsync("Kein Schreibformat gewählt", "Bitte mindestens ein Schreibformat wählen, in das die Tags geschrieben werden sollen.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (Workspace.IsDirty)
        {
            var decision = await Ui.AskSaveDiscardCancelAsync("Auto-Tag", "Wenn Sie jetzt Auto-Tag ausführen, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false);
            if (decision == DirtyDecision.Cancel || (decision == DirtyDecision.Save && !await SaveCoreAsync(askConfirmation: false).ConfigureAwait(false)))
            {
                return;
            }
        }

        var registry = Services.GetService<IMetadataFormatRegistry>();
        var formatNames = string.Join(", ", formats.Select(id => registry?.Find(id)?.ShortName ?? id));
        var fileSet = Workspace.FileSet;
        var projectId = fileSet?.Kind == FileSetKind.Project ? fileSet.ProjectId : null;
        var currentFolder = fileSet?.Kind == FileSetKind.Folder ? fileSet.Folder : null;
        var hasGeneral = HasGeneralFiles(paths);
        var start = await Dialogs.ShowAutoTagStartAsync(new AutoTagStartRequest(paths.Count, formatNames, folders, currentFolder, projectId, hasGeneral)).ConfigureAwait(false);
        if (start is null)
        {
            return;
        }

        await PersistAutoTagChoicesAsync(start, currentFolder, projectId).ConfigureAwait(false);
        if (skipped > 0)
        {
            Ui.Notify($"{skipped} nicht verfügbare Datei(en) wurden übersprungen.", NotificationLevel.Warning);
        }

        var operation = Services.GetRequiredService<IAutoTagOperation>();
        var autoTagContext = await ConfirmForeignCommentsAsync(Workspace.CreateContext(), paths).ConfigureAwait(false);
        if (autoTagContext is null)
        {
            return;
        }

        var batch = new AutoTagBatchOptions { Context = autoTagContext, AutoTag = start.Options };
        var renameOptions = CurrentTagRenameOptions();
        var coverOptions = CurrentAutoTagCoverOptions();
        if (renameOptions.Enabled
            && !await Ui.ConfirmAsync("Nach dem Taggen umbenennen",
                $"Die Dateien werden nach dem Speichern der Tags umbenannt (Vorlage: {renameOptions.Template ?? Workspace.CreateContext().Settings.FileRename.Template}). Fortfahren?", "Ja", "Nein").ConfigureAwait(false))
        {
            return;
        }
        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var jobId = Guid.NewGuid();
        var job = Jobs.Enqueue(new JobRequest
        {
            Id = jobId,
            Title = $"Auto-Tag ({paths.Count} {(paths.Count == 1 ? "Datei" : "Dateien")})",
            Kind = BatchKind.AutoTag,
            Paths = paths,
            // tag -> cover -> rename -> library -> sort, all under the same job id (one undo covers everything)
            Run = (list, progress, ct) => WithSortStep(LibraryStep(WithRenameStep(WithCoverStep((l, p, c) => operation.RunAsync(l, batch, p, c), coverOptions), batch.Context, renameOptions), batch.Context, jobId, start.MoveToLibrary, hasGeneral ? start.GeneralChoice : GeneralLibraryChoices.Undecided), batch.Context, jobId, start.SortIntoFolders)(list, progress, ct),
            Owner = owner,
            ProjectId = projectId,
            StartOptions = start.Options,
        });

        var finished = await FollowJobAsync(job.Id).ConfigureAwait(false);
        if (finished is null)
        {
            Ui.Notify("Der Auto-Tag läuft im Hintergrund weiter (siehe Aufträge).", NotificationLevel.Info);
            return;
        }

        await ShowAutoTagSummaryAsync(finished, formatNames).ConfigureAwait(false);
        if (start.RemoveFromList)
        {
            await RemoveSucceededFromListAsync(finished).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// "Archive nach Erfolg aus Liste entfernen" (plan 15 13): hides the successfully tagged files (old and new path) in the file list and drops
    /// them from the selection. The files stay on disk; a failed or undecided file stays listed.
    /// </summary>
    private async Task RemoveSucceededFromListAsync(JobSnapshot job)
    {
        try
        {
            var policy = Services.GetService<IFileAccessPolicy>();
            if (policy is null || Workspace.FileSet is not { } fileSet)
            {
                return;
            }

            var done = (job.Result?.Files ?? job.Results).Where(f => f.Status == OperationStatus.Success).ToList();
            var locations = new List<FileLocation>();
            foreach (var path in done.SelectMany(f => new[] { f.Path, f.NewPath }).Where(p => !string.IsNullOrEmpty(p)))
            {
                if (policy.ToLocation(path!) is { } location)
                {
                    locations.Add(location);
                }
            }

            if (locations.Count == 0)
            {
                return;
            }

            fileSet.HideEntries(locations);
            var hidden = new HashSet<string>(locations.Select(l => l.ToString()), StringComparer.OrdinalIgnoreCase);
            var remaining = Workspace.Selection.Where(e => e.Location is null || !hidden.Contains(e.Location.ToString())).ToList();
            if (remaining.Count != Workspace.Selection.Count)
            {
                await Workspace.SetSelectionAsync(remaining, CancellationToken.None).ConfigureAwait(false);
            }

            Ui.Notify($"{done.Count} Archiv(e) aus der Liste entfernt.", NotificationLevel.Info);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogWarning(ex, "Could not remove the tagged archives from the list");
        }
    }

    // True if any file is general (plan 11 11.1): in a general download folder or outside every download folder.
    private bool HasGeneralFiles(IReadOnlyList<string> paths)
    {
        if (Services.GetService<ISettingsStore>() is not { } settings || Services.GetService<IFileAccessPolicy>() is not { } policy)
        {
            return paths.Count > 0;
        }

        var map = new LibraryFolderMap(settings.Current.Library);
        return paths.Any(p => LibraryFilingScope.IsGeneral(p, map, policy));
    }

    /// <summary>Stores the defaults of the next run and the volume assignments the user asked to remember (failures never stop the batch).</summary>
    private async Task PersistAutoTagChoicesAsync(AutoTagStartResult start, FileLocation? currentFolder, Guid? projectId)
    {
        try
        {
            if (Services.GetService<ISettingsStore>() is { } settings)
            {
                var updated = AutoTagOptionsBuilder.WithPersistedDefaults(settings.Current, start.Options);
                updated.Library.MoveAfterAutoTag = start.MoveToLibrary; // like the other switches: the choice is the default of the next run
                updated.FolderSort.SortAfterAutoTag = start.SortIntoFolders;
                updated.AutoTag.RemoveFromListAfterSuccess = start.RemoveFromList;
                await settings.SaveAsync(updated, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log?.LogWarning(ex, "Could not store the auto-tag defaults");
        }

        if (start.RememberSeriesTemplate && Services.GetService<Tagging.Services.ISeriesTemplateStore>() is { } templates)
        {
            try
            {
                await SeriesTemplatePersistence.RememberAsync(templates, start.Options, currentFolder, projectId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log?.LogWarning(ex, "Could not remember the series name template");
                Ui.Notify("Der Seriennamen-Zusatz konnte nicht gemerkt werden.", NotificationLevel.Warning);
            }
        }

        if (!start.RememberVolumes || Services.GetService<IVolumeAssignmentStore>() is not { } store)
        {
            return;
        }

        try
        {
            await AutoTagPersistence.RememberVolumesAsync(store, start.Options, currentFolder, projectId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.LogWarning(ex, "Could not remember the volume assignments");
            Ui.Notify("Die Volume-Zuordnung konnte nicht gemerkt werden.", NotificationLevel.Warning);
        }
    }

    private async Task<JobSnapshot?> FollowJobAsync(Guid jobId)
    {
        if (FollowJobOverride is { } over)
        {
            return await over(jobId).ConfigureAwait(false);
        }

        var dialogs = Services.GetService<IDialogService>();
        if (dialogs is null)
        {
            return null;
        }

        var parameters = new DialogParameters { ["JobId"] = jobId };
        var options = new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true, CloseOnEscapeKey = true, BackdropClick = false, CloseButton = false };
        var reference = await dialogs.ShowAsync<AutoTagProgressDialog>("Auto-Tag", parameters, options).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false, Data: JobSnapshot snapshot } ? snapshot : null;
    }

    private async Task ShowAutoTagSummaryAsync(JobSnapshot job, string formatNames)
    {
        var results = job.Result?.Files ?? job.Results;
        var summary = AutoTagSummary.From(results);
        var text = summary.ToText(formatNames);
        if (job.State == JobState.Failed)
        {
            await Ui.ShowErrorAsync("Auto-Tag fehlgeschlagen", job.Message ?? "Der Auto-Tag konnte nicht ausgeführt werden.").ConfigureAwait(false);
            return;
        }

        if (job.State == JobState.Cancelled)
        {
            text = "Der Auto-Tag wurde abgebrochen.\n" + text;
        }

        if (!string.IsNullOrEmpty(job.Result?.Message) && (job.Result.Message.StartsWith("In die Bibliothek", StringComparison.Ordinal) || job.Result.Message.StartsWith("In Ordner einsortiert", StringComparison.Ordinal)))
        {
            text += "\n" + job.Result.Message;
        }

        await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
        if (summary.NeedsReview == 0)
        {
            await Ui.ShowMessageAsync("Auto-Tag-Zusammenfassung", text, summary.Success == summary.Total ? Severity.Success : Severity.Info).ConfigureAwait(false);
            return;
        }

        var review = await Ui.ConfirmAsync("Auto-Tag-Zusammenfassung",
            text + "\n\nMöchten Sie die Archive mit mehreren Treffern bzw. geringer Übereinstimmung jetzt manuell auswählen?", "Ja", "Nein").ConfigureAwait(false);
        if (review)
        {
            await ReviewAutoTagResultsAsync(job.Id).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ReviewAutoTagResultsAsync(Guid jobId)
    {
        var job = Jobs.Get(jobId);
        if (job is null || !job.IsFinished)
        {
            await Ui.ShowMessageAsync("Treffer prüfen", "Der Auftrag ist nicht mehr vorhanden oder noch nicht beendet.", Severity.Info).ConfigureAwait(false);
            return;
        }

        // the results keep their own path (GD-13): no lookup through the current UI selection
        var items = (job.Result?.Files ?? job.Results).OfType<AutoTagFileResult>().Where(r => r.Status.NeedsReview()).ToList();
        if (items.Count == 0)
        {
            await Ui.ShowMessageAsync("Treffer prüfen", "Es gibt keine Archive mit mehreren oder unsicheren Treffern.", Severity.Info).ConfigureAwait(false);
            return;
        }

        // "clear tags" / "auto imprint" come from the start dialog of the run, not from the settings (plan 15 13)
        var startOptions = job.StartOptions as AutoTagOptions;
        var reviewed = await Dialogs.ShowAutoTagReviewAsync(new AutoTagReviewRequest(items, startOptions?.ClearExistingTags, startOptions?.AutoImprint)).ConfigureAwait(false);
        if (reviewed is null)
        {
            return;
        }

        // written and deliberately skipped files are resolved: the job recomputes its state (all resolved = Succeeded, plan 15 15.1)
        var replaced = new List<FileResult>(reviewed.Results);
        foreach (var path in reviewed.SkippedPaths ?? [])
        {
            if (reviewed.Results.All(r => !string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                replaced.Add(new AutoTagFileResult(path, OperationStatus.Skipped, "Bei der Auswahl übersprungen.") { Detail = "review-skipped" });
            }
        }

        if (replaced.Count > 0)
        {
            var updated = await Jobs.UpdateResultsAsync(jobId, replaced, CancellationToken.None).ConfigureAwait(false);
            if (updated is not null)
            {
                var open = JobStateRules.OpenReviews(updated.Result?.Files ?? updated.Results);
                if (updated.State == JobState.Succeeded)
                {
                    Ui.Notify("Alle Treffer sind erledigt; der Auftrag ist erfolgreich beendet.", NotificationLevel.Success);
                }
                else if (open > 0)
                {
                    Ui.Notify($"Noch {open} Archiv(e) brauchen eine Auswahl.", NotificationLevel.Info);
                }
            }
        }

        if (reviewed.Results.Count > 0)
        {
            Ui.Notify($"Tags in {reviewed.Results.Count} Archiv(en) geschrieben.", NotificationLevel.Success);
            await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
