using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Maintenance;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Online.Tests.Integration;

/// <summary>OnlineCacheMaintenanceService (spec 05 §5.9, §8.4).</summary>
public sealed class MaintenanceServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (OnlineCacheMaintenanceService Service, IOnlineCache Cache, IImageCache Images, FakeTimeProvider Time) Create()
    {
        var cache = Substitute.For<IOnlineCache>();
        var images = Substitute.For<IImageCache>();
        var time = new FakeTimeProvider();
        return (new OnlineCacheMaintenanceService(cache, images, time, NullLogger<OnlineCacheMaintenanceService>.Instance), cache, images, time);
    }

    [Fact]
    public async Task RunOnce_ExpiresMetadata_AndEvictsImages()
    {
        var (service, cache, images, _) = Create();
        cache.ExpireAsync(Arg.Any<CancellationToken>()).Returns(3);
        images.EvictAsync(Arg.Any<CancellationToken>()).Returns(2);
        await service.RunOnceAsync(Ct);
        await cache.Received(1).ExpireAsync(Arg.Any<CancellationToken>());
        await images.Received(1).EvictAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_FailureOfOneStep_DoesNotSkipTheOther_AndDoesNotThrow()
    {
        var (service, cache, images, _) = Create();
        cache.ExpireAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("db locked"));
        await service.RunOnceAsync(Ct);
        await images.Received(1).EvictAsync(Arg.Any<CancellationToken>());

        var (service2, cache2, images2, _) = Create();
        images2.EvictAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("disk"));
        await service2.RunOnceAsync(Ct);
        await cache2.Received(1).ExpireAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_Cancellation_Propagates()
    {
        var (service, cache, _, _) = Create();
        cache.ExpireAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunOnceAsync(Ct));
    }

    [Fact]
    public async Task HostedService_RunsHourly_AndSurvivesFailures()
    {
        var (service, cache, _, time) = Create();
        var calls = 0;
        cache.ExpireAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("first pass fails");
            }

            return Task.FromResult(0);
        });
        await service.StartAsync(Ct);
        await Task.Delay(50, Ct);
        Assert.Equal(0, Volatile.Read(ref calls));
        time.Advance(TimeSpan.FromHours(1));
        await WaitFor(() => Volatile.Read(ref calls) >= 1);
        time.Advance(TimeSpan.FromHours(1));
        await WaitFor(() => Volatile.Read(ref calls) >= 2);
        await service.StopAsync(Ct);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25, Ct);
        }

        Assert.True(condition());
    }
}
