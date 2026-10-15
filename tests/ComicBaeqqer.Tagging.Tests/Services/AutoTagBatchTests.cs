#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Batch AutoTag + ApplyMatches (spec 09 §5/§7, GD-13/14/15/22/27, KI-REQ-03).
public sealed class AutoTagBatchTests
{
    private static TaggingContext Ctx() => new() { Settings = new AppSettings() };

    private static AutoTagFileResult Ok(string path) => new(path, OperationStatus.Success);

    [Fact]
    public async Task AllSuccessIsSucceededAndOrdered()
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(c => Ok(c.Arg<string>()));
        var result = await new AutoTagOperation(tagging).RunAsync(["a", "b", "c"], new AutoTagBatchOptions { Context = Ctx() }, null, CancellationToken.None);
        Assert.Equal(BatchKind.AutoTag, result.Kind);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
        Assert.Equal(["a", "b", "c"], result.Files.Select(f => f.Path));
        Assert.True(result.FinishedUtc >= result.StartedUtc);
    }

    [Fact]
    public async Task EveryStatusIsReportedAndOnlySuccessCountsAsRemovable_GD13_14_15()
    {
        var tagging = Substitute.For<ITaggingService>();
        var statuses = new Dictionary<string, OperationStatus>
        {
            ["ok"] = OperationStatus.Success,
            ["ro"] = OperationStatus.Skipped,
            ["rd"] = OperationStatus.ReadFailed,
            ["nm"] = OperationStatus.NoMatch,
            ["lc"] = OperationStatus.LowConfidence,
            ["mm"] = OperationStatus.MultipleMatches,
            ["ff"] = OperationStatus.FetchFailed,
        };
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(c => new AutoTagFileResult(c.Arg<string>(), statuses[c.Arg<string>()]));
        var result = await new AutoTagOperation(tagging).RunAsync([.. statuses.Keys], new AutoTagBatchOptions { Context = Ctx() }, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
        Assert.Equal(statuses.Count, result.Files.Count);
        Assert.Equal(["ok"], result.Files.Where(f => f.Status == OperationStatus.Success).Select(f => f.Path));
        Assert.Equal(1, result.Count(OperationStatus.Skipped));
        Assert.Equal(["rd", "ff"], result.FailedPaths);
    }

    [Fact]
    public async Task SkippedOnlyStillSucceeds()
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(new AutoTagFileResult("a", OperationStatus.Skipped));
        var result = await new AutoTagOperation(tagging).RunAsync(["a"], new AutoTagBatchOptions { Context = Ctx() }, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
    }

    [Fact]
    public async Task OneThrowingFileDoesNotAbortTheBatch_KIREQ03()
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<string>() == "bad" ? throw new InvalidOperationException("boom") : Ok(c.Arg<string>()));
        var result = await new AutoTagOperation(tagging).RunAsync(["a", "bad", "c"], new AutoTagBatchOptions { Context = Ctx() }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        Assert.True(result.Files[1].Status.IsFailure());
        Assert.Contains("bad", result.Files[1].Message, StringComparison.Ordinal);
        Assert.Contains("boom", result.Files[1].Message, StringComparison.Ordinal);
        Assert.Equal(OperationStatus.Success, result.Files[2].Status);
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
    }

    [Fact]
    public async Task CancellationMarksRemainingFilesAndNeverThrows_GD27()
    {
        using var cts = new CancellationTokenSource();
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                if (c.Arg<string>() == "b")
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                }

                return Ok(c.Arg<string>());
            });
        var result = await new AutoTagOperation(tagging).RunAsync(["a", "b", "c", "d"], new AutoTagBatchOptions { Context = Ctx() }, null, cts.Token);
        Assert.Equal(BatchOutcome.Cancelled, result.Outcome);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status); // already written files stay reported as success
        Assert.All(result.Files.Skip(1), f => Assert.Equal(OperationStatus.Cancelled, f.Status));
        Assert.Equal(4, result.Files.Count);
        await tagging.Received(2).AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AlreadyCancelledTokenProcessesNothing()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var tagging = Substitute.For<ITaggingService>();
        var result = await new AutoTagOperation(tagging).RunAsync(["a", "b"], new AutoTagBatchOptions { Context = Ctx() }, null, cts.Token);
        Assert.Equal(BatchOutcome.Cancelled, result.Outcome);
        Assert.All(result.Files, f => Assert.Equal(OperationStatus.Cancelled, f.Status));
        await tagging.DidNotReceiveWithAnyArgs().AutoTagFileAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task EmptyListSucceeds()
    {
        var result = await new AutoTagOperation(Substitute.For<ITaggingService>()).RunAsync([], new AutoTagBatchOptions { Context = Ctx() }, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task ProgressIsOneBasedAndCarriesResultsAndFileEvents_GD22()
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                c.Arg<IProgress<AutoTagFileProgress>?>()?.Report(new AutoTagFileProgress(new IdentifyProgress(1, 2, "http://cover", "comparing"), null, "comparing"));
                c.Arg<IProgress<AutoTagFileProgress>?>()?.Report(new AutoTagFileProgress(null, new RateLimitWait(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), "comicvine"), null));
                return Ok(c.Arg<string>());
            });
        var reports = new List<BatchProgress>();
        await new AutoTagOperation(tagging).RunAsync(["a", "b"], new AutoTagBatchOptions { Context = Ctx() }, new SyncProgress(reports.Add), CancellationToken.None);
        Assert.Equal(1, reports.First().Index);
        Assert.Contains(reports, r => r.LogLine == "Auto-Tagging 1 of 2: a");
        Assert.Contains(reports, r => r.LogLine == "Auto-Tagging 2 of 2: b");
        Assert.DoesNotContain(reports, r => r.LogLine?.Contains("0 of", StringComparison.Ordinal) == true);
        Assert.Contains(reports, r => r.CandidateCoverUrl == "http://cover" && r.CurrentPath == "a");
        Assert.Contains(reports, r => r.RateLimit is not null);
        Assert.Equal(["a", "b"], reports.Where(r => r.Completed is not null).Select(r => r.Completed!.Path));
        Assert.All(reports, r => Assert.Equal(2, r.Total));
    }

    [Fact]
    public async Task OptionsAreForwarded()
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(Ok("a"));
        var options = new AutoTagBatchOptions { Context = Ctx(), AutoTag = new AutoTagOptions { SaveOnLowConfidence = true, VolumeIds = ["1"] } };
        await new AutoTagOperation(tagging).RunAsync(["a"], options, null, CancellationToken.None);
        await tagging.Received(1).AutoTagFileAsync("a", options.Context, options.AutoTag, Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>());
    }

    // ---- ApplyMatches ------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApplyMatchesAppliesChosenMatchesAndSkipsTheRest()
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.ApplyMatchAsync(Arg.Any<string>(), Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<string>() == "fail" ? new AutoTagFileResult("fail", OperationStatus.FetchFailed, "x") : Ok(c.Arg<string>()));
        var matches = new Dictionary<string, OnlineMatchRef>
        {
            ["a"] = new("comicvine", "1"),
            ["fail"] = new("comicvine", "2"),
        };
        var result = await new ApplyMatchesOperation(tagging).RunAsync(["a", "skip", "fail"], new ApplyMatchesBatchOptions { Context = Ctx(), Matches = matches }, null, CancellationToken.None);
        Assert.Equal(BatchKind.ApplyMatches, result.Kind);
        Assert.Equal([OperationStatus.Success, OperationStatus.Skipped, OperationStatus.FetchFailed], result.Files.Select(f => f.Status));
        Assert.Equal("no-match-selected", result.Files[1].Detail);
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
        await tagging.Received(1).ApplyMatchAsync("a", matches["a"], Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>());
        await tagging.DidNotReceive().ApplyMatchAsync("skip", Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApplyMatchesCancelledResultEndsAsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var tagging = Substitute.For<ITaggingService>();
        tagging.ApplyMatchAsync(Arg.Any<string>(), Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return new AutoTagFileResult("a", OperationStatus.Cancelled);
            });
        var result = await new ApplyMatchesOperation(tagging).RunAsync(["a"], new ApplyMatchesBatchOptions { Context = Ctx(), Matches = new Dictionary<string, OnlineMatchRef> { ["a"] = new("comicvine", "1") } }, null, cts.Token);
        Assert.Equal(BatchOutcome.Cancelled, result.Outcome);
    }

    [Fact]
    public async Task ApplyMatchesForwardsRateLimitReports()
    {
        var tagging = Substitute.For<ITaggingService>();
        var inner = new List<RateLimitWait>();
        tagging.ApplyMatchAsync(Arg.Any<string>(), Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                c.Arg<ApplyMatchOptions>().RateLimitProgress!.Report(new RateLimitWait(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), "comicvine"));
                return Ok("a");
            });
        var reports = new List<BatchProgress>();
        await new ApplyMatchesOperation(tagging).RunAsync(["a"],
            new ApplyMatchesBatchOptions { Context = Ctx(), Matches = new Dictionary<string, OnlineMatchRef> { ["a"] = new("comicvine", "1") }, Apply = new ApplyMatchOptions { RateLimitProgress = new SyncProgress<RateLimitWait>(inner.Add) } },
            new SyncProgress(reports.Add), CancellationToken.None);
        Assert.Single(inner);
        Assert.Contains(reports, r => r.RateLimit is not null);
    }

    private sealed class SyncProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
