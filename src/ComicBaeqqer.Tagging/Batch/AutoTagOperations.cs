using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.Batch;

/// <summary>
/// Shared per-file loop of the online batches: 1-based progress (GD-22), per-file isolation (KI-REQ-03), cooperative cancellation
/// (remaining files become Cancelled, a cancel never throws out of the job, GD-27) and the overall outcome.
/// </summary>
internal static class OnlineBatchRunner
{
    public static async Task<BatchResult> RunAsync(
        BatchKind kind,
        IReadOnlyList<string> paths,
        IProgress<BatchProgress>? progress,
        CancellationToken cancellationToken,
        Func<string, int, Func<AutoTagFileProgress, BatchProgress>, Task<FileResult>> processFile,
        string verb)
    {
        var started = DateTimeOffset.UtcNow;
        var results = new List<FileResult>(paths.Count);
        var cancelled = false;
        using var job = JobScope.Start(kind.ToString().ToLowerInvariant(), paths.Count);
        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results.Add(FileResult.Fail(path, OperationStatus.Cancelled, $"The batch was cancelled before '{path}' was processed"));
                continue;
            }

            var index = i + 1;
            BatchProgress Map(AutoTagFileProgress p) => new()
            {
                Index = index,
                Total = paths.Count,
                CurrentPath = path,
                LogLine = p.LogLine,
                RateLimit = p.RateLimit,
                CandidateCoverUrl = p.Identify?.CandidateCoverUrl,
            };

            progress?.Report(new BatchProgress { Index = index, Total = paths.Count, CurrentPath = path, LogLine = $"{verb} {index} of {paths.Count}: {path}" });
            FileResult result;
            using var fileScope = job.StartFile(path, index);
            try
            {
                result = await processFile(path, index, Map).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                result = FileResult.Fail(path, OperationStatus.Cancelled, $"The batch was cancelled while '{path}' was processed");
            }
            catch (Exception ex)
            {
                // KI-REQ-03: one broken file never aborts the batch.
                fileScope.Fail(ex);
                result = FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot process '{path}': {ex.Message}");
            }

            fileScope.Complete(result.Status);
            results.Add(result);
            progress?.Report(new BatchProgress { Index = index, Total = paths.Count, CurrentPath = path, Completed = result });
        }

        cancelled |= cancellationToken.IsCancellationRequested && results.Any(r => r.Status == OperationStatus.Cancelled);
        var outcome = cancelled
            ? BatchOutcome.Cancelled
            : results.All(r => r.Status is OperationStatus.Success or OperationStatus.Skipped) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors;
        job.Finish(outcome.ToString());
        return new BatchResult { Kind = kind, Files = results, Outcome = outcome, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow };
    }

    /// <summary>Synchronous <see cref="IProgress{T}"/> (keeps report order).</summary>
    public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

/// <summary>
/// Default <see cref="IAutoTagOperation"/> (module tagging-services): one <see cref="ITaggingService.AutoTagFileAsync"/> per path.
/// Every status is reported in the result (read failures and read-only files included, GD-14/GD-15). The "remove from list after
/// success" option of the UI must only act on <see cref="OperationStatus.Success"/> files (GD-13).
/// </summary>
public sealed class AutoTagOperation(ITaggingService tagging) : IAutoTagOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.AutoTag;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, AutoTagBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        return OnlineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, async (path, _, map) =>
        {
            var fileProgress = progress is null ? null : new OnlineBatchRunner.SyncProgress<AutoTagFileProgress>(p => progress.Report(map(p)));
            return await Tagging.AutoTagFileAsync(path, options.Context, options.AutoTag, fileProgress, cancellationToken).ConfigureAwait(false);
        }, "Auto-Tagging");
    }
}

/// <summary>Default <see cref="IApplyMatchesOperation"/> (module tagging-services): the review queue uses the same apply path as auto-tag (#815).</summary>
public sealed class ApplyMatchesOperation(ITaggingService tagging) : IApplyMatchesOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.ApplyMatches;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ApplyMatchesBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        return OnlineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, async (path, index, map) =>
        {
            if (!options.Matches.TryGetValue(path, out var match))
            {
                return FileResult.Fail(path, OperationStatus.Skipped, $"No match was chosen for '{path}'") with { Detail = "no-match-selected" };
            }

            var apply = options.Apply;
            if (progress is not null)
            {
                var inner = apply.RateLimitProgress;
                apply = apply with
                {
                    RateLimitProgress = new OnlineBatchRunner.SyncProgress<RateLimitWait>(w =>
                    {
                        inner?.Report(w);
                        progress.Report(map(new AutoTagFileProgress(null, w, null)));
                    }),
                };
            }

            return await Tagging.ApplyMatchAsync(path, match, options.Context, apply, cancellationToken).ConfigureAwait(false);
        }, "Applying match");
    }
}
