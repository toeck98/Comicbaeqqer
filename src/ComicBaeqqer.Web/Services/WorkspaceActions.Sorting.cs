using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Sorting;
using ComicBaeqqer.Web.Components.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>"In Ordner einsortieren" (docs/plans/14-nach-tags-einsortieren.md section 14.2, package S2): selection, a folder, a project; undo.</summary>
public sealed partial class WorkspaceActions
{
    private const string SortTitle = FolderSortLogic.Title;

    /// <summary>Test hook: replaces the overview dialog (null result = cancelled).</summary>
    internal Func<FolderSortDialogRequest, Task<FolderSortDialogResult?>>? FolderSortDialogOverride { get; set; }

    /// <inheritdoc />
    public Task SortIntoFoldersAsync() => GuardAsync(SortTitle, async () =>
    {
        var (paths, entries) = CollectSelectionPaths();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync(SortTitle, "Keine Dateien ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        // selected folders mean all comics inside (recursively); folder comics are files of their own
        var files = new List<string>();
        for (var i = 0; i < paths.Count; i++)
        {
            if (!entries[i].IsFolderComic && Directory.Exists(paths[i]) && Services.GetService<ILibraryFilingService>() is { } filing)
            {
                files.AddRange(await filing.CollectComicFilesAsync(paths[i], CancellationToken.None).ConfigureAwait(false));
            }
            else
            {
                files.Add(paths[i]);
            }
        }

        files = [.. files.Distinct(StringComparer.Ordinal)];
        if (files.Count == 0)
        {
            await Ui.ShowMessageAsync(SortTitle, "In der Auswahl liegen keine Comics.", Severity.Info).ConfigureAwait(false);
            return;
        }

        await SortCoreAsync(files, FolderSortLogic.Files(files.Count)).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task SortFolderIntoFoldersAsync(FileLocation folder) => GuardAsync(SortTitle, async () =>
    {
        ArgumentNullException.ThrowIfNull(folder);
        var policy = Services.GetRequiredService<IFileAccessPolicy>();
        var resolved = policy.Resolve(folder, FileAccessKind.List);
        if (!resolved.Allowed || resolved.FullPath is null)
        {
            await Ui.ShowMessageAsync(SortTitle, "Der Ordner ist nicht zugänglich.", Severity.Warning).ConfigureAwait(false);
            return;
        }

        var files = await Services.GetRequiredService<ILibraryFilingService>().CollectComicFilesAsync(resolved.FullPath, CancellationToken.None).ConfigureAwait(false);
        if (files.Count == 0)
        {
            await Ui.ShowMessageAsync(SortTitle, "Im Ordner liegen keine Comics.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var name = folder.Name.Length == 0 ? folder.RootName : folder.Name;
        await SortCoreAsync(files, $"Der Ordner „{name}“ ({FolderSortLogic.Files(files.Count)})").ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task SortProjectIntoFoldersAsync() => GuardAsync(SortTitle, async () =>
    {
        if (Workspace.FileSet is not { Kind: FileSetKind.Project } set)
        {
            await Ui.ShowMessageAsync(SortTitle, "Es ist keine Projektansicht geöffnet.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var paths = set.Entries
            .Where(e => e.State is not (FileEntryState.Missing or FileEntryState.RootUnavailable or FileEntryState.Placeholder))
            .Select(PathOf)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync(SortTitle, "Das Projekt enthält keine verfügbaren Dateien.", Severity.Info).ConfigureAwait(false);
            return;
        }

        await SortCoreAsync(paths, $"Das Projekt „{set.Title}“ ({FolderSortLogic.Files(paths.Count)})").ConfigureAwait(false);
    });

    private async Task SortCoreAsync(IReadOnlyList<string> paths, string what)
    {
        if (!await ConfirmDiscardFormAsync(SortTitle, "Wenn Sie jetzt einsortieren, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        var approved = await ShowFolderSortDialogAsync(new FolderSortDialogRequest(paths, what)).ConfigureAwait(false);
        if (approved is null)
        {
            return;
        }

        var plan = approved.Plan;
        var selected = plan.Selected.Select(r => r.Source).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var sorting = Services.GetRequiredService<IFolderSortService>();
        var jobId = Guid.NewGuid();
        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var fileSet = Workspace.FileSet;
        var job = Jobs.Enqueue(new JobRequest
        {
            Id = jobId,
            Title = $"{SortTitle} ({FolderSortLogic.Files(selected.Count)})",
            Kind = BatchKind.SortIntoFolder,
            Paths = selected,
            Run = async (list, progress, ct) =>
            {
                // "Fehlgeschlagene wiederholen" passes only the failed paths: run exactly those rows of the approved plan.
                var only = new HashSet<string>(list, StringComparer.Ordinal);
                var run = await sorting.ExecuteAsync(plan with { Rows = [.. plan.Rows.Where(r => only.Contains(r.Source))] }, jobId, progress, ct).ConfigureAwait(false);
                return run.Batch with
                {
                    Files = [.. run.Batch.Files.Where(f => f.Detail is not "not-selected")],
                    Message = FolderSortLogic.ResultText(run),
                };
            },
            Owner = owner,
            ProjectId = fileSet?.Kind == FileSetKind.Project ? fileSet.ProjectId : null,
        });

        Ui.Notify($"{SortTitle} gestartet (siehe Aufträge).", NotificationLevel.Info);
        WatchSortJob(job.Id);
    }

    // When the job is done: the result with the number of sorted files and a "Rückgängig" link (plan 14 14.2).
    private void WatchSortJob(Guid jobId)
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
            if (snapshot.State == JobState.Failed)
            {
                Ui.Notify($"{SortTitle} fehlgeschlagen: {snapshot.Message}", NotificationLevel.Warning);
                return;
            }

            var files = snapshot.Result?.Files ?? snapshot.Results;
            var moved = files.Count(f => f.Status == OperationStatus.Success && f.Detail is not ("unchanged" or "dry-run"));
            var failed = files.Count(f => f.Status.IsFailure());
            var text = snapshot.Result?.Message is { Length: > 0 } message ? message : $"In Ordner einsortiert: {moved}.";
            var level = failed > 0 ? NotificationLevel.Warning : NotificationLevel.Success;
            if (moved > 0)
            {
                Ui.NotifyWithAction(text, level, "Rückgängig", () => UndoJobAsync(jobId));
            }
            else
            {
                Ui.Notify(text, level);
            }
        });
        if (Jobs.Get(jobId) is { IsFinished: true })
        {
            subscription.Dispose();
        }
    }

    private async Task<FolderSortDialogResult?> ShowFolderSortDialogAsync(FolderSortDialogRequest request)
    {
        if (FolderSortDialogOverride is { } over)
        {
            return await over(request).ConfigureAwait(false);
        }

        var dialogs = Services.GetService<IDialogService>();
        if (dialogs is null)
        {
            return null;
        }

        var parameters = new DialogParameters { ["Request"] = request };
        var options = new DialogOptions { MaxWidth = MaxWidth.ExtraLarge, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true, BackdropClick = false };
        var reference = await dialogs.ShowAsync<FolderSortDialog>(SortTitle, parameters, options).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false, Data: FolderSortDialogResult data } ? data : null;
    }

    /// <summary>
    /// Wraps the auto-tag run after the library step (plan 14 14.3): every successfully tagged file that was not filed into the library is
    /// sorted into folders by its tags, from its current path (<c>NewPath</c>) and under the id of the tag job, so one undo covers tags,
    /// rename, filing and sorting. No questions; the summary is appended to the batch message. A failure of this step keeps the result of
    /// the steps before it and only warns.
    /// </summary>
    internal Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> WithSortStep(
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<LibraryStepResult>> run,
        TaggingContext context,
        Guid jobId,
        bool enabled)
    {
        return async (paths, progress, ct) =>
        {
            var before = await run(paths, progress, ct).ConfigureAwait(false);
            if (!enabled)
            {
                return before.Result;
            }

            try
            {
                var sorting = Services.GetRequiredService<IFolderSortService>();
                var filed = before.FiledPaths.Count > 0 ? before.FiledPaths : null;
                var result = await sorting.SortAfterTaggingAsync(before.Result, context, jobId, ct, filed).ConfigureAwait(false);
                if (result.Sorted == 0 && result.AlreadySorted == 0 && result.NotSorted == 0)
                {
                    return result.Result;
                }

                var text = result.Summary + ".";
                return result.Result with { Message = string.IsNullOrEmpty(result.Result.Message) ? text : result.Result.Message + " " + text };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log?.LogError(ex, "Sorting into folders after auto-tag failed");
                Ui.Notify("Das Einsortieren in Ordner ist fehlgeschlagen; die Tags wurden gespeichert.", NotificationLevel.Warning);
                return before.Result;
            }
        };
    }

    // True if the change log holds sorting moves of the job that are not undone yet.
    private async Task<bool> HasSortMovesAsync(Guid jobId) =>
        Services.GetService<IFolderSortService>() is { } sorting && await sorting.HasSortMovesAsync(jobId, CancellationToken.None).ConfigureAwait(false);

    // Moves the sorted files of a job back (first step of the undo of a job that sorted); true when nothing failed.
    private async Task<bool> UndoSortAsync(Guid jobId)
    {
        var undo = await Services.GetRequiredService<IFolderSortService>().UndoAsync(jobId, CancellationToken.None).ConfigureAwait(false);
        var failed = undo.Files.Count(f => f.Status.IsFailure());
        var problems = undo.Files.Where(f => f.Status != OperationStatus.Success).ToList();
        Ui.Notify(FolderSortLogic.UndoText(undo), problems.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
        if (problems.Count > 0)
        {
            await Ui.ShowErrorAsync("Nicht alle Dateien konnten zurückgelegt werden", string.Join('\n', problems.Take(20).Select(f => f.Message ?? f.Path))).ConfigureAwait(false);
        }

        if (undo.Outcome == BatchOutcome.Cancelled)
        {
            Log?.LogInformation("Undo of the sorting of job {JobId} was cancelled", jobId);
        }

        return failed == 0 && undo.Outcome != BatchOutcome.Cancelled;
    }
}

/// <summary>Result of the library step of the auto-tag chain: the batch result and the current paths of the files filed into the library.</summary>
/// <param name="Result">The tag result (current paths in <c>NewPath</c>, message with the library summary).</param>
/// <param name="FiledPaths">Paths of the files that were filed into the library; the sorting step skips them.</param>
internal sealed record LibraryStepResult(BatchResult Result, IReadOnlyList<string> FiledPaths);
