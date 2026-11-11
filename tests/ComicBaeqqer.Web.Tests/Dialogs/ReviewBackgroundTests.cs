#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Sorting;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

// Plan 15 15.3 (package J2): the choices of the auto-tag review dialog are written by the foreground lane, the follow-up steps of the
// original run run for them under the original job id, and the original job changes its state only when the writes are done.
public sealed class ReviewBackgroundTests : IAsyncDisposable
{
    private const string Down = "/srv/down";
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly ITaggingService _tagging = Substitute.For<ITaggingService>();
    private readonly IFolderSortService _sorting = Substitute.For<IFolderSortService>();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly AppSettings _appSettings = new();
    private readonly JobService _jobs = new(Substitute.For<IProjectStore>(), Substitute.For<IFileAccessPolicy>(), TimeProvider.System, NullLogger<JobService>.Instance);
    private readonly WorkspaceActions _actions;
    private readonly List<Guid?> _tagJobIds = [];
    private readonly List<Guid?> _sortJobIds = [];

    public ReviewBackgroundTests()
    {
        _jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        _settings.Current.Returns(_appSettings);
        _workspace.CreateContext(Arg.Any<bool>(), Arg.Any<ConversionConfirmResult?>()).Returns(_ => TaggingContext.FromSettings(_appSettings));
        var services = new ServiceCollection()
            .AddSingleton(_tagging)
            .AddSingleton(_settings)
            .AddSingleton(_sorting)
            .BuildServiceProvider();
        _actions = new WorkspaceActions(_workspace, _jobs, _dialogs, _ui, services);

        // the sort step moves every file into Saga/ below the download folder
        _sorting.SortAfterTaggingAsync(default!, default!, default, default, default).ReturnsForAnyArgs(call =>
        {
            _sortJobIds.Add(call.ArgAt<Guid?>(2));
            var input = call.Arg<BatchResult>();
            var files = input.Files.Select(f => f with { NewPath = Down + "/Saga/" + Path.GetFileName(f.Path) }).ToList();
            return Task.FromResult(new FolderSortAfterTagResult(input with { Files = files }, files.Count, 0, 0, [], call.ArgAt<Guid?>(2)));
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.StopAsync(CancellationToken.None);
        _jobs.Dispose();
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static AutoTagFileResult Review(string name) => new(Down + "/" + name, OperationStatus.MultipleMatches, "several") { SourceId = "comicvine" };

    private static AutoTagReviewChoice Choice(string name) => new(Review(name), new OnlineMatchRef("comicvine", "i1", "s1", "1"), false, false);

    // A finished auto-tag job with two files that need a decision and the follow-up settings of the run (sorting on).
    private async Task<JobSnapshot> OriginalJobAsync()
    {
        var context = TaggingContext.FromSettings(_appSettings);
        var request = new JobRequest
        {
            Title = "Auto-Tag (2 Dateien)",
            Kind = BatchKind.AutoTag,
            Paths = [Down + "/a.cbz", Down + "/b.cbz"],
            StartOptions = new AutoTagOptions(),
            FollowUp = new AutoTagFollowUp(context, null, new TagRenameOptions(), false, "", true),
            Run = (_, _, _) => Task.FromResult(new BatchResult
            {
                Kind = BatchKind.AutoTag,
                Files = [Review("a.cbz"), Review("b.cbz")],
                Outcome = BatchOutcome.CompletedWithErrors,
            }),
        };
        var snapshot = _jobs.Enqueue(request);
        return await WaitAsync(snapshot.Id, s => s.IsFinished);
    }

    private async Task<JobSnapshot> WaitAsync(Guid id, Func<JobSnapshot, bool> done)
    {
        var finished = new TaskCompletionSource<JobSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _jobs.Subscribe(s =>
        {
            if (s.Id == id && done(s))
            {
                finished.TrySetResult(s);
            }
        });
        if (_jobs.Get(id) is { } now && done(now))
        {
            return now;
        }

        return await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // Opens the "dialog": hands the request to the test and stays open until the test closes it.
    private (Task<AutoTagReviewRequest> Opened, TaskCompletionSource<AutoTagReviewResult?> Close) FakeDialog()
    {
        var opened = new TaskCompletionSource<AutoTagReviewRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = new TaskCompletionSource<AutoTagReviewResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ShowAutoTagReviewAsync(Arg.Do<AutoTagReviewRequest>(r => opened.TrySetResult(r))).Returns(_ => close.Task);
        return (opened.Task, close);
    }

    private void TaggingReturns(Func<string, Task<AutoTagFileResult>> result) =>
        _tagging.ApplyMatchAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(call =>
        {
            _tagJobIds.Add(ChangeLogContext.Current?.JobId);
            return result(call.Arg<string>());
        });

    [Fact]
    public async Task TheDialogDoesNotWaitForTheWriteAndTheJobChangesItsStateOnlyWhenTheWriteIsDone()
    {
        var original = await OriginalJobAsync();
        Assert.Equal(JobState.NeedsUserAction, original.State);
        var gate = new TaskCompletionSource();
        TaggingReturns(async path =>
        {
            await gate.Task;
            return new AutoTagFileResult(path, OperationStatus.Success);
        });
        var (opened, close) = FakeDialog();
        var review = _actions.ReviewAutoTagResultsAsync(original.Id);
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var write = request.Write!(Choice("a.cbz")); // returns at once, the write is queued in the foreground lane
        Assert.False(write.IsCompleted);
        var queued = _jobs.GetJobs().Single(j => j.Id != original.Id);
        Assert.Equal(JobLane.Foreground, queued.Lane);
        Assert.Equal(BatchKind.ApplyMatches, queued.Kind);
        Assert.Equal(JobState.NeedsUserAction, _jobs.Get(original.Id)!.State); // not before the write is done
        Assert.Equal(2, JobStateRules.OpenReviews(_jobs.Get(original.Id)!.Result!.Files));

        gate.SetResult();
        var written = await write.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(OperationStatus.Success, written.Status);
        var afterWrite = _jobs.Get(original.Id)!;
        Assert.Equal(JobState.NeedsUserAction, afterWrite.State); // b.cbz is still open
        Assert.Equal(1, JobStateRules.OpenReviews(afterWrite.Result!.Files));
        Assert.Equal(OperationStatus.Success, afterWrite.Result.Files.Single(f => f.Path.EndsWith("a.cbz", StringComparison.Ordinal)).Status);

        // the user skips the other file and closes the dialog: everything is resolved
        request.Skipped!(Down + "/b.cbz");
        close.SetResult(new AutoTagReviewResult([], [Down + "/b.cbz"]));
        await review.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(JobState.Succeeded, _jobs.Get(original.Id)!.State);
    }

    [Fact]
    public async Task FollowUpStepsRunForTheChosenFileUnderTheOriginalJobId()
    {
        var original = await OriginalJobAsync();
        TaggingReturns(path => Task.FromResult(new AutoTagFileResult(path, OperationStatus.Success)));
        var (opened, close) = FakeDialog();
        var review = _actions.ReviewAutoTagResultsAsync(original.Id);
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var written = await request.Write!(Choice("a.cbz")).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        // tags and the sorting step (one undo covers both) run under the id of the original job, not under the id of the foreground job
        Assert.Equal([(Guid?)original.Id], _tagJobIds);
        Assert.Equal([(Guid?)original.Id], _sortJobIds);
        Assert.Equal(Down + "/Saga/a.cbz", written.NewPath);
        var stored = _jobs.Get(original.Id)!.Result!.Files.Single(f => f.Path.EndsWith("a.cbz", StringComparison.Ordinal));
        Assert.Equal(Down + "/Saga/a.cbz", stored.NewPath); // the original job shows the final path

        close.SetResult(new AutoTagReviewResult([], []));
        await review.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task AFailedWriteLeavesTheFileOpenInTheOriginalJobAndShowsAnErrorToast()
    {
        var original = await OriginalJobAsync();
        TaggingReturns(path => Task.FromResult(new AutoTagFileResult(path, OperationStatus.WriteFailed, "disk full")));
        var (opened, close) = FakeDialog();
        var review = _actions.ReviewAutoTagResultsAsync(original.Id);
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var written = await request.Write!(Choice("a.cbz")).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(OperationStatus.WriteFailed, written.Status);
        Assert.Equal(2, JobStateRules.OpenReviews(_jobs.Get(original.Id)!.Result!.Files)); // nothing resolved
        var row = _jobs.GetJobs().Single(j => j.Id != original.Id);
        var finished = await WaitAsync(row.Id, s => s.IsFinished);
        Assert.Equal(JobState.CompletedWithErrors, finished.State); // the error is in the job row too
        await WaitUntilAsync(() => _ui.ReceivedCalls().Any(c => c.GetArguments().FirstOrDefault() is string m && m.Contains("a.cbz") && m.Contains("disk full")));

        close.SetResult(null);
        await review.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task WritesContinueAfterTheDialogWasClosedAndTheSummaryComesWhenTheLastOneIsDone()
    {
        var original = await OriginalJobAsync();
        var gate = new TaskCompletionSource();
        TaggingReturns(async path =>
        {
            await gate.Task;
            return new AutoTagFileResult(path, OperationStatus.Success);
        });
        var (opened, close) = FakeDialog();
        var review = _actions.ReviewAutoTagResultsAsync(original.Id);
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var write = request.Write!(Choice("a.cbz"));

        close.SetResult(new AutoTagReviewResult([], []));
        await review.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(write.IsCompleted);
        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("im Hintergrund")), NotificationLevel.Info);

        gate.SetResult();
        await write.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await WaitUntilAsync(() => _ui.ReceivedCalls().Any(c => c.GetArguments().FirstOrDefault() is string m && m.StartsWith("Tags in 1 Archiv", StringComparison.Ordinal)));
        Assert.Equal(1, JobStateRules.OpenReviews(_jobs.Get(original.Id)!.Result!.Files));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not reached");
            await Task.Delay(10, Ct);
        }
    }
}
