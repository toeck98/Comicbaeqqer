using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>Bulk edit and undo (docs/plans/04-massenbearbeitung.md "Vorschau", "Anwenden", "Rückgängig machen").</summary>
public sealed partial class WorkspaceActions
{
    /// <inheritdoc />
    public async Task BulkEditAsync(BulkEditSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        try
        {
            await BulkEditCoreAsync(spec).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogError(ex, "Bulk edit failed");
            await Ui.ShowErrorAsync("Massenbearbeitung fehlgeschlagen", ex.Message, ex.ToString()).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task UndoJobAsync(Guid jobId)
    {
        try
        {
            var journal = Services.GetService<IUndoJournal>();
            if (Jobs.Get(jobId)?.Kind == BatchKind.ReplaceCovers && await CoverRunEntriesAsync(jobId).ConfigureAwait(false) is { Count: > 0 } coverEntries)
            {
                // cover job or dialog run: swap the covers back (plan 15 15.4)
                if (await UndoCoverRunAsync(jobId, coverEntries).ConfigureAwait(false) && Workspace.Current is not null)
                {
                    await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                }

                return;
            }

            var sorted = await HasSortMovesAsync(jobId).ConfigureAwait(false);
            var filed = await HasFilingMovesAsync(jobId).ConfigureAwait(false);
            if (sorted || filed)
            {
                // Moved files (sorted into folders, plan 14; filed into the library, plan 09 9.1): undone in reverse order of the
                // auto-tag chain — the sorting first, then the filing, then (if the job also wrote tags) the tags are restored.
                var moveTitle = Jobs.Get(jobId)?.Title ?? (sorted ? SortTitle : "In Bibliothek verschieben");
                var what = sorted && filed
                    ? "Die einsortierten und die in die Bibliothek verschobenen Dateien kommen an ihren alten Ort zurück, dabei angelegte leere Ordner werden entfernt, angelegte Kopien werden in den Papierkorb gelegt (ersetzte Dateien bleiben im Papierkorb)."
                    : sorted
                        ? "Die einsortierten Dateien kommen an ihren alten Ort zurück, dabei angelegte Ordner werden entfernt, sobald sie leer sind."
                        : "Die verschobenen Dateien kommen an ihren alten Ort zurück, angelegte Kopien werden in den Papierkorb gelegt (ersetzte Dateien bleiben im Papierkorb).";
                if (!await Ui.ConfirmAsync("Rückgängig", $"'{moveTitle}' wird rückgängig gemacht: {what} Fortfahren?", "Rückgängig machen", "Abbrechen").ConfigureAwait(false))
                {
                    return;
                }

                var movedBack = !sorted || await UndoSortAsync(jobId).ConfigureAwait(false);
                if (movedBack && filed)
                {
                    movedBack = await UndoFilingAsync(jobId).ConfigureAwait(false);
                }

                if (movedBack && journal is not null && await HasTagEntriesAsync(jobId).ConfigureAwait(false))
                {
                    var tags = await journal.UndoAsync(jobId, ConfirmChangedAsync, null, CancellationToken.None).ConfigureAwait(false);
                    var restoredTags = tags.Results.Count(r => r.Status == OperationStatus.Success);
                    Ui.Notify($"Rückgängig: {restoredTags} Datei(en) wiederhergestellt.", NotificationLevel.Success);
                }

                if (Workspace.Current is not null)
                {
                    await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                }

                return;
            }

            if (await ImageRemovalEntriesAsync(jobId).ConfigureAwait(false) is { Count: > 0 } removals)
            {
                // image cleanup job: the removed images come back from the trash, for the whole job (plan 15 (5))
                if (await UndoImageRemovalAsync(jobId, removals).ConfigureAwait(false) && Workspace.Current is not null)
                {
                    await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                }

                return;
            }

            if (journal is null || !journal.CanUndo(jobId))
            {
                await Ui.ShowMessageAsync("Rückgängig", "Für diesen Auftrag gibt es kein Rückgängig-Journal mehr.", Severity.Warning).ConfigureAwait(false);
                return;
            }

            var title = Jobs.Get(jobId)?.Title ?? "Massenbearbeitung";
            if (!await Ui.ConfirmAsync("Rückgängig", $"'{title}' wird rückgängig gemacht: Die bisherigen Metadaten aller geänderten Dateien werden wiederhergestellt. Fortfahren?", "Rückgängig machen", "Abbrechen").ConfigureAwait(false))
            {
                return;
            }

            var undo = await journal.UndoAsync(jobId, ConfirmChangedAsync, null, CancellationToken.None).ConfigureAwait(false);
            var failed = undo.Results.Count(r => r.Status.IsFailure());
            var restored = undo.Results.Count(r => r.Status == OperationStatus.Success);
            var skipped = undo.Results.Count - failed - restored;
            var text = $"Rückgängig: {restored} Datei(en) wiederhergestellt" + (skipped > 0 ? $", {skipped} übersprungen" : "") + (failed > 0 ? $", {failed} fehlgeschlagen" : "") + ".";
            Ui.Notify(text, failed > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
            if (failed > 0)
            {
                await Ui.ShowErrorAsync("Rückgängig teilweise fehlgeschlagen", string.Join('\n', undo.Results.Where(r => r.Status.IsFailure()).Select(r => r.Message ?? r.Path))).ConfigureAwait(false);
            }

            if (Workspace.Current is not null)
            {
                await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogError(ex, "Undo of job {JobId} failed", jobId);
            await Ui.ShowErrorAsync("Rückgängig fehlgeschlagen", ex.Message, ex.ToString()).ConfigureAwait(false);
        }
    }

    private async Task<bool> ConfirmChangedAsync(IReadOnlyList<string> paths) =>
        await Ui.ConfirmAsync("Dateien seither geändert",
            $"{paths.Count} Datei(en) wurden seit der Massenbearbeitung erneut geändert:\n{string.Join('\n', paths.Take(10).Select(System.IO.Path.GetFileName))}{(paths.Count > 10 ? "\n…" : "")}\nTrotzdem wiederherstellen?",
            "Wiederherstellen", "Überspringen").ConfigureAwait(false);

    private async Task BulkEditCoreAsync(BulkEditSpec spec)
    {
        if (Workspace.Selection.Count < 2)
        {
            await Ui.ShowMessageAsync("Massenbearbeitung", "Bitte mehrere Dateien auswählen.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (spec.Edits.Count == 0)
        {
            await Ui.ShowMessageAsync("Massenbearbeitung", "Es wurde kein Feld geändert.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var service = Services.GetRequiredService<IBulkEditService>();
        var policy = Services.GetService<IFileAccessPolicy>();
        var (targets, skipped) = BulkEditTargets.Build(Workspace.Selection, policy);
        if (targets.Count == 0)
        {
            await Ui.ShowMessageAsync("Massenbearbeitung", "Keine der ausgewählten Dateien ist zugänglich.", Severity.Warning).ConfigureAwait(false);
            return;
        }

        if (skipped > 0)
        {
            Ui.Notify($"{skipped} nicht verfügbare Datei(en) wurden übersprungen.", NotificationLevel.Warning);
        }

        // CBR/RAR cannot be written in place: ask once for the conversion (plan 01); no answer = abort (nothing is written).
        ConversionConfirmResult? conversion = null;
        var convertible = Workspace.Selection
            .Select(entry => (Entry: entry, Path: BulkEditTargets.PathOf(entry, policy)))
            .Where(x => x.Path is not null && BulkEditTargets.NeedsConversion(x.Entry, x.Path))
            .Select(x => x.Entry.Name)
            .ToList();
        if (convertible.Count > 0)
        {
            var archives = Services.GetService<ComicBaeqqer.Tagging.Settings.ISettingsStore>()?.Current.Archives;
            conversion = await Dialogs.ShowConversionConfirmAsync(new ConversionConfirmRequest(
                convertible, archives?.ConversionTargetFormat ?? ComicBaeqqer.Core.Archives.ConversionTargetFormat.Cbz, archives?.DeleteOriginalAfterConversion ?? false)).ConfigureAwait(false);
            if (conversion is null)
            {
                return;
            }
        }

        var context = await ConfirmForeignCommentsAsync(Workspace.CreateContext(conversion: conversion), [.. targets.Select(t => t.Path)]).ConfigureAwait(false);
        if (context is null)
        {
            return;
        }

        var approved = await Dialogs.ShowBulkEditPreviewAsync(new BulkEditPreviewRequest(targets, spec, context)).ConfigureAwait(false);
        if (approved is null)
        {
            return;
        }

        // plan 07 §7.6: combined preview (tag diff + new file names + warnings) when "Nach dem Speichern umbenennen" is on
        var renameOptions = CurrentTagRenameOptions();
        if (renameOptions.Enabled)
        {
            var resolved = await service.PreviewAsync(approved.Files, approved.Spec, context, CancellationToken.None).ConfigureAwait(false);
            var skip = approved.ExcludedPaths.ToHashSet(StringComparer.Ordinal);
            var inputs = resolved.Rows.Where(r => r.IsValid && !skip.Contains(r.Path)).Select(r => new TagRenameInput(r.Path, r.Result)).ToList();
            if (inputs.Count > 0 && !await ConfirmTagRenameAsync(inputs, context, renameOptions).ConfigureAwait(false))
            {
                return;
            }
        }

        var fileSet = Workspace.FileSet;
        var projectId = fileSet?.Kind == FileSetKind.Project ? fileSet.ProjectId : null;
        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var jobId = Guid.NewGuid();
        var paths = approved.Files.Select(f => f.Path).ToList();
        var excluded = approved.ExcludedPaths;
        var job = Jobs.Enqueue(new JobRequest
        {
            Id = jobId,
            Title = $"Massenbearbeitung ({paths.Count} {(paths.Count == 1 ? "Datei" : "Dateien")})",
            Kind = BatchKind.BulkEdit,
            Paths = paths,
            Run = (list, progress, ct) => WithRenameStep((_, p, c) => service.ApplyAsync(jobId, approved.Files, approved.Spec, excluded, context, p, c), context, renameOptions)(list, progress, ct),
            Owner = owner,
            ProjectId = projectId,
        });

        Ui.Notify("Massenbearbeitung gestartet (siehe Aufträge). Rückgängig ist dort nach dem Lauf möglich.", NotificationLevel.Info);
        WatchBulkEdit(job.Id);
    }

    private void WatchBulkEdit(Guid jobId)
    {
        IDisposable? subscription = null;
        var done = 0;
        subscription = Jobs.Subscribe(snapshot =>
        {
            if (snapshot.Id != jobId || !snapshot.IsFinished || Interlocked.Exchange(ref done, 1) == 1)
            {
                return;
            }

            subscription?.Dispose();
            var files = snapshot.Result?.Files ?? snapshot.Results;
            var written = files.Count(f => f.Status == OperationStatus.Success);
            var failed = files.Count(f => f.Status.IsFailure());
            Ui.Notify(snapshot.State == JobState.Failed
                    ? $"Massenbearbeitung fehlgeschlagen: {snapshot.Message}"
                    : $"Massenbearbeitung beendet: {written} geändert" + (failed > 0 ? $", {failed} fehlgeschlagen" : "") + ".",
                snapshot.State is JobState.Failed || failed > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
        });
        if (Jobs.Get(jobId) is { IsFinished: true })
        {
            subscription.Dispose();
        }
    }
}
