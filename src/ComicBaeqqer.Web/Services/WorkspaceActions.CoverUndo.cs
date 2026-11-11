using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.History;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

// Whole-run undo of cover jobs (plan 15 15.4): every cover write of a dialog run logs under the id of the run. The undo swaps the replaced
// covers back / re-inserts removed pages from the trash (newest change first) and restores the original tags (page types) afterwards.
// Added or moved pages (a new front cover in front of the old one, a page moved to the front) have no trash item and stay as they are.
public sealed partial class WorkspaceActions
{
    private async Task<IReadOnlyList<ChangeLogEntry>> CoverRunEntriesAsync(Guid jobId)
    {
        if (Services.GetService<IChangeLog>() is not { } log || Services.GetService<HistoryRestoreService>() is null)
        {
            return [];
        }

        return await log.QueryAsync(new ChangeLogQuery
        {
            JobId = jobId,
            Actions = [ChangeAction.ReplaceImage, ChangeAction.RemoveImages, ChangeAction.ReplaceCover, ChangeAction.AddImage, ChangeAction.MoveImage],
            States = [ChangeState.Done],
            Reverted = false,
            OldestFirst = true,
            Limit = 100000,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Undoes all cover changes of a job or run; returns false when nothing was done (the user declined or no entry is left).</summary>
    private async Task<bool> UndoCoverRunAsync(Guid jobId, IReadOnlyList<ChangeLogEntry> entries)
    {
        var log = Services.GetRequiredService<IChangeLog>();
        var restore = Services.GetRequiredService<HistoryRestoreService>();
        var title = Jobs.Get(jobId)?.Title ?? "Cover austauschen";
        var files = entries.Select(e => (e.After ?? e.Before).Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var keptPages = entries.Count(e => e.Action is ChangeAction.AddImage or ChangeAction.MoveImage);
        var text = $"'{title}' wird rückgängig gemacht: Die alten Cover von {files} Datei(en) werden aus dem Papierkorb zurückgeholt, die ursprünglichen Seitentypen werden wiederhergestellt."
            + (keptPages > 0 ? $" Bei {keptPages} Änderung(en) wurde ein Cover hinzugefügt oder eine Seite verschoben; das wird nicht automatisch zurückgenommen." : "")
            + " Fortfahren?";
        if (!await Ui.ConfirmAsync("Rückgängig", text, "Rückgängig machen", "Abbrechen").ConfigureAwait(false))
        {
            return false;
        }

        var restored = 0;
        var unavailable = 0;
        var problems = new List<string>();
        var reverted = new List<long>();
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        foreach (var entry in entries.Where(e => e.Action is ChangeAction.ReplaceImage or ChangeAction.RemoveImages).OrderByDescending(e => e.Id))
        {
            var blobs = await restore.GetTrashAsync(entry.Id, CancellationToken.None).ConfigureAwait(false);
            if (blobs.Count == 0)
            {
                unavailable++; // the trash entry expired or the trash was disabled: nothing to bring back
                continue;
            }

            var allBack = true;
            foreach (var blob in blobs)
            {
                var result = await restore.RestoreTrashAsync(blob, CancellationToken.None).ConfigureAwait(false);
                if (result.Status == OperationStatus.Success)
                {
                    restored++;
                }
                else
                {
                    allBack = false;
                    problems.Add(Components.Editor.MessageText.HideAbsolutePaths(result.Message ?? result.Path) ?? "?");
                }
            }

            if (allBack)
            {
                reverted.Add(entry.Id);
            }
        }

        var tagEntries = entries.Where(e => e.Action == ChangeAction.ReplaceCover).Select(e => e.Id).ToList();
        if (tagEntries.Count > 0)
        {
            var outcome = await restore.ApplyAsync(new RestoreRequest { EntryIds = tagEntries }, null, true, CancellationToken.None).ConfigureAwait(false);
            problems.AddRange(outcome.Results.Where(r => r.Status.IsFailure()).Select(r => Components.Editor.MessageText.HideAbsolutePaths(r.Message ?? r.Path) ?? "?"));
        }

        // the restore itself logs its page changes under the job id: they are part of the undo, not a new undoable change
        var maxEntryId = entries.Max(e => e.Id);
        var undoWrites = await log.QueryAsync(new ChangeLogQuery { JobId = jobId, States = [ChangeState.Done], Reverted = false, Limit = 100000 }, CancellationToken.None).ConfigureAwait(false);
        reverted.AddRange(undoWrites.Where(e => e.Id > maxEntryId).Select(e => e.Id));

        if (reverted.Count > 0)
        {
            await log.MarkRevertedAsync(reverted, CancellationToken.None).ConfigureAwait(false);
        }

        Ui.Notify($"Rückgängig: {restored} Cover/Seite(n) wiederhergestellt" + (unavailable > 0 ? $", {unavailable} nicht mehr im Papierkorb" : "") + (problems.Count > 0 ? $", {problems.Count} fehlgeschlagen" : "") + ".",
            problems.Count > 0 || unavailable > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
        if (problems.Count > 0)
        {
            await Ui.ShowErrorAsync("Rückgängig teilweise fehlgeschlagen", string.Join('\n', problems.Take(20))).ConfigureAwait(false);
        }

        return true;
    }
}
