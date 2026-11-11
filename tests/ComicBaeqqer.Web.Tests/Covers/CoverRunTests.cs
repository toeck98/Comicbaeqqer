#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Covers;
using ComicBaeqqer.Web.Tests.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Covers;

// Plan 15 15.4 (package J3): "Cover austauschen" for several files. Every choice is written by the foreground lane, the dialog does not
// wait, one change log id covers the whole run, and a single file takes the same way.
public sealed class CoverRunActionTests : IAsyncDisposable
{
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly ICoverReplaceService _covers = Substitute.For<ICoverReplaceService>();
    private readonly IUndoJournal _journal = Substitute.For<IUndoJournal>();
    private readonly JobService _jobs;
    private readonly WorkspaceActions _actions;
    private readonly List<Guid?> _logJobIds = [];
    private readonly List<CoverApplyRequest> _applied = [];

    public CoverRunActionTests()
    {
        _jobs = new JobService(Substitute.For<IProjectStore>(), Substitute.For<IFileAccessPolicy>(), TimeProvider.System, NullLogger<JobService>.Instance, _journal);
        _jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        var services = new ServiceCollection().AddSingleton(_covers).BuildServiceProvider();
        _actions = new WorkspaceActions(_workspace, _jobs, _dialogs, _ui, services);
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.StopAsync(CancellationToken.None);
        _jobs.Dispose();
    }

    // Completes when a toast with this level and text is shown (the toasts of a write come from a continuation after the write).
    private Task Notified(NotificationLevel level, string text)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.When(u => u.Notify(Arg.Is<string>(s => s.Contains(text)), level)).Do(_ => seen.TrySetResult());
        return seen.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static FileEntry Entry(string name) => new() { Name = name, Location = new FileLocation("Test", name), FullPath = "/srv/" + name };

    private void Select(params string[] names) => _workspace.Selection.Returns([.. names.Select(Entry)]);

    private void ApplyReturns(Func<CoverApplyRequest, Task<FileResult>> result) =>
        _covers.ApplyAsync(default!, default).ReturnsForAnyArgs(call =>
        {
            var request = call.Arg<CoverApplyRequest>();
            _logJobIds.Add(ChangeLogContext.Current?.JobId);
            _applied.Add(request);
            return result(request);
        });

    private static CoverChoice Choice(string name, int? afterCover = null) =>
        new(new CoverFile("/srv/" + name, null), new CoverApplyRequest { Path = "/srv/" + name, SourcePage = afterCover is null ? 2 : null }, afterCover);

    // Opens the "dialog": hands the request to the test and stays open until the test closes it.
    private (Task<CoverReplaceRequest> Opened, TaskCompletionSource<CoverReplaceResult?> Close) FakeDialog()
    {
        var opened = new TaskCompletionSource<CoverReplaceRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = new TaskCompletionSource<CoverReplaceResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _actions.CoverDialogOverride = request =>
        {
            opened.TrySetResult(request);
            return close.Task;
        };
        return (opened.Task, close);
    }

    private async Task<JobSnapshot> WaitFinishedAsync(Guid id)
    {
        var finished = new TaskCompletionSource<JobSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _jobs.Subscribe(s =>
        {
            if (s.Id == id && s.IsFinished)
            {
                finished.TrySetResult(s);
            }
        });
        if (_jobs.Get(id) is { IsFinished: true } now)
        {
            return now;
        }

        return await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task SeveralFilesOpenTheDialogWithAllOfThem()
    {
        Select("a.cbz", "b.cbz", "c.cbz");
        CoverReplaceRequest? seen = null;
        _actions.CoverDialogOverride = request => { seen = request; return Task.FromResult<CoverReplaceResult?>(null); };

        await _actions.ReplaceCoverAsync();

        Assert.Equal(["/srv/a.cbz", "/srv/b.cbz", "/srv/c.cbz"], seen!.Files.Select(f => f.Path));
        await _ui.DidNotReceive().ShowMessageAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Severity>());
    }

    [Fact]
    public async Task NothingSelectedShowsAHintAndOpensNoDialog()
    {
        Select();
        var opened = false;
        _actions.CoverDialogOverride = _ => { opened = true; return Task.FromResult<CoverReplaceResult?>(null); };

        await _actions.ReplaceCoverAsync();

        Assert.False(opened);
        await _ui.Received(1).ShowMessageAsync(Arg.Any<string>(), Arg.Is<string>(s => s.Contains("mindestens eine Datei")), Arg.Any<Severity>());
    }

