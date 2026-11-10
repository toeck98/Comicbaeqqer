using Bunit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Jobs;
using ComicBaeqqer.Web.Components.Pages;
using ComicBaeqqer.Web.Logging;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;
using Serilog.Events;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>German texts and decisions of the jobs panel.</summary>
public sealed class JobsTextTests
{
    private static JobSnapshot Job(JobState state = JobState.Succeeded, BatchKind kind = BatchKind.AutoTag, BatchResult? result = null, int done = 0, int total = 0, IReadOnlyList<FileResult>? results = null) => new()
    {
        Id = Guid.NewGuid(),
        Title = "T",
        Kind = kind,
        State = state,
        Done = done,
        Total = total,
        Result = result,
        Results = results ?? result?.Files ?? [],
    };

    private static BatchResult Result(params FileResult[] files) => new()
    {
        Kind = BatchKind.AutoTag,
        Files = files,
        Outcome = files.All(f => f.Status == OperationStatus.Success) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
    };

    [Theory]
    [InlineData(JobState.Queued, "Wartet")]
    [InlineData(JobState.Running, "Läuft")]
    [InlineData(JobState.Cancelling, "Wird abgebrochen")]
    [InlineData(JobState.Succeeded, "Erfolgreich")]
    [InlineData(JobState.CompletedWithErrors, "Mit Fehlern beendet")]
    [InlineData(JobState.Failed, "Fehlgeschlagen")]
    [InlineData(JobState.Cancelled, "Abgebrochen")]
    [InlineData(JobState.NeedsUserAction, "Benutzeraktion nötig")]
    public void StateLabels(JobState state, string expected) => Assert.Equal(expected, JobsText.StateLabel(state));

    [Fact]
    public void EveryStatusAndKindHasAGermanLabel()
    {
        foreach (var status in Enum.GetValues<OperationStatus>())
        {
            Assert.DoesNotContain(status.ToString(), JobsText.StatusLabel(status), StringComparison.Ordinal);
        }

        foreach (var kind in Enum.GetValues<BatchKind>())
        {
            Assert.False(string.IsNullOrWhiteSpace(JobsText.KindLabel(kind)));
        }
    }

    [Theory]
    [InlineData(OperationStatus.Success, "success")]
    [InlineData(OperationStatus.WriteFailed, "error")]
    [InlineData(OperationStatus.RateLimited, "error")]
    [InlineData(OperationStatus.MultipleMatches, "warning")]
    [InlineData(OperationStatus.NoMatch, "warning")]
    [InlineData(OperationStatus.Skipped, "default")]
    public void StatusColors(OperationStatus status, string expected) => Assert.Equal(expected, JobsText.StatusColor(status));

    [Fact]
    public void ProgressAndPercent()
    {
        Assert.Equal("3 von 12", JobsText.Progress(Job(done: 3, total: 12)));
        Assert.Equal(25, JobsText.Percent(Job(done: 3, total: 12)));
        Assert.Equal(0, JobsText.Percent(Job(JobState.Running)));
        Assert.Equal(100, JobsText.Percent(Job(JobState.Succeeded)));
        Assert.Equal(100, JobsText.Percent(Job(done: 15, total: 12))); // never above 100 %
    }

    [Fact]
    public void DisplayNameShowsOnlyTheFileName()
    {
        Assert.Equal("a.cbz", JobsText.DisplayName(Path.Combine("C:", "secret", "dir", "a.cbz")));
        Assert.Equal("", JobsText.DisplayName(null));
    }

    [Fact]
    public void MessagesNeverShowAbsolutePaths()
    {
        var path = Path.Combine(Path.GetTempPath(), "secret", "a.cbz");
        var job = Job(results: [FileResult.Fail(path, OperationStatus.WriteFailed, "x")]) with { Paths = [path] };

        var text = JobsText.HidePaths($"cannot write '{path}'", job);

        Assert.Equal("cannot write 'a.cbz'", text);
    }

