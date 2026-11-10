using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Services;

/// <summary>"Nach dem Speichern umbenennen" (plan 07 §7.6): combined preview and the rename step after batch runs.</summary>
public sealed partial class WorkspaceActions
{
    /// <summary>Test hook: replaces the combined preview dialog (true = confirmed).</summary>
    internal Func<TagRenamePreviewRequest, Task<bool>>? TagRenamePreviewOverride { get; set; }

    /// <summary>The current options (switch and optional own template from the settings).</summary>
    private TagRenameOptions CurrentTagRenameOptions() =>
        Services.GetService<ComicBaeqqer.Tagging.Settings.ISettingsStore>() is { } settings
            ? TagAndRenameService.FromSettings(settings.Current)
            : new TagRenameOptions();

    /// <summary>Shows the combined preview; true = the user confirmed (also when no dialog host exists, e.g. headless).</summary>
    internal async Task<bool> ConfirmTagRenameAsync(IReadOnlyList<TagRenameInput> inputs, TaggingContext context, TagRenameOptions options)
    {
        var request = new TagRenamePreviewRequest(inputs, context, options);
        if (TagRenamePreviewOverride is { } over)
        {
            return await over(request).ConfigureAwait(false);
        }

        var dialogs = Services.GetService<IDialogService>();
        if (dialogs is null)
        {
            return true;
        }

        var parameters = new DialogParameters { ["Request"] = request };
        var dialogOptions = new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true, CloseOnEscapeKey = true, BackdropClick = false };
        var reference = await dialogs.ShowAsync<TagRenamePreviewDialog>("Speichern und umbenennen", parameters, dialogOptions).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false };
    }

    /// <summary>Wraps a batch run: after it, every file whose tags were written is renamed; the result carries both steps.</summary>
    internal Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> WithRenameStep(
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run,
        TaggingContext context,
        TagRenameOptions options)
    {
        if (!options.Enabled)
        {
            return run;
        }

        return async (paths, progress, ct) =>
        {
            var tagged = await run(paths, progress, ct).ConfigureAwait(false);
            try
            {
                var service = Services.GetRequiredService<ITagAndRenameService>();
                var renamed = await TagRenameBatch.RenameWrittenAsync(service, tagged, context, options, ct).ConfigureAwait(false);
                if (renamed.RenameProblems > 0)
                {
                    Ui.Notify($"{renamed.RenameProblems} Datei(en) konnten nicht umbenannt werden (die Tags wurden gespeichert).", NotificationLevel.Warning);
                }

                return renamed.Result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log?.LogError(ex, "The rename step after tagging failed");
                Ui.Notify("Das Umbenennen nach dem Speichern ist fehlgeschlagen; die Tags wurden gespeichert.", NotificationLevel.Warning);
                return tagged;
            }
        };
    }
}
