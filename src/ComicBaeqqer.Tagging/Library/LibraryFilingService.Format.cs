using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

// Format suffix (plan 15 15.5): detection of TPB / One-Shot / Annual (and Digital), the suffix on the series tag, the tag write before the move.
public sealed partial class LibraryFilingService
{
    /// <summary>The outcome of the format planning of one file.</summary>
    private sealed record FormatPlan(FormatDetection Detected, FormatChoice Choice, FormatKind Applied, bool Digital, string? NewSeries);

    /// <summary>
    /// Detects the format of a file, in this order (the first match wins): the Format tag field, the word "Annual" in series or title,
    /// Comic Vine data in the cache (the TPB logic of the identifier; a volume with exactly one issue is a One-Shot), the file name.
    /// Digital is detected separately (file name, Format or ScanInfo) and only when the setting "Digital automatisch erkennen" is on.
    /// Never waits for the network: Comic Vine is asked from the cache only.
    /// </summary>
    internal async Task<FormatDetection> DetectFormatAsync(string path, GenericMetadata metadata, TaggingContext context, CancellationToken cancellationToken)
    {
        var library = context.Settings.Library ?? new LibrarySettings();
        var fileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var digital = library.DetectDigital
            && (FormatSuffix.HasDigitalHint(Path.GetFileNameWithoutExtension(fileName)) || FormatSuffix.HasDigitalHint(metadata.Format) || FormatSuffix.HasDigitalHint(metadata.ScanInfo));

        var kind = FormatSuffix.FromFormatField(metadata.Format);
        if (kind != FormatKind.None)
        {
            return new FormatDetection(kind, FormatSource.FormatField, digital);
        }

        if (FormatSuffix.HasAnnualWord(metadata.Series) || FormatSuffix.HasAnnualWord(metadata.Title))
        {
            return new FormatDetection(FormatKind.Annual, FormatSource.AnnualName, digital);
        }

        kind = await FromCacheAsync(metadata, context, cancellationToken).ConfigureAwait(false);
        if (kind != FormatKind.None)
        {
            return new FormatDetection(kind, FormatSource.ComicVine, digital);
        }

        kind = FromFileName(fileName, context);
        return kind != FormatKind.None ? new FormatDetection(kind, FormatSource.Filename, digital) : FormatDetection.Empty with { Digital = digital };
    }

    private FormatKind FromFileName(string fileName, TaggingContext context)
    {
        var kind = FormatSuffix.FromFileName(fileName);
        if (kind != FormatKind.None || filenameParser is null)
        {
            return kind;
        }

        var volumeWithoutIssue = false;
        try
        {
            var parsed = filenameParser.ExtractMetadata(Path.GetFileNameWithoutExtension(fileName), context.Settings.FilenameParsing.ToOptions());
            if (string.Equals(parsed.Format, "Annual", StringComparison.OrdinalIgnoreCase))
            {
                return FormatKind.Annual;
            }

            volumeWithoutIssue = parsed.Volume is not null && string.IsNullOrWhiteSpace(parsed.Issue);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"The file name '{fileName}' could not be parsed for the format detection: {ex.Message}");
        }

