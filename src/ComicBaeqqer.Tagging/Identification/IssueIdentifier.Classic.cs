using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Identification;

public sealed partial class IssueIdentifier
{
    /// <inheritdoc />
    public async Task<IdentificationResult> IdentifyAsync(
        IComicArchive archive,
        GenericMetadata localMetadata,
        IdentificationHints hints,
        IdentifierOptions options,
        IProgress<IdentifyProgress>? progress,
        IProgress<RateLimitWait>? rateLimitProgress,
        CancellationToken cancellationToken)
    {
        // plan 10: one span per identification (search and cover comparison are child spans)
        using var span = ComicTelemetry.Start("identify");
        span?.SetTag("identify.scope", options?.Scope.ToString());
        ComicTelemetry.SetFile(span, archive?.Path);
        try
        {
            var result = await IdentifyCoreAsync(archive!, localMetadata, hints, options!, progress, rateLimitProgress, cancellationToken).ConfigureAwait(false);
            span?.SetTag("identify.outcome", result.Outcome.ToString());
            span?.SetTag("identify.status", result.Status.ToString());
            span?.SetTag("identify.candidates", result.Candidates.Count);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ComicTelemetry.SetError(span, ex);
            throw;
        }
    }

    private async Task<IdentificationResult> IdentifyCoreAsync(
        IComicArchive archive,
        GenericMetadata localMetadata,
        IdentificationHints hints,
        IdentifierOptions options,
        IProgress<IdentifyProgress>? progress,
        IProgress<RateLimitWait>? rateLimitProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(localMetadata);
        ArgumentNullException.ThrowIfNull(hints);
        ArgumentNullException.ThrowIfNull(options);
        _logger.LogDebug("Identify {Path} (scope {Scope})", archive.Path, options.Scope);

        switch (options.Scope)
        {
            case IdentificationScope.FixedVolumes when options.VolumeIds.Count > 0:
                return await IdentifyInVolumesAsync(archive, localMetadata, options.VolumeIds, hints, options, progress, rateLimitProgress, cancellationToken).ConfigureAwait(false);
            case IdentificationScope.FromExistingTags:
                if (Sources.Find(options.SourceId)?.FindSeriesId(localMetadata) is { Length: > 0 } volumeId)
                {
                    return await IdentifyInVolumesAsync(archive, localMetadata, [volumeId], hints, options, progress, rateLimitProgress, cancellationToken).ConfigureAwait(false);
                }

                break;
        }

        // Auto, or fixed/tag scope without any volume id: classic series search.
        var run = new Run(this, archive, options, progress, rateLimitProgress);
        try
        {
            return await ClassicAsync(run, localMetadata, hints, cancellationToken).ConfigureAwait(false);
        }
        catch (MetadataSourceException ex)
        {
            return run.Failed(ex);
        }
    }

    private async Task<IdentificationResult> ClassicAsync(Run run, GenericMetadata localMetadata, IdentificationHints hints, CancellationToken ct)
    {
        var options = run.Options;
        if (!run.Archive.SeemsToBeAComicArchive())
        {
            run.Log($"Sorry, but {run.Archive.Path} is not a comic archive!");
            return run.Result(IdentificationOutcome.Failed, OperationStatus.ReadFailed, [], "Not a readable comic archive");
        }

        var source = Sources.Find(options.SourceId);
        if (source is null)
        {
            return run.Result(IdentificationOutcome.Failed, OperationStatus.FetchFailed, [], $"Metadata source '{options.SourceId}' is not available");
        }

        // The search terms are a COPY: the caller's metadata is never mutated (ID-B13).
        var md = IdentifySupport.ApplyHints(localMetadata, hints);
        var terms = IdentifySupport.GetSearchKeys(md);
        var covers = await run.LoadCoversAsync(md, ct).ConfigureAwait(false);

        if (terms.Series.Length == 0 || terms.IssueNumber.Length == 0)
        {
            run.Log("Not enough info for a search!");
            return run.Result(IdentificationOutcome.Failed, OperationStatus.NoMatch, [], "Not enough info for a search (series and issue number are required)",
                new IdentificationDetail("not-enough-info", terms.IssueNumber.Length == 0 ? null : terms.IssueNumber, [], false));
        }

        run.PrintTerms(source.Name, terms, covers);

        var requestOptions = new MetadataRequestOptions { RefreshCache = options.RefreshCache, RateLimitProgress = run.RateLimitProgress };

        // Series search + filter (ID-B4: errors are FetchFailed/RateLimited, not "no match").
        IReadOnlyList<ComicSeries> found;
        using (var searchSpan = ComicTelemetry.Start("identify search"))
        {
            searchSpan?.SetTag("source", options.SourceId);
            found = await source.SearchSeriesAsync(
                new SeriesSearchRequest { SeriesName = terms.Series, SeriesMatchThreshold = options.SeriesMatchSearchThreshold },
                new InlineProgress<SearchProgress>(p => run.Report(p.Current, p.Total, null)),
                requestOptions,
                ct).ConfigureAwait(false);
            searchSpan?.SetTag("search.results", found.Count);
        }

        var issues = new List<(ComicSeries Series, GenericMetadata Issue)>();
        var filtered = IdentifySupport.FilterSeries(terms.Series, terms.Year, found, options, line => _logger.LogDebug("{Line}", line));
        if (filtered.Count > 0)
        {
            run.Log($"Searching in {filtered.Count} series");
            run.Report(0, filtered.Count, null);
            var order = new List<string>();
            var byId = new Dictionary<string, ComicSeries>(StringComparer.Ordinal);
            foreach (var s in filtered)
            {
                if (byId.TryAdd(s.Id, s))
                {
                    order.Add(s.Id);
                }
                else
                {
                    byId[s.Id] = s; // duplicate ids collapse: last wins, first position
                }
            }

            var fetched = await source.FetchIssuesBySeriesAndNumberAsync(order, terms.IssueNumber, terms.Year, options.YearTolerance, requestOptions, ct).ConfigureAwait(false);
            run.Report(0, 0, null);
            foreach (var issue in fetched)
            {
                if (issue.SeriesId is { } sid && byId.TryGetValue(sid, out var series))
                {
                    issues.Add((series, issue));
                }
                else
                {
                    _logger.LogWarning("Source '{Source}' returned an issue of an unrequested series ({SeriesId})", source.Id, issue.SeriesId);
                }
            }
        }

        run.Log($"Found {issues.Count} series that have an issue #{terms.IssueNumber}");

        var rounds = await run.MatchAsync(issues, covers, keepFailedCandidates: false, ct).ConfigureAwait(false);
        var final = IdentifySupport.FilterTpb(md, rounds.Final, options, run.Log);
        var outcome = IdentifySupport.Classify(final, options, run.Log);
        return run.Result(outcome, MapOutcome(outcome, false).Status, final);
    }
}
