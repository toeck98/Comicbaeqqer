#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these file system tests

using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Tests.FileSystem;

public sealed class PathLockProviderTests
{
    private static string P(string name) => Path.Combine(Path.GetTempPath(), "cbq-lock", name);

    [Fact]
    public async Task SecondAcquireWaitsUntilFirstIsReleased()
    {
        var locks = new PathLockProvider();
        var first = await locks.AcquireAsync(P("a.cbz"), CancellationToken.None);
        Assert.True(locks.IsLocked(P("a.cbz")));

        var second = locks.AcquireAsync(P("a.cbz"), CancellationToken.None).AsTask();
        await Task.Delay(100);
        Assert.False(second.IsCompleted);

        await first.DisposeAsync();
        await using var held = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(locks.IsLocked(P("a.cbz")));
    }

    [Fact]
    public async Task DifferentPathsDoNotBlockEachOther()
    {
        var locks = new PathLockProvider();
        await using var a = await locks.AcquireAsync(P("a.cbz"), CancellationToken.None);
        await using var b = await locks.AcquireAsync(P("b.cbz"), CancellationToken.None);
        Assert.True(locks.IsLocked(P("a.cbz")));
        Assert.True(locks.IsLocked(P("b.cbz")));
        Assert.False(locks.IsLocked(P("c.cbz")));
    }

    [Fact]
    public async Task TryAcquireTimesOutWhenHeldAndSucceedsWhenFree()
    {
        var locks = new PathLockProvider();
        var free = await locks.TryAcquireAsync(P("a.cbz"), TimeSpan.Zero, CancellationToken.None);
        Assert.NotNull(free);
        Assert.Null(await locks.TryAcquireAsync(P("a.cbz"), TimeSpan.FromMilliseconds(50), CancellationToken.None));
        await free.DisposeAsync();
        await using var again = await locks.TryAcquireAsync(P("a.cbz"), TimeSpan.FromMilliseconds(50), CancellationToken.None);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task CancellationWhileWaitingThrowsAndLeavesLockIntact()
    {
        var locks = new PathLockProvider();
        await using var held = await locks.AcquireAsync(P("a.cbz"), CancellationToken.None);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await locks.AcquireAsync(P("a.cbz"), cts.Token));
        Assert.True(locks.IsLocked(P("a.cbz")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await locks.TryAcquireAsync(P("a.cbz"), TimeSpan.FromSeconds(5), cts.Token));
    }

    [Fact]
    public async Task DoubleDisposeReleasesOnlyOnce()
    {
        var locks = new PathLockProvider();
        var first = await locks.AcquireAsync(P("a.cbz"), CancellationToken.None);
        await first.DisposeAsync();
        var second = await locks.AcquireAsync(P("a.cbz"), CancellationToken.None);
        await first.DisposeAsync(); // must not release the second holder's lock
        Assert.True(locks.IsLocked(P("a.cbz")));
        await second.DisposeAsync();
        Assert.False(locks.IsLocked(P("a.cbz")));
    }

    [Fact]
    public async Task KeysAreNormalizedAndCaseFollowsThePlatform()
    {
        var locks = new PathLockProvider();
        await using var held = await locks.AcquireAsync(P("x/../a.cbz"), CancellationToken.None);
        Assert.True(locks.IsLocked(P("a.cbz")));
        Assert.Equal(OperatingSystem.IsWindows(), locks.IsLocked(P("A.CBZ")));
    }

    [Fact]
    public async Task UnusedLocksAreReleased()
    {
        var locks = new PathLockProvider();
        for (var i = 0; i < 100; i++)
        {
            await using var l = await locks.AcquireAsync(P("f" + i), CancellationToken.None);
        }

        Assert.Equal(0, locks.EntryCount);
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public async Task ConcurrentWritersAreSerialized()
    {
        var locks = new PathLockProvider();
        var inside = 0;
        var maxInside = 0;
        var tasks = Enumerable.Range(0, 20).Select(async _ =>
        {
            for (var i = 0; i < 20; i++)
            {
                await using var l = await locks.AcquireAsync(P("shared.cbz"), CancellationToken.None);
                var now = Interlocked.Increment(ref inside);
                InterlockedMax(ref maxInside, now);
                await Task.Yield();
                Interlocked.Decrement(ref inside);
            }
        });
        await Task.WhenAll(tasks);
        Assert.Equal(1, maxInside);
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public async Task NullOrEmptyPathIsRejected()
    {
        var locks = new PathLockProvider();
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await locks.AcquireAsync("", CancellationToken.None));
        Assert.Throws<ArgumentNullException>(() => locks.IsLocked(null!));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
