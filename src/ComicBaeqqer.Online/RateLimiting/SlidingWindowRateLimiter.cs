using System.Collections.Concurrent;
using ComicBaeqqer.Online.Models;

namespace ComicBaeqqer.Online.RateLimiting;

/// <summary>
/// Default <see cref="IKeyedRateLimiter"/> (module online-comicvine, spec 05 §6.2-§6.4, KI-REQ-06, T42). Sliding-log algorithm
/// per bucket key; check + enqueue are atomic per bucket. Waits are cancellable and reported per chunk through
/// <see cref="RateLimitAcquireOptions.Progress"/>. A wait that is already known to exceed <see cref="RateLimitAcquireOptions.MaxWait"/>
/// fails immediately with a RateLimit <see cref="MetadataSourceException"/> (the item ends as RateLimited instead of hanging).
/// Test with FakeTimeProvider.
/// </summary>
public sealed class SlidingWindowRateLimiter : IKeyedRateLimiter
{
    private static readonly TimeSpan YieldInterval = TimeSpan.FromMilliseconds(100);

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<RateLimitRule> _rules;

    /// <summary>Creates the limiter.</summary>
    /// <exception cref="ArgumentException">Rules not strictly increasing.</exception>
    public SlidingWindowRateLimiter(IReadOnlyList<RateLimitRule> rules, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(timeProvider);
        Validate(rules);
        _rules = [.. rules];
        TimeProvider = timeProvider;
    }

    /// <inheritdoc />
    public IReadOnlyList<RateLimitRule> Rules => _rules;

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public async Task AcquireAsync(string bucketKey, RateLimitAcquireOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bucketKey);
        ArgumentNullException.ThrowIfNull(options);
        var bucket = _buckets.GetOrAdd(bucketKey, _ => new Bucket());
        var foreground = (options.Priority ?? RateLimitPriorityContext.Current) == RateLimitPriority.Foreground;
        if (foreground)
        {
            Interlocked.Increment(ref bucket.ForegroundWaiters);
        }

        try
        {
            await AcquireCoreAsync(bucket, foreground, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (foreground)
            {
                Interlocked.Decrement(ref bucket.ForegroundWaiters);
            }
        }
    }

