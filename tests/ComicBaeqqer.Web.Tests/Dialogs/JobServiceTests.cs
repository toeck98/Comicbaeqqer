using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Minimal job runner used by the auto-tag flow: queue, progress, per-file results, cancel, retry, project status.</summary>
public sealed class JobServiceTests : IAsyncDisposable
{
    private readonly IProjectStore _projects = Substitute.For<IProjectStore>();
    private readonly IFileAccessPolicy _policy = Substitute.For<IFileAccessPolicy>();
    private readonly JobService _jobs;

    public JobServiceTests()
    {
        _jobs = new JobService(_projects, _policy, TimeProvider.System, NullLogger<JobService>.Instance);
        _jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.StopAsync(CancellationToken.None);
        _jobs.Dispose();
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static JobRequest Request(Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> run, IReadOnlyList<string>? paths = null, Guid? project = null) => new()
    {
        Title = "Test",
        Kind = BatchKind.AutoTag,
        Paths = paths ?? ["a.cbz", "b.cbz"],
        Run = run,
        ProjectId = project,
    };

    private static BatchResult Result(params FileResult[] files) => new()
    {
        Kind = BatchKind.AutoTag,
        Files = files,
        Outcome = files.All(f => f.Status == OperationStatus.Success) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
    };

    private async Task<JobSnapshot> WaitFinishedAsync(Guid id)
    {
        for (var i = 0; i < 400; i++)
        {
            if (_jobs.Get(id) is { IsFinished: true } job)
            {
                return job;
            }

            await Task.Delay(25, Ct);
        }

        throw new TimeoutException("Job did not finish");
    }

    [Fact]
    public async Task RunsTheJobReportsProgressAndKeepsPerFileResults()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<JobSnapshot>();
        var succeededNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _jobs.Subscribe(s =>
        {
            seen.Enqueue(s);
            if (s.State == JobState.Succeeded)
            {
                succeededNotified.TrySetResult();
            }
        });
        var snapshot = _jobs.Enqueue(Request((paths, progress, _) =>
        {
            var results = new List<FileResult>();
            for (var i = 0; i < paths.Count; i++)
            {
                progress.Report(new BatchProgress { Index = i + 1, Total = paths.Count, CurrentPath = paths[i], LogLine = $"Auto-Tagging {i + 1} of {paths.Count}: {paths[i]}" });
                var file = FileResult.Ok(paths[i]);
                results.Add(file);
                progress.Report(new BatchProgress { Index = i + 1, Total = paths.Count, CurrentPath = paths[i], Completed = file });
            }

            return Task.FromResult(Result([.. results]));
        }));

        Assert.Equal(JobState.Queued, snapshot.State);
        var done = await WaitFinishedAsync(snapshot.Id);
        await succeededNotified.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(JobState.Succeeded, done.State);
        Assert.Equal(2, done.Done);
        Assert.Equal(2, done.Total);
        Assert.Equal(["a.cbz", "b.cbz"], done.Results.Select(r => r.Path));
        Assert.Contains("Auto-Tagging 1 of 2: a.cbz", done.Log);
        Assert.NotNull(done.StartedUtc);
        Assert.NotNull(done.FinishedUtc);
        Assert.Contains(seen, s => s.State == JobState.Running);
        Assert.Contains(seen, s => s.State == JobState.Succeeded);
    }

    [Fact]
    public async Task FailingRunMarksTheJobFailedWithTheReason()
    {
        var snapshot = _jobs.Enqueue(Request((_, _, _) => throw new InvalidOperationException("boom")));
        var done = await WaitFinishedAsync(snapshot.Id);
        Assert.Equal(JobState.Failed, done.State);
        Assert.Equal("boom", done.Message);
    }

