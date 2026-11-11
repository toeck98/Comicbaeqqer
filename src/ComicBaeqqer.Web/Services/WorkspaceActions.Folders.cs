using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Folders;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>Rename, move and create folders; undo (docs/plans/15-auftraege-ordner-formatzusatz-restpunkte.md section 15.6, package F1).</summary>
public sealed partial class WorkspaceActions
{
    /// <summary>Test hook: replaces the name dialog (arguments: prompt, initial name, confirm text; null result = cancelled).</summary>
    internal Func<string, string, string, Task<string?>>? FolderNameDialogOverride { get; set; }

    private IFolderOperationService FolderService => Services.GetRequiredService<IFolderOperationService>();

    /// <inheritdoc />
    public Task RenameFolderAsync(FileLocation folder) => GuardAsync(FolderOperationText.RenameTitle, async () =>
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (FolderService.CheckFolder(folder) is { } blocked)
        {
            await ShowFolderProblemAsync(FolderOperationText.RenameTitle, blocked).ConfigureAwait(false);
            return;
        }

        var name = await AskFolderNameAsync($"Neuer Name für den Ordner „{FolderOperationText.NameOf(folder)}“:", folder.Name, "Umbenennen").ConfigureAwait(false);
        if (name is null || string.Equals(name, folder.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (await RunningJobBelowAsync(folder).ConfigureAwait(false) is { } job)
        {
            await Ui.ShowMessageAsync(FolderOperationText.RenameTitle, $"Im Ordner arbeitet noch der Auftrag „{job}“. Warten Sie, bis er fertig ist.", Severity.Warning).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync(FolderOperationText.RenameTitle, "Wenn Sie jetzt den Ordner umbenennen, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        FolderOperationResult result;
        using (await BeginUserScopeAsync().ConfigureAwait(false))
        {
            result = await FolderService.RenameAsync(folder, name, CancellationToken.None).ConfigureAwait(false);
        }

        await ReportFolderResultAsync(FolderOperationText.RenameTitle, result, rename: true).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task MoveFolderAsync(FileLocation folder) => GuardAsync(FolderOperationText.MoveTitle, async () =>
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (FolderService.CheckFolder(folder) is { } blocked)
        {
            await ShowFolderProblemAsync(FolderOperationText.MoveTitle, blocked).ConfigureAwait(false);
            return;
        }

        var picked = await Dialogs.ShowFolderPickerAsync(new FolderPickerRequest($"Zielordner für „{FolderOperationText.NameOf(folder)}“ wählen", folder.Parent, true)).ConfigureAwait(false);
        if (picked is null)
        {
            return;
        }

        if (await RunningJobBelowAsync(folder).ConfigureAwait(false) is { } job)
        {
            await Ui.ShowMessageAsync(FolderOperationText.MoveTitle, $"Im Ordner arbeitet noch der Auftrag „{job}“. Warten Sie, bis er fertig ist.", Severity.Warning).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync(FolderOperationText.MoveTitle, "Wenn Sie jetzt den Ordner verschieben, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        if (!FolderService.RequiresCopy(folder, picked.Folder))
        {
            FolderOperationResult result;
            using (await BeginUserScopeAsync().ConfigureAwait(false))
            {
                result = await FolderService.MoveAsync(folder, picked.Folder, null, CancellationToken.None).ConfigureAwait(false);
            }

            await ReportFolderResultAsync(FolderOperationText.MoveTitle, result, rename: false).ConfigureAwait(false);
            return;
        }

        await EnqueueFolderMoveAsync(folder, picked.Folder).ConfigureAwait(false);
    });

    /// <inheritdoc />
    public Task NewFolderAsync(FileLocation parent) => GuardAsync(FolderOperationText.CreateTitle, async () =>
    {
        ArgumentNullException.ThrowIfNull(parent);
        var name = await AskFolderNameAsync($"Name des neuen Ordners in „{FolderOperationText.NameOf(parent)}“:", "", "Anlegen").ConfigureAwait(false);
        if (name is null)
        {
            return;
        }

        var result = await FolderService.CreateAsync(parent, name, CancellationToken.None).ConfigureAwait(false);
        if (result.Success)
        {
            Ui.Notify($"Ordner „{name}“ angelegt.", NotificationLevel.Success);
        }
        else
        {
            await ShowFolderProblemAsync(FolderOperationText.CreateTitle, result).ConfigureAwait(false);
        }
    });

    /// <inheritdoc />
    public Task UndoFolderOperationAsync(long changeEntryId) => GuardAsync("Rückgängig", async () =>
    {
        if (!await Ui.ConfirmAsync("Rückgängig", "Der Ordner wird an seinen alten Ort mit dem alten Namen zurückgelegt. Fortfahren?", "Rückgängig machen", "Abbrechen").ConfigureAwait(false))
        {
            return;
        }

        FolderOperationResult result;
        using (await BeginUserScopeAsync().ConfigureAwait(false))
        {
            result = await FolderService.UndoAsync(changeEntryId, null, CancellationToken.None).ConfigureAwait(false);
        }

        if (result.Success)
        {
            Ui.Notify("Rückgängig: Der Ordner liegt wieder an seinem alten Ort.", NotificationLevel.Success);
            FollowCurrentFolder(result);
        }
        else
        {
            await ShowFolderProblemAsync("Rückgängig", result).ConfigureAwait(false);
        }
    });

    private Task EnqueueFolderMoveAsync(FileLocation folder, FileLocation target)
    {
        var policy = Services.GetRequiredService<IFileAccessPolicy>();
        var full = policy.Resolve(folder, FileAccessKind.List).FullPath ?? folder.ToString();
        var title = $"{FolderOperationText.MoveTitle}: {FolderOperationText.NameOf(folder)}";
        var owner = string.Empty;
        FolderOperationResult? last = null;
        var job = Jobs.Enqueue(new JobRequest
        {
            Title = title,
            Kind = BatchKind.MoveFolder,
            Paths = [full],
            Owner = owner,
            Run = async (_, progress, ct) =>
            {
                var started = DateTimeOffset.UtcNow;
                using (await BeginUserScopeAsync().ConfigureAwait(false))
                {
                    last = await FolderService.MoveAsync(folder, target, progress, ct).ConfigureAwait(false);
                }

                var file = last.Success
                    ? FileResult.Ok(full, FolderOperationText.Done(last, rename: false)) with { NewPath = last.NewPath }
                    : last.Status == FolderOperationStatus.Cancelled
                        ? new FileResult(full, OperationStatus.Cancelled, FolderOperationText.Reason(last))
                        : FileResult.Fail(full, OperationStatus.WriteFailed, FolderOperationText.Reason(last));
                return new BatchResult
                {
                    Kind = BatchKind.MoveFolder,
                    Files = [file],
                    Outcome = last.Success ? BatchOutcome.Succeeded : last.Status == FolderOperationStatus.Cancelled ? BatchOutcome.Cancelled : BatchOutcome.Failed,
                    StartedUtc = started,
                    FinishedUtc = DateTimeOffset.UtcNow,
                    Message = last.Success ? FolderOperationText.Done(last, rename: false) : FolderOperationText.Reason(last),
                };
            },
        });

        Ui.Notify($"{FolderOperationText.MoveTitle} gestartet (siehe Aufträge).", NotificationLevel.Info);
        IDisposable? subscription = null;
        var done = 0;
        subscription = Jobs.Subscribe(snapshot =>
        {
            if (snapshot.Id != job.Id || !snapshot.IsFinished || Interlocked.Exchange(ref done, 1) == 1)
            {
                return;
            }

            subscription?.Dispose();
            if (last is not null)
            {
                _ = ReportFolderResultAsync(FolderOperationText.MoveTitle, last, rename: false);
            }
        });
        if (Jobs.Get(job.Id) is { IsFinished: true })
        {
            subscription.Dispose();
        }

        return Task.CompletedTask;
    }

    private async Task<string?> AskFolderNameAsync(string prompt, string initial, string okText)
    {
        if (FolderNameDialogOverride is { } over)
        {
            return await over(prompt, initial, okText).ConfigureAwait(false);
        }

        var dialogs = Services.GetService<IDialogService>();
        if (dialogs is null)
        {
            return null;
        }

        var parameters = new DialogParameters { ["Prompt"] = prompt, ["InitialName"] = initial, ["OkText"] = okText };
        var reference = await dialogs.ShowAsync<FolderNameDialog>(okText == "Anlegen" ? FolderOperationText.CreateTitle : FolderOperationText.RenameTitle, parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true }).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false, Data: string name } ? name : null;
    }

    // The title of an unfinished job that works on files inside the folder (null = none).
    private Task<string?> RunningJobBelowAsync(FileLocation folder)
    {
        var policy = Services.GetService<IFileAccessPolicy>();
        var full = policy?.Resolve(folder, FileAccessKind.List).FullPath;
        if (full is null)
        {
            return Task.FromResult<string?>(null);
        }

        static string Norm(string path) => path.Replace('\\', '/').TrimEnd('/');
        var folderPath = Norm(full);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var running = Jobs.GetJobs().FirstOrDefault(j => !j.IsFinished && j.Paths.Any(p => Norm(p).StartsWith(folderPath + "/", comparison) || string.Equals(Norm(p), folderPath, comparison)));
        return Task.FromResult(running?.Title);
    }

    private async Task<IDisposable> BeginUserScopeAsync()
    {
        var log = Services.GetService<IChangeLog>();
        if (log is null)
        {
            return new NoScope();
        }

        var user = Services.GetService<IUserContext>() is { } context ? await context.GetUserNameAsync().ConfigureAwait(false) : "";
        return log.BeginScope(new ChangeLogScope { User = user });
    }

    private async Task ReportFolderResultAsync(string title, FolderOperationResult result, bool rename)
    {
        if (!result.Success)
        {
            await ShowFolderProblemAsync(title, result).ConfigureAwait(false);
            return;
        }

        var text = FolderOperationText.Done(result, rename);
        if (result.ChangeEntryId is { } id)
        {
            Ui.NotifyWithAction(text, NotificationLevel.Success, "Rückgängig", () => UndoFolderOperationAsync(id));
        }
        else
        {
            Ui.Notify(text, NotificationLevel.Success);
        }

        FollowCurrentFolder(result);
    }

    private async Task ShowFolderProblemAsync(string title, FolderOperationResult result)
    {
        if (result.Status == FolderOperationStatus.Cancelled)
        {
            Ui.Notify(FolderOperationText.Reason(result), NotificationLevel.Info);
            return;
        }

        var severity = result.Status is FolderOperationStatus.Failed ? Severity.Error : Severity.Warning;
        await Ui.ShowMessageAsync(title, FolderOperationText.Reason(result), severity).ConfigureAwait(false);
    }

    // When the folder that is shown (or one above it) was renamed or moved, the explorer follows it to its new place.
    private void FollowCurrentFolder(FolderOperationResult result)
    {
        try
        {
            if (Workspace.FileSet?.Folder is not { } current || result.NewLocation is not { } newLocation)
            {
                return;
            }

            var policy = Services.GetService<IFileAccessPolicy>();
            var from = result.OldPath is null ? null : policy?.ToLocation(result.OldPath);
            if (from is null)
            {
                return;
            }

            var rebased = FolderOperationText.Rebase(current, from, newLocation);
            if (!FileLocation.Comparer.Equals(rebased, current) && Services.GetService<NavigationManager>() is { } nav)
            {
                nav.NavigateTo(ExplorerUrls.For(rebased));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.LogDebug(ex, "The explorer could not follow the renamed folder");
        }
    }

    private sealed class NoScope : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
