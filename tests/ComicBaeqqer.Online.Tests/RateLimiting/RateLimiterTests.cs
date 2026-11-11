using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Online.Tests.RateLimiting;

/// <summary>Sliding window limiter + registry (spec 05 §6, KI-REQ-06, T42, #692).</summary>
public sealed class RateLimiterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeTimeProvider NewTime() => new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

    private static RateLimitRule[] Rules(params (int Limit, double Seconds)[] r) => [.. r.Select(x => new RateLimitRule(x.Limit, TimeSpan.FromSeconds(x.Seconds)))];

    /// <summary>Starts an acquire that must wait and returns once it is sleeping.</summary>
    private static async Task<(Task Task, List<RateLimitWait> Waits)> StartWaitingAsync(SlidingWindowRateLimiter limiter, string key, RateLimitAcquireOptions? options = null, CancellationToken ct = default) // ct default: callers pass TestContext token
    {
        var waits = new List<RateLimitWait>();
        var reported = new TaskCompletionSource();
        var progress = new SyncProgress(w =>
        {
            lock (waits)
            {
                waits.Add(w);
            }

            reported.TrySetResult();
        });
        var task = limiter.AcquireAsync(key, (options ?? new RateLimitAcquireOptions()) with { Progress = progress, SourceId = "cv" }, ct);
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await Task.Delay(30, Ct); // let the timer register
        return (task, waits);
    }

    private static async Task Immediate(Task t) => await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);

    private sealed class SyncProgress(Action<RateLimitWait> action) : IProgress<RateLimitWait>
    {
        public void Report(RateLimitWait value) => action(value);
    }

    [Fact]
    public async Task ForegroundRequest_GetsTheFreedSlotBeforeABackgroundRequest()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10), (100, 3600)), time);
        await Immediate(limiter.AcquireAsync("cv", new RateLimitAcquireOptions(), Ct));

        // the background request is waiting first, the foreground request arrives later
        var (background, _) = await StartWaitingAsync(limiter, "cv", new RateLimitAcquireOptions { Priority = RateLimitPriority.Background }, Ct);
        var (foreground, _) = await StartWaitingAsync(limiter, "cv", new RateLimitAcquireOptions { Priority = RateLimitPriority.Foreground }, Ct);

        time.Advance(TimeSpan.FromSeconds(10));
        await Immediate(foreground);
        await Task.Delay(30, Ct);
        Assert.False(background.IsCompleted);

        // the background request follows once its own slot is free (no foreground request is waiting any more)
        for (var i = 0; i < 40 && !background.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, Ct);
        }

        await Immediate(background);
    }

    [Fact]
    public async Task AmbientPriority_BackgroundScopeYieldsToForegroundWithoutExplicitOption()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10), (100, 3600)), time);
        await Immediate(limiter.AcquireAsync("cv", new RateLimitAcquireOptions(), Ct));
        Assert.Equal(RateLimitPriority.Foreground, RateLimitPriorityContext.Current);
        Task background;
        using (RateLimitPriorityContext.Push(RateLimitPriority.Background))
        {
            Assert.Equal(RateLimitPriority.Background, RateLimitPriorityContext.Current);
            (background, _) = await StartWaitingAsync(limiter, "cv", null, Ct);
        }

        Assert.Equal(RateLimitPriority.Foreground, RateLimitPriorityContext.Current);
        var (foreground, _) = await StartWaitingAsync(limiter, "cv", null, Ct);
        time.Advance(TimeSpan.FromSeconds(10));
        await Immediate(foreground);
        Assert.False(background.IsCompleted);
        for (var i = 0; i < 40 && !background.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, Ct);
        }

        await Immediate(background);
    }

    [Fact]
    public async Task SharedKeyRule_SecondRequestWaitsTenSeconds()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10), (100, 3600)), time);
        await Immediate(limiter.AcquireAsync("cv", new RateLimitAcquireOptions(), Ct));
        var (task, waits) = await StartWaitingAsync(limiter, "cv", null, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(30, Ct);
        Assert.False(task.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.1));
        await Immediate(task);
        var w = Assert.Single(waits);
        Assert.Equal(TimeSpan.FromSeconds(10), w.UntilNextRequest);
        Assert.Equal(TimeSpan.FromSeconds(10), w.SleepingFor);
        Assert.Equal("cv", w.SourceId);
    }

    [Fact]
    public async Task PersonalKeyRule_BurstOfTenThenWaitForTheFirstToLeave()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((10, 10), (200, 3600)), time);
        for (var i = 0; i < 10; i++)
        {
            await Immediate(limiter.AcquireAsync("issues/", new RateLimitAcquireOptions(), Ct));
            time.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(TimeSpan.FromSeconds(9), limiter.GetCurrentWait("issues/"));
        var (task, _) = await StartWaitingAsync(limiter, "issues/", null, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(9));
        await Immediate(task);
    }

    [Fact]
    public async Task SlidingWindow_WaitIsUntilTheSlotFreesNotAFixedInterval()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((2, 10)), time);
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct); // t=0
        time.Advance(TimeSpan.FromSeconds(4));
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct); // t=4
        Assert.Equal(TimeSpan.FromSeconds(6), limiter.GetCurrentWait("k"));
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(TimeSpan.Zero, limiter.GetCurrentWait("k")); // t=10: the first one left the window
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        Assert.Equal(TimeSpan.FromSeconds(4), limiter.GetCurrentWait("k")); // second (t=4) leaves at t=14
    }

    [Fact]
    public async Task HourlyCap_AppliesAcrossShortWindows()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((5, 10), (8, 3600)), time);
        for (var i = 0; i < 5; i++)
        {
            await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        }

        time.Advance(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 3; i++)
        {
            await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        }

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(3600 - 20), limiter.GetCurrentWait("k"));
    }

    [Fact]
    public async Task Buckets_AreIsolatedPerKey()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10)), time);
        await limiter.AcquireAsync("volumes/", new RateLimitAcquireOptions(), Ct);
        Assert.Equal(TimeSpan.FromSeconds(10), limiter.GetCurrentWait("volumes/"));
        Assert.Equal(TimeSpan.Zero, limiter.GetCurrentWait("issues/"));
        await Immediate(limiter.AcquireAsync("issues/", new RateLimitAcquireOptions(), Ct));
    }

    [Fact]
    public async Task GetCurrentWait_DoesNotConsumeASlot()
    {
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10)), NewTime());
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(TimeSpan.Zero, limiter.GetCurrentWait("k"));
        }

        await Immediate(limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct));
    }

    [Fact]
    public async Task Cancellation_StopsTheWait_AndDoesNotConsumeASlot()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10)), time);
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var (task, _) = await StartWaitingAsync(limiter, "k", ct: cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.Zero, limiter.GetCurrentWait("k"));
        await Immediate(limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct));
        Assert.Equal(TimeSpan.FromSeconds(10), limiter.GetCurrentWait("k")); // exactly one slot consumed afterwards
    }

    [Fact]
    public async Task AlreadyCancelledToken_ThrowsBeforeConsuming()
    {
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10)), NewTime());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.AcquireAsync("k", new RateLimitAcquireOptions(), cts.Token));
        Assert.Equal(TimeSpan.Zero, limiter.GetCurrentWait("k"));
    }

    [Fact]
    public async Task MaxWait_Exceeded_FailsImmediatelyAsRateLimited()
    {
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10)), NewTime());
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        var ex = await Assert.ThrowsAsync<MetadataSourceException>(() => limiter.AcquireAsync("k", new RateLimitAcquireOptions { MaxWait = TimeSpan.FromSeconds(5), SourceId = "Comic Vine" }, Ct));
        Assert.Equal(MetadataSourceErrorKind.RateLimit, ex.Kind);
        Assert.Equal(OperationStatus.RateLimited, ex.Status);
        Assert.Contains("Comic Vine", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxWait_LongEnough_Waits()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 10)), time);
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        var (task, _) = await StartWaitingAsync(limiter, "k", new RateLimitAcquireOptions { MaxWait = TimeSpan.FromSeconds(10) }, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(10));
        await Immediate(task);
    }

    [Fact]
    public async Task LongWaits_AreReportedInChunks()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((1, 25)), time);
        await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
        var (task, waits) = await StartWaitingAsync(limiter, "k", new RateLimitAcquireOptions { ReportInterval = TimeSpan.FromSeconds(10) }, TestContext.Current.CancellationToken);
        for (var i = 0; i < 3 && !task.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(i == 2 ? 5 : 10));
            await Task.Delay(50, Ct);
        }

        await Immediate(task);
        lock (waits)
        {
            Assert.Equal([25.0, 15.0, 5.0], waits.Select(w => w.UntilNextRequest.TotalSeconds));
            Assert.Equal([10.0, 10.0, 5.0], waits.Select(w => w.SleepingFor.TotalSeconds));
        }
    }

    [Fact]
    public async Task ManyConcurrentCallers_NeverExceedTheLimit()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((5, 10)), time);
        var stamps = new List<DateTimeOffset>();
        var tasks = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            await limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct);
            lock (stamps)
            {
                stamps.Add(time.GetUtcNow());
            }
        }, Ct)).ToArray();
        var all = Task.WhenAll(tasks);
        // The fake clock only advances once the recorded stamps have settled: a continuation that is scheduled late must not
        // stamp a request with a later fake time than the one it was granted at (that made the window check flaky under load).
        var settledPolls = 0;
        var lastCount = -1;
        for (var i = 0; i < 4000 && !all.IsCompleted; i++)
        {
            await Task.Delay(5, Ct);
            int count;
            lock (stamps)
            {
                count = stamps.Count;
            }

            settledPolls = count == lastCount ? settledPolls + 1 : 0;
            lastCount = count;
            if (settledPolls >= 4)
            {
                settledPolls = 0;
                time.Advance(TimeSpan.FromSeconds(1));
            }
        }

        await Immediate(all);
        Assert.Equal(20, stamps.Count);
        foreach (var s in stamps)
        {
            Assert.True(stamps.Count(o => o > s - TimeSpan.FromSeconds(10) && o <= s) <= 5, "more than 5 requests in a 10 s window");
        }
    }

    [Fact]
    public async Task BlockFor_RetryAfter_DelaysEveryone()
    {
        var time = NewTime();
        var limiter = new SlidingWindowRateLimiter(Rules((10, 10)), time);
        limiter.BlockFor("k", TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30), limiter.GetCurrentWait("k"));
        Assert.Equal(TimeSpan.Zero, limiter.GetCurrentWait("other"));
        time.Advance(TimeSpan.FromSeconds(30));
        await Immediate(limiter.AcquireAsync("k", new RateLimitAcquireOptions(), Ct));
    }

    [Fact]
    public void InvalidRules_AreRejected()
    {
        var time = NewTime();
        Assert.Throws<ArgumentException>(() => new SlidingWindowRateLimiter(Rules((10, 10), (5, 3600)), time));
        Assert.Throws<ArgumentException>(() => new SlidingWindowRateLimiter(Rules((10, 10), (20, 10)), time));
        Assert.Throws<ArgumentException>(() => new SlidingWindowRateLimiter(Rules((0, 10)), time));
        Assert.Throws<ArgumentException>(() => new SlidingWindowRateLimiter(Rules((1, 0)), time));
        Assert.Equal(2, new SlidingWindowRateLimiter(Rules((1, 10), (100, 3600)), time).Rules.Count);
    }

    [Fact]
    public void Registry_OneSharedLimiterPerSourceAndKey()
    {
        var registry = new RateLimiterRegistry(NewTime());
        var rules = Rules((10, 10), (200, 3600));
        var a = registry.GetLimiter("comicvine", SourceUrls.KeyFingerprint("key-a"), rules);
        Assert.Same(a, registry.GetLimiter("comicvine", SourceUrls.KeyFingerprint("key-a"), Rules((10, 10), (200, 3600)))); // all sessions share it
        Assert.NotSame(a, registry.GetLimiter("comicvine", SourceUrls.KeyFingerprint("key-b"), rules));
        Assert.NotSame(a, registry.GetLimiter("other", SourceUrls.KeyFingerprint("key-a"), rules));
    }

    [Fact]
    public async Task Registry_SharedLimiter_CountsRequestsOfAllSessions()
    {
        var registry = new RateLimiterRegistry(NewTime());
        var rules = Rules((1, 10));
        await registry.GetLimiter("cv", "fp", rules).AcquireAsync("cv", new RateLimitAcquireOptions(), Ct); // session 1
        Assert.Equal(TimeSpan.FromSeconds(10), registry.GetLimiter("cv", "fp", rules).GetCurrentWait("cv")); // session 2 sees it
        Assert.Equal(TimeSpan.Zero, registry.GetLimiter("cv", "fp-other", rules).GetCurrentWait("cv")); // another key does not
    }

    [Fact]
    public async Task Registry_ChangedRules_AreReplaced_ButRecordedRequestsKept()
    {
        var registry = new RateLimiterRegistry(NewTime());
        var limiter = registry.GetLimiter("cv", "fp", Rules((1, 10)));
        await limiter.AcquireAsync("cv", new RateLimitAcquireOptions(), Ct);
        var same = registry.GetLimiter("cv", "fp", Rules((1, 10), (100, 3600)));
        Assert.Same(limiter, same);
        Assert.Equal(2, same.Rules.Count);
        Assert.Equal(TimeSpan.FromSeconds(10), same.GetCurrentWait("cv"));
        Assert.Throws<ArgumentException>(() => registry.GetLimiter("cv", "fp", Rules((5, 10), (2, 100))));
        Assert.Equal(2, registry.GetLimiter("cv", "fp", Rules((1, 10), (100, 3600))).Rules.Count); // unchanged by the invalid call
    }

    [Fact]
    public async Task Registry_IsThreadSafe()
    {
        var registry = new RateLimiterRegistry(NewTime());
        var rules = Rules((1, 10));
        var limiters = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => registry.GetLimiter("cv", "fp", rules), Ct)));
        Assert.Single(limiters.Distinct());
    }

    [Fact]
    public void KeyFingerprint_NeverContainsTheKey_AndIsStable()
    {
        const string key = "27431e6787042105bd3e47e169a624521f89f3a4";
        var fp = SourceUrls.KeyFingerprint(key);
        Assert.DoesNotContain(key[..8], fp, StringComparison.Ordinal);
        Assert.Equal(fp, SourceUrls.KeyFingerprint("  " + key + "\n"));
        Assert.NotEqual(fp, SourceUrls.KeyFingerprint("other"));
        Assert.Equal("nokey", SourceUrls.KeyFingerprint(null));
    }
}
