#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Covers;
using ComicBaeqqer.Web.Tests.Dialogs;
using ComicBaeqqer.Web.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Covers;

public sealed class CoverDialogLogicTests
{
    [Theory]
    [InlineData("", OldCoverHandling.Remove)]
    [InlineData(null, OldCoverHandling.Remove)]
    [InlineData("InnerCover", OldCoverHandling.InnerCover)]
    [InlineData("Story", OldCoverHandling.Story)]
    [InlineData("garbage", OldCoverHandling.Remove)]
    public void SettingValueMapsToHandlingAndBack(string? setting, OldCoverHandling expected)
    {
        var handling = CoverDialogLogic.FromSetting(setting);

        Assert.Equal(expected, handling);
        Assert.Equal(expected == OldCoverHandling.Remove ? "" : setting, CoverDialogLogic.ToSetting(handling));
    }

    [Fact]
    public void DescriptionNamesTheConsequence()
    {
        Assert.Contains("Papierkorb", CoverDialogLogic.Describe(CoverMode.Replace, OldCoverHandling.Remove));
        Assert.Contains("InnerCover", CoverDialogLogic.Describe(CoverMode.Replace, OldCoverHandling.InnerCover));
        Assert.Contains("Seitentyp", CoverDialogLogic.Describe(CoverMode.Add, OldCoverHandling.Remove));
    }

    [Fact]
    public void RowStatusShowsTheProblemOrTheAlternatives()
    {
        Assert.Equal("Cover gefunden", CoverDialogLogic.RowStatus(new CoverPlanItem("a", new OnlineCoverInfo("cv", "1", ["u"], null))));
        Assert.Equal("Cover gefunden (+2 alternative)", CoverDialogLogic.RowStatus(new CoverPlanItem("a", new OnlineCoverInfo("cv", "1", ["u", "v", "w"], null))));
        var none = new CoverPlanItem("a", new OnlineCoverInfo(null, null, [], "no issue id"));
        Assert.False(none.CanApply);
        Assert.Contains("no issue id", CoverDialogLogic.RowStatus(none));
        Assert.Contains("keine Online-Zuordnung", CoverDialogLogic.RowStatus(new CoverPlanItem("a", new OnlineCoverInfo(null, null, [], null))));
    }

    [Theory]
    [InlineData(false, "page", 2, 5, false, true)]
    [InlineData(false, "page", 6, 5, false, false)]
    [InlineData(false, "page", 0, 5, false, false)]
    [InlineData(false, "online", 2, 5, true, true)]
    [InlineData(false, "upload", 2, 5, false, false)]
    [InlineData(true, "online", 2, 5, true, false)]
    public void CanApplyNeedsAnImageOrAValidPage(bool busy, string source, int page, int count, bool image, bool expected) =>
        Assert.Equal(expected, CoverDialogLogic.CanApply(busy, source, page, count, image));
}

public sealed class CoverBulkDialogTests : DialogTestBase
{
    private readonly ICoverReplaceService _service = Substitute.For<ICoverReplaceService>();

    protected override void ConfigureOnline()
    {
        base.ConfigureOnline();
        Services.AddSingleton(_service);
    }

    private async Task<IDialogReference> OpenAsync(params string[] paths)
    {
        var dialogs = Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters { ["Request"] = new CoverBulkRequest(paths) };
        return await Provider.InvokeAsync(() => dialogs.ShowAsync<CoverBulkDialog>("t", parameters));
    }

