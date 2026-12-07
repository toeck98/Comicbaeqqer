using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>The periodic check: only while <c>CheckForNewVersion</c> is on, at the start and every 24 hours, never fatal.</summary>
public sealed class UpdateCheckServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IUpdateService _updates = Substitute.For<IUpdateService>();
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly AppSettings _settings = new();
    private readonly FakeTimeProvider _clock = new();

    public UpdateCheckServiceTests()
    {
        _store.Current.Returns(_ => _settings);
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(UpdateCheckResult.Disabled));
    }

    private UpdateCheckService Create() => new(_updates, _store, _clock, NullLogger<UpdateCheckService>.Instance);

    private int Checks => _updates.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IUpdateService.CheckAsync));

    private async Task AdvanceUntilAsync(TimeSpan step, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the background service did not reach the expected state");
            _clock.Advance(step);
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task SwitchedOffNothingIsChecked()
    {
        _settings.General.CheckForNewVersion = false;

        Assert.False(await Create().RunOnceAsync(Ct));
        Assert.Equal(0, Checks);
    }

    [Fact]
    public async Task SwitchedOnTheCheckIsMade()
    {
        _settings.General.CheckForNewVersion = true;

        Assert.True(await Create().RunOnceAsync(Ct));
        Assert.Equal(1, Checks);
    }

    [Fact]
    public async Task AFailingCheckIsLoggedNotThrown()
    {
        _settings.General.CheckForNewVersion = true;
        _updates.CheckAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("bug"));

        Assert.True(await Create().RunOnceAsync(Ct));
    }

    [Fact]
    public async Task ErrorsAndUpdatesAreLoggedWithoutProblems()
    {
        _settings.General.CheckForNewVersion = true;
        var release = new ReleaseInfo("0.2.0", "v0.2.0", "x", null, false, "", "", [], null);
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(new UpdateCheckResult(false, null, false, null, "offline")),
            Task.FromResult(new UpdateCheckResult(true, release, true, null, null)),
            Task.FromResult(new UpdateCheckResult(false, release, false, null, null)));
        var service = Create();

        Assert.True(await service.RunOnceAsync(Ct));
        Assert.True(await service.RunOnceAsync(Ct));
        Assert.True(await service.RunOnceAsync(Ct));
        Assert.Equal(3, Checks);
    }

    [Fact]
    public async Task CancellationIsNotSwallowed()
    {
        _settings.General.CheckForNewVersion = true;
        _updates.CheckAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => Create().RunOnceAsync(Ct));
    }

    [Fact]
    public async Task ChecksAfterTheStartDelayAndThenEvery24Hours()
    {
        _settings.General.CheckForNewVersion = true;
        using var service = Create();
        await service.StartAsync(Ct);
        try
        {
            Assert.Equal(0, Checks); // not before the start delay

            await AdvanceUntilAsync(UpdateCheckService.StartupDelay, () => Checks >= 1);
            Assert.Equal(1, Checks);

            await AdvanceUntilAsync(UpdateCheckService.Interval, () => Checks >= 2);
            Assert.Equal(2, Checks);
        }
        finally
        {
            await service.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task WhileSwitchedOffTheSwitchIsLookedAtEveryHourAndTurningItOnIsPickedUp()
    {
        _settings.General.CheckForNewVersion = false;
        using var service = Create();
        await service.StartAsync(Ct);
        try
        {
            await AdvanceUntilAsync(UpdateCheckService.StartupDelay, () => _clock.GetUtcNow() >= _clock.Start + UpdateCheckService.StartupDelay);
            Assert.Equal(0, Checks);

            _settings.General.CheckForNewVersion = true;
            await AdvanceUntilAsync(UpdateCheckService.DisabledPoll, () => Checks >= 1);

            Assert.Equal(1, Checks);
        }
        finally
        {
            await service.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task StoppingTheHostEndsTheServiceCleanly()
    {
        _settings.General.CheckForNewVersion = true;
        using var service = Create();
        await service.StartAsync(Ct);

        await service.StopAsync(Ct);

        Assert.Equal(0, Checks);
    }
}
