using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>Online part of <see cref="TaggingService"/>: fetch/merge, apply match and the auto-tag pipeline (module tagging-services, part 2).</summary>
public sealed partial class TaggingService
{
    /// <inheritdoc />
    public async Task<OnlineMergeResult> FetchAndMergeAsync(GenericMetadata current, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        var fetched = await FetchOnlineAsync(match, options.RefreshCache, options.RateLimitProgress, cancellationToken).ConfigureAwait(false);
        if (fetched.Metadata is null)
        {
            // SRC-02: a failed fetch changes nothing.
            return new OnlineMergeResult(fetched.Status, null, fetched.Message, null);
        }

        try
        {
            var merged = Preparer.Prepare(current, fetched.Metadata, context.Settings, options);
            merged = await ApplySeriesNameAsync(merged, fetched, context.Settings, options, cancellationToken).ConfigureAwait(false);
            return new OnlineMergeResult(OperationStatus.Success, merged, null, fetched.Source?.AttributionHtml);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Preparing online metadata failed");
            return new OnlineMergeResult(OperationStatus.FetchFailed, null, $"Cannot process the downloaded metadata: {ex.Message}", null);
        }
    }

    /// <inheritdoc />
    public async Task<AutoTagFileResult> ApplyMatchAsync(string path, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        return await RunAutoIsolatedAsync(path, "apply the match to", rethrowCancel: false, async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blocked = Policy.GetWriteBlockReason(path);
            if (blocked is not null)
            {
                return AutoSkip(path, $"Cannot write tags to '{path}': {blocked}", "read-only");
            }

            var local = await ReadLocalMetadataAsync(path, context, new ReadMetadataOptions { UseFilename = FilenameUse.WhenNoTags }, cancellationToken).ConfigureAwait(false);
            if (local.Status != OperationStatus.Success)
            {
                return AutoFail(path, OperationStatus.ReadFailed, local.Message ?? $"Cannot read '{path}'");
            }

            var clear = options.ClearExisting ?? context.Settings.AutoTag.ClearTags;
            if (!clear && local.FormatErrors.Count > 0)
            {
                return AutoFail(path, OperationStatus.ReadFailed, $"{string.Join(" ", local.FormatErrors.Values)} Not writing to avoid losing data; use \"clear existing tags\" to replace them.");
            }

            return await ApplyCoreAsync(path, local.Metadata, match, context, options, [], cancellationToken, History.ChangeAction.ApplyMatch).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AutoTagFileResult> AutoTagFileAsync(string path, TaggingContext context, AutoTagOptions options, IProgress<AutoTagFileProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        var log = new List<string>();
        void Log(string line)
        {
            log.Add(line);
            progress?.Report(new AutoTagFileProgress(null, null, line));
        }

        var result = await RunAutoIsolatedAsync(path, "auto-tag", rethrowCancel: true, () => AutoTagCoreAsync(path, context, options, progress, Log, log, cancellationToken), cancellationToken).ConfigureAwait(false);
        return result with { Log = [.. log], SeriesNameTemplate = ResolveSeriesTemplate(path, options, context.Settings) };
    }

    private async Task<AutoTagFileResult> AutoTagCoreAsync(string path, TaggingContext context, AutoTagOptions options, IProgress<AutoTagFileProgress>? progress, Action<string> log, List<string> logLines, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = context.Settings;

        // GD-15: read-only archives are reported as Skipped, never silently ignored.
        var blocked = Policy.GetWriteBlockReason(path);
        if (blocked is not null)
        {
            return AutoSkip(path, $"Cannot write tags to '{path}': {blocked}", "read-only");
        }

        // GD-23: read with the configured merge settings; GD-14: read failures are reported.
        var local = await ReadLocalMetadataAsync(path, context, new ReadMetadataOptions
        {
            UseFilename = options.UseFilename,
            PreferFilename = options.PreferFilename,
            SplitWords = options.SplitWords,
        }, cancellationToken).ConfigureAwait(false);
        if (local.Status != OperationStatus.Success)
        {
            log(local.Message ?? $"Cannot read '{path}'");
            return AutoFail(path, OperationStatus.ReadFailed, local.Message ?? $"Cannot read '{path}'");
        }

        if (!options.ClearExistingTags && local.FormatErrors.Count > 0)
        {
            var message = $"{string.Join(" ", local.FormatErrors.Values)} Skipping '{path}' to prevent data loss; use \"clear existing tags\" to replace them.";
            log(message);
            return AutoFail(path, OperationStatus.ReadFailed, message);
        }

        var sourceId = settings.Sources.Source;
        var source = Sources.Find(sourceId);
        if (source is null)
        {
            return AutoFail(path, OperationStatus.FetchFailed, $"Metadata source '{sourceId}' is not available (file '{path}')");
        }

        if (options.SkipExistingTags)
        {
            using var probe = Archives.Open(path);
            if (context.WriteFormats.Any(probe.HasTags))
            {
                return AutoSkip(path, $"'{path}' already has tags in a write format; skipped", "existing-tags");
            }
        }

        var volumeIds = ResolveVolumeIds(path, options);
        var seriesTemplate = ResolveSeriesTemplate(path, options, settings);
        var applyOptions = new ApplyMatchOptions
        {
            SeriesNameTemplate = seriesTemplate,
            ClearExisting = options.ClearExistingTags,
            AutoImprint = options.AutoImprint,
            UserEdits = options.UserEdits,
            RefreshCache = options.RefreshCache,
            RateLimitProgress = progress is null ? null : new SyncProgress<RateLimitWait>(w => progress.Report(new AutoTagFileProgress(null, w, null))),
        };

        // 1. A fixed id ("--id") or an id stored in the file skips identification.
        OnlineMatchRef? match = null;
        if (!string.IsNullOrWhiteSpace(options.IssueId))
        {
            match = new OnlineMatchRef(sourceId, options.IssueId.Trim());
            log($"Using issue id {match.IssueId}");
        }
        else if (options.UseStoredIssueId && !(options.Scope == IdentificationScope.FixedVolumes && volumeIds.Count > 0))
        {
            var stored = source.FindIssueId(local.Metadata);
            if (!string.IsNullOrEmpty(stored))
            {
                match = new OnlineMatchRef(sourceId, stored);
                log($"Using issue id {stored} stored in the file");
            }
        }

        if (match is not null)
        {
            var applied = await ApplyCoreAsync(path, local.Metadata, match, context, applyOptions, logLines, cancellationToken).ConfigureAwait(false);
            return applied with { MatchStatus = applied.Status == OperationStatus.Success ? Identification.MatchStatus.GoodMatch : applied.MatchStatus };
        }

        // 2. Search terms: a COPY of the local metadata (SRC-01); the written metadata is never the search terms (GD-26).
        var terms = local.Metadata.Clone();
        if (!string.IsNullOrWhiteSpace(terms.Series))
        {
            // Plan 09 section 9.2: the addition of an earlier run must not disturb the search ("Spider-Man (DE)" -> "Spider-Man").
            var stripped = SeriesNameTemplate.StripAny([seriesTemplate, .. options.SeriesNameStripTemplates, settings.AutoTag.SeriesNameTemplate], terms.Series);
            // Plan 15 15.5: the format suffixes of the library filing ("(TPB)", "(One-Shot)", "(Annual)", "(Digital)") are removed as well.
            stripped = Library.FormatSuffix.Strip(stripped, settings.Library);
            if (!string.Equals(stripped, terms.Series, StringComparison.Ordinal))
            {
                log($"Searching for series '{stripped}' (addition removed from '{terms.Series}')");
                terms.Series = stripped;
            }
        }

        if (!HasContent(terms))
        {
            const string none = "No metadata given to search online with";
            log(none);
            return AutoFail(path, OperationStatus.NoMatch, $"{none} ('{path}')") with { MatchStatus = Identification.MatchStatus.NoMatch };
        }

        using var archive = Archives.Open(path);

        // 3. Optional quick-tag (hash server) first.
        if (options.UseQuickTag)
        {
            var quick = await TryQuickTagAsync(archive, terms, options, settings.QuickTag, sourceId, cancellationToken).ConfigureAwait(false);
            if (quick is { Status: QuickTagStatus.Matched, MatchedIssueId: { Length: > 0 } quickId })
            {
                log($"Quick-tag matched issue {quickId}");
                var applied = await ApplyCoreAsync(path, local.Metadata, new OnlineMatchRef(sourceId, quickId), context, applyOptions, logLines, cancellationToken).ConfigureAwait(false);
                return applied with { MatchStatus = applied.Status == OperationStatus.Success ? Identification.MatchStatus.GoodMatch : applied.MatchStatus };
            }

            if (quick is { Status: QuickTagStatus.NeedsSelection })
            {
                return AutoFail(path, OperationStatus.MultipleMatches, $"Quick-tag found several candidates for '{path}'; please choose one") with
                {
                    MatchStatus = Identification.MatchStatus.MultipleMatch,
                    QuickTagCandidates = quick.Candidates,
                };
            }

            log($"Quick-tag found no match ({quick?.Message ?? "no result"}); using the identifier");
        }

        // 4. Classic / volume-restricted identification on the copy with hints.
        var hints = options.Hints with { SeriesFromFilename = options.Hints.SeriesFromFilename || local.UsedFilename };
        var idOptions = IdentifierOptions.FromSettings(settings) with
        {
            SourceId = sourceId,
            SeriesMatchIdentifyThreshold = options.SeriesMatchIdentifyThreshold ?? settings.IssueIdentifier.SeriesMatchIdentifyThreshold,
            RefreshCache = options.RefreshCache,
            Scope = options.Scope == IdentificationScope.FixedVolumes && volumeIds.Count == 0 ? IdentificationScope.Auto : options.Scope,
            VolumeIds = volumeIds,
            RequireCoverConfirmation = options.RequireCoverConfirmation,
            CompareAllCoversWhenNoNumber = options.CompareAllCoversWhenNoNumber,
        };
        IProgress<IdentifyProgress>? idProgress = progress is null ? null : new SyncProgress<IdentifyProgress>(p => progress.Report(new AutoTagFileProgress(p, null, p.LogLine)));
        var identified = await Identifier.IdentifyAsync(archive, terms, hints, idOptions, idProgress, applyOptions.RateLimitProgress, cancellationToken).ConfigureAwait(false);
        foreach (var line in identified.Log)
        {
            logLines.Add(line);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var (status, matchStatus, apply) = MapIdentification(identified, options.SaveOnLowConfidence);
        if (!apply)
        {
            var message = identified.Message ?? DescribeStatus(status, path);
            log(message);
            return AutoFail(path, status, message) with { MatchStatus = matchStatus, Candidates = identified.Candidates };
        }

        var best = identified.Candidates.FirstOrDefault();
        var issueId = best?.Metadata.IssueId;
        if (string.IsNullOrEmpty(issueId))
        {
            return AutoFail(path, OperationStatus.FetchFailed, $"The matched candidate for '{path}' has no issue id") with { MatchStatus = matchStatus, Candidates = identified.Candidates };
        }

        var final = await ApplyCoreAsync(path, local.Metadata, new OnlineMatchRef(sourceId, issueId), context, applyOptions, logLines, cancellationToken).ConfigureAwait(false);
        return final with
        {
            // ID-B15: a saved low-confidence match is reported as such.
            MatchStatus = matchStatus,
            Candidates = identified.Candidates,
        };
    }

    private async Task<QuickTagOutcome?> TryQuickTagAsync(Core.Archives.IComicArchive archive, GenericMetadata terms, AutoTagOptions options, Settings.QuickTagSettings quickSettings, string sourceId, CancellationToken cancellationToken)
    {
        try
        {
            var query = terms.Clone();
            if (string.IsNullOrEmpty(query.Issue) && options.Hints.AssumeIssueOne)
            {
                query.Issue = "1"; // ID-B14: the prepared search terms are what is searched
            }

            return await QuickTag.IdentifyAsync(archive, query, quickSettings, sourceId, allowSelection: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // KI-REQ-03: a quick-tag problem falls back to the identifier instead of failing the file.
            _logger.LogWarning(ex, "Quick-tag failed for {Path}", archive.Path);
            return new QuickTagOutcome { Status = QuickTagStatus.Failed, Message = ex.Message };
        }
    }

    /// <summary>Pure mapping of an identification outcome (spec 06 §4.2) to status, match status and "apply now".</summary>
    internal static (OperationStatus Status, MatchStatus? MatchStatus, bool Apply) MapIdentification(IdentificationResult result, bool saveOnLowConfidence) => result.Outcome switch
    {
        IdentificationOutcome.SingleGoodMatch => (OperationStatus.Success, MatchStatus.GoodMatch, true),
        IdentificationOutcome.SingleBadCoverScore when saveOnLowConfidence => (OperationStatus.Success, MatchStatus.LowConfidenceMatch, true),
        IdentificationOutcome.SingleBadCoverScore => (OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch, false),
        IdentificationOutcome.MultipleBadCoverScores => (OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch, false),
        IdentificationOutcome.MultipleGoodMatches => (OperationStatus.MultipleMatches, MatchStatus.MultipleMatch, false),
        IdentificationOutcome.NoMatches => (OperationStatus.NoMatch, MatchStatus.NoMatch, false),
        _ => (result.Status is OperationStatus.Success or OperationStatus.NoMatch ? OperationStatus.FetchFailed : result.Status, null, false),
    };

    private static string DescribeStatus(OperationStatus status, string path) => status switch
    {
        OperationStatus.NoMatch => $"No match found for '{path}'",
        OperationStatus.LowConfidence => $"Only low-confidence matches for '{path}'; please review",
        OperationStatus.MultipleMatches => $"Several matches for '{path}'; please choose one",
        OperationStatus.RateLimited => $"The metadata source rate limit was hit while identifying '{path}'",
        OperationStatus.Cancelled => $"Identification of '{path}' was cancelled",
        _ => $"Identification of '{path}' failed",
    };

    /// <summary>Series name template for a file: per-folder remembered template first, then the dialog/option value, then the settings (plan 09 section 9.2).</summary>
    private string? ResolveSeriesTemplate(string path, AutoTagOptions options, Settings.AppSettings settings)
    {
        if (options.FolderSeriesNameTemplates.Count > 0)
        {
            var folder = Path.GetDirectoryName(path);
            var location = folder is null ? null : Policy.ToLocation(folder);
            if (location is not null)
            {
                foreach (var (key, template) in options.FolderSeriesNameTemplates)
                {
                    var separator = key.IndexOf(":/", StringComparison.Ordinal);
                    if (separator > 0 && FileLocation.Comparer.Equals(new FileLocation(key[..separator], key[(separator + 2)..]), location))
                    {
                        return template;
                    }
                }
            }
        }

        return options.SeriesNameTemplate ?? settings.AutoTag.SeriesNameTemplate;
    }

    /// <summary>Replaces the series name of the merged metadata by the template result (plan 09 section 9.2); user edits of the series win.</summary>
    private async Task<GenericMetadata> ApplySeriesNameAsync(GenericMetadata merged, FetchOutcome fetched, Settings.AppSettings settings, ApplyMatchOptions options, CancellationToken cancellationToken)
    {
        var template = options.SeriesNameTemplate ?? settings.AutoTag.SeriesNameTemplate;
        if (SeriesNameTemplate.Normalize(template) is null || fetched.Metadata is null || string.IsNullOrWhiteSpace(fetched.Metadata.Series))
        {
            return merged;
        }

        if (options.UserEdits is { } edits && (edits.FieldsToSet.Contains(MetadataField.Series) || edits.FieldsToClear.Contains(MetadataField.Series)))
        {
            return merged;
        }

        if (SeriesNameTemplate.Validate(template) is { } problem)
        {
            _logger.LogWarning("Series name template ignored: {Problem}", problem);
            return merged;
        }

        int? startYear = null;
        if (SeriesNameTemplate.UsesStartYear(template) && fetched.Source is not null && !string.IsNullOrEmpty(fetched.Metadata.SeriesId))
        {
            try
            {
                startYear = (await fetched.Source.FetchSeriesAsync(fetched.Metadata.SeriesId, new MetadataRequestOptions(), cancellationToken).ConfigureAwait(false))?.StartYear;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Series start year could not be fetched for the series name template");
            }
        }

        var result = merged.Clone();
        result.Series = SeriesNameTemplate.Apply(template, fetched.Metadata.Series, merged, startYear);
        return result;
    }

    /// <summary>Volume ids for a file: per-folder assignment first, then the global list (plan 05); empty = no restriction.</summary>
    private IReadOnlyList<string> ResolveVolumeIds(string path, AutoTagOptions options)
    {
        if (options.Scope != IdentificationScope.FixedVolumes)
        {
            return [];
        }

        if (options.FolderVolumeIds.Count > 0)
        {
            var folder = Path.GetDirectoryName(path);
            var location = folder is null ? null : Policy.ToLocation(folder);
            if (location is not null)
            {
                foreach (var (key, ids) in options.FolderVolumeIds)
                {
                    var separator = key.IndexOf(":/", StringComparison.Ordinal);
                    if (separator > 0 && FileLocation.Comparer.Equals(new FileLocation(key[..separator], key[(separator + 2)..]), location) && ids.Count > 0)
                    {
                        return [.. ids];
                    }
                }
            }
        }

        return [.. options.VolumeIds];
    }

    /// <summary>
    /// Fetch -> prepare -> merge -> verified write for one file. A failed fetch writes nothing (SRC-02, CLI-8); the written data is
    /// never the search terms (GD-26).
    /// </summary>
    private async Task<AutoTagFileResult> ApplyCoreAsync(string path, GenericMetadata local, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, List<string> logLines, CancellationToken cancellationToken, History.ChangeAction action = History.ChangeAction.AutoTag)
    {
        var fetched = await FetchOnlineAsync(match, options.RefreshCache, options.RateLimitProgress, cancellationToken).ConfigureAwait(false);
        if (fetched.Metadata is null)
        {
            logLines.Add(fetched.Message ?? "Fetch failed");
            return AutoFail(path, fetched.Status, $"{fetched.Message} ('{path}' was not changed)") with { SourceId = match.SourceId, IssueId = match.IssueId };
        }

        GenericMetadata merged;
        try
        {
            merged = Preparer.Prepare(local, fetched.Metadata, context.Settings, options);
            merged = await ApplySeriesNameAsync(merged, fetched, context.Settings, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Preparing metadata for {Path} failed", path);
            return AutoFail(path, OperationStatus.FetchFailed, $"Cannot process the downloaded metadata for '{path}': {ex.Message}") with { SourceId = match.SourceId, IssueId = match.IssueId };
        }

        // The archive may be written once the data is complete: no cancellation inside the verified write is reported as success
        // before it happened, and a finished write is always reported (GD-27).
        cancellationToken.ThrowIfCancellationRequested();
        var written = await WriteCoreAsync(path, merged, context.WriteFormats, context, null, action, cancellationToken).ConfigureAwait(false);
        var formats = written.Status == OperationStatus.Success ? (IReadOnlyList<string>)[.. context.WriteFormats.Distinct(StringComparer.Ordinal)] : [];
        if (written.Status == OperationStatus.Success)
        {
            logLines.Add("Save complete");
        }

        return new AutoTagFileResult(path, written.Status, written.Message)
        {
            NewPath = written.NewPath,
            Warnings = written.Warnings,
            Detail = written.Detail,
            SourceId = match.SourceId,
            IssueId = merged.IssueId ?? match.IssueId,
            FormatsWritten = formats,
            MatchStatus = written.Status == OperationStatus.Success ? Identification.MatchStatus.GoodMatch : null,
        };
    }

    private sealed record FetchOutcome(IMetadataSource? Source, GenericMetadata? Metadata, OperationStatus Status, string? Message);

    private async Task<FetchOutcome> FetchOnlineAsync(OnlineMatchRef match, bool refreshCache, IProgress<RateLimitWait>? rateLimit, CancellationToken cancellationToken)
    {
        var source = Sources.Find(match.SourceId);
        if (source is null)
        {
            return new FetchOutcome(null, null, OperationStatus.FetchFailed, $"Metadata source '{match.SourceId}' is not available");
        }

        if (string.IsNullOrWhiteSpace(match.IssueId) && (string.IsNullOrWhiteSpace(match.SeriesId) || string.IsNullOrWhiteSpace(match.IssueNumber)))
        {
            return new FetchOutcome(source, null, OperationStatus.FetchFailed, "The match has neither an issue id nor a series id with an issue number");
        }

        var requestOptions = new MetadataRequestOptions { RefreshCache = refreshCache, RateLimitProgress = rateLimit };
        try
        {
            var metadata = !string.IsNullOrWhiteSpace(match.IssueId)
                ? await source.FetchIssueAsync(match.IssueId, requestOptions, cancellationToken).ConfigureAwait(false)
                : await source.FetchIssueBySeriesAndNumberAsync(match.SeriesId!, match.IssueNumber!, requestOptions, cancellationToken).ConfigureAwait(false);
            if (metadata is null || metadata.IsEmpty)
            {
                var what = string.IsNullOrWhiteSpace(match.IssueId) ? $"#{match.IssueNumber} of series {match.SeriesId}" : $"issue {match.IssueId}";
                return new FetchOutcome(source, null, OperationStatus.FetchFailed, $"{source.Name} returned no data for {what}");
            }

            return new FetchOutcome(source, metadata, OperationStatus.Success, null);
        }
        catch (MetadataSourceException ex)
        {
            return new FetchOutcome(source, null, ex.Status == OperationStatus.RateLimited ? OperationStatus.RateLimited : OperationStatus.FetchFailed, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Fetching from {Source} failed", match.SourceId);
            return new FetchOutcome(source, null, OperationStatus.FetchFailed, $"Cannot fetch the issue from {source.Name}: {ex.Message}");
        }
    }

    /// <summary>Per-file error isolation for the online operations (KI-REQ-03/04/11).</summary>
    private async Task<AutoTagFileResult> RunAutoIsolatedAsync(string path, string verb, bool rethrowCancel, Func<Task<AutoTagFileResult>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (rethrowCancel)
            {
                throw;
            }

            return AutoFail(path, OperationStatus.Cancelled, $"The operation was cancelled before '{path}' was completed");
        }
        catch (FileAccessDeniedException ex)
        {
            return AutoSkip(path, ex.Message, "read-only");
        }
        catch (ComicBaeqqerException ex)
        {
            return AutoFail(path, ex.Status, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot {Verb} {Path}", verb, path);
            return AutoFail(path, OperationStatus.FetchFailed, $"Cannot {verb} '{path}': {ex.Message}");
        }
    }

    private static AutoTagFileResult AutoFail(string path, OperationStatus status, string message) => new(path, status, message);

    private static AutoTagFileResult AutoSkip(string path, string message, string detail) => new(path, OperationStatus.Skipped, message) { Detail = detail };

    /// <summary>Synchronous <see cref="IProgress{T}"/> (the framework class posts to the captured context, which reorders reports).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
