using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Services.Covers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>"Cover austauschen" and "Cover von Comic Vine einsetzen" (plan 07 7.9): dialogs, job for the bulk action, optional auto-tag step.</summary>
public sealed partial class WorkspaceActions
{
    /// <summary>Test hook: replaces the cover dialog (null = cancelled); the hook may call <see cref="CoverReplaceRequest.Write"/> like the dialog does.</summary>
    internal Func<CoverReplaceRequest, Task<CoverReplaceResult?>>? CoverDialogOverride { get; set; }

    /// <summary>What happens around one run of the cover dialog (the writes outlive the dialog).</summary>
    private sealed class CoverRun(string owner, int fileCount)
    {
        public Lock Gate { get; } = new();

        /// <summary>Id of the run: the first job takes it as its own id, every write of the run logs under it, so one undo covers the run.</summary>
        public Guid Id { get; } = Guid.NewGuid();

        public bool IdTaken { get; set; }

        public string Owner { get; } = owner;

        public int FileCount { get; } = fileCount;

        public int Pending { get; set; }

        public int Written { get; set; }

        public bool Announced { get; set; }

        public bool Closed { get; set; }
    }

    /// <inheritdoc />
    public Task ReplaceCoverAsync() => GuardAsync("Cover austauschen", async () =>
    {
        var (paths, entries) = CollectSelectionPaths();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync("Cover austauschen", "Bitte mindestens eine Datei auswählen.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync("Cover austauschen", "Wenn Sie jetzt das Cover ändern, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var run = new CoverRun(owner, paths.Count);
        var request = new CoverReplaceRequest([.. paths.Select((p, i) => new CoverFile(p, entries[i].Location))])
        {
            Write = choice => EnqueueCoverWrite(run, choice),
        };
        CoverReplaceResult? result;
        if (CoverDialogOverride is { } over)
        {
            result = await over(request).ConfigureAwait(false);
        }
        else
        {
            var dialogs = Services.GetService<IDialogService>();
            if (dialogs is null)
            {
                return;
            }

            var options = new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true, CloseOnEscapeKey = true, BackdropClick = false };
            var reference = await dialogs.ShowAsync<CoverReplaceDialog>("Cover austauschen", new DialogParameters { ["Request"] = request }, options).ConfigureAwait(false);
            var dialogResult = await reference.Result.ConfigureAwait(false);
            result = dialogResult is { Canceled: false, Data: CoverReplaceResult r } ? r : null;
        }

        int pending;
        lock (run.Gate)
        {
            run.Closed = true;
            pending = run.Pending;
        }

        if (pending > 0)
        {
            Ui.Notify($"{pending} Cover werden im Hintergrund weitergeschrieben (siehe Aufträge).", NotificationLevel.Info);
        }
        else if (run.FileCount > 1 && result is not null)
        {
            ReportCoverRun(run);
        }
    });

