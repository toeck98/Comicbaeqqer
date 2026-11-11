using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Auto-tag review dialog (spec 09 §9; GD-19, GD-28, GD-29).</summary>
public sealed class AutoTagReviewDialogTests : DialogTestBase
{
    private static IssueResult Candidate(string seriesId, string issue, int year, bool cover = true)
    {
        var md = Issue("i" + seriesId + issue, issue, year, 1, seriesId: seriesId);
        if (!cover)
        {
            md.CoverImage = null;
        }

        return new IssueResult(new Score(5, "u", 0, "ahash", 0), Series(seriesId, "Batman", 2016, 5), md);
    }

    private static AutoTagFileResult Item(string path, params IssueResult[] candidates) =>
        new(path, OperationStatus.MultipleMatches, "several") { SourceId = "comicvine", Candidates = candidates };

    private Task<AutoTagReviewResult?> Open(params AutoTagFileResult[] items)
    {
        var task = RealLauncher.ShowAutoTagReviewAsync(new AutoTagReviewRequest(items));
        WaitUntil(() => Assert.True(Has("review-title") || Has("review-empty")));
        return task;
    }

    private void ApplyReturns(string path, OperationStatus status, string? detail = null, string? message = null) =>
        Tagging.ApplyMatchAsync(path, Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagFileResult(path, status, message) { Detail = detail }));

    [Fact]
    public async Task AcceptWritesTheChosenMatchAdvancesAndReportsOnlyWrittenArchives()
    {
        ApplyReturns("/x/a.cbz", OperationStatus.Success);
        ApplyReturns("/x/b.cbz", OperationStatus.Success);
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001), Candidate("2", "1", 1999)), Item("/x/b.cbz", Candidate("3", "5", 2010)));

        Assert.Contains("(1 von 2): a.cbz", El("review-title").TextContent);
        Assert.Equal(2, All("review-row").Count);
        El("review-accept").Click();

        WaitUntil(() => Assert.Contains("(2 von 2): b.cbz", El("review-title").TextContent));
        // sorted by the date text ascending: the 1999 candidate (series 2) was selected first
        await Tagging.Received(1).ApplyMatchAsync("/x/a.cbz", Arg.Is<OnlineMatchRef>(m => m.SeriesId == "2" && m.SourceId == "comicvine" && m.IssueId == "i21"), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>());
        El("review-accept").Click();

        var result = await WaitResultAsync();
        Assert.Equal(["/x/a.cbz", "/x/b.cbz"], result!.Results.Select(r => r.Path));
        async Task<AutoTagReviewResult?> WaitResultAsync() => await task;
    }

    [Fact]
    public async Task WriteFailureIsShownAsFileStatusAndOffersARetry_GD29()
    {
        var calls = 0;
        Tagging.ApplyMatchAsync("/x/a.cbz", Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(++calls == 1
                ? new AutoTagFileResult("/x/a.cbz", OperationStatus.WriteFailed, "disk full")
                : new AutoTagFileResult("/x/a.cbz", OperationStatus.Success)));
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001)));

        El("review-accept").Click();

        WaitFor("review-retry");
        Assert.Contains("disk full", El("review-status-text").TextContent);
        Assert.Equal("failed", El("review-status").GetAttribute("data-state"));
        Assert.False(task.IsCompleted); // a failed file keeps the dialog open
        El("review-retry").Click();

        Assert.Single((await task)!.Results);
    }

    [Fact]
    public async Task ExceptionsDuringWritingAreShownNotThrown()
    {
        Tagging.ApplyMatchAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Task.FromException<AutoTagFileResult>(new IOException("locked")));
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001)));

        El("review-accept").Click();

        WaitFor("review-retry");
        Assert.Contains("locked", El("review-status-text").TextContent);
        El("review-close").Click();
        Assert.Empty((await task)!.Results);
    }

    [Fact]
    public async Task AChoiceIsHandedOverAndTheDialogMovesOnWithoutWaitingForTheWrite_J2()
    {
        var first = new TaskCompletionSource<FileResult>();
        var second = new TaskCompletionSource<FileResult>();
        var submitted = new List<string>();
        var request = new AutoTagReviewRequest([Item("/x/a.cbz", Candidate("1", "1", 2001)), Item("/x/b.cbz", Candidate("2", "1", 2002))])
        {
            Write = choice =>
            {
                submitted.Add(choice.Item.Path);
                return choice.Item.Path == "/x/a.cbz" ? first.Task : second.Task;
            },
        };
        var task = RealLauncher.ShowAutoTagReviewAsync(request);
        WaitUntil(() => Assert.True(Has("review-title")));

        El("review-accept").Click();

        WaitUntil(() => Assert.Contains("(2 von 2): b.cbz", El("review-title").TextContent)); // moved on at once
        Assert.Equal(["/x/a.cbz"], submitted);
        Assert.Equal("waiting", El("review-status").GetAttribute("data-state"));
        Assert.Contains("wartet", El("review-status-text").TextContent);
        await Tagging.DidNotReceiveWithAnyArgs().ApplyMatchAsync(default!, default!, default!, default!, Ct); // the dialog does not write itself

        El("review-accept").Click();
        WaitUntil(() => Assert.Contains("Alle Dateien sind bearbeitet", El("review-empty").TextContent));
        Assert.False(task.IsCompleted); // writes are still pending

        first.SetResult(new AutoTagFileResult("/x/a.cbz", OperationStatus.Success));
        WaitUntil(() => Assert.Contains(All("review-status"), e => e.GetAttribute("data-state") == "saved"));
        Assert.False(task.IsCompleted);
        second.SetResult(new AutoTagFileResult("/x/b.cbz", OperationStatus.Success));

        var result = await task;
        Assert.Equal(["/x/a.cbz", "/x/b.cbz"], result!.Results.Select(r => r.Path).Order());
    }

    [Fact]
    public async Task ClosingWhileWritesArePendingIsPossibleAndReportsWhatIsDone_J2()
    {
        Ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        var never = new TaskCompletionSource<FileResult>();
        var request = new AutoTagReviewRequest([Item("/x/a.cbz", Candidate("1", "1", 2001)), Item("/x/b.cbz", Candidate("2", "1", 2002))]) { Write = _ => never.Task };
        var task = RealLauncher.ShowAutoTagReviewAsync(request);
        WaitUntil(() => Assert.True(Has("review-title")));
        El("review-accept").Click();
        WaitUntil(() => Assert.Contains("b.cbz", El("review-title").TextContent));

        El("review-cancel").Click();

        var result = await task;
        Assert.Empty(result!.Results); // nothing is verified yet; the write continues in the lane
        await Ui.Received(1).ConfirmAsync("Zuordnung abbrechen", Arg.Is<string>(m => m.Contains("im Hintergrund")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task AFailedWriteOfTheLaneIsShownWithItsMessage_J2()
    {
        var request = new AutoTagReviewRequest([Item("/x/a.cbz", Candidate("1", "1", 2001))])
        {
            Write = _ => Task.FromResult<FileResult>(FileResult.Fail("/x/a.cbz", OperationStatus.WriteFailed, "locked by another job")),
        };
        var task = RealLauncher.ShowAutoTagReviewAsync(request);
        WaitUntil(() => Assert.True(Has("review-title")));

        El("review-accept").Click();

        WaitFor("review-retry");
        Assert.Contains("locked by another job", El("review-status-text").TextContent);
        El("review-close").Click();
        Assert.Empty((await task)!.Results);
    }

    [Fact]
    public async Task SkipAdvancesAndNeverReportsTheSkippedArchive()
    {
        ApplyReturns("/x/b.cbz", OperationStatus.Success);
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001)), Item("/x/b.cbz", Candidate("2", "1", 2002)));
        Assert.Contains("Weiter", El("review-skip").TextContent);

        El("review-skip").Click();
        WaitUntil(() => Assert.Contains("b.cbz", El("review-title").TextContent));
        Assert.Contains("Überspringen", El("review-skip").TextContent); // last archive
        El("review-accept").Click();

        Assert.Equal(["/x/b.cbz"], (await task)!.Results.Select(r => r.Path));
    }

    [Fact]
    public async Task CancelAsksYesNoAndNoKeepsTheDialogOpen_GD28()
    {
        ApplyReturns("/x/a.cbz", OperationStatus.Success);
        Ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(false), Task.FromResult(true));
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001)), Item("/x/b.cbz", Candidate("2", "1", 2002)));
        El("review-accept").Click();
        WaitUntil(() => Assert.Contains("b.cbz", El("review-title").TextContent));

        El("review-cancel").Click();
        await Task.Delay(100, Ct);
        Assert.False(task.IsCompleted); // "Nein"

        El("review-cancel").Click(); // "Ja"
        Assert.Equal(["/x/a.cbz"], (await task)!.Results.Select(r => r.Path)); // what was written stays reported
    }

    [Fact]
    public async Task ClearAndImprintCheckboxesAreInitialisedFromTheSettingsAndPassedOn()
    {
        Settings.AutoTag.ClearTags = true;
        ApplyMatchOptions? used = null;
        Tagging.ApplyMatchAsync(Arg.Any<string>(), Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Do<ApplyMatchOptions>(o => used = o), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagFileResult("/x/a.cbz", OperationStatus.Success)));
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001)));
        Assert.True(El("review-clear").HasAttribute("checked"));

        El("review-imprint").Change(true);
        El("review-clear").Change(false);
        El("review-accept").Click();
        await task;

        Assert.False(used!.ClearExisting);
        Assert.True(used.AutoImprint);
    }

    [Fact]
    public async Task NeedsConversionAsksAndRetriesWithTheConfirmation()
    {
        var calls = 0;
        Tagging.ApplyMatchAsync("/x/a.cbr", Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(++calls == 1
                ? new AutoTagFileResult("/x/a.cbr", OperationStatus.Unsupported, "rar") { Detail = "needs-conversion" }
                : new AutoTagFileResult("/x/a.cbr", OperationStatus.Success)));
        var confirmation = new ConversionConfirmResult(Core.Archives.ConversionTargetFormat.Cbz, false);
        Launcher.ShowConversionConfirmAsync(Arg.Any<ConversionConfirmRequest>()).Returns(Task.FromResult<ConversionConfirmResult?>(confirmation));
        var task = Open(Item("/x/a.cbr", Candidate("1", "1", 2001)));

        El("review-accept").Click();

        Assert.Single((await task)!.Results);
        Workspace.Received().CreateContext(Arg.Any<bool>(), confirmation);
    }

    [Fact]
    public async Task CandidateWithoutCoverShowsAPlaceholderAndAnEmptyItemCanBeSkipped_GD19()
    {
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001, cover: false)), Item("/x/b.cbz"));
        WaitUntil(() => Assert.True(Has("cover-placeholder")));

        El("review-skip").Click();
        WaitFor("review-none");
        Assert.True(El("review-accept").HasAttribute("disabled"));
        El("review-skip").Click();

        Assert.Empty((await task)!.Results);
    }

    [Fact]
    public async Task ClearTagsAndImprintComeFromTheRunNotFromTheSettings()
    {
        Settings.AutoTag.ClearTags = false;
        Settings.AutoTag.AutoImprint = false;
        ApplyReturns("/x/a.cbz", OperationStatus.Success);
        var task = RealLauncher.ShowAutoTagReviewAsync(new AutoTagReviewRequest([Item("/x/a.cbz", Candidate("1", "1", 2001))], ClearTags: true, AutoImprint: true));
        WaitUntil(() => Assert.True(Has("review-title")));

        Assert.True(El("review-clear").HasAttribute("checked"));
        Assert.True(El("review-imprint").HasAttribute("checked"));
        El("review-accept").Click();
        await task;

        await Tagging.Received(1).ApplyMatchAsync("/x/a.cbz", Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Is<ApplyMatchOptions>(o => o.ClearExisting == true && o.AutoImprint == true), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkippedArchivesAreReportedAsSkippedPaths()
    {
        ApplyReturns("/x/b.cbz", OperationStatus.Success);
        var task = Open(Item("/x/a.cbz", Candidate("1", "1", 2001)), Item("/x/b.cbz", Candidate("2", "1", 2002)));

        El("review-skip").Click();
        WaitUntil(() => Assert.Contains("b.cbz", El("review-title").TextContent));
        El("review-accept").Click();

        var result = await task;
        Assert.Equal(["/x/b.cbz"], result!.Results.Select(r => r.Path));
        Assert.Equal(["/x/a.cbz"], result.SkippedPaths);
    }
}

/// <summary>Auto-tag progress dialog (spec 09 §8; GD-22, KI-REQ-06).</summary>
public sealed class AutoTagProgressDialogTests : DialogTestBase
{
    private readonly Guid _id = Guid.NewGuid();
    private Action<JobSnapshot>? _handler;

    private JobSnapshot Snapshot(JobState state, int done = 1, int total = 3) => new()
    {
        Id = _id,
        Title = "Auto-Tag (3 Dateien)",
        Kind = BatchKind.AutoTag,
        State = state,
        Done = done,
        Total = total,
        CurrentPath = "/srv/comics/X-Men/a.cbz",
        Paths = ["/srv/comics/X-Men/a.cbz"],
        Log = ["Auto-Tagging 2 of 3: /srv/comics/X-Men/a.cbz"],
    };

    private async Task<IDialogReference> Open(JobSnapshot? initial)
    {
        Jobs.Get(_id).Returns(initial);
        Jobs.Subscribe(Arg.Do<Action<JobSnapshot>>(h => _handler = h)).Returns(Substitute.For<IDisposable>());
        var reference = await Services.GetRequiredService<IDialogService>().ShowAsync<AutoTagProgressDialog>("Auto-Tag", new DialogParameters { ["JobId"] = _id });
        return reference;
    }

    private void Push(JobSnapshot snapshot) => Provider.InvokeAsync(() => _handler!(snapshot));

    [Fact]
    public async Task ShowsOneBasedProgressTheLogAndNeverTheAbsolutePath_GD22()
    {
        Policy.ToLocation("/srv/comics/X-Men/a.cbz").Returns(new ComicBaeqqer.Core.FileSystem.FileLocation("Comics", "X-Men/a.cbz"));
        await Open(Snapshot(JobState.Running));

        WaitFor("progress-count");
        Assert.Equal("Auto-Tag 2 / 3", El("progress-count").TextContent);
        Assert.Equal("X-Men/a.cbz", El("progress-file").TextContent);
        Assert.DoesNotContain("/srv/comics", Provider.Markup);
        Assert.Contains("Auto-Tagging 2 of 3: X-Men/a.cbz", El("progress-log").TextContent);
        Assert.Contains("Comic Vine", Provider.Markup); // attribution
    }

    [Fact]
    public async Task RateLimitWaitIsVisibleAndCancelStopsTheJob_KIREQ06()
    {
        await Open(Snapshot(JobState.Running));
        WaitFor("progress-count");

        Push(Snapshot(JobState.Running) with { RateLimit = new RateLimitWait(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20), "comicvine") });
        WaitFor("rate-limit");
        Assert.Contains("20 s", El("rate-limit-text").TextContent);

        El("rate-limit-cancel").Click();
        Jobs.Received(1).Cancel(_id);
        El("progress-cancel").Click();
        Jobs.Received(2).Cancel(_id);
    }

    [Fact]
    public async Task CancellingStateIsShownAndTheButtonIsDisabled()
    {
        await Open(Snapshot(JobState.Running));
        WaitFor("progress-count");

        Push(Snapshot(JobState.Cancelling));

        WaitUntil(() => Assert.Contains("Abbruch läuft", El("progress-cancel").TextContent));
        Assert.True(El("progress-cancel").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ShowsTheCandidateCoverBeingCompared()
    {
        await Open(Snapshot(JobState.Running) with { CandidateCoverUrl = "https://img.example/c.jpg" });

        WaitFor("cover-img");
        Assert.Contains("images%2Fremote".Replace("%2F", "/"), El("cover-img").GetAttribute("src")!.Replace("%2F", "/"));
    }

    [Fact]
    public async Task ClosesWithTheFinishedJobWhenItEnds()
    {
        var reference = await Open(Snapshot(JobState.Running));
        WaitFor("progress-count");

        var done = Snapshot(JobState.Succeeded, 3, 3);
        Push(done);

        var result = await reference.Result;
        Assert.False(result!.Canceled);
        Assert.Equal(JobState.Succeeded, ((JobSnapshot)result.Data!).State);
    }

    [Fact]
    public async Task ClosesAtOnceWhenTheJobAlreadyFinished()
    {
        var reference = await Open(Snapshot(JobState.CompletedWithErrors, 3, 3));

        var result = await reference.Result;
        Assert.False(result!.Canceled);
        Assert.Equal(JobState.CompletedWithErrors, ((JobSnapshot)result.Data!).State);
    }

    [Fact]
    public async Task BackgroundButtonClosesCancelledAndLeavesTheJobRunning()
    {
        var reference = await Open(Snapshot(JobState.Running));
        WaitFor("progress-background");

        El("progress-background").Click();

        Assert.True((await reference.Result)!.Canceled);
        Jobs.DidNotReceiveWithAnyArgs().Cancel(default);
    }

    [Fact]
    public async Task UnknownJobIsReportedInsteadOfCrashing()
    {
        await Open(null);

        WaitFor("progress-missing");
        Assert.True(El("progress-cancel").HasAttribute("disabled"));
    }

    [Fact]
    public async Task UpdatesOfOtherJobsAreIgnored()
    {
        await Open(Snapshot(JobState.Running));
        WaitFor("progress-count");

        Push(Snapshot(JobState.Running, 3, 3) with { Id = Guid.NewGuid() });

        Assert.Equal("Auto-Tag 2 / 3", El("progress-count").TextContent);
    }
}
