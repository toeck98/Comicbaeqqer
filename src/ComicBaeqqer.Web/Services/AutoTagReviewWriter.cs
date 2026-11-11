using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Web.Services.Covers;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Dialogs;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Settings of the original auto-tag run that the follow-up steps of a manual choice need (plan 15 15.3): kept in the job request so the
/// files chosen in the review dialog get the same cover, rename, library and sorting steps under the same job id.
/// </summary>
/// <param name="Context">Tagging context of the run (formats, settings, confirmed foreign-comment replacement).</param>
/// <param name="Cover">Cover step options; null = switched off.</param>
/// <param name="Rename">Rename-after-tagging options.</param>
/// <param name="MoveToLibrary">File into the library after tagging.</param>
/// <param name="GeneralChoice">Choice for general files of this run (plan 11 11.1).</param>
/// <param name="SortIntoFolders">Sort into folders after tagging.</param>
internal sealed record AutoTagFollowUp(
    TaggingContext Context,
    CoverBatchOptions? Cover,
    TagRenameOptions Rename,
    bool MoveToLibrary,
    string GeneralChoice,
    bool SortIntoFolders);

/// <summary>Writes one choice of the auto-tag review dialog (shared by the foreground job and the dialog's own fallback).</summary>
internal static class AutoTagReviewWriter
{
    /// <summary>
    /// Writes the chosen match to the file. A file that cannot be written in place asks for the conversion through
    /// <paramref name="askConversion"/> and tries again with the confirmation. Never throws except cancellation; failures are results.
    /// </summary>
    /// <param name="tagging">Tagging service.</param>
    /// <param name="contextFor">Creates the tagging context, with the confirmed conversion if there is one.</param>
    /// <param name="askConversion">Asks the user to confirm a conversion; null result = declined.</param>
    /// <param name="choice">The choice.</param>
    /// <param name="rateLimitProgress">Receives rate-limit waits.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<AutoTagFileResult> ApplyAsync(
        ITaggingService tagging,
        Func<ConversionConfirmResult?, TaggingContext> contextFor,
        Func<Task<ConversionConfirmResult?>> askConversion,
        AutoTagReviewChoice choice,
        IProgress<RateLimitWait>? rateLimitProgress,
        CancellationToken cancellationToken)
    {
        var item = choice.Item;
        var options = new ApplyMatchOptions
        {
            ClearExisting = choice.ClearTags,
            AutoImprint = choice.AutoImprint,
            SeriesNameTemplate = item.SeriesNameTemplate,
            RateLimitProgress = rateLimitProgress,
        };
        var result = await tagging.ApplyMatchAsync(item.Path, choice.Match, contextFor(null), options, cancellationToken).ConfigureAwait(false);
        if (result.Detail == "needs-conversion")
        {
            var conversion = await askConversion().ConfigureAwait(false);
            if (conversion is null)
            {
                return new AutoTagFileResult(item.Path, OperationStatus.Skipped, "Die Datei wurde nicht konvertiert; die Tags wurden nicht geschrieben.") { Detail = "conversion-declined" };
            }

            result = await tagging.ApplyMatchAsync(item.Path, choice.Match, contextFor(conversion), options, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }
}