    [Fact]
    public void ActionAvailability()
    {
        var failed = Result(FileResult.Ok("a"), FileResult.Fail("b", OperationStatus.ReadFailed, "x"));
        var review = Result(FileResult.Ok("a"), new FileResult("b", OperationStatus.MultipleMatches));

        Assert.True(JobsText.CanCancel(Job(JobState.Queued)));
        Assert.True(JobsText.CanCancel(Job(JobState.Running)));
        Assert.False(JobsText.CanCancel(Job(JobState.Cancelling)));
        Assert.False(JobsText.CanCancel(Job(JobState.Succeeded)));
        Assert.True(JobsText.CanRetry(Job(JobState.CompletedWithErrors, result: failed)));
        Assert.False(JobsText.CanRetry(Job(JobState.Succeeded, result: Result(FileResult.Ok("a")))));
        Assert.False(JobsText.CanRetry(Job(JobState.Running, result: failed)));
        Assert.True(JobsText.CanReview(Job(JobState.CompletedWithErrors, result: review)));
        Assert.False(JobsText.CanReview(Job(JobState.CompletedWithErrors, BatchKind.Rename, review)));
        Assert.False(JobsText.CanReview(Job(JobState.Running, result: review)));
    }

    [Fact]
    public void SummaryCountsPerStatusInStableOrder()
    {
        var text = JobsText.Summary([FileResult.Ok("a"), FileResult.Ok("b"), new FileResult("c", OperationStatus.Skipped), FileResult.Fail("d", OperationStatus.WriteFailed, "x")]);

        Assert.Equal("2 Erfolgreich, 1 Schreiben fehlgeschlagen, 1 Übersprungen", text);
    }
}

/// <summary>Log buffer filtering and export.</summary>
public sealed class LogFilterTests
{
    private static LogEntry Entry(long seq, LogEventLevel level, string message, string? source = "ComicBaeqqer.Test", string? exception = null) =>
        new(seq, new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero).AddSeconds(seq), level, source, message, exception);

    private static readonly LogEntry[] All =
    [
        Entry(1, LogEventLevel.Debug, "debug thing"),
        Entry(2, LogEventLevel.Information, "Started"),
        Entry(3, LogEventLevel.Warning, "Careful", "Other.Source"),
        Entry(4, LogEventLevel.Error, "Boom", exception: "System.IOException: disk"),
        Entry(5, LogEventLevel.Fatal, "Dead"),
    ];

    [Fact]
    public void MinimumLevelFilters()
    {
        Assert.Equal([3L, 4L, 5L], LogFilter.Apply(All, LogEventLevel.Warning, null).Select(e => e.Sequence));
        Assert.Equal(5, LogFilter.Apply(All, LogEventLevel.Verbose, "").Count);
        Assert.Single(LogFilter.Apply(All, LogEventLevel.Fatal, null));
    }

    [Theory]
    [InlineData("started", 1)]
    [InlineData("OTHER.source", 1)]
    [InlineData("ioexception", 1)]
    [InlineData("  boom  ", 1)]
    [InlineData("nothing", 0)]
    public void SearchIsCaseInsensitiveOverMessageSourceAndException(string term, int expected) =>
        Assert.Equal(expected, LogFilter.Apply(All, LogEventLevel.Verbose, term).Count);

    [Fact]
    public void OnlyTheLastMatchesAreKept()
    {
        var many = Enumerable.Range(1, 50).Select(i => Entry(i, LogEventLevel.Information, "m" + i)).ToList();

        var view = LogFilter.Apply(many, LogEventLevel.Verbose, null, max: 10);

        Assert.Equal(10, view.Count);
        Assert.Equal(41, view[0].Sequence);
        Assert.Equal(50, view[^1].Sequence);
    }

    [Fact]
    public void TextExportIsInvariantAndContainsExceptions()
    {
        var text = LogFilter.FormatText([All[1], All[3]]);

        Assert.Equal("2026-10-15 12:00:02.000 INF [ComicBaeqqer.Test] Started\n2026-10-15 12:00:04.000 ERR [ComicBaeqqer.Test] Boom\nSystem.IOException: disk", text);
    }

    [Fact]
    public void EntryWithoutSourceHasNoBrackets() =>
        Assert.Equal("2026-10-15 12:00:01.000 DBG hello", LogFilter.FormatLine(Entry(1, LogEventLevel.Debug, "hello", source: null)));

    [Fact]
    public void RingBufferIsBoundedAndKeepsTheNewest_GM40()
    {
        var buffer = new InMemoryLogBuffer(3);

        for (var i = 1; i <= 10; i++)
        {
            buffer.Add(Entry(i, LogEventLevel.Information, "m" + i));
        }

        Assert.Equal([8L, 9L, 10L], buffer.GetEntries().Select(e => e.Sequence));
    }
}

