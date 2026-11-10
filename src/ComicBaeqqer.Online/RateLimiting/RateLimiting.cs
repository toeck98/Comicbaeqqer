using ComicBaeqqer.Online.Models;

namespace ComicBaeqqer.Online.RateLimiting;

/// <summary>"At most <paramref name="Limit"/> requests in any window of <paramref name="Interval"/>" (pyrate_limiter RequestRate, spec 05 §6.1).</summary>
/// <param name="Limit">Max requests.</param>
/// <param name="Interval">Sliding window length.</param>
public sealed record RateLimitRule(int Limit, TimeSpan Interval);

/// <summary>Priority of a rate-limited request (plan 15 15.2): a foreground request is served before background requests of the same bucket.</summary>
public enum RateLimitPriority
{
    /// <summary>Long running background work (auto-tag batches); yields to foreground requests.</summary>
    Background,

    /// <summary>Requests the user waits for (online search, manual choice); the default.</summary>
    Foreground,
}

/// <summary>
/// Ambient priority of the current async flow. The job service pushes <see cref="RateLimitPriority.Background"/> around background jobs;
/// everything else (UI calls, foreground jobs) keeps the default <see cref="RateLimitPriority.Foreground"/>.
/// </summary>
public static class RateLimitPriorityContext
{
    private static readonly AsyncLocal<RateLimitPriority?> CurrentValue = new();

    /// <summary>Priority of the current async flow (default <see cref="RateLimitPriority.Foreground"/>).</summary>
    public static RateLimitPriority Current => CurrentValue.Value ?? RateLimitPriority.Foreground;

    /// <summary>Sets the priority until the returned scope is disposed.</summary>
    public static IDisposable Push(RateLimitPriority priority)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = priority;
        return new Scope(previous);
    }

    private sealed class Scope(RateLimitPriority? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}

/// <summary>Options of one acquire.</summary>
public sealed record RateLimitAcquireOptions
{
    /// <summary>Source id (for the progress record).</summary>
    public string SourceId { get; init; } = "";

    /// <summary>Receives a <see cref="RateLimitWait"/> before every wait chunk.</summary>
    public IProgress<RateLimitWait>? Progress { get; init; }

    /// <summary>Max length of one wait chunk (report interval), default 10 s.</summary>
    public TimeSpan ReportInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Max total wait; exceeded -> <see cref="MetadataSourceException"/> with kind RateLimit (status RateLimited). Null = unlimited.</summary>
    public TimeSpan? MaxWait { get; init; }

    /// <summary>Priority; null = the ambient <see cref="RateLimitPriorityContext.Current"/>. Background requests wait while a foreground request of the bucket is waiting.</summary>
    public RateLimitPriority? Priority { get; init; }
}

/// <summary>
/// Sliding-log rate limiter with one bucket per key (spec 05 §6.2–§6.4): check + enqueue atomic per bucket, waits with
/// <c>Task.Delay(chunk, timeProvider, ct)</c> (cancellable, reports progress per chunk). The slot is consumed at request start.
/// </summary>
public interface IKeyedRateLimiter
{
    /// <summary>Rules of this limiter (strictly increasing limit and interval).</summary>
    IReadOnlyList<RateLimitRule> Rules { get; }

    /// <summary>Waits until a request for <paramref name="bucketKey"/> is allowed and consumes the slot.</summary>
    Task AcquireAsync(string bucketKey, RateLimitAcquireOptions options, CancellationToken cancellationToken);

    /// <summary>Current wait for a key without consuming (UI "Warte auf Rate-Limit (n s)"); TimeSpan.Zero if free.</summary>
    TimeSpan GetCurrentWait(string bucketKey);
}

/// <summary>
/// Process-wide registry: ONE limiter per (source, API key fingerprint) shared by all users/sessions/jobs (KI-REQ-06, #692).
/// The fingerprint is a hash of the key – never the key itself. Thread-safe singleton. Module online-comicvine.
/// </summary>
public interface IRateLimiterRegistry
{
    /// <summary>Gets or creates the limiter for a (source, key fingerprint) pair. Rules of an existing limiter are replaced when they differ (settings change).</summary>
    IKeyedRateLimiter GetLimiter(string sourceId, string apiKeyFingerprint, IReadOnlyList<RateLimitRule> rules);
}