    [Fact]
    public async Task OneBrokenResultGivesCompletedWithErrorsAndRetryUsesOnlyTheFailedPaths()
    {
        var calls = new List<IReadOnlyList<string>>();
        var snapshot = _jobs.Enqueue(Request((paths, _, _) =>
        {
            calls.Add(paths);
            return Task.FromResult(Result(FileResult.Ok("a.cbz"), FileResult.Fail("b.cbz", OperationStatus.WriteFailed, "no")));
        }));
        var done = await WaitFinishedAsync(snapshot.Id);
        Assert.Equal(JobState.CompletedWithErrors, done.State);

        var retry = _jobs.RetryFailed(snapshot.Id);
        Assert.NotNull(retry);
        await WaitFinishedAsync(retry!.Id);
        Assert.Equal(["b.cbz"], calls[1]);
        Assert.NotEqual(snapshot.Id, retry.Id);
    }

    [Fact]
    public async Task RetryWithoutFailuresReturnsNull()
    {
        var snapshot = _jobs.Enqueue(Request((_, _, _) => Task.FromResult(Result(FileResult.Ok("a.cbz")))));
        await WaitFinishedAsync(snapshot.Id);
        Assert.Null(_jobs.RetryFailed(snapshot.Id));
        Assert.Null(_jobs.RetryFailed(Guid.NewGuid()));
    }