    private void Plan(params CoverPlanItem[] items) =>
        _service.PlanOnlineAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>()).Returns(items);

    [Fact]
    public async Task ListsEveryFileAndPreselectsOnlyThoseWithACover()
    {
        Plan(new CoverPlanItem("a.cbz", new OnlineCoverInfo("cv", "1", ["http://x/a.jpg"], null)),
            new CoverPlanItem("b.cbz", new OnlineCoverInfo(null, null, [], "no issue id")));

        await OpenAsync("a.cbz", "b.cbz");

        Provider.WaitForAssertion(() => Assert.Equal(2, All("coverbulk-row").Count));
        Assert.Contains("1 von 2", El("coverbulk-summary").TextContent);
        Assert.Contains("Cover gefunden", All("coverbulk-status")[0].TextContent);
        Assert.Contains("Kein Cover", All("coverbulk-status")[1].TextContent);
        Assert.Contains("/api/images/remote", Provider.Find("img[alt='Online-Cover']").GetAttribute("src"));
    }

    [Fact]
    public async Task ConfirmingReturnsTheSelectedItemsAndStoresTheAutoTagOption()
    {
        Plan(new CoverPlanItem("a.cbz", new OnlineCoverInfo("cv", "1", ["http://x/a.jpg"], null)));
        var reference = await OpenAsync("a.cbz");
        Provider.WaitForAssertion(() => El("coverbulk-ok"));
        var box = El("coverbulk-autotag");
        (box.TagName.Equals("INPUT", StringComparison.OrdinalIgnoreCase) ? box : box.QuerySelector("input")!).Change(true);

        El("coverbulk-ok").Click();

        var result = await reference.Result;
        var choice = Assert.IsType<CoverBulkChoice>(result!.Data);
        Assert.Equal(["a.cbz"], choice.Items.Select(i => i.Path));
        Assert.Equal(OldCoverHandling.Remove, choice.Options.OldCover);
        await SettingsStore.Received().SaveAsync(Arg.Is<ComicBaeqqer.Tagging.Settings.AppSettings>(s => s.AutoTag.SetCoverOnline), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OkIsDisabledWhenNothingCanBeApplied()
    {
        Plan(new CoverPlanItem("b.cbz", new OnlineCoverInfo(null, null, [], "x")));

        await OpenAsync("b.cbz");

        Provider.WaitForAssertion(() => Assert.True(El("coverbulk-ok").HasAttribute("disabled")));
    }

    [Fact]
    public async Task PlanFailureIsShown()
    {
        _service.PlanOnlineAsync(default!, default, default).ReturnsForAnyArgs<Task<IReadOnlyList<CoverPlanItem>>>(_ => throw new InvalidOperationException("boom"));

        await OpenAsync("a.cbz");

        Provider.WaitForAssertion(() => Assert.Contains("boom", El("coverbulk-error").TextContent));
    }
}

public sealed class CoverActionsTests : EditorWorkspaceTestBase
{
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly ICoverReplaceService _covers = Substitute.For<ICoverReplaceService>();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public CoverActionsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        services.AddSingleton(_covers);
        _actions = new WorkspaceActions(Workspace, _jobs, _dialogs, _ui, services.BuildServiceProvider());
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
    }

    private async Task SelectManyAsync(params string[] names) =>
        await Workspace.SetSelectionAsync([.. names.Select(n => Entry(n))], Ct);

    [Fact]
    public async Task SingleCoverNeedsExactlyOneFile()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        var opened = false;
        _actions.CoverDialogOverride = _ => { opened = true; return Task.FromResult<FileResult?>(null); };

        await _actions.ReplaceCoverAsync();

        Assert.False(opened);
        await _ui.Received(1).ShowMessageAsync(Arg.Any<string>(), Arg.Is<string>(s => s.Contains("eine Datei")), Arg.Any<Severity>());
    }

    [Fact]
    public async Task SingleCoverOpensTheDialogForTheFileAndReportsSuccess()
    {
        await SelectManyAsync("a.cbz");
        CoverReplaceRequest? seen = null;
        _actions.CoverDialogOverride = request => { seen = request; return Task.FromResult<FileResult?>(FileResult.Ok(request.Path)); };

        await _actions.ReplaceCoverAsync();

        Assert.EndsWith("a.cbz", seen!.Path);
        _ui.Received().Notify(Arg.Is<string>(s => s.Contains("Cover")), NotificationLevel.Success);
    }

    [Fact]
    public async Task CancellingTheSingleDialogChangesNothing()
    {
        await SelectManyAsync("a.cbz");
        _actions.CoverDialogOverride = _ => Task.FromResult<FileResult?>(null);

        await _actions.ReplaceCoverAsync();

        _ui.DidNotReceive().Notify(Arg.Any<string>(), NotificationLevel.Success);
    }

    [Fact]
    public async Task BulkStartsAReplaceCoversJobWithTheConfirmedItemsOnly()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        var item = new CoverPlanItem("a.cbz", new OnlineCoverInfo("cv", "1", ["http://x/a.jpg"], null));
        var options = new CoverBatchOptions { OldCover = OldCoverHandling.InnerCover };
        _actions.CoverBulkDialogOverride = _ => Task.FromResult<CoverBulkChoice?>(new CoverBulkChoice([item], options));
        _covers.ApplyOnlineAsync(Arg.Any<IReadOnlyList<CoverPlanItem>>(), Arg.Any<CoverBatchOptions>(), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new BatchResult { Kind = BatchKind.ReplaceCovers, Files = [], Outcome = BatchOutcome.Succeeded });

        await _actions.SetCoversOnlineAsync();

        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.ReplaceCovers, _enqueued.Kind);
        Assert.Equal(["a.cbz"], _enqueued.Paths.Select(Path.GetFileName));
        await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
        await _covers.Received(1).ApplyOnlineAsync(Arg.Is<IReadOnlyList<CoverPlanItem>>(l => l.Count == 1), options, Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellingTheBulkDialogStartsNoJob()
    {
        await SelectManyAsync("a.cbz");
        _actions.CoverBulkDialogOverride = _ => Task.FromResult<CoverBulkChoice?>(null);

        await _actions.SetCoversOnlineAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public void AutoTagCoverStepFollowsTheSetting()
    {
        Assert.Null(_actions.CurrentAutoTagCoverOptions());

        Settings.Current.Returns(new ComicBaeqqer.Tagging.Settings.AppSettings { AutoTag = { SetCoverOnline = true, CoverKeepOldAs = "Story" } });

        Assert.Equal(OldCoverHandling.Story, _actions.CurrentAutoTagCoverOptions()!.OldCover);
    }

    [Fact]
    public async Task WithCoverStepRunsAfterTaggingAndPassesTheResultThrough()
    {
        var tagged = new BatchResult { Kind = BatchKind.AutoTag, Files = [FileResult.Ok("a.cbz")], Outcome = BatchOutcome.Succeeded };
        var covered = new BatchResult { Kind = BatchKind.AutoTag, Files = [FileResult.Ok("a.cbz") with { Warnings = ["Cover replaced"] }], Outcome = BatchOutcome.Succeeded };
        var options = new CoverBatchOptions();
        _covers.ApplyAfterTaggingAsync(tagged, options, Arg.Any<CancellationToken>()).Returns((covered, 0));

        var run = _actions.WithCoverStep((_, _, _) => Task.FromResult(tagged), options);
        var result = await run(["a.cbz"], new Progress<BatchProgress>(), Ct);

        Assert.Same(covered, result);
    }

    [Fact]
    public async Task WithCoverStepSwitchedOffReturnsTheOriginalRun()
    {
        Func<IReadOnlyList<string>, IProgress<BatchProgress>, CancellationToken, Task<BatchResult>> inner = (_, _, _) => Task.FromResult(new BatchResult { Kind = BatchKind.AutoTag, Files = [], Outcome = BatchOutcome.Succeeded });

        Assert.Same(inner, _actions.WithCoverStep(inner, null));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ACoverStepFailureKeepsTheTaggingResult()
    {
        var tagged = new BatchResult { Kind = BatchKind.AutoTag, Files = [FileResult.Ok("a.cbz")], Outcome = BatchOutcome.Succeeded };
        _covers.ApplyAfterTaggingAsync(default!, default!, default).ReturnsForAnyArgs<Task<(BatchResult, int)>>(_ => throw new InvalidOperationException("x"));

        var result = await _actions.WithCoverStep((_, _, _) => Task.FromResult(tagged), new CoverBatchOptions())(["a.cbz"], new Progress<BatchProgress>(), Ct);

        Assert.Same(tagged, result);
        _ui.Received().Notify(Arg.Any<string>(), NotificationLevel.Warning);
    }
}
