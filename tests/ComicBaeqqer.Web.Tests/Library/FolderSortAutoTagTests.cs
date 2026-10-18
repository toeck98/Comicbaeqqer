#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Sorting;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Library;

// Plan 14 14.3 (package S3): the sorting step of the auto-tag chain after the library step, its interplay with the library switch
// (all four combinations of the table), the shared job id, errors that do not abort the job, the summary and the persisted switch.
public sealed class FolderSortAutoTagTests
{
    private const string Down = "/srv/down";
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IAutoTagOperation _operation = Substitute.For<IAutoTagOperation>();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly ILibraryFilingService _filing = Substitute.For<ILibraryFilingService>();
    private readonly IFolderSortService _sorting = Substitute.For<IFolderSortService>();
    private readonly AppSettings _appSettings = new();
    private readonly WorkspaceActions _actions;
    private readonly BatchResult _tagged;
    private JobRequest? _enqueued;

    public FolderSortAutoTagTests()
    {
        _settings.Current.Returns(_appSettings);
        _settings.SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>())));
        var services = new ServiceCollection()
            .AddSingleton(Substitute.For<ITaggingService>())
            .AddSingleton(_operation)
            .AddSingleton(_settings)
            .AddSingleton(_filing)
            .AddSingleton(_sorting)
            .AddSingleton<IMetadataFormatRegistry>(new MetadataFormatRegistry([new ComicInfoFormat()]))
            .BuildServiceProvider();
        _workspace.WriteFormats.Returns(["cix"]);
        _workspace.CreateContext(Arg.Any<bool>(), Arg.Any<ConversionConfirmResult?>()).Returns(_ => TaggingContext.FromSettings(_appSettings));
        _jobs.Enqueue(Arg.Do<JobRequest>(r => _enqueued = r)).Returns(call =>
        {
            var r = call.Arg<JobRequest>();
            return new JobSnapshot { Id = r.Id, Title = r.Title, Kind = r.Kind, State = JobState.Queued, Paths = r.Paths };
        });
        _actions = new WorkspaceActions(_workspace, _jobs, _dialogs, _ui, services) { FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(null) };

        var entries = new[] { File("a.cbz"), File("b.cbz") };
        _workspace.Selection.Returns(entries);
        _workspace.Current.Returns(entries[0]);
        _tagged = new BatchResult
        {
            Kind = BatchKind.AutoTag,
            Files = [FileResult.Ok(Down + "/a.cbz"), FileResult.Ok(Down + "/b.cbz")],
            Outcome = BatchOutcome.Succeeded,
            StartedUtc = DateTimeOffset.UtcNow,
            FinishedUtc = DateTimeOffset.UtcNow,
        };
        _operation.RunAsync(default!, default!, default, default).ReturnsForAnyArgs(Task.FromResult(_tagged));
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static FileEntry File(string name) => new() { Name = name, Location = new FileLocation("Down", name), FullPath = Down + "/" + name };

    // Starts the auto-tag with the two switches and runs the enqueued job; returns the job result.
    private async Task<BatchResult> RunAsync(bool library, bool sort)
    {
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>())
            .Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false, MoveToLibrary: library, SortIntoFolders: sort)));
        await _actions.AutoTagAsync();
        Assert.NotNull(_enqueued);
        return await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
    }

    // The library step files a.cbz (now in the library) and leaves b.cbz in the download folder (not ready).
    private BatchResult LibraryFilesA()
    {
        var afterLibrary = _tagged with { Files = [FileResult.Ok(Down + "/a.cbz") with { NewPath = "/srv/lib/Saga/a.cbz" }, FileResult.Ok(Down + "/b.cbz")] };
        _filing.FileAfterTaggingAsync(default!, default!, default, default, default!)
            .ReturnsForAnyArgs(Task.FromResult(new FilingAfterTagResult(afterLibrary, 1, 1, null) { FiledPaths = ["/srv/lib/Saga/a.cbz"] }));
        return afterLibrary;
    }

    // The sort step sorts every file it gets into Saga/ below the download folder.
    private void SortingSortsEverything()
    {
        _sorting.SortAfterTaggingAsync(default!, default!, default, default, default).ReturnsForAnyArgs(call =>
        {
            var input = call.Arg<BatchResult>();
            var filed = call.ArgAt<IReadOnlyCollection<string>?>(4) ?? [];
            var files = input.Files.Select(f => filed.Contains(f.NewPath ?? f.Path) ? f : f with { NewPath = Down + "/Saga/" + Path.GetFileName(f.NewPath ?? f.Path) }).ToList();
            var sorted = files.Count - filed.Count;
            return Task.FromResult(new FolderSortAfterTagResult(input with { Files = files }, sorted, 0, 0, [], call.ArgAt<Guid?>(2)));
        });
    }

    [Fact]
    public async Task BothOff_FilesStayWhereTheyAre()
    {
        var result = await RunAsync(library: false, sort: false);

        Assert.Same(_tagged, result);
        await _filing.DidNotReceiveWithAnyArgs().FileAfterTaggingAsync(default!, default!, default, default, default!);
        await _sorting.DidNotReceiveWithAnyArgs().SortAfterTaggingAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task OnlySorting_AllTaggedFilesAreSortedUnderTheJobId()
    {
        SortingSortsEverything();

        var result = await RunAsync(library: false, sort: true);

        await _filing.DidNotReceiveWithAnyArgs().FileAfterTaggingAsync(default!, default!, default, default, default!);
        await _sorting.Received(1).SortAfterTaggingAsync(_tagged, Arg.Any<TaggingContext>(), _enqueued!.Id, Arg.Any<CancellationToken>(), null);
        Assert.Equal([Down + "/Saga/a.cbz", Down + "/Saga/b.cbz"], result.Files.Select(f => f.NewPath));
        Assert.Equal("In Ordner einsortiert: 2, schon einsortiert: 0, nicht einsortiert: 0.", result.Message);
    }

    [Fact]
    public async Task OnlyLibrary_LikeBeforeWithoutSorting()
    {
        var afterLibrary = LibraryFilesA();

        var result = await RunAsync(library: true, sort: false);

        await _filing.Received(1).FileAfterTaggingAsync(_tagged, Arg.Any<TaggingContext>(), _enqueued!.Id, Arg.Any<CancellationToken>(), Arg.Any<string>());
        await _sorting.DidNotReceiveWithAnyArgs().SortAfterTaggingAsync(default!, default!, default, default, default);
        Assert.Equal(afterLibrary.Files, result.Files);
        Assert.Equal("In die Bibliothek verschoben: 1, nicht verschoben: 1.", result.Message);
    }

    [Fact]
    public async Task Both_LibraryFirstThenTheLeftoverFilesAreSortedUnderTheSameJobId()
    {
        var afterLibrary = LibraryFilesA();
        SortingSortsEverything();

        var result = await RunAsync(library: true, sort: true);

        var jobId = _enqueued!.Id;
        Received.InOrder(() =>
        {
            _filing.FileAfterTaggingAsync(_tagged, Arg.Any<TaggingContext>(), jobId, Arg.Any<CancellationToken>(), Arg.Any<string>());
            _sorting.SortAfterTaggingAsync(Arg.Is<BatchResult>(r => r.Files.SequenceEqual(afterLibrary.Files)), Arg.Any<TaggingContext>(), jobId, Arg.Any<CancellationToken>(), Arg.Is<IReadOnlyCollection<string>?>(p => p != null && p.SequenceEqual(new[] { "/srv/lib/Saga/a.cbz" })));
        });
        Assert.Equal(["/srv/lib/Saga/a.cbz", Down + "/Saga/b.cbz"], result.Files.Select(f => f.NewPath));
        Assert.Equal("In die Bibliothek verschoben: 1, nicht verschoben: 1. In Ordner einsortiert: 1, schon einsortiert: 0, nicht einsortiert: 0.", result.Message);
    }

    [Fact]
    public async Task Both_NothingFiledMeansEverythingIsOfferedToTheSorting()
    {
        _filing.FileAfterTaggingAsync(default!, default!, default, default, default!).ReturnsForAnyArgs(Task.FromResult(new FilingAfterTagResult(_tagged, 0, 0, null)));
        SortingSortsEverything();

        await RunAsync(library: true, sort: true);

        await _sorting.Received(1).SortAfterTaggingAsync(_tagged, Arg.Any<TaggingContext>(), _enqueued!.Id, Arg.Any<CancellationToken>(), null);
    }

    [Fact]
    public async Task FailingLibraryStepStillSortsTheTaggedFiles()
    {
        _filing.FileAfterTaggingAsync(default!, default!, default, default, default!).ReturnsForAnyArgs<Task<FilingAfterTagResult>>(_ => throw new IOException("share gone"));
        SortingSortsEverything();

        var result = await RunAsync(library: true, sort: true);

        await _sorting.Received(1).SortAfterTaggingAsync(_tagged, Arg.Any<TaggingContext>(), _enqueued!.Id, Arg.Any<CancellationToken>(), null);
        Assert.StartsWith("In Ordner einsortiert: 2", result.Message, StringComparison.Ordinal);
        _ui.Received(1).Notify(Arg.Is<string>(s => s.Contains("Bibliothek ist fehlgeschlagen")), NotificationLevel.Warning);
    }

    [Fact]
    public async Task FailingSortStepDoesNotAbortTheJobAndKeepsTheLibraryResult()
    {
        var afterLibrary = LibraryFilesA();
        _sorting.SortAfterTaggingAsync(default!, default!, default, default, default).ReturnsForAnyArgs<Task<FolderSortAfterTagResult>>(_ => throw new IOException("share gone"));

        var result = await RunAsync(library: true, sort: true);

        Assert.Equal(afterLibrary.Files, result.Files);
        Assert.Equal("In die Bibliothek verschoben: 1, nicht verschoben: 1.", result.Message);
        _ui.Received(1).Notify("Das Einsortieren in Ordner ist fehlgeschlagen; die Tags wurden gespeichert.", NotificationLevel.Warning);
    }

    [Fact]
    public async Task CancellationInTheSortStepIsNotSwallowed()
    {
        _sorting.SortAfterTaggingAsync(default!, default!, default, default, default).ReturnsForAnyArgs<Task<FolderSortAfterTagResult>>(_ => throw new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(library: false, sort: true));
    }

    [Fact]
    public async Task NothingToSortLeavesTheMessageAlone()
    {
        _sorting.SortAfterTaggingAsync(default!, default!, default, default, default).ReturnsForAnyArgs(call => Task.FromResult(new FolderSortAfterTagResult(call.Arg<BatchResult>(), 0, 0, 0, [], null)));

        var result = await RunAsync(library: false, sort: true);

        Assert.Null(result.Message);
    }

    [Fact]
    public async Task SummaryWithReasonsIsAppendedToTheJobMessage()
    {
        _sorting.SortAfterTaggingAsync(default!, default!, default, default, default).ReturnsForAnyArgs(call =>
            Task.FromResult(new FolderSortAfterTagResult(call.Arg<BatchResult>(), 0, 1, 1, [new FolderSortSkippedFile(Down + "/b.cbz", "Ziel existiert")], Guid.NewGuid())));

        var result = await RunAsync(library: false, sort: true);

        Assert.Equal("In Ordner einsortiert: 0, schon einsortiert: 1, nicht einsortiert: 1 (b.cbz: Ziel existiert).", result.Message);
    }

    [Fact]
    public async Task TheAutoTagSummaryShowsTheSortLine()
    {
        var finished = new JobSnapshot
        {
            Id = Guid.NewGuid(),
            Title = "Auto-Tag",
            Kind = BatchKind.AutoTag,
            State = JobState.Succeeded,
            Results = [FileResult.Ok("a")],
            Total = 1,
            Done = 1,
            Result = new BatchResult { Kind = BatchKind.AutoTag, Files = [FileResult.Ok("a")], Outcome = BatchOutcome.Succeeded, Message = "In Ordner einsortiert: 1, schon einsortiert: 0, nicht einsortiert: 0." },
        };
        _actions.FollowJobOverride = _ => Task.FromResult<JobSnapshot?>(finished);
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false, SortIntoFolders: true)));

        await _actions.AutoTagAsync();

        await _ui.Received(1).ShowMessageAsync("Auto-Tag-Zusammenfassung", Arg.Is<string>(m => m.Contains("In Ordner einsortiert: 1")), Arg.Any<MudBlazor.Severity>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSwitchIsPersistedAsTheDefaultOfTheNextRun(bool sort)
    {
        _appSettings.FolderSort.SortAfterAutoTag = !sort;
        _dialogs.ShowAutoTagStartAsync(Arg.Any<AutoTagStartRequest>()).Returns(Task.FromResult<AutoTagStartResult?>(new AutoTagStartResult(new AutoTagOptions(), false, SortIntoFolders: sort)));

        await _actions.AutoTagAsync();

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.FolderSort.SortAfterAutoTag == sort), Arg.Any<CancellationToken>());
    }
}
