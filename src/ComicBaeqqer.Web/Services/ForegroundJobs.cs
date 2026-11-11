using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;

namespace ComicBaeqqer.Web.Services;

/// <summary>A write that was enqueued in the foreground lane (plan 15 15.2/15.3).</summary>
/// <param name="JobId">Id of the job in the job list.</param>
/// <param name="Completion">Completes with the result of the write; also when the job was cancelled or failed before the write ran (never faults).</param>
/// <param name="Finished">Completes when the job reached a final state in the job list.</param>
internal sealed record ForegroundWrite(Guid JobId, Task<FileResult> Completion, Task Finished);

/// <summary>Enqueues single-file writes the user triggered directly in the foreground lane of the <see cref="IJobService"/>.</summary>
internal static class ForegroundJobs
{
    /// <summary>
    /// Enqueues <paramref name="write"/> as a one-file foreground job. The job finishes with the result of the write; an exception of
    /// the write becomes a WriteFailed result. The returned task completes when the write is done (or when the job ended without running it).
    /// </summary>
    public static ForegroundWrite EnqueueWrite(
        IJobService jobs,
        string title,
        BatchKind kind,
        string path,
        string owner,
        Func<IProgress<BatchProgress>, CancellationToken, Task<FileResult>> write,
        object? startOptions = null,
        Guid? jobId = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(write);
        var completion = new TaskCompletionSource<FileResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = jobId ?? Guid.NewGuid();
        IDisposable? subscription = null;
        var request = new JobRequest
        {
            Id = id,
            Title = title,
            Kind = kind,
            Lane = JobLane.Foreground,
            Paths = [path],
            Owner = owner,
            StartOptions = startOptions,
            Run = async (_, progress, ct) =>
            {
                var started = DateTimeOffset.UtcNow;
                FileResult result;
                try
                {
                    result = await write(progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    result = FileResult.Fail(path, OperationStatus.Cancelled, "Cancelled");
                }
                catch (Exception ex)
                {
                    result = FileResult.Fail(path, OperationStatus.WriteFailed, Components.Editor.MessageText.HideAbsolutePaths(ex.Message) ?? ex.GetType().Name);
                }

                completion.TrySetResult(result);
                return new BatchResult
                {
                    Kind = kind,
                    Files = [result],
                    Outcome = result.Status == OperationStatus.Cancelled ? BatchOutcome.Cancelled : result.Status.IsFailure() ? BatchOutcome.CompletedWithErrors : BatchOutcome.Succeeded,
                    StartedUtc = started,
                    FinishedUtc = DateTimeOffset.UtcNow,
                };
            },
        };

        // a job that ends without running (cancelled while queued, runner crash) must not leave the caller waiting
        subscription = jobs.Subscribe(snapshot =>
        {
            if (snapshot.Id == id && snapshot.IsFinished)
            {
                finished.TrySetResult();
                completion.TrySetResult(snapshot.Results.Count > 0 ? snapshot.Results[0] : FileResult.Fail(path, snapshot.State == JobState.Cancelled ? OperationStatus.Cancelled : OperationStatus.WriteFailed, snapshot.Message ?? "The job did not run"));
            }
        });
        _ = finished.Task.ContinueWith(_ => subscription?.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            jobs.Enqueue(request);
        }
        catch
        {
            subscription.Dispose();
            throw;
        }

        return new ForegroundWrite(id, completion.Task, finished.Task);
    }
}