    /// <summary>Enqueues the write of one cover choice in the foreground lane and returns at once; the task completes when the file is written.</summary>
    private Task<FileResult> EnqueueCoverWrite(CoverRun run, CoverChoice choice)
    {
        var path = choice.File.Path;
        Guid? jobId = null;
        bool announce;
        lock (run.Gate)
        {
            run.Pending++;
            if (!run.IdTaken)
            {
                run.IdTaken = true;
                jobId = run.Id;
            }

            announce = !run.Announced;
            run.Announced = true;
        }

        if (announce)
        {
            Ui.Notify("Cover wird ausgetauscht …", NotificationLevel.Info);
        }

        ForegroundWrite write;
        try
        {
            write = ForegroundJobs.EnqueueWrite(Jobs, $"Cover austauschen: {System.IO.Path.GetFileName(path)}", BatchKind.ReplaceCovers, path, run.Owner,
                (_, ct) => RunCoverChoiceAsync(run, choice, ct), jobId: jobId);
        }
        catch
        {
            lock (run.Gate)
            {
                run.Pending--;
                if (jobId is not null)
                {
                    run.IdTaken = false;
                }
            }

            throw;
        }

        _ = write.Completion.ContinueWith(t => OnCoverWriteDoneAsync(run, path, t.Result), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        return write.Completion;
    }

    /// <summary>The write of the foreground lane: every change lands in the change log under the id of the run.</summary>
    private async Task<FileResult> RunCoverChoiceAsync(CoverRun run, CoverChoice choice, CancellationToken ct)
    {
        var service = Services.GetService<ICoverReplaceService>() ?? CoverReplaceService.Create(Services);
        using var logScope = ChangeLogContext.Push(new ChangeLogScope { JobId = run.Id, User = run.Owner.Length > 0 ? run.Owner : null });
        var apply = choice.Apply;
        if (choice.PagesAfterCover is { } distance)
        {
            var cover = await service.FindCoverIndexAsync(apply.Path, ct).ConfigureAwait(false);
            apply = apply with { SourcePage = cover + distance };
        }

        return await service.ApplyAsync(apply, ct).ConfigureAwait(false);
    }

    // After one write: error toast, reload of the shown file, and the summary toast when it was the last open write of a closed dialog.
    private async Task OnCoverWriteDoneAsync(CoverRun run, string path, FileResult result)
    {
        try
        {
            var ok = result.Status == OperationStatus.Success;
            bool last;
            lock (run.Gate)
            {
                run.Pending--;
                if (ok)
                {
                    run.Written++;
                }

                last = run.Closed && run.Pending == 0;
            }

            var name = System.IO.Path.GetFileName(path);
            if (!ok)
            {
                Ui.Notify($"Das Cover von '{name}' konnte nicht geändert werden: {MessageText.HidePath(result.Message, path) ?? result.Status.ToString()}", NotificationLevel.Error);
            }
            else
            {
                if (run.FileCount == 1)
                {
                    Ui.Notify("Das Cover wurde geändert; das alte Cover ist im Papierkorb wiederherstellbar.", NotificationLevel.Success);
                }

                if (Workspace.Current is { } current && PathOf(current) is { } shown && (string.Equals(shown, path, StringComparison.OrdinalIgnoreCase) || string.Equals(shown, result.NewPath, StringComparison.OrdinalIgnoreCase)))
                {
                    if (Workspace.IsDirty)
                    {
                        Ui.Notify($"'{name}' wurde geändert, das Formular hat ungespeicherte Änderungen: bitte „Neu laden“ wählen.", NotificationLevel.Info);
                    }
                    else
                    {
                        await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }

            if (last && run.FileCount > 1)
            {
                ReportCoverRun(run);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogError(ex, "Finishing a cover write failed");
        }
    }

    private void ReportCoverRun(CoverRun run)
    {
        int written;
        lock (run.Gate)
        {
            written = run.Written;
        }

        if (written > 0)
        {
            Ui.Notify($"Cover in {written} Archiv(en) geändert.", NotificationLevel.Success);
        }
    }

    /// <summary>Test hook: replaces the bulk cover dialog (null = cancelled).</summary>
    internal Func<CoverBulkRequest, Task<CoverBulkChoice?>>? CoverBulkDialogOverride { get; set; }

    /// <inheritdoc />
    public Task SetCoversOnlineAsync() => GuardAsync("Cover von Comic Vine einsetzen", async () =>
    {
        var (paths, _) = CollectSelectionPaths();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync("Cover von Comic Vine einsetzen", "Keine Archive ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync("Cover von Comic Vine einsetzen", "Wenn Sie jetzt Cover einsetzen, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        var request = new CoverBulkRequest(paths);
        CoverBulkChoice? choice;
        if (CoverBulkDialogOverride is { } over)
        {
            choice = await over(request).ConfigureAwait(false);
        }
        else
        {
            var dialogs = Services.GetService<IDialogService>();
            if (dialogs is null)
            {
                return;
            }

            var options = new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true, CloseOnEscapeKey = true, BackdropClick = false };
            var reference = await dialogs.ShowAsync<CoverBulkDialog>("Cover von Comic Vine einsetzen", new DialogParameters { ["Request"] = request }, options).ConfigureAwait(false);
            var dialogResult = await reference.Result.ConfigureAwait(false);
            choice = dialogResult is { Canceled: false, Data: CoverBulkChoice c } ? c : null;
        }

        if (choice is null || choice.Items.Count == 0)
        {
            return;
        }

        var service = Services.GetService<ICoverReplaceService>() ?? CoverReplaceService.Create(Services);
        var items = choice.Items;
        await EnqueueAsync("Cover einsetzen", BatchKind.ReplaceCovers, [.. items.Select(i => i.Path)],
            (_, progress, ct) => service.ApplyOnlineAsync(items, choice.Options, progress, ct), pathsChange: true).ConfigureAwait(false);
    });

    /// <summary>Options of the cover step of the auto-tag (null = switched off in the settings).</summary>
    internal CoverBatchOptions? CurrentAutoTagCoverOptions()
    {
        if (Services.GetService<ISettingsStore>()?.Current is not { } settings || !settings.AutoTag.SetCoverOnline)
        {
            return null;
        }

        return new CoverBatchOptions { OldCover = CoverDialogLogic.FromSetting(settings.AutoTag.CoverKeepOldAs) };
    }

    /// <summary>Wraps a tagging run: afterwards every successfully tagged file gets the online cover (problems become warnings of the file).</summary>
    internal Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> WithCoverStep(
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run,
        CoverBatchOptions? options)
    {
        if (options is null)
        {
            return run;
        }

        return async (paths, progress, ct) =>
        {
            var tagged = await run(paths, progress, ct).ConfigureAwait(false);
            try
            {
                var service = Services.GetService<ICoverReplaceService>() ?? CoverReplaceService.Create(Services);
                var (result, problems) = await service.ApplyAfterTaggingAsync(tagged, options, ct).ConfigureAwait(false);
                if (problems > 0)
                {
                    Ui.Notify($"Bei {problems} Datei(en) konnte das Cover nicht eingesetzt werden (die Tags wurden gespeichert).", NotificationLevel.Warning);
                }

                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log?.LogError(ex, "The cover step after tagging failed");
                Ui.Notify("Das Einsetzen der Cover nach dem Auto-Tag ist fehlgeschlagen; die Tags wurden gespeichert.", NotificationLevel.Warning);
                return tagged;
            }
        };
    }
}