    [Fact]
    public async Task TheChoiceIsWrittenByTheForegroundLaneAndTheDialogDoesNotWait()
    {
        Select("a.cbz");
        var gate = new TaskCompletionSource();
        ApplyReturns(async request =>
        {
            await gate.Task;
            return FileResult.Ok(request.Path);
        });
        var done = Notified(NotificationLevel.Success, "geändert");
        var (opened, close) = FakeDialog();
        var action = _actions.ReplaceCoverAsync();
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var write = request.Write!(Choice("a.cbz")); // returns at once, the write is queued in the foreground lane

        Assert.False(write.IsCompleted);
        var queued = _jobs.GetJobs().Single();
        Assert.Equal(JobLane.Foreground, queued.Lane);
        Assert.Equal(BatchKind.ReplaceCovers, queued.Kind);
        _ui.Received().Notify("Cover wird ausgetauscht …", NotificationLevel.Info);
        _ui.DidNotReceive().Notify(Arg.Any<string>(), NotificationLevel.Success); // "geändert" only when the write is done

        gate.SetResult();
        Assert.Equal(OperationStatus.Success, (await write.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Status);
        close.SetResult(new CoverReplaceResult([], []));
        await action.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await done;
    }

    [Fact]
    public async Task AFailedWriteIsReportedAndTheResultCarriesTheError()
    {
        Select("a.cbz");
        ApplyReturns(request => Task.FromResult(FileResult.Fail(request.Path, OperationStatus.WriteFailed, "disk full")));
        var reported = Notified(NotificationLevel.Error, "a.cbz");
        var (opened, close) = FakeDialog();
        var action = _actions.ReplaceCoverAsync();
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var result = await request.Write!(Choice("a.cbz")).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        close.SetResult(new CoverReplaceResult([], []));
        await action.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        await reported;
    }

    [Fact]
    public async Task AllWritesOfARunShareOneChangeLogIdAndTheFirstJobCarriesIt()
    {
        Select("a.cbz", "b.cbz");
        ApplyReturns(request => Task.FromResult(FileResult.Ok(request.Path)));
        var summary = Notified(NotificationLevel.Success, "2 Archiv");
        var (opened, close) = FakeDialog();
        var action = _actions.ReplaceCoverAsync();
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await request.Write!(Choice("a.cbz")).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await request.Write!(Choice("b.cbz")).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        close.SetResult(new CoverReplaceResult([], []));
        await action.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(2, _logJobIds.Count);
        Assert.NotNull(_logJobIds[0]);
        Assert.Equal(_logJobIds[0], _logJobIds[1]);
        var jobs = _jobs.GetJobs().OrderBy(j => j.Title).ToList();
        Assert.Equal(2, jobs.Count);
        Assert.Single(jobs, j => j.Id == _logJobIds[0]); // exactly one job is the undo handle of the run
        await summary;
    }

    [Fact]
    public async Task TheUndoHandleOfARunOffersTheUndo()
    {
        Select("a.cbz");
        ApplyReturns(request => Task.FromResult(FileResult.Ok(request.Path)));
        _journal.CanUndo(Arg.Any<Guid>()).Returns(true);
        var (opened, close) = FakeDialog();
        var action = _actions.ReplaceCoverAsync();
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await request.Write!(Choice("a.cbz")).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        close.SetResult(new CoverReplaceResult([], []));
        await action.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var job = await WaitFinishedAsync(_logJobIds[0]!.Value);
        Assert.True(job.CanUndo);
    }

    [Fact]
    public async Task TheRuleFirstPageAfterTheCoverIsResolvedWhenTheWriteRuns()
    {
        Select("a.cbz");
        _covers.FindCoverIndexAsync("/srv/a.cbz", Arg.Any<CancellationToken>()).Returns(3);
        ApplyReturns(request => Task.FromResult(FileResult.Ok(request.Path)));
        var (opened, close) = FakeDialog();
        var action = _actions.ReplaceCoverAsync();
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await request.Write!(Choice("a.cbz", afterCover: 1)).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        close.SetResult(new CoverReplaceResult([], []));
        await action.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(4, _applied.Single().SourcePage);
    }

    [Fact]
    public async Task ClosingTheDialogWhileWritesAreOpenKeepsThemRunning()
    {
        Select("a.cbz");
        var gate = new TaskCompletionSource();
        ApplyReturns(async request =>
        {
            await gate.Task;
            return FileResult.Ok(request.Path);
        });
        var (opened, close) = FakeDialog();
        var action = _actions.ReplaceCoverAsync();
        var request = await opened.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var write = request.Write!(Choice("a.cbz"));

        close.SetResult(new CoverReplaceResult([], []));
        await action.WaitAsync(TimeSpan.FromSeconds(10), Ct); // the action returns although the write is still open

        _ui.Received().Notify(Arg.Is<string>(s => s.Contains("im Hintergrund")), NotificationLevel.Info);
        gate.SetResult();
        Assert.Equal(OperationStatus.Success, (await write.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Status);
    }
}

// The dialog walks through the files, hands every choice to the caller and shows the status per file.
public sealed class CoverReplaceDialogTests : DialogTestBase
{
    private readonly ICoverReplaceService _service = Substitute.For<ICoverReplaceService>();

    protected override void ConfigureOnline()
    {
        base.ConfigureOnline();
        Services.AddSingleton(_service);
    }

    public CoverReplaceDialogTests()
    {
        var archive = Substitute.For<IComicArchive>();
        archive.GetPageNames().Returns(["1.jpg", "2.jpg", "3.jpg"]);
        archive.GetCapabilities().Returns(new ArchiveCapabilities(true, true, false, true, null, null));
        ArchiveFactory.Open(Arg.Any<string>()).Returns(archive);
        _service.FindCoverIndexAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(0);
        // every file has an online cover that is fetched at once, so the file can be applied
        _service.FindOnlineCoversAsync(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.Metadata.GenericMetadata?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call => new OnlineCoverInfo("cv", "1", ["http://x/" + Path.GetFileName(call.ArgAt<string>(0)) + ".jpg"], null));
        _service.FetchCoverAsync(Arg.Any<string>(), Arg.Any<CoverImageOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => new CoverPrepareResult(new PreparedCover([1, 2, 3], "c.jpg", 10, 10, "image/jpeg", false), null));
    }

    private readonly List<CoverChoice> _choices = [];
    private readonly List<TaskCompletionSource<FileResult>> _writes = [];
    private readonly List<string> _skipped = [];

    private async Task<IDialogReference> OpenAsync(params string[] names)
    {
        var request = new CoverReplaceRequest([.. names.Select(n => new CoverFile("/srv/" + n, null))])
        {
            Write = choice =>
            {
                _choices.Add(choice);
                var source = new TaskCompletionSource<FileResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                _writes.Add(source);
                return source.Task;
            },
            Skipped = _skipped.Add,
        };
        var dialogs = Services.GetRequiredService<IDialogService>();
        var reference = await Provider.InvokeAsync(() => dialogs.ShowAsync<CoverReplaceDialog>("t", new DialogParameters { ["Request"] = request }));
        WaitUntil(() => Assert.False(El("cover-apply").HasAttribute("disabled")));
        return reference;
    }

    private void WaitForTitle(string text) => WaitUntil(() => Assert.Contains(text, El("cover-title").TextContent));

    [Fact]
    public async Task TheDialogWalksThroughTheFilesAndHandsEveryChoiceOver()
    {
        await OpenAsync("a.cbz", "b.cbz");
        WaitForTitle("1 von 2");

        El("cover-apply").Click();

        WaitForTitle("2 von 2");
        WaitUntil(() => Assert.False(El("cover-apply").HasAttribute("disabled")));
        El("cover-apply").Click();
        Assert.Equal(["/srv/a.cbz", "/srv/b.cbz"], _choices.Select(c => c.File.Path));
        Assert.All(_choices, c => Assert.NotNull(c.Apply.Image));
    }

    [Fact]
    public async Task TheDialogMovesOnAtOnceAndShowsTheStatusOfEveryFile()
    {
        var reference = await OpenAsync("a.cbz", "b.cbz");

        El("cover-apply").Click(); // the write of a.cbz is still open

        WaitForTitle("2 von 2");
        Assert.Equal("waiting", El("cover-status").GetAttribute("data-state"));
        Assert.Contains("wartet", El("cover-status-text").TextContent);
        Assert.False(reference.Result.IsCompleted);

        _writes[0].SetResult(FileResult.Ok("/srv/a.cbz"));
        WaitUntil(() => Assert.Equal("saved", El("cover-status").GetAttribute("data-state")));
    }

    [Fact]
    public async Task SkipAndBackMoveBetweenTheFiles()
    {
        await OpenAsync("a.cbz", "b.cbz", "c.cbz");
        WaitForTitle("1 von 3");
        Assert.True(El("cover-back").HasAttribute("disabled"));

        El("cover-skip").Click();
        WaitForTitle("2 von 3");
        Assert.Equal(["/srv/a.cbz"], _skipped);
        Assert.Empty(_choices);

        El("cover-back").Click();
        WaitForTitle("1 von 3");
        WaitUntil(() => Assert.False(El("cover-apply").HasAttribute("disabled")));
        El("cover-apply").Click();
        Assert.Equal(["/srv/a.cbz"], _choices.Select(c => c.File.Path));
        WaitForTitle("2 von 3");
    }

    [Fact]
    public async Task TheRuleForAllHandsOverEveryRemainingFileWithoutAChoice()
    {
        await OpenAsync("a.cbz", "b.cbz", "c.cbz");
        WaitForTitle("1 von 3");
        El("cover-skip").Click(); // a.cbz is skipped, the rule applies to b.cbz and c.cbz
        WaitForTitle("2 von 3");

        El("cover-rule-apply").Click();

        Assert.Equal(["/srv/b.cbz", "/srv/c.cbz"], _choices.Select(c => c.File.Path));
        Assert.All(_choices, c => Assert.Equal(1, c.PagesAfterCover)); // first page after the current cover
        Assert.All(_choices, c => Assert.Null(c.Apply.Image));
        Assert.Equal(2, All("cover-status").Count);
    }

    [Fact]
    public async Task TheRulePageNumberIsAFixedSourcePage()
    {
        await OpenAsync("a.cbz", "b.cbz");
        WaitForTitle("1 von 2");
        var radios = El("cover-rule").QuerySelectorAll("input[type=radio]");
        radios[0].Click();
        El("cover-rule-page").Change("3");

        El("cover-rule-apply").Click();

        Assert.Equal(2, _choices.Count);
        Assert.All(_choices, c => Assert.Null(c.PagesAfterCover));
        Assert.All(_choices, c => Assert.Equal(2, c.Apply.SourcePage)); // page 3 = archive index 2
    }

    [Fact]
    public async Task AFailedWriteStaysVisibleAndCanBeRetried()
    {
        var reference = await OpenAsync("a.cbz");
        El("cover-apply").Click();

        _writes[0].SetResult(FileResult.Fail("/srv/a.cbz", OperationStatus.WriteFailed, "disk full"));

        WaitUntil(() => Assert.Equal("failed", El("cover-status").GetAttribute("data-state")));
        Assert.Contains("disk full", El("cover-status-text").TextContent);
        Assert.False(reference.Result.IsCompleted);

        El("cover-retry").Click();

        Assert.Equal(2, _choices.Count);
        WaitUntil(() => Assert.Equal("waiting", El("cover-status").GetAttribute("data-state")));
        _writes[1].SetResult(FileResult.Ok("/srv/a.cbz"));
        var result = await reference.Result.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
        var data = Assert.IsType<CoverReplaceResult>(result!.Data);
        Assert.Equal(["/srv/a.cbz"], data.Results.Select(r => r.Path));
    }

    [Fact]
    public async Task TheDialogClosesByItselfWhenEverythingIsSaved()
    {
        var reference = await OpenAsync("a.cbz");
        El("cover-apply").Click();
        Assert.False(reference.Result.IsCompleted);

        _writes[0].SetResult(FileResult.Ok("/srv/a.cbz"));

        var result = await reference.Result.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
        Assert.False(result!.Canceled);
    }

    [Fact]
    public async Task ASingleFileDoesNotShowTheWalkThroughControls()
    {
        await OpenAsync("a.cbz");

        Assert.False(Has("cover-skip"));
        Assert.False(Has("cover-rule-apply"));
    }
}
