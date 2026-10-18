using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>"In Bibliothek verschieben" (plan 09 section 9.1, package D2): selection, a download folder, a project; undo; the step after auto-tag.</summary>
public sealed partial class WorkspaceActions
{
    private const string FilingTitle = "In Bibliothek verschieben";

    /// <summary>Test hook: replaces the preview dialog (null result = cancelled).</summary>
    internal Func<LibraryFilingRequest, Task<LibraryFilingResult?>>? LibraryFilingDialogOverride { get; set; }

    /// <inheritdoc />
    public Task MoveToLibraryAsync() => GuardAsync(FilingTitle, async () =>
    {
        var (paths, _) = CollectSelectionPaths();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync(FilingTitle, "Keine Dateien ausgewählt!", Severity.Info).ConfigureAwait(false);
            return;
        }

        await FileToLibraryAsync(paths, paths.Count == 1 ? "1 Datei" : $"{paths.Count} Dateien").ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task MoveFolderToLibraryAsync(FileLocation folder) => GuardAsync(FilingTitle, async () =>
    {
        ArgumentNullException.ThrowIfNull(folder);
        var policy = Services.GetRequiredService<IFileAccessPolicy>();
        var resolved = policy.Resolve(folder, FileAccessKind.List);
        if (!resolved.Allowed || resolved.FullPath is null)
        {
            await Ui.ShowMessageAsync(FilingTitle, "Der Ordner ist nicht zugänglich.", Severity.Warning).ConfigureAwait(false);
            return;
        }

        var files = await Services.GetRequiredService<ILibraryFilingService>().CollectComicFilesAsync(resolved.FullPath, CancellationToken.None).ConfigureAwait(false);
        if (files.Count == 0)
        {
            await Ui.ShowMessageAsync(FilingTitle, "Im Ordner liegen keine Comics.", Severity.Info).ConfigureAwait(false);
            return;
        }

        await FileToLibraryAsync(files, $"Der Ordner „{folder.Name}“ ({files.Count} {(files.Count == 1 ? "Datei" : "Dateien")})", folderEntry: true, sourceFolder: resolved.FullPath).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task MoveProjectToLibraryAsync() => GuardAsync(FilingTitle, async () =>
    {
        if (Workspace.FileSet is not { Kind: FileSetKind.Project } set)
        {
            await Ui.ShowMessageAsync(FilingTitle, "Es ist keine Projektansicht geöffnet.", Severity.Info).ConfigureAwait(false);
            return;
        }

        var paths = set.Entries
            .Where(e => e.State is not (FileEntryState.Missing or FileEntryState.RootUnavailable or FileEntryState.Placeholder))
            .Select(PathOf)
            .OfType<string>()
            .ToList();
        if (paths.Count == 0)
        {
            await Ui.ShowMessageAsync(FilingTitle, "Das Projekt enthält keine verfügbaren Dateien.", Severity.Info).ConfigureAwait(false);
            return;
        }

        await FileToLibraryAsync(paths, $"Das Projekt „{set.Title}“ ({paths.Count} Dateien)").ConfigureAwait(false);
    });

    private async Task FileToLibraryAsync(IReadOnlyList<string> paths, string what, bool folderEntry = false, string? sourceFolder = null)
    {
        var settings = Services.GetRequiredService<Tagging.Settings.ISettingsStore>().Current;
        if (settings.Library.Targets.Count == 0)
        {
            await Ui.ShowMessageAsync(FilingTitle, "Es ist noch kein Zielordner festgelegt. Bitte unter Einstellungen › Ablage für Comics (und Manga) einen Zielordner wählen.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync(FilingTitle, "Wenn Sie jetzt verschieben, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        // Plan 11 11.1: files of comic/manga download folders go to their library; ONE question for all general files.
        var generalChoice = GeneralLibraryChoices.ByField;
        var policy = Services.GetService<IFileAccessPolicy>();
        var map = new LibraryFolderMap(settings.Library);
        var general = policy is null ? [.. paths] : paths.Where(p => LibraryFilingScope.IsGeneral(p, map, policy)).ToList();
        if (general.Count > 0)
        {
            var generalFolders = policy is null ? [] : LibraryFilingScope.GeneralFolders(general, map, policy);
            var remembered = policy is null ? "" : LibraryChoiceLogic.Remembered(general, settings.Library, policy);
            var answer = await ShowLibraryChoiceDialogAsync(new LibraryChoiceRequest(general.Count, paths.Count, remembered, remembered.Length > 0)).ConfigureAwait(false);
            if (answer is null)
            {
                return;
            }

            generalChoice = answer.Choice;
            await RememberGeneralChoiceAsync(settings, generalFolders, answer).ConfigureAwait(false);
        }

        var approved = await ShowFilingDialogAsync(new LibraryFilingRequest(paths, what, generalChoice, folderEntry, sourceFolder)).ConfigureAwait(false);
        if (approved is null)
        {
            return;
        }

        var filing = Services.GetRequiredService<ILibraryFilingService>();
        var context = Workspace.CreateContext();
        var jobId = Guid.NewGuid();
        var options = new FilingRunOptions
        {
            Context = context,
            RemoveEmptyFolders = approved.RemoveEmptyFolders,
            TakeCompanionFiles = approved.TakeCompanionFiles,
            JobId = jobId,
        };
        var selected = approved.Preview.Selected.Select(r => r.Source)
            .Concat(approved.Preview.SelectedFolders.SelectMany(f => f.SelectedEntries).Select(e => e.Source))
            .ToList();
        var owner = Services.GetService<IUserContext>() is { } user ? await user.GetUserNameAsync().ConfigureAwait(false) : "";
        var fileSet = Workspace.FileSet;
        var job = Jobs.Enqueue(new JobRequest
        {
            Id = jobId,
            Title = $"{FilingTitle} ({selected.Count} {(selected.Count == 1 ? "Datei" : "Dateien")})",
            Kind = BatchKind.MoveToLibrary,
            Paths = selected,
            Run = async (list, progress, ct) =>
            {
                // "Fehlgeschlagene wiederholen" passes only the failed paths: run exactly those rows of the approved preview.
                var only = new HashSet<string>(list, StringComparer.Ordinal);
                var rows = approved.Preview with
                {
                    Rows = [.. approved.Preview.Rows.Where(r => only.Contains(r.Source))],
                    FolderPlans = [.. approved.Preview.FolderPlans.Select(f => f with { Entries = [.. f.Entries.Where(e => only.Contains(e.Source))] })],
                };
                var run = await filing.RunAsync(rows, options, progress, ct).ConfigureAwait(false);
                var filed = run.Batch.Files.Count(f => f.Status == OperationStatus.Success);
                var skipped = run.Batch.Files.Count(f => f.Status == OperationStatus.Skipped && f.Detail is not "not-selected");
                var failed = run.Batch.Files.Count(f => f.Status.IsFailure());
                var message = LibraryFilingLogic.ResultText(filed, skipped, failed, run.RemovedFolders.Count);
                if (run.Folders.Count > 0)
                {
                    message += " " + string.Join(" ", run.Folders.Select(LibraryFilingLogic.FolderResultText));
                }

                return run.Batch with
                {
                    Files = [.. run.Batch.Files.Where(f => f.Detail is not "not-selected")],
                    Message = message,
                };
            },
            Owner = owner,
            ProjectId = fileSet?.Kind == FileSetKind.Project ? fileSet.ProjectId : null,
        });

        Ui.Notify($"{FilingTitle} gestartet (siehe Aufträge).", NotificationLevel.Info);
        WatchJob(job.Id, FilingTitle, pathsChange: true);
    }

    /// <summary>Test hook: replaces the question "In welche Bibliothek?" (null result = cancelled).</summary>
    internal Func<LibraryChoiceRequest, Task<LibraryChoiceResult?>>? LibraryChoiceDialogOverride { get; set; }

    private async Task<LibraryChoiceResult?> ShowLibraryChoiceDialogAsync(LibraryChoiceRequest request)
    {
        if (LibraryChoiceDialogOverride is { } over)
        {
            return await over(request).ConfigureAwait(false);
        }

        var dialogs = Services.GetService<IDialogService>();
        if (dialogs is null)
        {
            return null;
        }

        var parameters = new DialogParameters { ["Request"] = request };
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true, BackdropClick = false };
        var reference = await dialogs.ShowAsync<LibraryChoiceDialog>("In welche Bibliothek?", parameters, options).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false, Data: LibraryChoiceResult data } ? data : null;
    }

    // Stores (or clears) the remembered choice of the general download folders involved; failures never stop the filing.
    private async Task RememberGeneralChoiceAsync(AppSettings current, IReadOnlyList<DownloadFolderInfo> folders, LibraryChoiceResult answer)
    {
        if (folders.Count == 0 || Services.GetService<ISettingsStore>() is not { } store)
        {
            return;
        }

        try
        {
            var updated = LibraryChoiceLogic.WithRemembered(current, folders, answer.Choice, answer.Remember);
            await store.SaveAsync(updated, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogWarning(ex, "Could not store the remembered library choice");
        }
    }

    private async Task<LibraryFilingResult?> ShowFilingDialogAsync(LibraryFilingRequest request)
    {
        if (LibraryFilingDialogOverride is { } over)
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
        var reference = await dialogs.ShowAsync<LibraryFilingDialog>(FilingTitle, parameters, options).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false, Data: LibraryFilingResult data } ? data : null;
    }

    /// <summary>
    /// Wraps the auto-tag run: after tagging (and renaming), successfully tagged files that are ready and have no conflict are filed
    /// into the library under the id of the tag job (one undo covers both); the batch message tells how many.
    /// </summary>
    internal Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> WithLibraryStep(
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run,
        TaggingContext context,
        Guid jobId,
        bool enabled,
        string generalChoice = GeneralLibraryChoices.Undecided)
    {
        if (!enabled)
        {
            return run;
        }

        var step = LibraryStep(run, context, jobId, enabled, generalChoice);
        return async (paths, progress, ct) => (await step(paths, progress, ct).ConfigureAwait(false)).Result;
    }

    /// <summary>
    /// Like <see cref="WithLibraryStep"/>, but also hands on the paths of the files filed into the library, so the sorting step after
    /// it (<see cref="WithSortStep"/>) can skip them. Switched off, it runs the tag run alone and reports no filed paths.
    /// </summary>
    internal Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<LibraryStepResult>> LibraryStep(
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run,
        TaggingContext context,
        Guid jobId,
        bool enabled,
        string generalChoice = GeneralLibraryChoices.Undecided)
    {
        if (!enabled)
        {
            return async (paths, progress, ct) => new LibraryStepResult(await run(paths, progress, ct).ConfigureAwait(false), []);
        }

        return async (paths, progress, ct) =>
        {
            var tagged = await run(paths, progress, ct).ConfigureAwait(false);
            try
            {
                var filing = Services.GetRequiredService<ILibraryFilingService>();
                var result = await filing.FileAfterTaggingAsync(tagged, context, jobId, ct, generalChoice).ConfigureAwait(false);
                if (result.Filed == 0 && result.NotFiled == 0)
                {
                    return new LibraryStepResult(result.Result, result.FiledPaths);
                }

                var text = $"In die Bibliothek verschoben: {result.Filed}" + (result.NotFiled > 0 ? $", nicht verschoben: {result.NotFiled}" : "") + ".";
                // the reasons (not ready, target exists ...) of the files that stayed, so the summary says why
                const string marker = "Not filed into the library: ";
                var reasons = result.Result.Files
                    .SelectMany(f => f.Warnings.Where(w => w.StartsWith(marker, StringComparison.Ordinal)).Select(w => $"{System.IO.Path.GetFileName(f.NewPath ?? f.Path)}: {LibraryFilingLogic.GermanReason(w[marker.Length..])}"))
                    .Take(5)
                    .ToList();
                if (reasons.Count > 0)
                {
                    text += " " + string.Join("; ", reasons) + (result.NotFiled > reasons.Count ? "; ..." : "");
                }
                return new LibraryStepResult(result.Result with { Message = string.IsNullOrEmpty(result.Result.Message) ? text : result.Result.Message + " " + text }, result.FiledPaths);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log?.LogError(ex, "Filing into the library after auto-tag failed");
                Ui.Notify("Das Verschieben in die Bibliothek ist fehlgeschlagen; die Tags wurden gespeichert.", NotificationLevel.Warning);
                return new LibraryStepResult(tagged, []);
            }
        };
    }

    // True if the change log holds filing moves of the job.
    private async Task<bool> HasFilingMovesAsync(Guid jobId)
    {
        if (Services.GetService<ILibraryFilingService>() is null || Services.GetService<IChangeLog>() is not { } log)
        {
            return false;
        }

        var entries = await log.QueryAsync(new ChangeLogQuery
        {
            JobId = jobId,
            Actions = [ChangeAction.MoveToLibrary, ChangeAction.Other],
            States = [ChangeState.Done],
            Reverted = false,
            Limit = 5000,
        }, CancellationToken.None).ConfigureAwait(false);
        // moves, and the copies of a whole folder (the undo takes them out into the trash)
        return entries.Any(e => e.Action == ChangeAction.MoveToLibrary || e.Message?.StartsWith(LibraryFilingService.CopyMarker, StringComparison.Ordinal) == true);
    }

    // True if the job also wrote tags (entries with formats that are not reverted yet).
    private async Task<bool> HasTagEntriesAsync(Guid jobId)
    {
        if (Services.GetService<IChangeLog>() is not { } log)
        {
            return false;
        }

        var entries = await log.QueryAsync(new ChangeLogQuery { JobId = jobId, Reverted = false, Limit = 1000 }, CancellationToken.None).ConfigureAwait(false);
        return entries.Any(e => e.RevertedUtc is null && e.Formats.Count > 0);
    }

    // Moves the filed files of a job back (first step of the undo of a filing job).
    private async Task<bool> UndoFilingAsync(Guid jobId)
    {
        var undo = await Services.GetRequiredService<ILibraryFilingService>().UndoAsync(jobId, CancellationToken.None).ConfigureAwait(false);
        var copiesRemoved = undo.Files.Count(f => f.Status == OperationStatus.Success && f.Detail == "copy-removed");
        var back = undo.Count(OperationStatus.Success) - copiesRemoved;
        var failed = undo.Files.Count(f => f.Status.IsFailure());
        var skipped = undo.Files.Count - back - failed;
        Ui.Notify((back > 0 || copiesRemoved == 0 ? $"Zurück verschoben: {back} Datei(en)" : "Rückgängig") + (copiesRemoved > 0 ? $"{(back > 0 ? ", " : ": ")}{copiesRemoved} Kopie(n) in den Papierkorb gelegt" : "") + (skipped > 0 ? $", {skipped} übersprungen" : "") + (failed > 0 ? $", {failed} fehlgeschlagen" : "") + ".",
            failed > 0 || skipped > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
        var problems = undo.Files.Where(f => f.Status != OperationStatus.Success).Select(f => f.Message ?? f.Path).ToList();
        if (problems.Count > 0)
        {
            await Ui.ShowErrorAsync("Nicht alle Dateien konnten zurück verschoben werden", string.Join('\n', problems.Take(20))).ConfigureAwait(false);
        }

        return failed == 0;
    }
}
