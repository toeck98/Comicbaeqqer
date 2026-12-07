using System.Threading.Channels;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Hosting;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Default <see cref="IJobService"/> + hosted worker (module web-explorer-editor; the queue, progress, per-file results, cancel,
/// retry and project status handling were implemented minimally by web-dialogs-projects for the auto-tag flow). Two lanes (plan 15
/// 15.2): the background lane and the foreground lane run in parallel, each one job at a time in queue order on a background thread;
/// path locks keep concurrent writes to one file apart. No UI is touched from the worker (GD-24).
/// </summary>
public sealed class JobService : BackgroundService, IJobService
{
    private const int MaxLogLines = 10_000;
    private const int MaxFinishedJobs = 50;
    private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(100);

    private readonly ILogger<JobService> _logger;
    private readonly Lock _gate = new();
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<Guid> _foregroundQueue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<Guid, Entry> _jobs = [];
    private readonly List<Action<JobSnapshot>> _subscribers = [];

    // maintenance mode (plan 16 16.3, U4), all guarded by _gate: _maintenanceGate is non-null while on and completes when it ends
    private TaskCompletionSource? _maintenanceGate;
    private string? _maintenanceReason;
    private TaskCompletionSource? _idleSignal;

    /// <summary>Creates the service (must not throw).</summary>
    public JobService(IProjectStore projects, IFileAccessPolicy policy, TimeProvider timeProvider, ILogger<JobService> logger, IUndoJournal? undoJournal = null)
    {
        UndoJournal = undoJournal;
        Projects = projects;
        Policy = policy;
        TimeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Project store (per-file results of project jobs -> project_items.last_status, plan 03).</summary>
    public IProjectStore Projects { get; }

    /// <summary>Policy (absolute path -> FileLocation for the project status update).</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>Undo journal of bulk edits (the undo hook: finished BulkEdit jobs with a journal report <see cref="JobSnapshot.CanUndo"/>); null = no undo.</summary>
    public IUndoJournal? UndoJournal { get; }

    /// <inheritdoc />
    public JobSnapshot Enqueue(JobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = new Entry(request, TimeProvider.GetUtcNow());
        JobSnapshot snapshot;
        var rejected = false;
        lock (_gate)
        {
            if (_jobs.ContainsKey(request.Id))
            {
                throw new InvalidOperationException($"A job with id {request.Id} already exists");
            }

            if (_maintenanceGate is not null)
            {
                // maintenance mode: the job is not accepted (neither lane); callers get a finished, failed job with a clear message
                rejected = true;
                entry.State = JobState.Failed;
                entry.Finished = TimeProvider.GetUtcNow();
                entry.Message = $"Wartungsmodus ({_maintenanceReason}): Neue Aufträge werden vorübergehend nicht angenommen.";
            }

            _jobs[request.Id] = entry;
            if (rejected)
            {
                TrimFinished();
            }

            snapshot = Snap(entry);
        }

        if (!rejected)
        {
            (request.Lane == JobLane.Foreground ? _foregroundQueue : _queue).Writer.TryWrite(request.Id);
        }

        Publish(snapshot);
        return snapshot;
    }

    /// <inheritdoc />
    public IReadOnlyList<JobSnapshot> GetJobs()
    {
        lock (_gate)
        {
            return [.. _jobs.Values.OrderByDescending(e => e.Created).ThenByDescending(e => e.Sequence).Select(Snap)];
        }
    }

    /// <inheritdoc />
    public JobSnapshot? Get(Guid id)
    {
        lock (_gate)
        {
            return _jobs.TryGetValue(id, out var entry) ? Snap(entry) : null;
        }
    }

    /// <inheritdoc />
    public bool Cancel(Guid id)
    {
        JobSnapshot snapshot;
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var entry) || entry.State is not (JobState.Queued or JobState.Running or JobState.Cancelling))
            {
                return false;
            }

            if (entry.State == JobState.Queued)
            {
                entry.State = JobState.Cancelled;
                entry.Finished = TimeProvider.GetUtcNow();
                entry.Message = "Der Auftrag wurde vor dem Start abgebrochen.";
            }
            else
            {
                entry.State = JobState.Cancelling;
                entry.Cancellation.Cancel();
            }

            snapshot = Snap(entry);
        }

        Publish(snapshot);
        return true;
    }

    /// <inheritdoc />
    public JobSnapshot? RetryFailed(Guid id)
    {
        JobRequest? retry = null;
        lock (_gate)
        {
            if (_jobs.TryGetValue(id, out var entry) && Snap(entry) is { IsFinished: true, Result: { } result } && result.FailedPaths.Count > 0)
            {
                retry = entry.Request with { Id = Guid.NewGuid(), Paths = result.FailedPaths, Title = entry.Request.Title + " (Wiederholung)" };
            }
        }

        return retry is null ? null : Enqueue(retry);
    }

    /// <inheritdoc />
    public async Task<JobSnapshot?> UpdateResultsAsync(Guid id, IReadOnlyList<FileResult> replaced, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(replaced);
        cancellationToken.ThrowIfCancellationRequested();
        JobSnapshot snapshot;
        Entry entry;
        var projectResults = new List<(string Path, FileResult Result)>();
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var found) || !found.IsFinished || found.Result is not { } batch || batch.Outcome is BatchOutcome.Cancelled or BatchOutcome.Failed)
            {
                return null;
            }

            entry = found;
            var files = new List<FileResult>(batch.Files);
            foreach (var result in replaced)
            {
                var index = files.FindIndex(f => string.Equals(f.Path, result.Path, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    continue;
                }

                files[index] = result;
                projectResults.Add((result.NewPath ?? result.Path, result));
                var shown = entry.Results.FindIndex(f => string.Equals(f.Path, result.Path, StringComparison.OrdinalIgnoreCase));
                if (shown >= 0)
                {
                    entry.Results[shown] = result;
                }
            }

            var state = JobStateRules.Compute(BatchOutcome.CompletedWithErrors, files);
            entry.State = state;
            entry.Result = batch with { Files = files, Outcome = state == JobState.Succeeded ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors };
            snapshot = Snap(entry);
        }

        await WriteProjectStatusesAsync(entry, projectResults).ConfigureAwait(false);
        Publish(snapshot);
        return snapshot;
    }

    /// <inheritdoc />
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var entry) || !entry.IsFinished)
            {
                return false;
            }

            entry.Cancellation.Dispose();
            return _jobs.Remove(id);
        }
    }

    /// <inheritdoc />
    public IDisposable Subscribe(Action<JobSnapshot> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        lock (_gate)
        {
            _subscribers.Add(onChanged);
        }

        return new Subscription(this, onChanged);
    }

    /// <summary>Time <see cref="EnterMaintenanceAsync"/> waits for cancelled jobs to end after the limit expired.</summary>
    public TimeSpan CancelGrace { get; init; } = TimeSpan.FromSeconds(15);

    /// <inheritdoc />
    public event EventHandler? MaintenanceChanged;

    /// <inheritdoc />
    public bool IsInMaintenance
    {
        get
        {
            lock (_gate)
            {
                return _maintenanceGate is not null;
            }
        }
    }

    /// <inheritdoc />
    public string? MaintenanceReason
    {
        get
        {
            lock (_gate)
            {
                return _maintenanceReason;
            }
        }
    }

    /// <inheritdoc />
    public async Task<MaintenanceEntry> EnterMaintenanceAsync(string reason, TimeSpan? drainTimeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var limit = drainTimeout ?? IJobService.DefaultDrainTimeout;
        if (limit < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(drainTimeout), "The limit must not be negative.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        Task idle;
        int waited;
        lock (_gate)
        {
            if (_maintenanceGate is not null)
            {
                throw new InvalidOperationException("Der Wartungsmodus ist bereits aktiv.");
            }

            _maintenanceGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _maintenanceReason = reason.Trim();
            _idleSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waited = RunningEntries().Count;
            if (waited == 0)
            {
                _idleSignal.TrySetResult();
            }

            idle = _idleSignal.Task;
        }

        MaintenanceChanged?.Invoke(this, EventArgs.Empty);
        var cancelled = 0;
        try
        {
            if (!await WaitAsync(idle, limit, cancellationToken).ConfigureAwait(false))
            {
                // limit reached: cancel the jobs that are still running (both lanes), then give them a moment to end cleanly
                cancelled = CancelRunning();
                await WaitAsync(idle, CancelGrace, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            ExitMaintenance();
            throw;
        }

        int stillRunning;
        lock (_gate)
        {
            stillRunning = RunningEntries().Count;
        }

        return new MaintenanceEntry(waited, cancelled, stillRunning);
    }

    /// <inheritdoc />
    public void ExitMaintenance()
    {
        TaskCompletionSource? gate;
        lock (_gate)
        {
            gate = _maintenanceGate;
            _maintenanceGate = null;
            _maintenanceReason = null;
            _idleSignal = null;
        }

        if (gate is null)
        {
            return;
        }

        gate.TrySetResult(); // lets the held lane runners start the queued jobs
        MaintenanceChanged?.Invoke(this, EventArgs.Empty);
    }

    // true = the task completed within the limit
    private async Task<bool> WaitAsync(Task task, TimeSpan limit, CancellationToken cancellationToken)
    {
        try
        {
            await task.WaitAsync(limit, TimeProvider, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    // caller holds _gate
    private List<Entry> RunningEntries() => [.. _jobs.Values.Where(e => e.State is JobState.Running or JobState.Cancelling)];

    private int CancelRunning()
    {
        var snapshots = new List<JobSnapshot>();
        int count;
        lock (_gate)
        {
            var running = RunningEntries();
            count = running.Count;
            foreach (var entry in running)
            {
                if (entry.State == JobState.Running)
                {
                    entry.State = JobState.Cancelling;
                    snapshots.Add(Snap(entry));
                }

                entry.Cancellation.Cancel();
            }
        }

        foreach (var snapshot in snapshots)
        {
            Publish(snapshot);
        }

        return count;
    }

    // caller holds _gate: a job just ended; during the maintenance mode this may be the last one the drain waits for
    private void SignalIdleIfDrained()
    {
        if (_idleSignal is not null && RunningEntries().Count == 0)
        {
            _idleSignal.TrySetResult();
        }
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // two lanes (plan 15 15.2): each runs its jobs strictly one after the other, the lanes run in parallel
        Task.WhenAll(RunLaneAsync(_queue.Reader, stoppingToken), RunLaneAsync(_foregroundQueue.Reader, stoppingToken));

    private async Task RunLaneAsync(ChannelReader<Guid> queue, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var id in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                var entry = await StartWhenAllowedAsync(id, stoppingToken).ConfigureAwait(false);
                if (entry is null)
                {
                    continue; // cancelled or removed while queued
                }

                try
                {
                    await RunAsync(entry, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // one broken job must never stop the queue
                    _logger.LogError(ex, "Job {Title} crashed the runner", entry.Request.Title);
                    FinishAsFailed(entry, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // host shutdown
        }
    }

    private void FinishAsFailed(Entry entry, string message)
    {
        JobSnapshot snapshot;
        lock (_gate)
        {
            if (entry.IsFinished)
            {
                return;
            }

            entry.State = JobState.Failed;
            entry.Finished = TimeProvider.GetUtcNow();
            entry.Message = message;
            entry.RateLimit = null;
            entry.Current = null;
            entry.Candidate = null;
            SignalIdleIfDrained();
            snapshot = Snap(entry);
        }

        Publish(snapshot);
    }

    // jobs that write tags: their change log entries (job id) can be undone as a whole
    private static readonly HashSet<BatchKind> UndoableKinds = [BatchKind.BulkEdit, BatchKind.AutoTag, BatchKind.RemoveTags, BatchKind.CopyTags, BatchKind.ParseFilenames, BatchKind.ApplyCbl, BatchKind.ApplyMatches, BatchKind.ReplaceCovers, BatchKind.MoveToLibrary, BatchKind.SortIntoFolder, BatchKind.ImageCleanup];

    private JobSnapshot Snap(Entry entry)
    {
        var snapshot = entry.Snapshot();
        if (UndoJournal is null || !UndoableKinds.Contains(entry.Request.Kind) || !entry.IsFinished)
        {
            return snapshot;
        }

        try
        {
            return UndoJournal.CanUndo(entry.Request.Id) ? snapshot with { CanUndo = true } : snapshot;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not check the undo journal of job {JobId}", entry.Request.Id);
            return snapshot;
        }
    }

    // Takes the next job of a lane: waits while the maintenance mode is on (queued jobs are held, not lost) and switches the entry to Running in
    // the same lock that EnterMaintenanceAsync uses to count running jobs, so no job can slip in between. Null = no longer queued.
    private async Task<Entry?> StartWhenAllowedAsync(Guid id, CancellationToken stoppingToken)
    {
        while (true)
        {
            Task? hold;
            JobSnapshot? snapshot = null;
            Entry? entry;
            lock (_gate)
            {
                if (!_jobs.TryGetValue(id, out entry) || entry.State != JobState.Queued)
                {
                    return null;
                }

                hold = _maintenanceGate?.Task;
                if (hold is null)
                {
                    entry.State = JobState.Running;
                    entry.Started = TimeProvider.GetUtcNow();
                    entry.Total = entry.Request.Paths.Count;
                    snapshot = Snap(entry);
                }
            }

            if (snapshot is not null)
            {
                Publish(snapshot);
                return entry;
            }

            await hold!.WaitAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RunAsync(Entry entry, CancellationToken stoppingToken)
    {
        JobSnapshot snapshot;
        var projectResults = new List<(string Path, FileResult Result)>();
        var progress = new SyncProgress(p => OnProgress(entry, p, projectResults));
        BatchResult? result = null;
        string? failure = null;
        using var link = CancellationTokenSource.CreateLinkedTokenSource(entry.Cancellation.Token, stoppingToken);
        try
        {
            result = await Task.Run(async () =>
            {
                // background jobs yield to foreground requests at the Comic Vine rate limiter (plan 15 15.2)
                using var priority = RateLimitPriorityContext.Push(entry.Request.Lane == JobLane.Foreground ? RateLimitPriority.Foreground : RateLimitPriority.Background);
                using var laneScope = Core.Diagnostics.JobLaneContext.Push(entry.Request.Lane == JobLane.Foreground ? "foreground" : "background");
                // every write of the job lands in the change log under the job id (plan 07 7.1: group by job, undo the whole job)
                using var logScope = ChangeLogContext.Push(new ChangeLogScope { JobId = entry.Request.Id, User = entry.Request.Owner.Length > 0 ? entry.Request.Owner : null });
                return await entry.Request.Run(entry.Request.Paths, progress, link.Token).ConfigureAwait(false);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            failure = "cancelled";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {Title} failed", entry.Request.Title);
            failure = ex.Message;
        }

        await WriteProjectStatusesAsync(entry, projectResults).ConfigureAwait(false);
        lock (_gate)
        {
            entry.Finished = TimeProvider.GetUtcNow();
            entry.RateLimit = null;
            entry.Current = null;
            entry.Candidate = null;
            if (result is not null)
            {
                entry.Result = result;
                entry.Message = result.Message;
                if (result.Files.Count >= entry.Results.Count)
                {
                    // the batch result holds one entry per input path (also for files that never reported their own completion)
                    entry.Results.Clear();
                    entry.Results.AddRange(result.Files);
                }

                entry.State = JobStateRules.Compute(result.Outcome, entry.Results);

                entry.Done = Math.Max(entry.Done, entry.Results.Count);
            }
            else
            {
                entry.State = failure == "cancelled" ? JobState.Cancelled : JobState.Failed;
                entry.Message = failure == "cancelled" ? "Der Auftrag wurde abgebrochen." : failure;
            }

            TrimFinished();
            SignalIdleIfDrained();
            snapshot = Snap(entry);
        }

        Publish(snapshot);
    }

    private void OnProgress(Entry entry, BatchProgress p, List<(string Path, FileResult Result)> projectResults)
    {
        JobSnapshot? snapshot = null;
        lock (_gate)
        {
            if (p.Total > 0)
            {
                entry.Total = p.Total;
            }

            entry.Current = p.CurrentPath ?? entry.Current;
            if (p.LogLine is { } line)
            {
                entry.Log.Add(line);
                if (entry.Log.Count > MaxLogLines)
                {
                    entry.Log.RemoveRange(0, entry.Log.Count - MaxLogLines);
                }
            }

            // rate-limit waits are visible while they last (KI-REQ-06); any later progress without a wait clears them
            entry.RateLimit = p.RateLimit;
            if (p.CandidateCoverUrl is not null)
            {
                entry.Candidate = p.CandidateCoverUrl;
            }

            var completed = p.Completed is not null;
            if (p.Completed is { } file)
            {
                entry.Results.Add(file);
                entry.Done = entry.Results.Count;
                entry.Candidate = null;
                if (entry.Request.ProjectId is not null)
                {
                    projectResults.Add((file.NewPath ?? file.Path, file));
                }
            }

            var now = TimeProvider.GetTimestamp();
            if (completed || p.RateLimit is not null || TimeProvider.GetElapsedTime(entry.LastPublish, now) >= PublishInterval)
            {
                entry.LastPublish = now;
                snapshot = Snap(entry);
            }
        }

        if (snapshot is not null)
        {
            Publish(snapshot);
        }
    }

    private async Task WriteProjectStatusesAsync(Entry entry, List<(string Path, FileResult Result)> results)
    {
        if (entry.Request.ProjectId is not { } projectId || results.Count == 0)
        {
            return;
        }

        try
        {
            var items = new List<(FileLocation, FileResult)>();
            foreach (var (path, result) in results)
            {
                if (Policy.ToLocation(path) is { } location)
                {
                    items.Add((location, result));
                }
            }

            if (items.Count > 0)
            {
                await Projects.UpdateStatusesAsync(projectId, items, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // the job result itself stays valid; only the project status could not be stored
            _logger.LogWarning(ex, "Could not store the job results in project {ProjectId}", projectId);
        }
    }

    private void TrimFinished()
    {
        var finished = _jobs.Values.Where(e => e.IsFinished).OrderBy(e => e.Finished).ToList();
        for (var i = 0; i < finished.Count - MaxFinishedJobs; i++)
        {
            finished[i].Cancellation.Dispose();
            _jobs.Remove(finished[i].Request.Id);
        }
    }

    private void Publish(JobSnapshot snapshot)
    {
        Action<JobSnapshot>[] handlers;
        lock (_gate)
        {
            handlers = [.. _subscribers];
        }

        foreach (var handler in handlers)
        {
            try
            {
                handler(snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A job subscriber failed");
            }
        }
    }

    private sealed class SyncProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }

    private sealed class Subscription(JobService owner, Action<JobSnapshot> handler) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._subscribers.Remove(handler);
            }
        }
    }

    private sealed class Entry(JobRequest request, DateTimeOffset created)
    {
        private static long _sequence;

        public JobRequest Request { get; } = request;

        public DateTimeOffset Created { get; } = created;

        public long Sequence { get; } = Interlocked.Increment(ref _sequence);

        public CancellationTokenSource Cancellation { get; } = new();

        public JobState State { get; set; } = JobState.Queued;

        public int Done { get; set; }

        public int Total { get; set; } = request.Paths.Count;

        public string? Current { get; set; }

        public string? Candidate { get; set; }

        public Online.Models.RateLimitWait? RateLimit { get; set; }

        public List<FileResult> Results { get; } = [];

        public List<string> Log { get; } = [];

        public BatchResult? Result { get; set; }

        public string? Message { get; set; }

        public DateTimeOffset? Started { get; set; }

        public DateTimeOffset? Finished { get; set; }

        public long LastPublish { get; set; }

        public bool IsFinished => State is JobState.Succeeded or JobState.CompletedWithErrors or JobState.Failed or JobState.Cancelled or JobState.NeedsUserAction;

        public JobSnapshot Snapshot() => new()
        {
            Id = Request.Id,
            Title = Request.Title,
            Kind = Request.Kind,
            Lane = Request.Lane,
            State = State,
            Owner = Request.Owner,
            ProjectId = Request.ProjectId,
            StartOptions = Request.StartOptions,
            FollowUp = Request.FollowUp,
            Paths = Request.Paths,
            Done = Done,
            Total = Total,
            CurrentPath = Current,
            Results = [.. Results],
            Log = [.. Log],
            RateLimit = RateLimit,
            CandidateCoverUrl = Candidate,
            Result = Result,
            Message = Message,
            CreatedUtc = Created,
            StartedUtc = Started,
            FinishedUtc = Finished,
        };
    }
}