    [Fact]
    public async Task CancelStopsARunningJobCooperatively()
    {
        var started = new TaskCompletionSource();
        var snapshot = _jobs.Enqueue(Request(async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Result();
        }));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(_jobs.Cancel(snapshot.Id));
        Assert.Equal(JobState.Cancelling, _jobs.Get(snapshot.Id)!.State);
        var done = await WaitFinishedAsync(snapshot.Id);
        Assert.Equal(JobState.Cancelled, done.State);
        Assert.False(_jobs.Cancel(snapshot.Id)); // finished
    }

    [Fact]
    public async Task QueuedJobsRunOneAtATimeAndAQueuedJobCanBeCancelled()
    {
        var gate = new TaskCompletionSource();
        var second = false;
        var first = _jobs.Enqueue(Request(async (_, _, _) =>
        {
            await gate.Task;
            return Result(FileResult.Ok("a.cbz"));
        }));
        var queued = _jobs.Enqueue(Request((_, _, _) =>
        {
            second = true;
            return Task.FromResult(Result());
        }));
        var cancelledQueued = _jobs.Enqueue(Request((_, _, _) => throw new InvalidOperationException("must not run")));

        Assert.True(_jobs.Cancel(cancelledQueued.Id));
        Assert.Equal(JobState.Cancelled, _jobs.Get(cancelledQueued.Id)!.State);
        Assert.False(second);
        gate.SetResult();
        await WaitFinishedAsync(first.Id);
        await WaitFinishedAsync(queued.Id);

        Assert.True(second);
        Assert.Equal(JobState.Cancelled, _jobs.Get(cancelledQueued.Id)!.State);
        Assert.Equal(3, _jobs.GetJobs().Count);
    }

    [Fact]
    public async Task RateLimitWaitIsVisibleInTheSnapshot()
    {
        var waiting = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var snapshot = _jobs.Enqueue(Request(async (paths, progress, _) =>
        {
            progress.Report(new BatchProgress { Index = 1, Total = 1, CurrentPath = paths[0], RateLimit = new RateLimitWait(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), "comicvine") });
            waiting.SetResult();
            await release.Task;
            return Result();
        }));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(30, _jobs.Get(snapshot.Id)!.RateLimit!.Value.SleepingFor.TotalSeconds);
        release.SetResult();
        Assert.Null((await WaitFinishedAsync(snapshot.Id)).RateLimit);
    }

    [Fact]
    public async Task ProjectJobsWriteThePerFileStatusToTheProject()
    {
        var projectId = Guid.NewGuid();
        _policy.ToLocation(Arg.Any<string>()).Returns(call => new FileLocation("Root", Path.GetFileName(call.ArgAt<string>(0))));
        var snapshot = _jobs.Enqueue(Request((paths, progress, _) =>
        {
            var file = FileResult.Ok("/x/a.cbz") with { NewPath = "/x/renamed.cbz" };
            progress.Report(new BatchProgress { Index = 1, Total = 2, CurrentPath = paths[0], Completed = file });
            return Task.FromResult(Result(file));
        }, project: projectId));
        await WaitFinishedAsync(snapshot.Id);

        await _projects.Received(1).UpdateStatusesAsync(projectId,
            Arg.Is<IReadOnlyList<(FileLocation File, FileResult Result)>>(l => l.Count == 1 && l[0].File.RelativePath == "renamed.cbz"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProjectStatusFailureDoesNotSpoilTheJobResult()
    {
        _policy.ToLocation(Arg.Any<string>()).Returns(new FileLocation("Root", "a.cbz"));
        _projects.UpdateStatusesAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyList<(FileLocation, FileResult)>>(), Arg.Any<CancellationToken>()).Returns(_ => throw new NotImplementedException());
        var snapshot = _jobs.Enqueue(Request((paths, progress, _) =>
        {
            var file = FileResult.Ok("a.cbz");
            progress.Report(new BatchProgress { Index = 1, Total = 1, CurrentPath = paths[0], Completed = file });
            return Task.FromResult(Result(file));
        }, project: Guid.NewGuid()));
        Assert.Equal(JobState.Succeeded, (await WaitFinishedAsync(snapshot.Id)).State);
    }

    [Fact]
    public async Task RemoveOnlyRemovesFinishedJobs()
    {
        var gate = new TaskCompletionSource();
        var snapshot = _jobs.Enqueue(Request(async (_, _, _) =>
        {
            await gate.Task;
            return Result();
        }));
        Assert.False(_jobs.Remove(snapshot.Id));
        gate.SetResult();
        await WaitFinishedAsync(snapshot.Id);
        Assert.True(_jobs.Remove(snapshot.Id));
        Assert.Null(_jobs.Get(snapshot.Id));
        Assert.False(_jobs.Remove(snapshot.Id));
    }

    [Fact]
    public async Task UnsubscribedHandlersAreNotCalledAndFailingHandlersAreIsolated()
    {
        var count = 0;
        var subscription = _jobs.Subscribe(_ => count++);
        using var bad = _jobs.Subscribe(_ => throw new InvalidOperationException());
        subscription.Dispose();
        var snapshot = _jobs.Enqueue(Request((_, _, _) => Task.FromResult(Result())));
        Assert.Equal(JobState.Succeeded, (await WaitFinishedAsync(snapshot.Id)).State);
        Assert.Equal(0, count);
    }

    [Fact]
    public void EnqueueRejectsADuplicateJobId()
    {
        var id = Guid.NewGuid();
        var request = Request((_, _, _) => Task.FromResult(Result())) with { Id = id };
        _jobs.Enqueue(request);
        Assert.Throws<InvalidOperationException>(() => _jobs.Enqueue(request));
    }

    [Fact]
    public async Task ForegroundLaneRunsInParallelToABlockedBackgroundJob()
    {
        var gate = new TaskCompletionSource();
        var background = _jobs.Enqueue(Request(async (_, _, _) =>
        {
            await gate.Task;
            return Result(FileResult.Ok("a.cbz"));
        }));
        var foreground = _jobs.Enqueue(Request((_, _, _) => Task.FromResult(Result(FileResult.Ok("b.cbz")))) with { Lane = JobLane.Foreground });

        var done = await WaitFinishedAsync(foreground.Id);
        Assert.Equal(JobLane.Foreground, done.Lane);
        Assert.False(_jobs.Get(background.Id)!.IsFinished);
        Assert.Equal(JobLane.Background, _jobs.Get(background.Id)!.Lane);

        gate.SetResult();
        await WaitFinishedAsync(background.Id);
    }

    [Fact]
    public async Task EachLaneRunsItsJobsStrictlyInOrder()
    {
        var order = new List<string>();
        var gateF1 = new TaskCompletionSource();
        var gateB1 = new TaskCompletionSource();
        var f1Started = new TaskCompletionSource();
        var b1Started = new TaskCompletionSource();
        JobRequest Job(string name, TaskCompletionSource? started, TaskCompletionSource? gate, JobLane lane) => Request(async (_, _, _) =>
        {
            lock (order)
            {
                order.Add(name + " start");
            }

            started?.TrySetResult();
            if (gate is not null)
            {
                await gate.Task;
            }

            lock (order)
            {
                order.Add(name + " end");
            }

            return Result();
        }) with { Lane = lane };

        var f1 = _jobs.Enqueue(Job("f1", f1Started, gateF1, JobLane.Foreground));
        var f2 = _jobs.Enqueue(Job("f2", null, null, JobLane.Foreground));
        var b1 = _jobs.Enqueue(Job("b1", b1Started, gateB1, JobLane.Background));
        var b2 = _jobs.Enqueue(Job("b2", null, null, JobLane.Background));
        await f1Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await b1Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct); // both lanes are busy at the same time

        Assert.Equal(JobState.Queued, _jobs.Get(f2.Id)!.State);
        Assert.Equal(JobState.Queued, _jobs.Get(b2.Id)!.State);
        gateF1.SetResult();
        gateB1.SetResult();
        foreach (var id in new[] { f1.Id, f2.Id, b1.Id, b2.Id })
        {
            await WaitFinishedAsync(id);
        }

        lock (order)
        {
            Assert.True(order.IndexOf("f1 end") < order.IndexOf("f2 start"));
            Assert.True(order.IndexOf("b1 end") < order.IndexOf("b2 start"));
        }
    }

    [Fact]
    public async Task ForegroundWriteOnALockedFileWaitsOnlyForThatFile()
    {
        var locks = new PathLockProvider();
        var held = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var background = _jobs.Enqueue(Request(async (_, _, ct) =>
        {
            await using var _ = await locks.AcquireAsync("a.cbz", ct);
            held.SetResult();
            await release.Task;
            return Result(FileResult.Ok("a.cbz"));
        }));
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        BatchResult Write(string path) => Result(FileResult.Ok(path));
        JobRequest Foreground(string path) => Request(async (_, _, ct) =>
        {
            await using var _ = await locks.AcquireAsync(path, ct);
            return Write(path);
        }, [path]) with { Lane = JobLane.Foreground };

        // another file is written while the background job holds a.cbz
        var other = _jobs.Enqueue(Foreground("b.cbz"));
        Assert.Equal(JobState.Succeeded, (await WaitFinishedAsync(other.Id)).State);

        // the locked file waits until the background job lets go
        var locked = _jobs.Enqueue(Foreground("a.cbz"));
        await Task.Delay(50, Ct);
        Assert.False(_jobs.Get(locked.Id)!.IsFinished);
        release.SetResult();
        Assert.Equal(JobState.Succeeded, (await WaitFinishedAsync(locked.Id)).State);
        await WaitFinishedAsync(background.Id);
    }

    [Fact]
    public async Task BackgroundJobsRunWithBackgroundRateLimitPriorityAndForegroundJobsDoNot()
    {
        var seen = new Dictionary<JobLane, Online.RateLimiting.RateLimitPriority>();
        JobRequest Probe(JobLane lane) => Request((_, _, _) =>
        {
            lock (seen)
            {
                seen[lane] = Online.RateLimiting.RateLimitPriorityContext.Current;
            }

            return Task.FromResult(Result());
        }) with { Lane = lane };

        await WaitFinishedAsync(_jobs.Enqueue(Probe(JobLane.Background)).Id);
        await WaitFinishedAsync(_jobs.Enqueue(Probe(JobLane.Foreground)).Id);
        Assert.Equal(Online.RateLimiting.RateLimitPriority.Background, seen[JobLane.Background]);
        Assert.Equal(Online.RateLimiting.RateLimitPriority.Foreground, seen[JobLane.Foreground]);
    }
}
