using ComicBaeqqer.Online.Models;

namespace ComicBaeqqer.Online.RateLimiting;

/// <summary>"At most <paramref name="Limit"/> requests in any window of <paramref name="Interval"/>" (pyrate_limiter RequestRate, spec 05 §6.1).</summary>
/// <param name="Limit">Max requests.</param>
/// <param name="Interval">Sliding window length.</param>
public sealed record RateLimitRule(int Limit, TimeSpan Interval);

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

/// <summary>Default <see cref="IKeyedRateLimiter"/> (module online-comicvine). Test with FakeTimeProvider.</summary>
public sealed class SlidingWindowRateLimiter : IKeyedRateLimiter
{
    /// <summary>Creates the limiter.</summary>
    /// <exception cref="ArgumentException">Rules not strictly increasing.</exception>
    public SlidingWindowRateLimiter(IReadOnlyList<RateLimitRule> rules, TimeProvider timeProvider)
    {
        Rules = rules;
        TimeProvider = timeProvider;
    }

    /// <inheritdoc />
    public IReadOnlyList<RateLimitRule> Rules { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public Task AcquireAsync(string bucketKey, RateLimitAcquireOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §6.2-§6.4, KI-REQ-06");

    /// <inheritdoc />
    public TimeSpan GetCurrentWait(string bucketKey) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §6.2");
}

/// <summary>Default <see cref="IRateLimiterRegistry"/> (module online-comicvine).</summary>
public sealed class RateLimiterRegistry : IRateLimiterRegistry
{
    /// <summary>Creates the registry.</summary>
    public RateLimiterRegistry(TimeProvider timeProvider)
    {
        TimeProvider = timeProvider;
    }

    /// <summary>Clock passed to the limiters.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public IKeyedRateLimiter GetLimiter(string sourceId, string apiKeyFingerprint, IReadOnlyList<RateLimitRule> rules) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §6.4, KI-REQ-06");
}
