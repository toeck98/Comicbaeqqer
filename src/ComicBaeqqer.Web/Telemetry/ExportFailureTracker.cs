namespace ComicBaeqqer.Web.Telemetry;

/// <summary>State of the server export of one signal.</summary>
/// <param name="Signal">The signal.</param>
/// <param name="LastSuccessUtc">Last successful export.</param>
/// <param name="LastFailureUtc">Last failed export.</param>
/// <param name="FailingSinceUtc">Start of the current failure series (null while healthy).</param>
/// <param name="ConsecutiveFailures">Failures since the last success.</param>
/// <param name="TotalFailures">Failures since start.</param>
/// <param name="LastError">Last error text (no secrets), null if none.</param>
public sealed record SignalExportState(
    TelemetrySignal Signal,
    DateTimeOffset? LastSuccessUtc,
    DateTimeOffset? LastFailureUtc,
    DateTimeOffset? FailingSinceUtc,
    int ConsecutiveFailures,
    long TotalFailures,
    string? LastError);

/// <summary>
/// Tracks successes and failures of the OTLP exports per signal (fed by <see cref="TrackingExporter{T}"/>). A failure series
/// that lasts longer than the configured time raises the "Telemetrie-Server nicht erreichbar" warning
/// (<see cref="IsFailingLongerThan"/>).
/// </summary>
public sealed class ExportFailureTracker
{
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private readonly Dictionary<TelemetrySignal, SignalExportState> _states = [];

    /// <summary>Creates a tracker.</summary>
    public ExportFailureTracker(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised after every change (may be raised on any thread).</summary>
    public event Action? Changed;

    /// <summary>Records a successful export.</summary>
    public void RecordSuccess(TelemetrySignal signal)
    {
        lock (_gate)
        {
            var s = Get(signal);
            _states[signal] = s with { LastSuccessUtc = _time.GetUtcNow(), FailingSinceUtc = null, ConsecutiveFailures = 0, LastError = null };
        }

        Changed?.Invoke();
    }

    /// <summary>Records a failed export. <paramref name="error"/> must not contain secrets.</summary>
    public void RecordFailure(TelemetrySignal signal, string? error)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var s = Get(signal);
            _states[signal] = s with
            {
                LastFailureUtc = now,
                FailingSinceUtc = s.FailingSinceUtc ?? now,
                ConsecutiveFailures = s.ConsecutiveFailures + 1,
                TotalFailures = s.TotalFailures + 1,
                LastError = string.IsNullOrWhiteSpace(error) ? "Export failed" : error,
            };
        }

        Changed?.Invoke();
    }

    /// <summary>State of one signal.</summary>
    public SignalExportState GetState(TelemetrySignal signal)
    {
        lock (_gate)
        {
            return Get(signal);
        }
    }

    /// <summary>States of all signals that had at least one export.</summary>
    public IReadOnlyList<SignalExportState> Snapshot()
    {
        lock (_gate)
        {
            return _states.Values.OrderBy(s => s.Signal).ToList();
        }
    }

    /// <summary>Total failures over all signals.</summary>
    public long TotalFailures
    {
        get
        {
            lock (_gate)
            {
                return _states.Values.Sum(s => s.TotalFailures);
            }
        }
    }

    /// <summary>Whether any signal has been failing continuously for at least <paramref name="duration"/>.</summary>
    public bool IsFailingLongerThan(TimeSpan duration)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            return _states.Values.Any(s => s.FailingSinceUtc is { } since && now - since >= duration);
        }
    }

    /// <summary>Start of the oldest running failure series, null while all signals are healthy.</summary>
    public DateTimeOffset? OldestFailingSince
    {
        get
        {
            lock (_gate)
            {
                return _states.Values.Where(s => s.FailingSinceUtc is not null).Select(s => s.FailingSinceUtc).Min();
            }
        }
    }

    /// <summary>Most recent successful export over all signals.</summary>
    public DateTimeOffset? LastSuccessUtc
    {
        get
        {
            lock (_gate)
            {
                return _states.Values.Select(s => s.LastSuccessUtc).Max();
            }
        }
    }

    private SignalExportState Get(TelemetrySignal signal) =>
        _states.TryGetValue(signal, out var s) ? s : new SignalExportState(signal, null, null, null, 0, 0, null);
}
