using Bunit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Layout;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Maintenance mode of the job service (plan 16 16.3, step U4): both lanes stop, running jobs are awaited, then cancelled.</summary>
public sealed class JobServiceMaintenanceTests : IAsyncDisposable
{
    private readonly List<JobService> _services = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var service in _services)
        {
            service.ExitMaintenance();
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private JobService Start(TimeSpan? cancelGrace = null)
    {
        var jobs = new JobService(Substitute.For<IProjectStore>(), Substitute.For<IFileAccessPolicy>(), TimeProvider.System, NullLogger<JobService>.Instance)
        {
            CancelGrace = cancelGrace ?? TimeSpan.FromSeconds(5),
        };
        jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        _services.Add(jobs);
        return jobs;
    }

    private static BatchResult Done(BatchKind kind = BatchKind.AutoTag) => new()
    {
        Kind = kind,
        Files = [FileResult.Ok("a.cbz")],
        Outcome = BatchOutcome.Succeeded,
    };

    private static JobRequest Request(JobLane lane, Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run) => new()
    {
        Title = lane + " test",
        Kind = BatchKind.AutoTag,
        Paths = ["a.cbz"],
        Run = run,
        Lane = lane,
    };

    // a job that runs until the test releases it (ignores the cancellation token)
    private sealed class Gate
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        public bool Started => Volatile.Read(ref _started) == 1;

        public void Release() => _release.TrySetResult();

        public JobRequest Job(JobLane lane) => Request(lane, async (_, _, _) =>
        {
            Volatile.Write(ref _started, 1);
            await _release.Task;
            return Done();
        });
    }

    // a job that runs until it is cancelled
    private static JobRequest Cancellable(JobLane lane, Action? started = null) => Request(lane, async (_, _, ct) =>
    {
        started?.Invoke();
        await Task.Delay(Timeout.Infinite, ct);
        return Done();
    });

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 400; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25, Ct);
        }

        throw new TimeoutException("Condition was not reached");
    }

    [Theory]
    [InlineData(JobLane.Background)]
    [InlineData(JobLane.Foreground)]
    public async Task RejectsNewJobsOfBothLanesWhileInMaintenance(JobLane lane)
    {
        var jobs = Start();
        var entry = await jobs.EnterMaintenanceAsync("Update auf v0.2.0", TimeSpan.FromSeconds(5), Ct);
        var ran = false;

        var snapshot = jobs.Enqueue(Request(lane, (_, _, _) =>
        {
            ran = true;
            return Task.FromResult(Done());
        }));
        await Task.Delay(150, Ct);

        Assert.True(jobs.IsInMaintenance);
        Assert.Equal("Update auf v0.2.0", jobs.MaintenanceReason);
        Assert.True(entry.AllStopped);
        Assert.Equal(0, entry.WaitedForJobs);
        Assert.Equal(JobState.Failed, snapshot.State);
        Assert.True(snapshot.IsFinished);
        Assert.Contains("Wartungsmodus", snapshot.Message, StringComparison.Ordinal);
        Assert.Contains("Update auf v0.2.0", snapshot.Message, StringComparison.Ordinal);
        Assert.False(ran);
        Assert.Equal(JobState.Failed, jobs.Get(snapshot.Id)!.State); // visible in the list, as a failed job
    }

    [Fact]
    public async Task RejectedJobsNotifySubscribers()
    {
        var jobs = Start();
        await jobs.EnterMaintenanceAsync("Test", TimeSpan.Zero, Ct);
        var seen = new List<JobSnapshot>();
        using var subscription = jobs.Subscribe(seen.Add);

        var snapshot = jobs.Enqueue(Request(JobLane.Foreground, (_, _, _) => Task.FromResult(Done())));

        Assert.Contains(seen, s => s.Id == snapshot.Id && s.IsFinished);
    }

    [Fact]
    public async Task WaitsForRunningJobsOfBothLanesUntilTheyFinish()
    {
        var jobs = Start();
        var background = new Gate();
        var foreground = new Gate();
        var bg = jobs.Enqueue(background.Job(JobLane.Background));
        var fg = jobs.Enqueue(foreground.Job(JobLane.Foreground));
        await UntilAsync(() => background.Started && foreground.Started);

        var enter = jobs.EnterMaintenanceAsync("Update", TimeSpan.FromSeconds(30), Ct);
        await Task.Delay(200, Ct);
        Assert.False(enter.IsCompleted);
        Assert.True(jobs.IsInMaintenance);

        background.Release();
        await Task.Delay(100, Ct);
        Assert.False(enter.IsCompleted); // the foreground job still runs

        foreground.Release();
        var entry = await enter;

        Assert.Equal(2, entry.WaitedForJobs);
        Assert.Equal(0, entry.CancelledJobs);
        Assert.True(entry.AllStopped);
        Assert.Equal(JobState.Succeeded, jobs.Get(bg.Id)!.State);
        Assert.Equal(JobState.Succeeded, jobs.Get(fg.Id)!.State);
    }

    [Fact]
    public async Task CancelsJobsOfBothLanesAfterTheLimit()
    {
        var jobs = Start();
        var bgStarted = false;
        var fgStarted = false;
        var bg = jobs.Enqueue(Cancellable(JobLane.Background, () => bgStarted = true));
        var fg = jobs.Enqueue(Cancellable(JobLane.Foreground, () => fgStarted = true));
        await UntilAsync(() => bgStarted && fgStarted);

        var entry = await jobs.EnterMaintenanceAsync("Update", TimeSpan.FromMilliseconds(200), Ct);

        Assert.Equal(2, entry.WaitedForJobs);
        Assert.Equal(2, entry.CancelledJobs);
        Assert.Equal(0, entry.StillRunningJobs);
        Assert.True(entry.AllStopped);
        Assert.Equal(JobState.Cancelled, jobs.Get(bg.Id)!.State);
        Assert.Equal(JobState.Cancelled, jobs.Get(fg.Id)!.State);
    }

    [Fact]
    public async Task ReportsAJobThatDoesNotEndAfterCancelling()
    {
        var jobs = Start(TimeSpan.FromMilliseconds(150));
        var stuck = new Gate(); // ignores the cancellation token
        jobs.Enqueue(stuck.Job(JobLane.Background));
        await UntilAsync(() => stuck.Started);

        var entry = await jobs.EnterMaintenanceAsync("Update", TimeSpan.FromMilliseconds(100), Ct);

        Assert.Equal(1, entry.CancelledJobs);
        Assert.Equal(1, entry.StillRunningJobs);
        Assert.False(entry.AllStopped);
        Assert.True(jobs.IsInMaintenance); // the caller decides; the mode stays on until ExitMaintenance
        stuck.Release();
    }

    [Fact]
    public async Task QueuedJobsWaitForTheEndOfTheMaintenance()
    {
        var jobs = Start();
        var first = new Gate();
        var queuedRan = false;
        jobs.Enqueue(first.Job(JobLane.Background));
        var queued = jobs.Enqueue(Request(JobLane.Background, (_, _, _) =>
        {
            queuedRan = true;
            return Task.FromResult(Done());
        }));
        await UntilAsync(() => first.Started);

        var enter = jobs.EnterMaintenanceAsync("Update", TimeSpan.FromSeconds(30), Ct);
        first.Release();
        await enter;
        await Task.Delay(250, Ct);

        Assert.False(queuedRan);
        Assert.Equal(JobState.Queued, jobs.Get(queued.Id)!.State);

        jobs.ExitMaintenance();
        await UntilAsync(() => jobs.Get(queued.Id)!.IsFinished);

        Assert.True(queuedRan);
        Assert.Equal(JobState.Succeeded, jobs.Get(queued.Id)!.State);
    }

    [Theory]
    [InlineData(JobLane.Background)]
    [InlineData(JobLane.Foreground)]
    public async Task AcceptsJobsAgainAfterExitMaintenance(JobLane lane)
    {
        var jobs = Start();
        var changes = 0;
        jobs.MaintenanceChanged += (_, _) => Interlocked.Increment(ref changes);
        await jobs.EnterMaintenanceAsync("Update", TimeSpan.Zero, Ct);

        jobs.ExitMaintenance();
        var snapshot = jobs.Enqueue(Request(lane, (_, _, _) => Task.FromResult(Done())));
        await UntilAsync(() => jobs.Get(snapshot.Id)!.IsFinished);

        Assert.False(jobs.IsInMaintenance);
        Assert.Null(jobs.MaintenanceReason);
        Assert.Equal(JobState.Succeeded, jobs.Get(snapshot.Id)!.State);
        Assert.Equal(2, changes); // on and off
    }

    [Fact]
    public void ExitMaintenanceWhenNotInMaintenanceDoesNothing()
    {
        var jobs = Start();
        var changes = 0;
        jobs.MaintenanceChanged += (_, _) => changes++;

        jobs.ExitMaintenance();

        Assert.False(jobs.IsInMaintenance);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task EnteringTwiceIsRefused()
    {
        var jobs = Start();
        await jobs.EnterMaintenanceAsync("Update", TimeSpan.Zero, Ct);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.EnterMaintenanceAsync("Rollback", TimeSpan.Zero, Ct));

        Assert.Contains("bereits", ex.Message, StringComparison.Ordinal);
        Assert.Equal("Update", jobs.MaintenanceReason);
    }

    [Fact]
    public async Task CancellingTheWaitEndsTheMaintenance()
    {
        var jobs = Start();
        var running = new Gate();
        jobs.Enqueue(running.Job(JobLane.Background));
        await UntilAsync(() => running.Started);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var enter = jobs.EnterMaintenanceAsync("Update", TimeSpan.FromSeconds(30), cts.Token);
        await UntilAsync(() => jobs.IsInMaintenance);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => enter);
        Assert.False(jobs.IsInMaintenance); // aborted update: the service takes jobs again
        running.Release();
    }

    [Fact]
    public async Task UsesTwoMinutesAsTheDefaultLimit()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), IJobService.DefaultDrainTimeout);
        var jobs = Start();

        var entry = await jobs.EnterMaintenanceAsync("Update", cancellationToken: Ct); // nothing runs: returns at once

        Assert.True(entry.AllStopped);
    }

    [Fact]
    public async Task RequiresAReason()
    {
        var jobs = Start();

        await Assert.ThrowsAsync<ArgumentException>(() => jobs.EnterMaintenanceAsync(" ", TimeSpan.Zero, Ct));
    }
}

