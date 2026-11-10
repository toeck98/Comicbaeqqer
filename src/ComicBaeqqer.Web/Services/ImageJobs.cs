using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.ImageCleanup;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Adapters that let the image cleanup and the duplicate removal run through the general job list (plan 15 12): they turn the results of
/// <see cref="IImageCleanupService"/> and <see cref="IDuplicateFinder"/> into <see cref="BatchResult"/>s and let a page wait for its job.
/// </summary>
public static class ImageJobs
{
    /// <summary>Maps a cleanup file outcome to a job result (removed = Success, blocked files = Unsupported so the job shows them, the rest Skipped).</summary>
    public static FileResult ToFileResult(CleanupFileResult file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var (status, detail) = file.Outcome switch
        {
            CleanupOutcome.Removed => (OperationStatus.Success, "removed"),
            CleanupOutcome.WouldRemove => (OperationStatus.Skipped, "would-remove"),
            CleanupOutcome.Marked => (OperationStatus.Skipped, "marked"),
            CleanupOutcome.NoMatch => (OperationStatus.Skipped, "no-match"),
            CleanupOutcome.CoverProtected => (OperationStatus.Unsupported, "cover-protected"),
            CleanupOutcome.TooFewPages => (OperationStatus.Unsupported, "too-few-pages"),
            CleanupOutcome.NeedsConversion => (OperationStatus.Unsupported, "needs-conversion"),
            CleanupOutcome.ReadOnly => (OperationStatus.Unsupported, "read-only"),
            CleanupOutcome.Cancelled => (OperationStatus.Cancelled, "cancelled"),
            _ => (OperationStatus.WriteFailed, "failed"),
        };
        return new FileResult(file.Path, status, file.Message) { Detail = detail, NewPath = file.FileResult?.NewPath };
    }

    /// <summary>Maps the progress of a cleanup run (a finished file is reported as completed, so the job list counts it).</summary>
    public static BatchProgress ToBatchProgress(CleanupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new BatchProgress
        {
            Index = Math.Min(progress.Done + 1, Math.Max(progress.Total, 1)),
            Total = progress.Total,
            CurrentPath = string.IsNullOrEmpty(progress.CurrentPath) ? null : progress.CurrentPath,
            Completed = progress.Last is null ? null : ToFileResult(progress.Last),
        };
    }

    /// <summary>Batch result of a cleanup run.</summary>
    public static BatchResult ToBatchResult(CleanupResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var files = result.Files.Select(ToFileResult).ToList();
        return new BatchResult
        {
            Kind = BatchKind.ImageCleanup,
            Files = files,
            Outcome = result.Cancelled ? BatchOutcome.Cancelled : files.All(f => f.Status is OperationStatus.Success or OperationStatus.Skipped) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
        };
    }

    /// <summary>Batch result of a duplicate removal run (one entry per file that should be removed).</summary>
    public static BatchResult ToBatchResult(DuplicateRemovalResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new BatchResult
        {
            Kind = BatchKind.RemoveDuplicates,
            Files = result.Files,
            Outcome = result.Cancelled ? BatchOutcome.Cancelled : result.Files.All(f => f.Status is OperationStatus.Success or OperationStatus.Skipped) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
        };
    }

    /// <summary>Completes when the job reached a finished state (or <paramref name="cancellationToken"/> is cancelled, then with that exception).</summary>
    public static async Task<JobSnapshot> WaitFinishedAsync(this IJobService jobs, Guid id, Action<JobSnapshot>? onChanged, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var done = new TaskCompletionSource<JobSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = jobs.Subscribe(snapshot =>
        {
            if (snapshot.Id != id)
            {
                return;
            }

            onChanged?.Invoke(snapshot);
            if (snapshot.IsFinished)
            {
                done.TrySetResult(snapshot);
            }
        });
        if (jobs.Get(id) is { IsFinished: true } already)
        {
            return already;
        }

        using var registration = cancellationToken.Register(() => done.TrySetCanceled(cancellationToken));
        return await done.Task.ConfigureAwait(false);
    }
}
