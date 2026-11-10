using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;

namespace ComicBaeqqer.Web.Services;

/// <summary>Pure rule that derives the final <see cref="JobState"/> of a finished job from the batch outcome and its per-file results (plan 15 15.1).</summary>
public static class JobStateRules
{
    /// <summary>
    /// Final state. Cancelled/Failed outcomes stay as they are. Otherwise: every file Success/Skipped = Succeeded; at least one file
    /// that needs a decision (<see cref="OperationStatusExtensions.NeedsReview"/>) and no other open problem (failure, no match,
    /// unsupported ...) = <see cref="JobState.NeedsUserAction"/>; any other problem = CompletedWithErrors.
    /// Skipped files count as resolved. A <see cref="BatchOutcome.Succeeded"/> outcome stays Succeeded.
    /// </summary>
    public static JobState Compute(BatchOutcome outcome, IReadOnlyList<FileResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        switch (outcome)
        {
            case BatchOutcome.Cancelled:
                return JobState.Cancelled;
            case BatchOutcome.Failed:
                return JobState.Failed;
            case BatchOutcome.Succeeded:
                return JobState.Succeeded; // the operation itself judged every file fine
        }

        var review = results.Count(r => r.Status.NeedsReview());
        var problems = results.Count(r => r.Status is not (OperationStatus.Success or OperationStatus.Skipped) && !r.Status.NeedsReview());
        if (problems > 0)
        {
            return JobState.CompletedWithErrors;
        }

        return review > 0 ? JobState.NeedsUserAction : JobState.Succeeded;
    }

    /// <summary>Number of files that still need a decision.</summary>
    public static int OpenReviews(IEnumerable<FileResult> results) => results.Count(r => r.Status.NeedsReview());
}