/// <summary>The maintenance hint in the layout (plan 16 16.3, step U4).</summary>
public sealed class MaintenanceBannerTests : BunitContext
{
    private readonly IJobService _jobs = Substitute.For<IJobService>();

    public MaintenanceBannerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
    }

    [Fact]
    public void IsHiddenOutsideTheMaintenance()
    {
        _jobs.IsInMaintenance.Returns(false);
        Services.AddSingleton(_jobs);

        var cut = Render<MaintenanceBanner>();

        Assert.Empty(cut.FindAll("[data-testid=maintenance-banner]"));
    }

    [Fact]
    public void ShowsTheReasonAndDisappearsWhenTheMaintenanceEnds()
    {
        _jobs.IsInMaintenance.Returns(true);
        _jobs.MaintenanceReason.Returns("Update auf v0.2.0");
        Services.AddSingleton(_jobs);
        var cut = Render<MaintenanceBanner>();

        var banner = cut.Find("[data-testid=maintenance-banner]");
        Assert.Contains("Update auf v0.2.0", banner.TextContent, StringComparison.Ordinal);
        Assert.Contains("Neue Aufträge", banner.TextContent, StringComparison.Ordinal);

        _jobs.IsInMaintenance.Returns(false);
        _jobs.MaintenanceReason.Returns((string?)null);
        _jobs.MaintenanceChanged += Raise.Event<EventHandler>(_jobs, EventArgs.Empty);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=maintenance-banner]")));
    }

    [Fact]
    public void AppearsWhenTheMaintenanceStartsWhileShown()
    {
        _jobs.IsInMaintenance.Returns(false);
        Services.AddSingleton(_jobs);
        var cut = Render<MaintenanceBanner>();

        _jobs.IsInMaintenance.Returns(true);
        _jobs.MaintenanceReason.Returns("Rollback");
        _jobs.MaintenanceChanged += Raise.Event<EventHandler>(_jobs, EventArgs.Empty);

        cut.WaitForAssertion(() => Assert.Contains("Rollback", cut.Find("[data-testid=maintenance-banner]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void RendersNothingWithoutAJobService()
    {
        var cut = Render<MaintenanceBanner>();

        Assert.Empty(cut.FindAll("[data-testid=maintenance-banner]"));
    }
}