        return volumeWithoutIssue ? FormatKind.Tpb : FormatKind.None;
    }

    // Comic Vine data from the cache only: the TPB logic of the identifier on the cached issue, then "a volume with one issue = One-Shot".
    private async Task<FormatKind> FromCacheAsync(GenericMetadata metadata, TaggingContext context, CancellationToken cancellationToken)
    {
        if (sources is null)
        {
            return FormatKind.None;
        }

        var source = sources.Find(context.Settings.Sources.Source);
        if (source is null)
        {
            return FormatKind.None;
        }

        var options = new MetadataRequestOptions { CacheOnly = true };
        try
        {
            var issueId = source.FindIssueId(metadata);
            GenericMetadata? issue = null;
            if (!string.IsNullOrWhiteSpace(issueId))
            {
                issue = await source.FetchIssueAsync(issueId, options, cancellationToken).ConfigureAwait(false);
                if (issue is not null && Identification.IdentifySupport.ComicIsTpb(issue))
                {
                    return FormatKind.Tpb;
                }
            }

            // A cached series with exactly one issue is a One-Shot; only for a file that is issue 1 (or has no number), so a young
            // ongoing series whose first issue is all Comic Vine knows so far is not taken for one.
            var seriesId = source.FindSeriesId(metadata) ?? issue?.SeriesId;
            if (!string.IsNullOrWhiteSpace(seriesId) && IsFirstOrNoIssue(metadata.Issue))
            {
                var series = await source.FetchSeriesAsync(seriesId, options, cancellationToken).ConfigureAwait(false);
                if (series?.CountOfIssues == 1)
                {
                    return FormatKind.OneShot;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Comic Vine data for the format detection is not available: {ex.Message}");
        }

        return FormatKind.None;
    }

    private static bool IsFirstOrNoIssue(string? issue)
    {
        var text = (issue ?? "").Trim();
        return text.Length == 0 || text is "1" or "0" or "01" or "001";
    }

    // Detection + choice of the user -> the series name that is written. Null NewSeries = no change.
    private Task<FormatPlan> PlanFormatAsync(string path, GenericMetadata metadata, FilingRequest request, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "library format suffix",
            _ => PlanFormatCoreAsync(path, metadata, request, cancellationToken),
            (scope, plan) =>
            {
                scope.Tag("format.detected", plan.Detected.Kind.ToString());
                scope.Tag("format.source", plan.Detected.Source.ToString());
                scope.Tag("format.applied", plan.Applied.ToString());
                scope.Tag("format.digital", plan.Digital);
                scope.Tag("format.series_changed", plan.NewSeries is not null);
            },
            path);

    private async Task<FormatPlan> PlanFormatCoreAsync(string path, GenericMetadata metadata, FilingRequest request, CancellationToken cancellationToken)
    {
        var library = request.Context.Settings.Library ?? new LibrarySettings();
        var detected = await DetectFormatAsync(path, metadata, request.Context, cancellationToken).ConfigureAwait(false);
        var choice = request.FormatChoices is not null && request.FormatChoices.TryGetValue(path, out var wanted) ? wanted : new FormatChoice();
        var applied = choice.Kind switch
        {
            FormatChoiceKind.Auto => library.AppendFormatSuffix ? detected.Kind : FormatKind.None,
            FormatChoiceKind.Tpb => FormatKind.Tpb,
            FormatChoiceKind.OneShot => FormatKind.OneShot,
            FormatChoiceKind.Annual => FormatKind.Annual,
            _ => FormatKind.None,
        };
        var digital = choice.Digital ?? (library.AppendFormatSuffix && detected.Digital);
        var current = metadata.Series?.Trim() ?? "";
        var changed = FormatSuffix.Apply(current, applied, digital, library);
        return new FormatPlan(detected, choice, applied, digital, current.Length == 0 || string.Equals(changed, current, StringComparison.Ordinal) ? null : changed);
    }

    // The series tag gets the suffix BEFORE the file moves, under the job id of the filing (one undo restores tag and place).
    // Returns null when the tag was written (or needs no change), otherwise the result that ends the file.
    private async Task<FileResult?> WriteSeriesTagAsync(FilingRow row, FilingRunOptions options, CancellationToken cancellationToken)
    {
        var path = row.Source;
        LocalMetadataResult read;
        try
        {
            read = await tagging.ReadLocalMetadataAsync(path, options.Context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot read '{path}' to add the format suffix: {ex.Message}");
        }

        if (OfflineBatchRunner.ReadProblem(path, read) is { } problem)
        {
            return problem;
        }

        var metadata = read.Metadata.Clone();
        var current = metadata.Series?.Trim() ?? "";
        if (string.Equals(current, row.NewSeries, StringComparison.Ordinal))
        {
            return null; // already carries the suffix
        }

        if (!string.Equals(current, row.Series, StringComparison.Ordinal))
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' was not filed: the series tag changed since the preview", "changed-since-preview");
        }

        metadata.Series = row.NewSeries;
        var saved = await tagging.SaveMetadataAsync(path, metadata, options.Context, cancellationToken).ConfigureAwait(false);
        if (saved.Status == OperationStatus.Success)
        {
            return null;
        }

        var reason = saved.Message ?? saved.Status.ToString();
        return saved.Status == OperationStatus.Skipped
            ? OfflineBatchRunner.Skipped(path, $"'{path}' was not filed: the series tag could not be updated ({reason})", "suffix-tag-failed")
            : FileResult.Fail(path, saved.Status, $"'{path}' was not filed: the series tag could not be updated ({reason})");
    }
}
