using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Tagging.Batch;

/// <summary>Maps a <see cref="BatchResult"/> to the tags and the status of an <see cref="OperationScope"/> (plan 15 O1).</summary>
internal static class BatchTelemetry
{
    /// <summary>Sets file counts, the batch outcome and the status (Cancelled, Failed, otherwise ok) on <paramref name="scope"/>.</summary>
    public static void Describe(OperationScope scope, BatchResult batch)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(batch);
        scope.Tag("files.processed", batch.Files.Count);
        scope.Tag("files.succeeded", batch.Count(OperationStatus.Success));
        scope.Tag("files.failed", batch.FailedPaths.Count);
        scope.Tag("batch.outcome", batch.Outcome.ToString());
        scope.Complete(
            batch.Outcome switch
            {
                BatchOutcome.Cancelled => OperationScope.Cancelled,
                BatchOutcome.Failed => OperationScope.Failed,
                _ => OperationScope.Ok,
            },
            batch.Outcome.ToString());
    }
}
