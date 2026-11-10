using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Online search, auto-identify and auto-tag actions of the workspace (spec 09 §1, §5, §9; plan 05; GD-13, GD-24, KI-REQ-09).</summary>
public sealed class OnlineActionsTests
{
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly ITaggingService _tagging = Substitute.For<ITaggingService>();
    private readonly IAutoTagOperation _operation = Substitute.For<IAutoTagOperation>();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IVolumeAssignmentStore _store = Substitute.For<IVolumeAssignmentStore>();
    private readonly AppSettings _appSettings = new();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public OnlineActionsTests()
    {
        _settings.Current.Returns(_appSettings);
        _settings.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>())));
        var services = new ServiceCollection()
            .AddSingleton(_tagging)
            .AddSingleton(_operation)
            .AddSingleton(_settings)
            .AddSingleton(_store)
            .AddSingleton<IMetadataFormatRegistry>(new MetadataFormatRegistry([new ComicBaeqqer.Core.Tags.ComicInfoFormat()]))
            .BuildServiceProvider();
        _workspace.WriteFormats.Returns(["cix"]);
        _workspace.CreateContext(Arg.Any<bool>(), Arg.Any<ConversionConfirmResult?>()).Returns(_ => TaggingContext.FromSettings(_appSettings));
        _jobs.Enqueue(Arg.Do<JobRequest>(r => _enqueued = r)).Returns(call =>
        {
            var r = call.Arg<JobRequest>();
            return new JobSnapshot { Id = r.Id, Title = r.Title, Kind = r.Kind, State = JobState.Queued, Paths = r.Paths };
        });
        _actions = new WorkspaceActions(_workspace, _jobs, _dialogs, _ui, services);
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static FileEntry File(string name, string folder = "X-Men") => new()
    {
        Name = name,
        Location = new FileLocation("Comics", folder + "/" + name),
        FullPath = "/srv/comics/" + folder + "/" + name,
    };

    private void Select(params FileEntry[] entries)
    {
        _workspace.Selection.Returns(entries);
        _workspace.Current.Returns(entries.Length > 0 ? entries[0] : null);
    }

    private void FileSetIs(FileSetKind kind, FileLocation? folder = null, Guid? project = null)
    {
        var set = Substitute.For<IFileSet>();
        set.Kind.Returns(kind);
        set.Folder.Returns(folder);
        set.ProjectId.Returns(project);
        _workspace.FileSet.Returns(set);
    }

    // ---- online search / auto identify ----

    [Fact]
    public async Task SearchOnlineNeedsExactlyOneFile()
    {
        Select(File("a.cbz"), File("b.cbz"));

        await _actions.SearchOnlineAsync(false);

        await _dialogs.DidNotReceiveWithAnyArgs().ShowOnlineSearchAsync(default!);
        await _ui.Received().ShowMessageAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MudBlazor.Severity>());
    }

    [Fact]
    public async Task SearchOnlinePassesTheFormTermsAndMergesTheChosenIssueIntoTheForm()
    {
        var entry = File("a.cbz");
        Select(entry);
        var form = new GenericMetadata { Series = " Batman ", Issue = "5", Year = 2016, IssueCount = 12 };
        _workspace.EditedMetadata.Returns(form);
        OnlineSearchRequest? request = null;
        _dialogs.ShowOnlineSearchAsync(Arg.Do<OnlineSearchRequest>(r => request = r)).Returns(Task.FromResult<OnlineSearchResult?>(new OnlineSearchResult("comicvine", "9", "i5", "5")));
        var merged = new GenericMetadata { Series = "Batman", Issue = "5", Title = "Merged" };
        _tagging.FetchAndMergeAsync(Arg.Any<GenericMetadata>(), Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OnlineMergeResult(OperationStatus.Success, merged, null, null)));

        await _actions.SearchOnlineAsync(literal: true);

        Assert.Equal("Batman", request!.SeriesName);
        Assert.Equal("5", request.IssueNumber);
        Assert.Equal(2016, request.Year);
        Assert.Equal(12, request.IssueCount);
        Assert.True(request.Literal);
        Assert.False(request.AutoIdentify);
        Assert.Equal("/srv/comics/X-Men/a.cbz", request.ArchivePath);
        Assert.NotSame(form, request.CurrentMetadata); // a copy
        await _tagging.Received(1).FetchAndMergeAsync(Arg.Is<GenericMetadata>(g => g.Series == " Batman "), Arg.Is<OnlineMatchRef>(m => m.IssueId == "i5" && m.SeriesId == "9"), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>());
        _workspace.Received(1).UpdateEditedMetadata(merged);
    }

    [Fact]
    public async Task CancelledDialogChangesNothing()
    {
        Select(File("a.cbz"));
        _dialogs.ShowOnlineSearchAsync(Arg.Any<OnlineSearchRequest>()).Returns(Task.FromResult<OnlineSearchResult?>(null));

        await _actions.SearchOnlineAsync(false);

        await _tagging.DidNotReceiveWithAnyArgs().FetchAndMergeAsync(default!, default!, default!, default!, Ct);
        _workspace.DidNotReceiveWithAnyArgs().UpdateEditedMetadata(default!);
    }

    [Fact]
    public async Task FetchFailureIsShownAsAnErrorAndTheFormStaysUntouched_GD24()
    {
        Select(File("a.cbz"));
        _dialogs.ShowOnlineSearchAsync(Arg.Any<OnlineSearchRequest>()).Returns(Task.FromResult<OnlineSearchResult?>(new OnlineSearchResult("comicvine", "9", "i5", "5")));
        _tagging.FetchAndMergeAsync(Arg.Any<GenericMetadata>(), Arg.Any<OnlineMatchRef>(), Arg.Any<TaggingContext>(), Arg.Any<ApplyMatchOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OnlineMergeResult(OperationStatus.FetchFailed, null, "Comic Vine encountered a Network error.", null)));

        await _actions.SearchOnlineAsync(false);

        await _ui.Received().ShowErrorAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("Network")), Arg.Any<string?>());
        _workspace.DidNotReceiveWithAnyArgs().UpdateEditedMetadata(default!);
    }

    [Fact]
    public async Task ThrownFetchErrorsAreShownToo()
    {
        Select(File("a.cbz"));
        _dialogs.ShowOnlineSearchAsync(Arg.Any<OnlineSearchRequest>()).Returns(Task.FromResult<OnlineSearchResult?>(new OnlineSearchResult("comicvine", "9", "i5", "5")));
        _tagging.FetchAndMergeAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Task.FromException<OnlineMergeResult>(new InvalidOperationException("kaputt")));

        await _actions.SearchOnlineAsync(false);

        await _ui.Received().ShowErrorAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("kaputt")), Arg.Any<string?>());
    }

    [Fact]
    public async Task EmptySeriesNameStillOpensTheDialogWhichNeverSearchesEmpty_KIREQ09()
    {
        Select(File("a.cbz"));
        _workspace.EditedMetadata.Returns(new GenericMetadata());
        OnlineSearchRequest? request = null;
        _dialogs.ShowOnlineSearchAsync(Arg.Do<OnlineSearchRequest>(r => request = r)).Returns(Task.FromResult<OnlineSearchResult?>(null));

        await _actions.SearchOnlineAsync(false);

        Assert.Equal("", request!.SeriesName);
    }

    [Fact]
    public async Task AutoIdentifyNeedsAnIssueNumber()
    {
        Select(File("a.cbz"));
        _workspace.EditedMetadata.Returns(new GenericMetadata { Series = "Batman" });

        await _actions.AutoIdentifyAsync();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowOnlineSearchAsync(default!);
        await _ui.Received().ShowMessageAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("Heftnummer")), Arg.Any<MudBlazor.Severity>());
    }

    [Fact]
    public async Task AutoIdentifyOpensTheDialogWithTheAutoIdentifyFlag()
    {
        Select(File("a.cbz"));
        _workspace.EditedMetadata.Returns(new GenericMetadata { Series = "Batman", Issue = "5" });
        OnlineSearchRequest? request = null;
        _dialogs.ShowOnlineSearchAsync(Arg.Do<OnlineSearchRequest>(r => request = r)).Returns(Task.FromResult<OnlineSearchResult?>(null));

        await _actions.AutoIdentifyAsync();

        Assert.True(request!.AutoIdentify);
    }

    // ---- auto tag ----

    private AutoTagOptions Fixed(params string[] ids) => new() { Scope = IdentificationScope.FixedVolumes, VolumeIds = ids, SaveOnLowConfidence = true };

    [Fact]
    public async Task AutoTagWithoutSelectionOrFormatsExplainsWhy()
    {
        Select();
        await _actions.AutoTagAsync();
        await _ui.Received().ShowMessageAsync("Auto-Tag", Arg.Is<string>(m => m.Contains("Keine Archive")), Arg.Any<MudBlazor.Severity>());

        Select(File("a.cbz"));
        _workspace.WriteFormats.Returns([]);
        await _actions.AutoTagAsync();
        await _ui.Received().ShowMessageAsync(Arg.Is<string>(t => t.Contains("Schreibformat")), Arg.Any<string>(), Arg.Any<MudBlazor.Severity>());
        await _dialogs.DidNotReceiveWithAnyArgs().ShowAutoTagStartAsync(default!);
    }

    [Fact]
    public async Task AutoTagStartsWithFoldersAndContextAndEnqueuesAJobPerFileList()
    {
        Select(File("a.cbz"), File("b.cbz"), File("c.cbz", "Batman"));
        FileSetIs(FileSetKind.Folder, new FileLocation("Comics", "X-Men"));
        AutoTagStartRequest? request = null;
        _dialogs.ShowAutoTagStartAsync(Arg.Do<AutoTagStartRequest>(r => request = r)).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(Fixed("4605"), false)));
        var batch = new BatchResult { Kind = BatchKind.AutoTag, Files = [], Outcome = BatchOutcome.Succeeded };
        _operation.RunAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<AutoTagBatchOptions>(), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(batch));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        Assert.Equal(3, request!.FileCount);
        Assert.Equal(2, request.Folders.Count);
        Assert.Equal(new FileLocation("Comics", "X-Men"), request.CurrentFolder);
        Assert.Null(request.ProjectId);
        Assert.NotEmpty(request.WriteFormatNames);
        Assert.Equal(BatchKind.AutoTag, _enqueued!.Kind);
        Assert.Equal(["/srv/comics/X-Men/a.cbz", "/srv/comics/X-Men/b.cbz", "/srv/comics/Batman/c.cbz"], _enqueued.Paths);
        Assert.Contains("3 Dateien", _enqueued.Title);

        var result = await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
        Assert.Same(batch, result);
        await _operation.Received(1).RunAsync(_enqueued.Paths, Arg.Is<AutoTagBatchOptions>(o => o.AutoTag.VolumeIds.SequenceEqual(new[] { "4605" }) && o.Context.WriteFormats.Count > 0), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProjectAutoTagCarriesTheProjectIdIntoTheJob()
    {
        var project = Guid.NewGuid();
        Select(File("a.cbz"));
        FileSetIs(FileSetKind.Project, null, project);
        AutoTagStartRequest? request = null;
        _dialogs.ShowAutoTagStartAsync(Arg.Do<AutoTagStartRequest>(r => request = r)).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false)));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        Assert.Equal(project, request!.ProjectId);
        Assert.Null(request.CurrentFolder);
        Assert.Equal(project, _enqueued!.ProjectId);
    }

    [Fact]
    public async Task CancellingTheStartDialogEnqueuesNothing()
    {
        Select(File("a.cbz"));
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(null));

        await _actions.AutoTagAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task UnsavedChangesAreHandledBeforeTheBatch()
    {
        Select(File("a.cbz"));
        _workspace.IsDirty.Returns(true);
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Cancel));

        await _actions.AutoTagAsync();
        await _dialogs.DidNotReceiveWithAnyArgs().ShowAutoTagStartAsync(default!);

        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Discard));
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(null));
        await _actions.AutoTagAsync();
        await _dialogs.Received(1).ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>());
    }

    [Fact]
    public async Task MissingFilesAreSkippedWithAHint()
    {
        Select(File("a.cbz"), File("gone.cbz") with { State = FileEntryState.Missing });
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false)));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        Assert.Equal(["/srv/comics/X-Men/a.cbz"], _enqueued!.Paths);
        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("übersprungen")), Arg.Any<NotificationLevel>());
    }

    [Fact]
    public async Task DefaultsAndRememberedVolumesArePersisted()
    {
        Select(File("a.cbz"));
        FileSetIs(FileSetKind.Folder, new FileLocation("Comics", "X-Men"));
        var options = Fixed("4605") with { Hints = new IdentificationHints { UseYear = false, AssumeIssueOne = true } };
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(options, true)));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.AutoTag.SaveOnLowConfidence && !s.AutoTag.UseYearWhenIdentifying && s.AutoTag.AssumeIssueOne), Arg.Any<CancellationToken>());
        await _store.Received(1).SetAsync(VolumeAssignmentScope.Folder, "Comics:/X-Men", Arg.Is<IReadOnlyList<ComicVineId>>(l => l.Single().Id == "4605"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailingStoreOrSettingsNeverStopTheBatch()
    {
        Select(File("a.cbz"));
        FileSetIs(FileSetKind.Folder, new FileLocation("Comics", "X-Men"));
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(Fixed("4605"), true)));
        _settings.SaveAsync(default!, Ct).ReturnsForAnyArgs(_ => Task.FromException<SettingsValidationResult>(new IOException("ro")));
        _store.SetAsync(default, default!, default!, Ct).ReturnsForAnyArgs(_ => Task.FromException(new NotImplementedException()));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        Assert.NotNull(_enqueued);
        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("Volume-Zuordnung")), Arg.Any<NotificationLevel>());
    }

    private static JobSnapshot Finished(JobState state, params FileResult[] files) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Auto-Tag",
        Kind = BatchKind.AutoTag,
        State = state,
        Results = files,
        Total = files.Length,
        Done = files.Length,
        Result = new BatchResult { Kind = BatchKind.AutoTag, Files = files, Outcome = state == JobState.Succeeded ? BatchOutcome.Succeeded : BatchOutcome.CompletedWithErrors },
    };

    private async Task RunAutoTagFinishing(JobSnapshot finished)
    {
        Select(File("a.cbz"));
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false)));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(finished);
        _jobs.Get(finished.Id).Returns(finished);
        await _actions.AutoTagAsync();
    }

    [Fact]
    public async Task AllSuccessShowsTheSummaryAndReloadsTheForm()
    {
        await RunAutoTagFinishing(Finished(JobState.Succeeded, FileResult.Ok("a"), FileResult.Ok("b")));

        await _ui.Received(1).ShowMessageAsync("Auto-Tag-Zusammenfassung", Arg.Is<string>(m => m.Contains("2 Archiv(en)")), Arg.Any<MudBlazor.Severity>());
        await _workspace.Received(1).ReloadCurrentAsync(Arg.Any<CancellationToken>());
        await _dialogs.DidNotReceiveWithAnyArgs().ShowAutoTagReviewAsync(default!);
    }

    [Fact]
    public async Task ReviewIsOfferedForMultipleAndLowConfidenceAndOpensTheDialogWithTheirOwnPaths_GD13()
    {
        var multiple = new AutoTagFileResult("/srv/comics/X-Men/b.cbz", OperationStatus.MultipleMatches, "m");
        var low = new AutoTagFileResult("/srv/comics/X-Men/c.cbz", OperationStatus.LowConfidence, "l");
        var finished = Finished(JobState.CompletedWithErrors, FileResult.Ok("a"), multiple, low, FileResult.Fail("d", OperationStatus.NoMatch, "n"));
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        AutoTagReviewRequest? request = null;
        _dialogs.ShowAutoTagReviewAsync(Arg.Do<AutoTagReviewRequest>(r => request = r)).Returns(Task.FromResult<AutoTagReviewResult?>(new AutoTagReviewResult([low])));

        await RunAutoTagFinishing(finished);

        await _ui.Received(1).ConfirmAsync("Auto-Tag-Zusammenfassung", Arg.Is<string>(m => m.Contains("mehreren Treffern") && m.Contains("ohne Treffer")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        Assert.Equal(["/srv/comics/X-Men/b.cbz", "/srv/comics/X-Men/c.cbz"], request!.Items.Select(i => i.Path));
        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("1 Archiv")), NotificationLevel.Success);
    }

    [Fact]
    public async Task DecliningTheReviewOpensNothing()
    {
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(false));

        await RunAutoTagFinishing(Finished(JobState.CompletedWithErrors, new AutoTagFileResult("/x/b.cbz", OperationStatus.MultipleMatches)));

        await _dialogs.DidNotReceiveWithAnyArgs().ShowAutoTagReviewAsync(default!);
    }

    [Fact]
    public async Task FailedJobShowsAnErrorInsteadOfASummary()
    {
        await RunAutoTagFinishing(Finished(JobState.Failed) with { Message = "boom" });

        await _ui.Received().ShowErrorAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("boom")), Arg.Any<string?>());
    }

    [Fact]
    public async Task BackgroundRunOnlyNotifies()
    {
        Select(File("a.cbz"));
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false)));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("Hintergrund")), NotificationLevel.Info);
        await _ui.DidNotReceiveWithAnyArgs().ShowMessageAsync(default!, default!, default);
    }

    [Fact]
    public async Task ReviewOfAnUnknownOrEmptyJobExplainsInsteadOfOpeningTheDialog()
    {
        await _actions.ReviewAutoTagResultsAsync(Guid.NewGuid());
        var noReview = Finished(JobState.Succeeded, FileResult.Ok("a"));
        _jobs.Get(noReview.Id).Returns(noReview);
        await _actions.ReviewAutoTagResultsAsync(noReview.Id);

        await _ui.Received(2).ShowMessageAsync("Treffer prüfen", Arg.Any<string>(), Arg.Any<MudBlazor.Severity>());
        await _dialogs.DidNotReceiveWithAnyArgs().ShowAutoTagReviewAsync(default!);
    }

    [Fact]
    public async Task ReviewTakesClearTagsAndAutoImprintFromTheStartOptionsOfTheRun()
    {
        var low = new AutoTagFileResult("/srv/comics/X-Men/c.cbz", OperationStatus.LowConfidence, "l");
        var job = Finished(JobState.NeedsUserAction, low) with { StartOptions = new AutoTagOptions { ClearExistingTags = true, AutoImprint = true } };
        _jobs.Get(job.Id).Returns(job);
        _appSettings.AutoTag.ClearTags = false;
        AutoTagReviewRequest? request = null;
        _dialogs.ShowAutoTagReviewAsync(Arg.Do<AutoTagReviewRequest>(r => request = r)).Returns(Task.FromResult<AutoTagReviewResult?>(null));

        await _actions.ReviewAutoTagResultsAsync(job.Id);

        Assert.True(request!.ClearTags);
        Assert.True(request.AutoImprint);
    }

    [Fact]
    public async Task ReviewWithoutStartOptionsLeavesTheDialogToTheSettings()
    {
        var job = Finished(JobState.NeedsUserAction, new AutoTagFileResult("/x/c.cbz", OperationStatus.LowConfidence, "l"));
        _jobs.Get(job.Id).Returns(job);
        AutoTagReviewRequest? request = null;
        _dialogs.ShowAutoTagReviewAsync(Arg.Do<AutoTagReviewRequest>(r => request = r)).Returns(Task.FromResult<AutoTagReviewResult?>(null));

        await _actions.ReviewAutoTagResultsAsync(job.Id);

        Assert.Null(request!.ClearTags);
        Assert.Null(request.AutoImprint);
    }

    [Fact]
    public async Task ReviewResultsAndSkipsAreHandedToTheJobService()
    {
        var written = new AutoTagFileResult("/x/b.cbz", OperationStatus.Success);
        var job = Finished(JobState.NeedsUserAction, new AutoTagFileResult("/x/b.cbz", OperationStatus.MultipleMatches), new AutoTagFileResult("/x/c.cbz", OperationStatus.LowConfidence));
        _jobs.Get(job.Id).Returns(job);
        _dialogs.ShowAutoTagReviewAsync(Arg.Any<AutoTagReviewRequest>()).Returns(Task.FromResult<AutoTagReviewResult?>(new AutoTagReviewResult([written], ["/x/c.cbz"])));
        IReadOnlyList<FileResult>? replaced = null;
        _jobs.UpdateResultsAsync(job.Id, Arg.Do<IReadOnlyList<FileResult>>(r => replaced = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<JobSnapshot?>(job with { State = JobState.Succeeded }));

        await _actions.ReviewAutoTagResultsAsync(job.Id);

        Assert.Equal(["/x/b.cbz", "/x/c.cbz"], replaced!.Select(r => r.Path));
        Assert.Equal([OperationStatus.Success, OperationStatus.Skipped], replaced!.Select(r => r.Status));
        _ui.Received().Notify(Arg.Is<string>(m => m.Contains("erfolgreich beendet")), NotificationLevel.Success);
    }

    [Fact]
    public async Task ReviewThatSkipsNothingAndWritesNothingLeavesTheJobAlone()
    {
        var job = Finished(JobState.NeedsUserAction, new AutoTagFileResult("/x/b.cbz", OperationStatus.MultipleMatches));
        _jobs.Get(job.Id).Returns(job);
        _dialogs.ShowAutoTagReviewAsync(Arg.Any<AutoTagReviewRequest>()).Returns(Task.FromResult<AutoTagReviewResult?>(new AutoTagReviewResult([], [])));

        await _actions.ReviewAutoTagResultsAsync(job.Id);

        await _jobs.DidNotReceiveWithAnyArgs().UpdateResultsAsync(default, default!, Ct);
    }

    [Fact]
    public async Task TheStartOptionsOfTheRunAreStoredInTheJobRequestAndTheRemoveSwitchIsPersisted()
    {
        Select(File("a.cbz"));
        var options = new AutoTagOptions { ClearExistingTags = true };
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(options, false, RemoveFromList: true)));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null);

        await _actions.AutoTagAsync();

        Assert.Same(options, _enqueued!.StartOptions);
        await _settings.Received().SaveAsync(Arg.Is<AppSettings>(s => s.AutoTag.RemoveFromListAfterSuccess), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveFromListHidesTheSuccessfulFilesAndKeepsTheOthers()
    {
        var okEntry = File("a.cbz");
        var badEntry = File("b.cbz");
        Select(okEntry, badEntry);
        var policy = Substitute.For<IFileAccessPolicy>();
        policy.ToLocation(Arg.Any<string>()).Returns(call => new FileLocation("Comics", "X-Men/" + Path.GetFileName(call.ArgAt<string>(0))));
        var set = Substitute.For<IFileSet>();
        set.Kind.Returns(FileSetKind.Folder);
        _workspace.FileSet.Returns(set);
        var services = new ServiceCollection()
            .AddSingleton(_tagging).AddSingleton(_operation).AddSingleton(_settings).AddSingleton(_store).AddSingleton(policy)
            .AddSingleton<IMetadataFormatRegistry>(new MetadataFormatRegistry([new ComicBaeqqer.Core.Tags.ComicInfoFormat()]))
            .BuildServiceProvider();
        var actions = new WorkspaceActions(_workspace, _jobs, _dialogs, _ui, services);
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false, RemoveFromList: true)));
        var finished = Finished(JobState.CompletedWithErrors, FileResult.Ok("/srv/comics/X-Men/a.cbz"), FileResult.Fail("/srv/comics/X-Men/b.cbz", OperationStatus.NoMatch, "n"));
        actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(finished);
        _jobs.Get(finished.Id).Returns(finished);

        await actions.AutoTagAsync();

        set.Received(1).HideEntries(Arg.Is<IReadOnlyCollection<FileLocation>>(l => l.Count == 1 && l.Single().RelativePath == "X-Men/a.cbz"));
        await _workspace.Received().SetSelectionAsync(Arg.Is<IReadOnlyList<FileEntry>>(s => s.Count == 1 && s[0].Name == "b.cbz"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithoutTheRemoveSwitchTheListStaysAsItIs()
    {
        Select(File("a.cbz"));
        var set = Substitute.For<IFileSet>();
        _workspace.FileSet.Returns(set);
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false)));
        var finished = Finished(JobState.Succeeded, FileResult.Ok("/srv/comics/X-Men/a.cbz"));
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(finished);
        _jobs.Get(finished.Id).Returns(finished);

        await _actions.AutoTagAsync();

        set.DidNotReceiveWithAnyArgs().HideEntries(default!);
    }
}
