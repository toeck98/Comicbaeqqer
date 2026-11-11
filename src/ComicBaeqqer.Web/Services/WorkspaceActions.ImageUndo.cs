using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.History;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

// Whole-job undo of image removal jobs (plan 15 (5)): the image cleanup removes pages and puts them into the trash of the change log;
// the undo brings the removed images of EVERY file of the job back from the trash (the same restore as the per-file restore of the history).
public sealed partial class WorkspaceActions
{
    // Entries of the job that removed images and were not reverted yet.
    private async Task<IReadOnlyList<ChangeLogEntry>> ImageRemovalEntriesAsync(Guid jobId)
    {
        if (Services.GetService<IChangeLog>() is not { } log || Services.GetService<HistoryRestoreService>() is null)
        {
            return [];
        }

        return await log.QueryAsync(new ChangeLogQuery
        {
            JobId = jobId,
            Actions = [ChangeAction.RemoveImages],
            States = [ChangeState.Done],
            Reverted = false,
            OldestFirst = true,
            Limit = 100000,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Restores the removed images of all files of a job; returns false when nothing was done (the user declined or no entry is left).</summary>
    private async Task<bool> UndoImageRemovalAsync(Guid jobId, IReadOnlyList<ChangeLogEntry> entries)
    {
        var log = Services.GetRequiredService<IChangeLog>();
        var restore = Services.GetRequiredService<HistoryRestoreService>();
        var title = Jobs.Get(jobId)?.Title ?? "Bildbereinigung";
        var files = entries.Select(e => (e.After ?? e.Before).Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (!await Ui.ConfirmAsync("Rückgängig", $"'{title}' wird rückgängig gemacht: Die entfernten Bilder von {files} Datei(en) werden aus dem Papierkorb zurückgeholt. Fortfahren?", "Rückgängig machen", "Abbrechen").ConfigureAwait(false))
        {
            return false;
        }

        var restored = 0;
        var unavailable = 0;
        var problems = new List<string>();
        var reverted = new List<long>();
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        foreach (var entry in entries.OrderByDescending(e => e.Id))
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

        // the restore itself logs its page changes under the job id: they are part of the undo, not a new undoable change
        var maxEntryId = entries.Max(e => e.Id);
        var undoWrites = await log.QueryAsync(new ChangeLogQuery { JobId = jobId, States = [ChangeState.Done], Reverted = false, Limit = 100000 }, CancellationToken.None).ConfigureAwait(false);
        reverted.AddRange(undoWrites.Where(e => e.Id > maxEntryId).Select(e => e.Id));

        if (reverted.Count > 0)
        {
            await log.MarkRevertedAsync(reverted, CancellationToken.None).ConfigureAwait(false);
        }

        Ui.Notify($"Rückgängig: {restored} Bild(er) wiederhergestellt" + (unavailable > 0 ? $", {unavailable} nicht mehr im Papierkorb" : "") + (problems.Count > 0 ? $", {problems.Count} fehlgeschlagen" : "") + ".",
            problems.Count > 0 || unavailable > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
        if (problems.Count > 0)
        {
            await Ui.ShowErrorAsync("Rückgängig teilweise fehlgeschlagen", string.Join('\n', problems.Take(20))).ConfigureAwait(false);
        }

        return true;
    }
}
