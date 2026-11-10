using System.Diagnostics;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Core.Diagnostics;

/// <summary>
/// Telemetry of one job (plan 10 "Traces"): one trace per job (a root span that never joins an HTTP request trace), one child
/// span per file with the result status, and the metrics "files processed by action and status" and "duration of jobs/files".
/// All members are cheap no-ops without a listener.
/// </summary>
public sealed class JobScope : IDisposable
{
    private readonly Activity? _activity;
    private readonly string _action;
    private readonly long _started = Stopwatch.GetTimestamp();
    private string? _outcome;
    private bool _disposed;

    private JobScope(string action, int fileCount)
    {
        _action = action;
        _activity = ComicTelemetry.Source.StartActivity("job " + action, ActivityKind.Internal, parentContext: default);
        _activity?.SetTag("job.action", action);
        _activity?.SetTag("job.files", fileCount);
        if (JobLaneContext.Current is { } lane)
        {
            _activity?.SetTag("job.lane", lane);
        }
    }

    /// <summary>Starts the root span of a job. <paramref name="action"/> is a stable lower-case name such as "autotag".</summary>
    public static JobScope Start(string action, int fileCount) => new(action, fileCount);

    /// <summary>Starts the span of one file (child of the job span).</summary>
    public FileScope StartFile(string? path, int index)
    {
        var activity = ComicTelemetry.Source.StartActivity("file " + _action, ActivityKind.Internal, _activity?.Context ?? default);
        if (activity is not null)
        {
            activity.SetTag("file.index", index);
            ComicTelemetry.SetFile(activity, path);
        }

        return new FileScope(_action, activity);
    }

    /// <summary>Records a file that was decided without real work (skipped, excluded, cancelled) as an instant span and in the metrics.</summary>
    public void RecordFile(string? path, int index, OperationStatus status)
    {
        using var file = StartFile(path, index);
        file.Complete(status);
    }

    /// <summary>Sets the outcome of the job (for example "Succeeded", "CompletedWithErrors", "Cancelled", "Failed").</summary>
    public void Finish(string outcome)
    {
        _outcome = outcome;
        if (_activity is not null)
        {
            _activity.SetTag("job.outcome", outcome);
            if (outcome is "Failed")
            {
                _activity.SetStatus(ActivityStatusCode.Error, outcome);
            }
        }
    }

    /// <summary>Marks the job as failed with an exception (type only).</summary>
    public void Fail(Exception exception)
    {
        ComicTelemetry.SetError(_activity, exception);
        _outcome ??= "Failed";
        _activity?.SetTag("job.outcome", _outcome);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ComicTelemetry.JobDuration.Record(
            Stopwatch.GetElapsedTime(_started).TotalSeconds,
            new KeyValuePair<string, object?>("action", _action),
            new KeyValuePair<string, object?>("status", _outcome ?? "Unknown"));
        _activity?.Dispose();
    }
}

/// <summary>Span and metrics of one file of a job; see <see cref="JobScope.StartFile"/>.</summary>
public sealed class FileScope : IDisposable
{
    private readonly string _action;
    private readonly Activity? _activity;
    private readonly long _started = Stopwatch.GetTimestamp();
    private bool _completed;

    internal FileScope(string action, Activity? activity)
    {
        _action = action;
        _activity = activity;
    }

    /// <summary>Span of the file (null without listener).</summary>
    public Activity? Activity => _activity;

    /// <summary>Completes the file with its result status (counted once; later calls are ignored).</summary>
    public void Complete(OperationStatus status) => Complete(status.ToString(), status is not (OperationStatus.Success or OperationStatus.Skipped or OperationStatus.NoMatch or OperationStatus.Cancelled));

    /// <summary>Completes the file with a status name; <paramref name="failed"/> marks the span as an error.</summary>
    public void Complete(string status, bool failed)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        var tags = new[] { new KeyValuePair<string, object?>("action", _action), new KeyValuePair<string, object?>("status", status) };
        ComicTelemetry.FilesProcessed.Add(1, tags);
        ComicTelemetry.FileDuration.Record(Stopwatch.GetElapsedTime(_started).TotalSeconds, tags);
        if (_activity is not null)
        {
            _activity.SetTag("file.status", status);
            if (failed)
            {
                _activity.SetStatus(ActivityStatusCode.Error, status);
            }
        }
    }

    /// <summary>Marks the span as failed by an exception (type only); the status is set by <see cref="Complete(OperationStatus)"/>.</summary>
    public void Fail(Exception exception) => ComicTelemetry.SetError(_activity, exception);

    /// <inheritdoc />
    public void Dispose()
    {
        Complete("Unknown", failed: false);
        _activity?.Dispose();
    }
}
