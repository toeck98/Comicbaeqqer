using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Identification;

public sealed partial class IssueIdentifier
{
    private const string VolumePrefix = "4050-";

    /// <inheritdoc />
    public async Task<IdentificationResult> IdentifyInVolumesAsync(
        IComicArchive archive,
        GenericMetadata localMetadata,
        IReadOnlyList<string> volumeIds,
        IdentificationHints hints,
        IdentifierOptions options,
        IProgress<IdentifyProgress>? progress,
        IProgress<RateLimitWait>? rateLimitProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(localMetadata);
        ArgumentNullException.ThrowIfNull(volumeIds);
        ArgumentNullException.ThrowIfNull(hints);
        ArgumentNullException.ThrowIfNull(options);
        _logger.LogDebug("Identify {Path} in volumes {Volumes}", archive.Path, volumeIds);

        var run = new Run(this, archive, options, progress, rateLimitProgress);
        try
        {
            return await VolumesAsync(run, localMetadata, NormalizeVolumeIds(volumeIds), hints, cancellationToken).ConfigureAwait(false);
        }
        catch (MetadataSourceException ex)
        {
            return run.Failed(ex);
        }
    }

    private static List<string> NormalizeVolumeIds(IEnumerable<string> ids)
    {
        var list = new List<string>();
        foreach (var raw in ids)
        {
            var id = raw.Trim();
            if (id.StartsWith(VolumePrefix, StringComparison.Ordinal))
            {
                id = id[VolumePrefix.Length..];
            }

            if (id.Length > 0 && !list.Contains(id, StringComparer.Ordinal))
            {
                list.Add(id);
            }
        }

        return list;
    }

    private static string DescribeVolume(IdentifiedVolume v)
    {
        var name = v.StartYear is { } y ? $"{v.Name} ({y.ToString(CultureInfo.InvariantCulture)})" : v.Name;
        var count = v.IssueCount is { } c ? $", {c.ToString(CultureInfo.InvariantCulture)} issues" : "";
        return $"{name} ({VolumePrefix}{v.Id}{count})";
    }

    private async Task<IdentificationResult> VolumesAsync(Run run, GenericMetadata localMetadata, List<string> ids, IdentificationHints hints, CancellationToken ct)
    {
        var options = run.Options;
        if (ids.Count == 0)
        {
            return run.Result(IdentificationOutcome.Failed, OperationStatus.NoMatch, [], "No volume id given", new IdentificationDetail("no-volume", null, [], false));
        }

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

        var md = IdentifySupport.ApplyHints(localMetadata, hints);
        var number = IdentifySupport.NormalizeIssue(md.Issue);
        var requestOptions = new MetadataRequestOptions { RefreshCache = options.RefreshCache, RateLimitProgress = run.RateLimitProgress };

        // Volume cards (also the Series of every IssueResult); unknown volumes are reported, not silently ignored.
        var volumes = new Dictionary<string, ComicSeries>(StringComparer.Ordinal);
        var infos = new List<IdentifiedVolume>();
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var series = await source.FetchSeriesAsync(id, requestOptions, ct).ConfigureAwait(false);
            if (series is null)
            {
                run.Log($"Volume {VolumePrefix}{id} not found");
                infos.Add(new IdentifiedVolume(id, null, null, null));
                continue;
            }

            volumes[id] = series;
            infos.Add(new IdentifiedVolume(id, series.Name, series.StartYear, series.CountOfIssues));
        }

        if (volumes.Count == 0)
        {
            var text = string.Join("; ", ids.Select(i => $"Volume {VolumePrefix}{i} not found"));
            return run.Result(IdentificationOutcome.NoMatches, OperationStatus.NoMatch, [], text, new IdentificationDetail("volume-not-found", number.Length == 0 ? null : number, infos, false));
        }

        var existing = ids.Where(volumes.ContainsKey).ToList();
        var covers = await run.LoadCoversAsync(md, ct).ConfigureAwait(false);
        List<(ComicSeries Series, GenericMetadata Issue)> candidates;
        var reloaded = false;