/// <summary>The log page (spec 08 §10.2 port).</summary>
public sealed class LogPageTests : BunitContext
{
    private readonly InMemoryLogBuffer _buffer = new(100);

    public LogPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        Services.AddSingleton<ILogBuffer>(_buffer);
    }

    private void Add(LogEventLevel level, string message, string? source = "Test.Source") =>
        _buffer.Add(new LogEntry(_buffer.NextSequence(), DateTimeOffset.UtcNow, level, source, message, null));

    [Fact]
    public void ShowsEntriesFromInformationUpAndNoTestButton_GM40()
    {
        Add(LogEventLevel.Debug, "hidden debug");
        Add(LogEventLevel.Information, "visible info");
        Add(LogEventLevel.Error, "visible error");

        var cut = Render<LogPage>();

        var entries = cut.FindAll("[data-testid='log-entry']");
        Assert.Equal(2, entries.Count);
        Assert.DoesNotContain("hidden debug", cut.Markup);
        Assert.DoesNotContain("Test Me", cut.Markup);
        Assert.DoesNotContain("file://", cut.Markup);
        Assert.Contains("2 von 3 Einträgen", cut.Find("[data-testid='log-count']").TextContent);
    }

    [Fact]
    public void LevelFilterAndSearchNarrowTheList()
    {
        Add(LogEventLevel.Debug, "debug one");
        Add(LogEventLevel.Warning, "warn alpha");
        Add(LogEventLevel.Error, "error beta");
        var cut = Render<LogPage>();

        cut.Find("[data-testid='log-level']").Change("Debug");
        Assert.Equal(3, cut.FindAll("[data-testid='log-entry']").Count);
        cut.Find("[data-testid='log-level']").Change("Error");
        Assert.Single(cut.FindAll("[data-testid='log-entry']"));
        cut.Find("[data-testid='log-level']").Change("Debug");
        cut.Find("[data-testid='log-search']").Input("ALPHA");

        var shown = cut.FindAll("[data-testid='log-entry']");
        Assert.Single(shown);
        Assert.Contains("warn alpha", shown[0].TextContent);
    }

    [Fact]
    public void EmptyFilterResultShowsAHint()
    {
        var cut = Render<LogPage>();

        Assert.Contains("Keine Einträge", cut.Find("[data-testid='log-empty']").TextContent);
        Assert.True(cut.Find("[data-testid='log-download']").HasAttribute("disabled"));
    }

    [Fact]
    public void NewEntriesAppearLiveAndAreThrottled()
    {
        var cut = Render<LogPage>();

        for (var i = 0; i < 20; i++)
        {
            Add(LogEventLevel.Information, "live " + i);
        }

        cut.WaitForAssertion(() => Assert.Equal(20, cut.FindAll("[data-testid='log-entry']").Count), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void PausedViewDoesNotChangeUntilResumed()
    {
        Add(LogEventLevel.Information, "first");
        var cut = Render<LogPage>();
        cut.Find("[data-testid='log-pause']").Change(true);

        Add(LogEventLevel.Information, "second");
        Thread.Sleep(500);

        Assert.Single(cut.FindAll("[data-testid='log-entry']"));
        cut.Find("[data-testid='log-pause']").Change(false);
        Assert.Equal(2, cut.FindAll("[data-testid='log-entry']").Count);
    }

    [Fact]
    public void LongRunningBufferShowsOnlyTheCapacity()
    {
        for (var i = 0; i < 250; i++)
        {
            Add(LogEventLevel.Information, "m" + i);
        }

        var cut = Render<LogPage>();

        Assert.Equal(100, cut.FindAll("[data-testid='log-entry']").Count);
        Assert.Contains("m249", cut.Markup);
        Assert.DoesNotContain(">m0<", cut.Markup);
    }

    [Fact]
    public void DownloadSendsTheFilteredTextToTheBrowserModule()
    {
        var module = JSInterop.SetupModule("./Components/Pages/LogPage.razor.js");
        module.SetupVoid("scrollToEnd", _ => true).SetVoidResult();
        module.SetupVoid("downloadText", _ => true).SetVoidResult();
        Add(LogEventLevel.Information, "export me");
        var cut = Render<LogPage>();

        cut.Find("[data-testid='log-download']").Click();

        var call = Assert.Single(module.Invocations, i => i.Identifier == "downloadText");
        Assert.StartsWith("comicbaeqqer-log-", call.Arguments[0]!.ToString());
        Assert.Contains("export me", call.Arguments[1]!.ToString());
    }

    [Fact]
    public void ExceptionTextIsShownInADisclosure()
    {
        _buffer.Add(new LogEntry(_buffer.NextSequence(), DateTimeOffset.UtcNow, LogEventLevel.Error, "X", "failed", "System.Exception: trace"));

        var cut = Render<LogPage>();

        Assert.Contains("System.Exception: trace", cut.Find(".cb-log-exception pre").TextContent);
    }
}

/// <summary>The jobs panel with a substituted job service.</summary>
public sealed class JobsPanelTests : BunitContext
{
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IWorkspaceActions _actions = Substitute.For<IWorkspaceActions>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private Action<JobSnapshot>? _handler;
    private List<JobSnapshot> _list = [];

    public JobsPanelTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        _jobs.GetJobs().Returns(_ => _list);
        _jobs.Subscribe(Arg.Any<Action<JobSnapshot>>()).Returns(call =>
        {
            _handler = call.Arg<Action<JobSnapshot>>();
            return Substitute.For<IDisposable>();
        });
        Services.AddSingleton(_jobs);
        Services.AddSingleton(_actions);
        Services.AddSingleton(_ui);
        Services.AddSingleton<IImageUrlBuilder>(new ImageUrlBuilder());
        Render<MudPopoverProvider>();
    }

    private static JobSnapshot Job(JobState state, string title = "Auto-Tag (2 Dateien)", BatchResult? result = null, IReadOnlyList<FileResult>? results = null, BatchKind kind = BatchKind.AutoTag) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Kind = kind,
        State = state,
        Owner = "tim",
        Total = 2,
        Done = results?.Count ?? 0,
        Result = result,
        Results = results ?? result?.Files ?? [],
        Paths = [@"C:\secret\a.cbz", @"C:\secret\b.cbz"],
    };

    private static BatchResult Result(params FileResult[] files) => new()
    {
        Kind = BatchKind.AutoTag,
        Files = files,
        Outcome = files.All(f => f.Status == OperationStatus.Success) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
    };

    [Fact]
    public void NoJobsShowsAHint()
    {
        var cut = Render<JobsPanel>();

        Assert.Contains("Keine Aufträge", cut.Find("[data-testid='jobs-empty']").TextContent);
    }

    [Fact]
    public void RunningJobShowsTitleOwnerProgressAndCurrentFileNameOnly()
    {
        var running = Job(JobState.Running) with { Done = 1, CurrentPath = @"C:\secret\b.cbz" };
        _list = [running];

        var cut = Render<JobsPanel>();

        Assert.Equal("Auto-Tag (2 Dateien)", cut.Find("[data-testid='job-title']").TextContent.Trim());
        Assert.Equal("Läuft", cut.Find("[data-testid='job-state']").TextContent.Trim());
        Assert.Contains("tim", cut.Find("[data-testid='job-meta']").TextContent);
        Assert.Contains("1 von 2", cut.Find("[data-testid='job-progress']").TextContent);
        Assert.Contains("b.cbz", cut.Find("[data-testid='job-current']").TextContent);
        Assert.DoesNotContain("secret", cut.Markup);
        Assert.NotEmpty(cut.FindAll("[data-testid='job-cancel']"));
        Assert.Empty(cut.FindAll("[data-testid='job-remove']"));
    }

    [Fact]
    public void CancelCallsTheJobService()
    {
        var job = Job(JobState.Running);
        _list = [job];
        _jobs.Cancel(job.Id).Returns(true);
        var cut = Render<JobsPanel>();

        cut.Find("[data-testid='job-cancel']").Click();

        _jobs.Received(1).Cancel(job.Id);
    }

    [Fact]
    public void FinishedJobWithFailuresOffersRetryRemoveAndDetails()
    {
        var result = Result(FileResult.Ok(@"C:\secret\a.cbz"), FileResult.Fail(@"C:\secret\b.cbz", OperationStatus.WriteFailed, @"cannot write C:\secret\b.cbz"));
        var job = Job(JobState.CompletedWithErrors, result: result);
        _list = [job];
        _jobs.RetryFailed(job.Id).Returns(Job(JobState.Queued) with { Total = 1 });
        var cut = Render<JobsPanel>();

        Assert.Contains("1 Erfolgreich, 1 Schreiben fehlgeschlagen", cut.Find("[data-testid='job-summary']").TextContent);
        Assert.Empty(cut.FindAll("[data-testid='job-cancel']"));
        cut.Find("[data-testid='job-details-toggle']").Click();
        var rows = cut.FindAll("[data-testid='job-result']");
        Assert.Equal(2, rows.Count);
        Assert.Contains("Schreiben fehlgeschlagen", rows[1].TextContent);
        Assert.Contains("cannot write b.cbz", rows[1].TextContent);
        Assert.DoesNotContain("secret", cut.Markup);
        cut.Find("[data-testid='job-retry']").Click();

        _jobs.Received(1).RetryFailed(job.Id);
        cut.Find("[data-testid='job-remove']").Click();
        _jobs.Received(1).Remove(job.Id);
    }

    [Fact]
    public void SucceededJobHasNoRetry()
    {
        _list = [Job(JobState.Succeeded, result: Result(FileResult.Ok("a"), FileResult.Ok("b")))];

        var cut = Render<JobsPanel>();

        Assert.Empty(cut.FindAll("[data-testid='job-retry']"));
        Assert.Empty(cut.FindAll("[data-testid='job-review']"));
        Assert.Empty(cut.FindAll("[data-testid='job-undo']"));
    }

    [Fact]
    public void ReviewButtonOpensTheAutoTagReview()
    {
        var job = Job(JobState.CompletedWithErrors, result: Result(FileResult.Ok("a"), new FileResult("b", OperationStatus.MultipleMatches)));
        _list = [job];
        var cut = Render<JobsPanel>();

        cut.Find("[data-testid='job-review']").Click();

        _actions.Received(1).ReviewAutoTagResultsAsync(job.Id);
    }

    [Fact]
    public void NeedsUserActionJobShowsTheWarningStateAndTheSelectNowButton()
    {
        var job = Job(JobState.NeedsUserAction, result: Result(FileResult.Ok("a"), new FileResult("b", OperationStatus.MultipleMatches), new FileResult("c", OperationStatus.LowConfidence)));
        _list = [job];
        var cut = Render<JobsPanel>();

        Assert.Equal("Benutzeraktion nötig", cut.Find("[data-testid='job-state']").TextContent.Trim());
        Assert.Contains("mud-chip-color-warning", cut.Find("[data-testid='job-state']").ClassName);
        Assert.Contains("2 brauchen eine Auswahl", cut.Find("[data-testid='job-review-hint']").TextContent);
        Assert.Equal("Jetzt auswählen", cut.Find("[data-testid='job-review']").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid='job-retry']"));
        cut.Find("[data-testid='job-review']").Click();
        _actions.Received(1).ReviewAutoTagResultsAsync(job.Id);
    }

    [Fact]
    public void JobWithReviewsAndFailuresShowsTheHintNextToTheErrorState()
    {
        var job = Job(JobState.CompletedWithErrors, result: Result(new FileResult("b", OperationStatus.MultipleMatches), FileResult.Fail("c", OperationStatus.WriteFailed, "x")));
        _list = [job];
        var cut = Render<JobsPanel>();

        Assert.Equal("Mit Fehlern beendet", cut.Find("[data-testid='job-state']").TextContent.Trim());
        Assert.Contains("1 brauchen eine Auswahl", cut.Find("[data-testid='job-review-hint']").TextContent);
    }

    [Fact]
    public void SucceededJobHasNoSelectButtonAndNoHint()
    {
        _list = [Job(JobState.Succeeded, result: Result(FileResult.Ok("a"), new FileResult("b", OperationStatus.Skipped)))];
        var cut = Render<JobsPanel>();

        Assert.Empty(cut.FindAll("[data-testid='job-review']"));
        Assert.Empty(cut.FindAll("[data-testid='job-review-hint']"));
    }

    [Fact]
    public void UndoHookIsShownOnlyWhenTheJobCanBeUndone()
    {
        var job = Job(JobState.Succeeded, "Massenbearbeitung", Result(FileResult.Ok("a")), kind: BatchKind.BulkEdit) with { CanUndo = true };
        _list = [job];
        var cut = Render<JobsPanel>();

        cut.Find("[data-testid='job-undo']").Click();

        _actions.Received(1).UndoJobAsync(job.Id);
    }


    [Fact]
    public void RateLimitWaitAndLogAreVisible()
    {
        var job = Job(JobState.Running) with
        {
            RateLimit = new RateLimitWait(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(2), "comicvine"),
            Log = ["identify a.cbz", "candidate 1"],
            CandidateCoverUrl = "https://comicvine.example/c.jpg",
        };
        _list = [job];
        var cut = Render<JobsPanel>();

        Assert.Contains("Rate-Limit", cut.Find("[data-testid='rate-limit-text']").TextContent);
        Assert.Contains("/api/images/remote?url=", cut.Find("[data-testid='job-cover']").GetAttribute("src"));
        cut.Find("[data-testid='job-details-toggle']").Click();
        Assert.Contains("candidate 1", cut.Find("[data-testid='job-log']").TextContent);
    }

    [Fact]
    public void ProgressUpdatesArriveThroughTheSubscription()
    {
        var job = Job(JobState.Running);
        _list = [job];
        var cut = Render<JobsPanel>();
        Assert.Contains("0 von 2", cut.Find("[data-testid='job-progress']").TextContent);

        var updated = job with { Done = 2 };
        _list = [updated];
        _handler!(updated);

        cut.WaitForAssertion(() => Assert.Contains("2 von 2", cut.Find("[data-testid='job-progress']").TextContent), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void RemoveFinishedClearsEveryFinishedJob()
    {
        var done1 = Job(JobState.Succeeded, "A", Result(FileResult.Ok("a")));
        var done2 = Job(JobState.Cancelled, "B");
        var running = Job(JobState.Running, "C");
        _list = [running, done1, done2];
        var cut = Render<JobsPanel>();

        cut.Find("[data-testid='jobs-remove-finished']").Click();

        _jobs.Received(1).Remove(done1.Id);
        _jobs.Received(1).Remove(done2.Id);
        _jobs.DidNotReceive().Remove(running.Id);
    }

    [Fact]
    public void JobsPageHostsThePanel()
    {
        _list = [Job(JobState.Queued)];

        var cut = Render<JobsPage>();

        Assert.Equal("Wartet", cut.Find("[data-testid='job-state']").TextContent.Trim());
    }
}

/// <summary>JobService additions: undo hook, queue resilience, retry details.</summary>
public sealed class JobServiceCompletionTests : IAsyncDisposable
{
    private readonly IUndoJournal _journal = Substitute.For<IUndoJournal>();
    private readonly JobService _jobs;

    public JobServiceCompletionTests()
    {
        _jobs = new JobService(Substitute.For<IProjectStore>(), Substitute.For<IFileAccessPolicy>(), TimeProvider.System, NullLogger<JobService>.Instance, _journal);
        _jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.StopAsync(CancellationToken.None);
        _jobs.Dispose();
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static BatchResult Result(BatchKind kind, params FileResult[] files) => new()
    {
        Kind = kind,
        Files = files,
        Outcome = files.All(f => f.Status == OperationStatus.Success) ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors,
    };

    private JobRequest Request(BatchKind kind, Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>>? run = null, Guid? id = null, IReadOnlyList<string>? paths = null) => new()
    {
        Title = "T",
        Kind = kind,
        Paths = paths ?? ["a.cbz"],
        Id = id ?? Guid.NewGuid(),
        Run = run ?? ((p, _, _) => Task.FromResult(Result(kind, [.. p.Select(x => FileResult.Ok(x))]))),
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

        throw new TimeoutException("job did not finish");
    }

    [Fact]
    public async Task BulkEditJobWithAJournalCanBeUndone()
    {
        var job = _jobs.Enqueue(Request(BatchKind.BulkEdit));
        _journal.CanUndo(job.Id).Returns(true);

        var finished = await WaitFinishedAsync(job.Id);

        Assert.True(finished.CanUndo);
        Assert.True(_jobs.GetJobs().Single().CanUndo);
    }

    [Fact]
    public async Task NoJournalMeansNoUndo()
    {
        var job = _jobs.Enqueue(Request(BatchKind.BulkEdit));
        _journal.CanUndo(job.Id).Returns(false);

        Assert.False((await WaitFinishedAsync(job.Id)).CanUndo);
    }

    [Fact]
    public async Task NonWritingKindsAreNeverUndoableAndTheJournalIsNotAsked()
    {
        var job = _jobs.Enqueue(Request(BatchKind.Rename));

        Assert.False((await WaitFinishedAsync(job.Id)).CanUndo);
        _journal.DidNotReceive().CanUndo(Arg.Any<Guid>());
    }

    [Fact]
    public async Task TagWritingJobsOfAnyKindCanBeUndoneThroughTheChangeLog()
    {
        var job = _jobs.Enqueue(Request(BatchKind.AutoTag));
        _journal.CanUndo(job.Id).Returns(true);

        Assert.True((await WaitFinishedAsync(job.Id)).CanUndo);
    }

    [Fact]
    public async Task EveryJobRunsInAChangeLogScopeWithItsIdAndOwner()
    {
        ComicBaeqqer.Tagging.History.ChangeLogScope? seen = null;
        var request = Request(BatchKind.AutoTag, (p, _, _) =>
        {
            seen = ComicBaeqqer.Tagging.History.ChangeLogContext.Current;
            return Task.FromResult(Result(BatchKind.AutoTag, [.. p.Select(x => FileResult.Ok(x))]));
        }) with { Owner = "tim" };

        var job = _jobs.Enqueue(request);
        await WaitFinishedAsync(job.Id);

        Assert.Equal(request.Id, seen?.JobId);
        Assert.Equal("tim", seen?.User);
        Assert.Null(ComicBaeqqer.Tagging.History.ChangeLogContext.Current);
    }

    [Fact]
    public async Task ABrokenJournalCheckNeverBreaksTheSnapshot()
    {
        var job = _jobs.Enqueue(Request(BatchKind.BulkEdit));
        _journal.CanUndo(Arg.Any<Guid>()).Returns(_ => throw new IOException("disk"));

        var finished = await WaitFinishedAsync(job.Id);

        Assert.False(finished.CanUndo);
    }

    [Fact]
    public async Task ARunningJobIsNotUndoable()
    {
        var gate = new TaskCompletionSource();
        var job = _jobs.Enqueue(Request(BatchKind.BulkEdit, async (p, _, _) =>
        {
            await gate.Task;
            return Result(BatchKind.BulkEdit, [.. p.Select(x => FileResult.Ok(x))]);
        }));
        _journal.CanUndo(job.Id).Returns(true);
        await Task.Delay(100, Ct);

        Assert.False(_jobs.Get(job.Id)!.CanUndo);
        gate.SetResult();
        Assert.True((await WaitFinishedAsync(job.Id)).CanUndo);
    }

    [Fact]
    public async Task ACrashingJobFailsAndTheQueueKeepsRunning()
    {
        var bad = _jobs.Enqueue(Request(BatchKind.AutoTag, (_, _, _) => throw new InvalidOperationException("kaputt")));
        var good = _jobs.Enqueue(Request(BatchKind.AutoTag));

        var badDone = await WaitFinishedAsync(bad.Id);
        var goodDone = await WaitFinishedAsync(good.Id);

        Assert.Equal(JobState.Failed, badDone.State);
        Assert.Contains("kaputt", badDone.Message);
        Assert.Equal(JobState.Succeeded, goodDone.State);
    }

    [Fact]
    public async Task RetryKeepsKindOwnerAndRunsOnlyTheFailedPaths()
    {
        var seen = new List<string>();
        var request = Request(BatchKind.Rename, (p, _, _) =>
        {
            seen.AddRange(p);
            return Task.FromResult(Result(BatchKind.Rename, [.. p.Select(x => x == "b.cbz" ? FileResult.Fail(x, OperationStatus.WriteFailed, "no") : FileResult.Ok(x))]));
        }, paths: ["a.cbz", "b.cbz"]) with { Owner = "tim" };
        var job = _jobs.Enqueue(request);
        await WaitFinishedAsync(job.Id);

        var retry = _jobs.RetryFailed(job.Id);

        Assert.NotNull(retry);
        Assert.Equal(BatchKind.Rename, retry.Kind);
        Assert.Equal("tim", retry.Owner);
        Assert.Equal(["b.cbz"], retry.Paths);
        await WaitFinishedAsync(retry.Id);
        Assert.Equal(["a.cbz", "b.cbz", "b.cbz"], seen);
    }

    [Fact]
    public async Task OnlyFinishedJobsCanBeRemoved()
    {
        var gate = new TaskCompletionSource();
        var job = _jobs.Enqueue(Request(BatchKind.AutoTag, async (p, _, _) =>
        {
            await gate.Task;
            return Result(BatchKind.AutoTag, [.. p.Select(x => FileResult.Ok(x))]);
        }));
        await Task.Delay(100, Ct);

        Assert.False(_jobs.Remove(job.Id));
        gate.SetResult();
        await WaitFinishedAsync(job.Id);
        Assert.True(_jobs.Remove(job.Id));
        Assert.Null(_jobs.Get(job.Id));
    }

    [Fact]
    public async Task QueuedJobCanBeCancelledBeforeItStarts()
    {
        var gate = new TaskCompletionSource();
        var first = _jobs.Enqueue(Request(BatchKind.AutoTag, async (p, _, _) =>
        {
            await gate.Task;
            return Result(BatchKind.AutoTag, [.. p.Select(x => FileResult.Ok(x))]);
        }));
        var second = _jobs.Enqueue(Request(BatchKind.AutoTag));
        await Task.Delay(100, Ct);

        Assert.True(_jobs.Cancel(second.Id));
        gate.SetResult();
        await WaitFinishedAsync(first.Id);

        Assert.Equal(JobState.Cancelled, _jobs.Get(second.Id)!.State);
        Assert.False(_jobs.Cancel(second.Id));
    }

    [Fact]
    public async Task UnsubscribedHandlersAreNotCalledAndFailingHandlersAreIsolated()
    {
        var calls = 0;
        using var failing = _jobs.Subscribe(_ => throw new InvalidOperationException("handler"));
        var counting = _jobs.Subscribe(_ => Interlocked.Increment(ref calls));
        var job = _jobs.Enqueue(Request(BatchKind.AutoTag));
        await WaitFinishedAsync(job.Id);
        counting.Dispose();
        var before = Volatile.Read(ref calls);

        var job2 = _jobs.Enqueue(Request(BatchKind.AutoTag));
        await WaitFinishedAsync(job2.Id);

        Assert.True(before >= 2);
        Assert.Equal(before, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task ProgressAndPerFileResultsAreVisibleWhileRunning()
    {
        var step = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var job = _jobs.Enqueue(Request(BatchKind.AutoTag, async (p, progress, _) =>
        {
            progress.Report(new BatchProgress { Index = 1, Total = 2, CurrentPath = "a.cbz", LogLine = "start a" });
            progress.Report(new BatchProgress { Index = 1, Total = 2, Completed = FileResult.Ok("a.cbz") });
            step.SetResult();
            await release.Task;
            return Result(BatchKind.AutoTag, FileResult.Ok("a.cbz"), FileResult.Ok("b.cbz"));
        }, paths: ["a.cbz", "b.cbz"]));
        await step.Task;

        var running = _jobs.Get(job.Id)!;

        Assert.Equal(JobState.Running, running.State);
        Assert.Equal(1, running.Done);
        Assert.Equal(2, running.Total);
        Assert.Equal(["start a"], running.Log);
        Assert.Single(running.Results);
        release.SetResult();
        Assert.Equal(2, (await WaitFinishedAsync(job.Id)).Done);
    }
}
