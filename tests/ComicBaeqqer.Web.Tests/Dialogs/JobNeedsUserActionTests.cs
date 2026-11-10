using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Job state "Benutzeraktion nötig" (plan 15 15.1): the pure rule.</summary>
public sealed class JobStateRulesTests
{
    private static FileResult R(OperationStatus status) => new("x", status);

    [Fact]
    public void OnlyReviewsGiveNeedsUserAction() =>
        Assert.Equal(JobState.NeedsUserAction, JobStateRules.Compute(BatchOutcome.CompletedWithErrors, [R(OperationStatus.Success), R(OperationStatus.MultipleMatches), R(OperationStatus.LowConfidence)]));

    [Fact]
    public void ReviewsPlusARealFailureStayCompletedWithErrors() =>
        Assert.Equal(JobState.CompletedWithErrors, JobStateRules.Compute(BatchOutcome.CompletedWithErrors, [R(OperationStatus.MultipleMatches), R(OperationStatus.WriteFailed)]));

    [Fact]
    public void ReviewsPlusNoMatchStayCompletedWithErrors() =>
        Assert.Equal(JobState.CompletedWithErrors, JobStateRules.Compute(BatchOutcome.CompletedWithErrors, [R(OperationStatus.MultipleMatches), R(OperationStatus.NoMatch)]));

    [Fact]
    public void AllResolvedIsSucceededAndSkippedCountsAsResolved() =>
        Assert.Equal(JobState.Succeeded, JobStateRules.Compute(BatchOutcome.CompletedWithErrors, [R(OperationStatus.Success), R(OperationStatus.Skipped)]));

    [Fact]
    public void SucceededOutcomeStaysSucceeded() =>
        Assert.Equal(JobState.Succeeded, JobStateRules.Compute(BatchOutcome.Succeeded, [R(OperationStatus.Success)]));

    [Theory]
    [InlineData(BatchOutcome.Cancelled, JobState.Cancelled)]
    [InlineData(BatchOutcome.Failed, JobState.Failed)]
    public void CancelledAndFailedAreNeverChanged(BatchOutcome outcome, JobState expected) =>
        Assert.Equal(expected, JobStateRules.Compute(outcome, [R(OperationStatus.MultipleMatches)]));

    [Fact]
    public void NeedsUserActionIsAFinishedState() =>
        Assert.True(new JobSnapshot { Id = Guid.NewGuid(), Title = "t", Kind = BatchKind.AutoTag, State = JobState.NeedsUserAction }.IsFinished);
}

/// <summary>Job state after a manual review (plan 15 15.1): <see cref="JobService.UpdateResultsAsync"/>.</summary>
public sealed class JobUpdateResultsTests : IAsyncDisposable
{
    private readonly IProjectStore _projects = Substitute.For<IProjectStore>();
    private readonly IFileAccessPolicy _policy = Substitute.For<IFileAccessPolicy>();
    private readonly JobService _jobs;

