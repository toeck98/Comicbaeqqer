using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Services.Covers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>"Cover austauschen" and "Cover von Comic Vine einsetzen" (plan 07 7.9): dialogs, job for the bulk action, optional auto-tag step.</summary>
public sealed partial class WorkspaceActions
{
    /// <summary>Test hook: replaces the single-file cover dialog (the result is the change result or null when cancelled).</summary>
    internal Func<CoverReplaceRequest, Task<FileResult?>>? CoverDialogOverride { get; set; }

    /// <summary>Test hook: replaces the bulk cover dialog (null = cancelled).</summary>
    internal Func<CoverBulkRequest, Task<CoverBulkChoice?>>? CoverBulkDialogOverride { get; set; }

    /// <inheritdoc />
    public Task ReplaceCoverAsync() => GuardAsync("Cover austauschen", async () =>
    {
        if (Workspace.Selection.Count != 1 || Workspace.Current is not { } entry || PathOf(entry) is not { } path)
        {
            await Ui.ShowMessageAsync("Cover austauschen", "Bitte genau eine Datei auswählen. Für mehrere Dateien gibt es „Cover von Comic Vine einsetzen“.", Severity.Info).ConfigureAwait(false);
            return;
        }

        if (!await ConfirmDiscardFormAsync("Cover austauschen", "Wenn Sie jetzt das Cover ändern, gehen nicht gespeicherte Änderungen im Formular verloren. Sind Sie sicher?").ConfigureAwait(false))
        {
            return;
        }

        var request = new CoverReplaceRequest(path, entry.Location);
        FileResult? result;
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
            result = dialogResult is { Canceled: false, Data: FileResult r } ? r : null;
        }

        if (result is null)
        {
            return;
        }

        Ui.Notify("Das Cover wurde geändert; das alte Cover ist im Papierkorb wiederherstellbar.", NotificationLevel.Success);
        await Workspace.ReloadCurrentAsync(CancellationToken.None).ConfigureAwait(false);
    });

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