        if (number.Length == 0)
        {
            if (!options.CompareAllCoversWhenNoNumber)
            {
                run.Log("No issue number: cannot look up the issue in the volume");
                return run.Result(IdentificationOutcome.NoMatches, OperationStatus.NoMatch, [], "No issue number to look up in " + string.Join("; ", infos.Select(DescribeVolume)),
                    new IdentificationDetail("no-issue-number", null, infos, false));
            }

            // Slow path: one cover comparison per issue of the volume(s).
            candidates = [];
            foreach (var id in existing)
            {
                foreach (var issue in await source.FetchIssuesInSeriesAsync(id, requestOptions, ct).ConfigureAwait(false))
                {
                    candidates.Add((volumes[id], issue));
                }
            }

            run.Log($"No issue number: comparing the cover with {candidates.Count} issue(s) of {existing.Count} volume(s)");
        }
        else
        {
            candidates = await LookUpAsync(source, run, existing, volumes, number, requestOptions, ct).ConfigureAwait(false);
            if (candidates.Count == 0 && !options.RefreshCache)
            {
                // #846: the cached list may be stale (new issues); reload exactly once.
                run.Log($"Issue #{number} not in the cached issue list; reloading it from the source");
                reloaded = true;
                candidates = await LookUpAsync(source, run, existing, volumes, number, requestOptions with { RefreshCache = true }, ct).ConfigureAwait(false);
            }

            if (candidates.Count == 0)
            {
                var text = string.Join("; ", infos.Select(v => v.Name is null ? $"Volume {VolumePrefix}{v.Id} not found" : $"Issue #{number} not found in {DescribeVolume(v)}"));
                run.Log(text);
                return run.Result(IdentificationOutcome.NoMatches, OperationStatus.NoMatch, [], text, new IdentificationDetail("issue-not-in-volume", number, infos, reloaded));
            }

            run.Log($"Found {candidates.Count} issue(s) numbered #{number}");

            if (candidates.Count == 1 && !options.RequireCoverConfirmation)
            {
                // "Nummer genuegt": the unique number match is accepted without a cover check.
                var only = candidates[0];
                var trusted = new IssueResult(new Score(0, "", 0, "0", 0), only.Series, only.Issue);
                run.Log(IdentifySupport.MatchLine(trusted));
                return run.Result(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, [trusted], null, new IdentificationDetail("number-match", number, infos, reloaded));
            }
        }

        var rounds = await run.MatchAsync(candidates, covers, keepFailedCandidates: true, ct).ConfigureAwait(false);
        var outcome = IdentifySupport.Classify(rounds.Final, options, run.Log);
        return run.Result(outcome, MapOutcome(outcome, false).Status, rounds.Final, null, new IdentificationDetail("cover-compare", number.Length == 0 ? null : number, infos, reloaded));
    }

    /// <summary>Finds the issues with the normalised number: one request for several volumes, the full list for a single one (duplicate numbers, GH #448).</summary>
    private static async Task<List<(ComicSeries Series, GenericMetadata Issue)>> LookUpAsync(
        IMetadataSource source,
        Run run,
        IReadOnlyList<string> ids,
        Dictionary<string, ComicSeries> volumes,
        string number,
        MetadataRequestOptions requestOptions,
        CancellationToken ct)
    {
        IReadOnlyList<GenericMetadata> issues = ids.Count == 1
            ? await source.FetchIssuesInSeriesAsync(ids[0], requestOptions, ct).ConfigureAwait(false)
            : await source.FetchIssuesBySeriesAndNumberAsync(ids, number, null, run.Options.YearTolerance, requestOptions, ct).ConfigureAwait(false);

        var result = new List<(ComicSeries, GenericMetadata)>();
        foreach (var issue in issues)
        {
            if (!IdentifySupport.SameIssueNumber(issue.Issue, number))
            {
                continue;
            }

            if (issue.SeriesId is { } sid && volumes.TryGetValue(sid, out var series))
            {
                result.Add((series, issue));
            }
            else if (ids.Count == 1)
            {
                result.Add((volumes[ids[0]], issue));
            }
        }

        return result;
    }
}