    public JobUpdateResultsTests()
    {
        _policy.ToLocation(Arg.Any<string>()).Returns(call => new FileLocation("Root", Path.GetFileName(call.ArgAt<string>(0))));
        _jobs = new JobService(_projects, _policy, TimeProvider.System, NullLogger<JobService>.Instance);
        _jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.StopAsync(CancellationToken.None);
        _jobs.Dispose();
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private async Task<JobSnapshot> RunAsync(IReadOnlyList<FileResult> files, Guid? project = null)
    {
        var snapshot = _jobs.Enqueue(new JobRequest
        {
            Title = "Auto-Tag",
            Kind = BatchKind.AutoTag,
            Paths = [.. files.Select(f => f.Path)],
            Run = (_, _, _) => Task.FromResult(new BatchResult
            {
                Kind = BatchKind.AutoTag,
                Files = files,
                Outcome = files.All(f => f.Status == OperationStatus.Success) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
            }),
            ProjectId = project,
        });
        for (var i = 0; i < 400; i++)
        {
            if (_jobs.Get(snapshot.Id) is { IsFinished: true } job)
            {
                return job;
            }

            await Task.Delay(25, Ct);
        }

        throw new TimeoutException("Job did not finish");
    }

    private static FileResult Review(string path) => new AutoTagFileResult(path, OperationStatus.MultipleMatches, "several");

    [Fact]
    public async Task AJobWithOnlyReviewsEndsAsNeedsUserAction()
    {
        var job = await RunAsync([FileResult.Ok("a.cbz"), Review("b.cbz")]);

        Assert.Equal(JobState.NeedsUserAction, job.State);
        Assert.True(job.IsFinished);
    }

    [Fact]
    public async Task AJobWithReviewsAndFailuresStaysCompletedWithErrors()
    {
        var job = await RunAsync([Review("b.cbz"), FileResult.Fail("c.cbz", OperationStatus.WriteFailed, "no")]);

        Assert.Equal(JobState.CompletedWithErrors, job.State);
    }

    [Fact]
    public async Task ResolvingEveryOpenFileGivesSucceeded()
    {
        var job = await RunAsync([FileResult.Ok("a.cbz"), Review("b.cbz"), Review("c.cbz")]);
        var published = new List<JobSnapshot>();
        using var subscription = _jobs.Subscribe(published.Add);

        var updated = await _jobs.UpdateResultsAsync(job.Id, [FileResult.Ok("b.cbz"), new FileResult("c.cbz", OperationStatus.Skipped, "Bei der Auswahl übersprungen.")], Ct);

        Assert.Equal(JobState.Succeeded, updated!.State);
        Assert.Equal(BatchOutcome.Succeeded, updated.Result!.Outcome);
        Assert.Equal(OperationStatus.Skipped, updated.Results.Single(r => r.Path == "c.cbz").Status);
        Assert.Equal(JobState.Succeeded, _jobs.Get(job.Id)!.State);
        Assert.Equal(JobState.Succeeded, published.Single().State);
    }

    [Fact]
    public async Task ResolvingOnlyPartOfTheOpenFilesKeepsNeedsUserActionWithTheRest()
    {
        var job = await RunAsync([Review("a.cbz"), Review("b.cbz"), Review("c.cbz")]);

        var updated = await _jobs.UpdateResultsAsync(job.Id, [FileResult.Ok("a.cbz")], Ct);

        Assert.Equal(JobState.NeedsUserAction, updated!.State);
        Assert.Equal(2, JobStateRules.OpenReviews(updated.Result!.Files));
        Assert.Equal(3, updated.Results.Count);
    }

    [Fact]
    public async Task SkippedFilesCountAsResolvedButAppearInTheSummary()
    {
        var job = await RunAsync([Review("a.cbz"), Review("b.cbz")]);

        var updated = await _jobs.UpdateResultsAsync(job.Id, [FileResult.Ok("a.cbz"), new FileResult("b.cbz", OperationStatus.Skipped)], Ct);

        Assert.Equal(JobState.Succeeded, updated!.State);
        Assert.Equal("1 Erfolgreich, 1 Übersprungen", ComicBaeqqer.Web.Components.Jobs.JobsText.Summary(updated.Results));
    }

    [Fact]
    public async Task ResolvingTheReviewsDoesNotHideARealFailure()
    {
        var job = await RunAsync([Review("a.cbz"), FileResult.Fail("b.cbz", OperationStatus.WriteFailed, "no")]);

        var updated = await _jobs.UpdateResultsAsync(job.Id, [FileResult.Ok("a.cbz")], Ct);

        Assert.Equal(JobState.CompletedWithErrors, updated!.State);
    }

    [Fact]
    public async Task UnknownOrRunningJobsAreRejected()
    {
        Assert.Null(await _jobs.UpdateResultsAsync(Guid.NewGuid(), [FileResult.Ok("a.cbz")], Ct));
    }

    [Fact]
    public async Task ProjectItemStatusIsUpdatedWithTheReviewResults()
    {
        var projectId = Guid.NewGuid();
        var job = await RunAsync([Review("a.cbz")], projectId);
        _projects.ClearReceivedCalls();

        await _jobs.UpdateResultsAsync(job.Id, [FileResult.Ok("a.cbz") with { NewPath = "/x/renamed.cbz" }], Ct);

        await _projects.Received(1).UpdateStatusesAsync(projectId,
            Arg.Is<IReadOnlyList<(FileLocation File, FileResult Result)>>(l => l.Count == 1 && l[0].File.RelativePath == "renamed.cbz" && l[0].Result.Status == OperationStatus.Success), Arg.Any<CancellationToken>());
    }
}