    private async Task AcquireCoreAsync(Bucket bucket, bool foreground, RateLimitAcquireOptions options, CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wait = TryAcquire(bucket, foreground);
            if (wait is null)
            {
                return;
            }

            var full = wait.Value;
            if (options.MaxWait is { } max && waited + full > max)
            {
                var name = string.IsNullOrEmpty(options.SourceId) ? "The source" : options.SourceId;
                throw new MetadataSourceException(
                    name,
                    MetadataSourceErrorKind.RateLimit,
                    $"The rate limit requires a wait of {Math.Ceiling(full.TotalSeconds):0} s, longer than the configured maximum of {Math.Ceiling(max.TotalSeconds):0} s.");
            }

            var chunk = options.ReportInterval > TimeSpan.Zero && options.ReportInterval < full ? options.ReportInterval : full;
            options.Progress?.Report(new RateLimitWait(full, chunk, options.SourceId));
            await Task.Delay(chunk, TimeProvider, cancellationToken).ConfigureAwait(false);
            waited += chunk;
        }
    }

    /// <inheritdoc />
    public TimeSpan GetCurrentWait(string bucketKey)
    {
        ArgumentNullException.ThrowIfNull(bucketKey);
        if (!_buckets.TryGetValue(bucketKey, out var bucket))
        {
            return TimeSpan.Zero;
        }

        lock (bucket.Gate)
        {
            return Check(bucket, Now()) ?? TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Blocks a bucket for <paramref name="duration"/> (server sent Retry-After / HTTP 429): every session sharing this limiter
    /// waits, not only the one that received the answer.
    /// </summary>
    public void BlockFor(string bucketKey, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(bucketKey);
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        var bucket = _buckets.GetOrAdd(bucketKey, _ => new Bucket());
        lock (bucket.Gate)
        {
            var until = Now() + duration;
            if (until > bucket.BlockedUntil)
            {
                bucket.BlockedUntil = until;
            }
        }
    }

    /// <summary>Replaces the rules (settings change) but keeps the recorded requests. Throws on invalid rules without changing anything.</summary>
    internal void SetRules(IReadOnlyList<RateLimitRule> rules)
    {
        Validate(rules);
        _rules = [.. rules];
    }

    private static void Validate(IReadOnlyList<RateLimitRule> rules)
    {
        for (var i = 0; i < rules.Count; i++)
        {
            if (rules[i].Limit < 1 || rules[i].Interval <= TimeSpan.Zero)
            {
                throw new ArgumentException("Rate limit rules need a limit of at least 1 and a positive interval.", nameof(rules));
            }

            if (i > 0 && (rules[i].Limit <= rules[i - 1].Limit || rules[i].Interval <= rules[i - 1].Interval))
            {
                throw new ArgumentException("Rate limit rules must be strictly increasing in limit and interval.", nameof(rules));
            }
        }
    }

    private TimeSpan Now() => TimeProvider.GetElapsedTime(0, TimeProvider.GetTimestamp());

    /// <summary>Consumes a slot and returns null, or returns the time until the next request is allowed.</summary>
    private TimeSpan? TryAcquire(Bucket bucket, bool foreground)
    {
        lock (bucket.Gate)
        {
            var now = Now();
            var wait = Check(bucket, now);
            if (wait is not null)
            {
                return wait;
            }

            if (!foreground && Volatile.Read(ref bucket.ForegroundWaiters) > 0)
            {
                // a foreground request is registered for this bucket: leave the free slot to it and look again shortly
                return YieldInterval;
            }

            bucket.Log.Enqueue(now);
            return null;
        }
    }

    /// <summary>Must run under the bucket lock. Also drops log entries older than the longest window.</summary>
    private TimeSpan? Check(Bucket bucket, TimeSpan now)
    {
        var rules = _rules;
        TimeSpan? result = null;
        if (rules.Count > 0)
        {
            var longest = rules[^1].Interval;
            while (bucket.Log.Count > 0 && bucket.Log.Peek() <= now - longest)
            {
                bucket.Log.Dequeue();
            }
        }

        if (bucket.BlockedUntil > now)
        {
            result = bucket.BlockedUntil - now;
        }

        foreach (var rule in rules)
        {
            if (bucket.Log.Count < rule.Limit)
            {
                continue;
            }

            var windowStart = now - rule.Interval;
            var inWindow = 0;
            TimeSpan? freeing = null;
            foreach (var t in bucket.Log)
            {
                if (t > windowStart)
                {
                    inWindow++;
                }
            }

            if (inWindow < rule.Limit)
            {
                continue;
            }

            // The (inWindow - limit + 1)-th oldest in-window entry must leave the window before a slot is free.
            var needed = inWindow - rule.Limit;
            var index = 0;
            foreach (var t in bucket.Log)
            {
                if (t <= windowStart)
                {
                    continue;
                }

                if (index++ == needed)
                {
                    freeing = t - windowStart;
                    break;
                }
            }

            if (freeing is { } f && (result is null || f > result))
            {
                result = f;
            }
        }

        return result;
    }

    private sealed class Bucket
    {
        public object Gate { get; } = new();

        public Queue<TimeSpan> Log { get; } = new();

        public TimeSpan BlockedUntil { get; set; }

        // number of foreground acquires currently in flight (background acquires yield while this is > 0)
        public int ForegroundWaiters;
    }
}

/// <summary>Default <see cref="IRateLimiterRegistry"/> (module online-comicvine, KI-REQ-06): one shared limiter per (source, key fingerprint).</summary>
public sealed class RateLimiterRegistry : IRateLimiterRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Source, string Key), SlidingWindowRateLimiter> _limiters = [];

    /// <summary>Creates the registry.</summary>
    public RateLimiterRegistry(TimeProvider timeProvider)
    {
        TimeProvider = timeProvider;
    }

    /// <summary>Clock passed to the limiters.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public IKeyedRateLimiter GetLimiter(string sourceId, string apiKeyFingerprint, IReadOnlyList<RateLimitRule> rules)
    {
        ArgumentNullException.ThrowIfNull(sourceId);
        ArgumentNullException.ThrowIfNull(apiKeyFingerprint);
        ArgumentNullException.ThrowIfNull(rules);
        lock (_gate)
        {
            if (_limiters.TryGetValue((sourceId, apiKeyFingerprint), out var existing))
            {
                if (!existing.Rules.SequenceEqual(rules))
                {
                    existing.SetRules(rules);
                }

                return existing;
            }

            var created = new SlidingWindowRateLimiter(rules, TimeProvider);
            _limiters[(sourceId, apiKeyFingerprint)] = created;
            return created;
        }
    }
}
