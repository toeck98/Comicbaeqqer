using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;

namespace ComicBaeqqer.Web.Services;

/// <summary>Job lifecycle.</summary>
public enum JobState
{
    /// <summary>Waiting in the queue.</summary>
    Queued,

    /// <summary>Running.</summary>
    Running,

    /// <summary>Cancel requested, stops after the current file.</summary>
    Cancelling,

    /// <summary>Every file Success/Skipped.</summary>
    Succeeded,

    /// <summary>Finished with failures (see results).</summary>
    CompletedWithErrors,

    /// <summary>Could not run.</summary>
    Failed,

    /// <summary>Cancelled.</summary>
    Cancelled,

    /// <summary>Finished without failures, but at least one file needs a decision from the user (auto-tag review, plan 15 15.1).</summary>
    NeedsUserAction,
}

/// <summary>Lane of a job (plan 15 15.2): each lane runs one job at a time, the two lanes run in parallel.</summary>
public enum JobLane
{
    /// <summary>Long runs (auto-tag, rename, convert, filing, bulk edit ...); the default.</summary>
    Background,

    /// <summary>Short writes the user triggered directly (save tags, manual choice in the review dialog, single cover).</summary>
    Foreground,
}

/// <summary>A job to enqueue. <see cref="Run"/> is invoked on a background thread with the paths (also for "retry failed").</summary>
public sealed record JobRequest
{
    /// <summary>German title shown in the jobs panel, e.g. "Auto-Tag (12 Dateien)".</summary>
    public required string Title { get; init; }

    /// <summary>Operation kind.</summary>
    public required BatchKind Kind { get; init; }

    /// <summary>Input paths.</summary>
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>The work: typically <c>(paths, progress, ct) =&gt; operation.RunAsync(paths, options, progress, ct)</c>.</summary>
    public required Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> Run { get; init; }

    /// <summary>Lane the job runs in (default <see cref="JobLane.Background"/>).</summary>
    public JobLane Lane { get; init; } = JobLane.Background;

    /// <summary>Owner (user name, IUserContext) – jobs are visible to everyone, owners are displayed.</summary>
    public string Owner { get; init; } = "";

    /// <summary>Job id (pre-assigned for bulk edits: the id is also the undo journal id, plan 04).</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// When started from a project: per-file results are written to the project items (IProjectStore.UpdateStatusesAsync with the
    /// location of <c>NewPath ?? Path</c>, plan 03). Callers leave placeholder/missing rows in <see cref="Paths"/> out or pass them
    /// so the batch reports Skipped "missing".
    /// </summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Start options of the run, kept for the review dialog (auto-tag: <c>AutoTagOptions</c>), null if none.</summary>
    public object? StartOptions { get; init; }

    /// <summary>
    /// What the follow-up steps of a later manual choice need (auto-tag: cover, rename, library and sorting settings of the run, plan 15 15.3);
    /// opaque to the job service, null if none.
    /// </summary>
    public object? FollowUp { get; init; }
}

/// <summary>Immutable snapshot of a job for the UI.</summary>
public sealed record JobSnapshot
{
    /// <summary>Id.</summary>
    public required Guid Id { get; init; }

    /// <summary>Title.</summary>
    public required string Title { get; init; }

    /// <summary>Kind.</summary>
    public required BatchKind Kind { get; init; }

    /// <summary>Lane the job runs in.</summary>
    public JobLane Lane { get; init; } = JobLane.Background;

    /// <summary>State.</summary>
    public required JobState State { get; init; }

    /// <summary>Owner.</summary>
    public string Owner { get; init; } = "";

    /// <summary>Project whose items receive the statuses, if any.</summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Start options of the run (auto-tag: <c>AutoTagOptions</c>; the review dialog takes "clear tags"/"auto imprint" from them), null if none.</summary>
    public object? StartOptions { get; init; }

    /// <summary>Follow-up settings of the run (see <see cref="JobRequest.FollowUp"/>), null if none.</summary>
    public object? FollowUp { get; init; }

    /// <summary>True if the job can be undone (bulk edit with journal, plan 04).</summary>
    public bool CanUndo { get; init; }

    /// <summary>Input paths.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    /// <summary>Files finished.</summary>
    public int Done { get; init; }

    /// <summary>Total files.</summary>
    public int Total { get; init; }

    /// <summary>File in progress.</summary>
    public string? CurrentPath { get; init; }

    /// <summary>Per-file results so far (in completion order).</summary>
    public IReadOnlyList<FileResult> Results { get; init; } = [];

    /// <summary>Log lines (capped, e.g. 10 000).</summary>
    public IReadOnlyList<string> Log { get; init; } = [];

    /// <summary>Current rate-limit wait ("Warte auf Rate-Limit"), null if none.</summary>
    public RateLimitWait? RateLimit { get; init; }

    /// <summary>Candidate cover currently compared (auto-tag).</summary>
    public string? CandidateCoverUrl { get; init; }

    /// <summary>Final result (when finished).</summary>
    public BatchResult? Result { get; init; }

    /// <summary>Message (failure reason).</summary>
    public string? Message { get; init; }

    /// <summary>Creation time.</summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>Start time.</summary>
    public DateTimeOffset? StartedUtc { get; init; }

    /// <summary>End time.</summary>
    public DateTimeOffset? FinishedUtc { get; init; }

    /// <summary>True when finished (any terminal state).</summary>
    public bool IsFinished => State is JobState.Succeeded or JobState.CompletedWithErrors or JobState.Failed or JobState.Cancelled or JobState.NeedsUserAction;
}

/// <summary>Outcome of <see cref="IJobService.EnterMaintenanceAsync"/> (plan 16 16.3 "Pausieren der Hintergrund-Jobs").</summary>
/// <param name="WaitedForJobs">Jobs that were running (both lanes) when the maintenance mode started.</param>
/// <param name="CancelledJobs">Of those, jobs that did not finish within the limit and were cancelled.</param>
/// <param name="StillRunningJobs">Jobs that did not end even after cancelling (a stuck job); 0 = nothing runs any more.</param>
public sealed record MaintenanceEntry(int WaitedForJobs, int CancelledJobs, int StillRunningJobs)
{
    /// <summary>True when no job runs any more in either lane (the backup and the switch can begin).</summary>
    public bool AllStopped => StillRunningJobs == 0;
}

/// <summary>
/// Background job queue for batch operations (docs/ARCHITECTURE.md "Jobs panel", spec 09 §5 "Port requirements", spec 07
/// §6.14): hosted service fed by a Channel; jobs survive circuit disconnects; progress throttled (≤ 10 updates/s) and
/// published to subscribers; cancel between files; "retry failed" creates a new job with the failed paths only
/// (BatchResult.FailedPaths); per-file results of project jobs are written to IProjectStore (plan 03); finished jobs kept in
/// memory (bounded, e.g. last 50). Thread-safe singleton. Module web-explorer-editor.
/// </summary>
public interface IJobService
{
    /// <summary>Enqueues a job.</summary>
    JobSnapshot Enqueue(JobRequest request);

    /// <summary>All known jobs, newest first.</summary>
    IReadOnlyList<JobSnapshot> GetJobs();

    /// <summary>One job or null.</summary>
    JobSnapshot? Get(Guid id);

    /// <summary>Requests cancellation; false if unknown/finished.</summary>
    bool Cancel(Guid id);

    /// <summary>Enqueues a new job with the failed paths of a finished job; null if nothing to retry.</summary>
    JobSnapshot? RetryFailed(Guid id);

    /// <summary>
    /// Replaces per-file results of a finished job (matched by <see cref="FileResult.Path"/>) after a manual review, recomputes the
    /// state (<see cref="JobStateRules"/>: all resolved = Succeeded), writes the project item statuses and publishes the change.
    /// Null if the job is unknown or not finished with a batch result.
    /// </summary>
    Task<JobSnapshot?> UpdateResultsAsync(Guid id, IReadOnlyList<FileResult> replaced, CancellationToken cancellationToken = default);

    /// <summary>Removes a finished job from the list.</summary>
    bool Remove(Guid id);

    /// <summary>Subscribes to job changes (handler is called on a background thread; UI must InvokeAsync). Dispose to unsubscribe.</summary>
    IDisposable Subscribe(Action<JobSnapshot> onChanged);

    /// <summary>Default time running jobs may finish before they are cancelled: 2 minutes.</summary>
    static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromMinutes(2);

    /// <summary>True while the maintenance mode is on (plan 16 16.3): no new jobs are accepted, queued jobs wait.</summary>
    bool IsInMaintenance { get; }

    /// <summary>German reason shown in the UI while <see cref="IsInMaintenance"/> (e.g. "Update auf v0.2.0"), otherwise null.</summary>
    string? MaintenanceReason { get; }

    /// <summary>Raised (on any thread) when the maintenance mode starts or ends.</summary>
    event EventHandler? MaintenanceChanged;

    /// <summary>
    /// Starts the maintenance mode for BOTH lanes (plan 16 16.3, U4): from now on <see cref="Enqueue"/> does not accept jobs any more (it returns
    /// a job that is already <see cref="JobState.Failed"/> with a German message, so callers need no special case), jobs that are still queued
    /// do not start but wait for the end of the maintenance. Jobs that are running are awaited up to <paramref name="drainTimeout"/>
    /// (default <see cref="DefaultDrainTimeout"/>), then cancelled through their token, and the call waits a short time for them to end.
    /// If <paramref name="cancellationToken"/> is cancelled while waiting, the maintenance mode ends again and the exception is thrown.
    /// The mode stays on until <see cref="ExitMaintenance"/> (also when <see cref="MaintenanceEntry.StillRunningJobs"/> is above 0).
    /// </summary>
    /// <exception cref="InvalidOperationException">The maintenance mode is already on.</exception>
    Task<MaintenanceEntry> EnterMaintenanceAsync(string reason, TimeSpan? drainTimeout = null, CancellationToken cancellationToken = default);

    /// <summary>Ends the maintenance mode (no-op when it is off): new jobs are accepted again and waiting jobs start.</summary>
    void ExitMaintenance();
}
