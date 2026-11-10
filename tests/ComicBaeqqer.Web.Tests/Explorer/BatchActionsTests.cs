#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Offline selection actions (rename, convert, copy tags, parse filename, copy path): R5 regression tests for the formerly stubbed actions.</summary>
public sealed class BatchActionsTests : EditorWorkspaceTestBase
{
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IFilenameParser _parser = Substitute.For<IFilenameParser>();
    private readonly IComicArchiveFactory _archives = Substitute.For<IComicArchiveFactory>();
    private readonly IParseFilenamesOperation _parseOperation = Substitute.For<IParseFilenamesOperation>();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public BatchActionsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        services.AddSingleton(_parser);
        services.AddSingleton(Substitute.For<IRenameOperation>());
        services.AddSingleton(Substitute.For<IConvertOperation>());
        services.AddSingleton(Substitute.For<ICopyTagsOperation>());
        services.AddSingleton(_parseOperation);
        services.AddSingleton(_archives);
        _actions = new WorkspaceActions(Workspace, _jobs, _dialogs, _ui, services.BuildServiceProvider());
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
    }

    private async Task SelectManyAsync(params string[] names) =>
        await Workspace.SetSelectionAsync([.. names.Select(n => Entry(n))], Ct);

    [Fact]
    public async Task RenameStartsAJobWithTheApprovedPreview()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        var preview = new RenamePreview([], null);
        var options = new RenameBatchOptions { Context = Workspace.CreateContext() };
        _dialogs.ShowRenamePreviewAsync(default!).ReturnsForAnyArgs(Task.FromResult<RenamePreviewResult?>(
            new RenamePreviewResult(preview, options)));

        await _actions.RenameAsync();

        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.Rename, _enqueued.Kind);
        Assert.Equal(2, _enqueued.Paths.Count);
    }

    [Fact]
    public async Task CancellingTheRenamePreviewStartsNoJob()
    {
        await SelectManyAsync("a.cbz");
        _dialogs.ShowRenamePreviewAsync(default!).ReturnsForAnyArgs(Task.FromResult<RenamePreviewResult?>(null));

        await _actions.RenameAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task ConvertingOnlyCbzFilesShowsAHintWithoutADialog()
    {
        await SelectManyAsync("a.cbz");

        await _actions.ConvertAsync();

        await _ui.Received(1).ShowMessageAsync(Arg.Any<string>(), Arg.Is<string>(s => s.Contains("CBZ")), Arg.Any<Severity>());
        await _dialogs.DidNotReceiveWithAnyArgs().ShowConvertAsync(default!);
    }

    [Fact]
    public async Task ConvertingOffersOnlyTheNonCbzFilesAndStartsAJob()
    {
        await SelectManyAsync("a.cbz", "old.cbr");
        _dialogs.ShowConvertAsync(default!).ReturnsForAnyArgs(Task.FromResult<ConvertDialogResult?>(new ConvertDialogResult(new ArchiveConversionOptions())));

        await _actions.ConvertAsync();

        await _dialogs.Received(1).ShowConvertAsync(Arg.Is<ConvertDialogRequest>(r => r.Count == 1));
        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.Convert, _enqueued.Kind);
        Assert.Single(_enqueued.Paths);
        Assert.EndsWith("old.cbr", _enqueued.Paths[0]);
    }

    [Fact]
    public async Task CopyTagsOntoItselfIsRejectedAndTheConfiguredListsStayUntouched()
    {
        await SelectManyAsync("a.cbz");
        var read = Workspace.ReadFormats.ToList();
        var write = Workspace.WriteFormats.ToList();

        await _actions.CopyTagsAsync();

        await _ui.Received(1).ShowMessageAsync("Tags kopieren", Arg.Is<string>(s => s.Contains("sich selbst")), Arg.Any<Severity>());
        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
        Assert.Equal(read, Workspace.ReadFormats);
        Assert.Equal(write, Workspace.WriteFormats); // GM-06
    }

    [Fact]
    public async Task ParseFilenameOfASingleFileFillsTheFormOnlyWithNonEmptyParsedValues()
    {
        var entry = await SelectAsync("Batman 005.cbz");
        _parser.ExtractMetadata(entry.Name, Arg.Any<FilenameParserOptions>()).Returns(new GenericMetadata { Issue = "5" });

        await _actions.ParseFilenameAsync();

        Assert.Equal("5", Workspace.EditedMetadata!.Issue);
        Assert.Equal("Batman", Workspace.EditedMetadata.Series); // untouched by the empty parsed series
        Assert.True(Workspace.IsDirty);
        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    private void ForeignCommentOn(string comment, bool hasCbl = false)
    {
        var archive = Substitute.For<IComicArchive>();
        archive.GetComment().Returns(comment);
        archive.HasTags("cbl").Returns(hasCbl);
        _archives.Open(Arg.Any<string>()).Returns(archive);
    }

    [Fact]
    public async Task BatchWriteOfComicBookLoverAsksOnceBeforeReplacingForeignComments_H1()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        Workspace.SetWriteFormats(["cr", "cbl"]);
        ForeignCommentOn("Scanned by Hans");

        await _actions.ParseFilenameAsync();

        await _ui.Received(1).ConfirmAsync("Vorhandene Archivkommentare", Arg.Is<string>(m => m.Contains("2 Archive") && m.Contains("a.cbz")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        Assert.NotNull(_enqueued);
        var batch = _enqueued.Run;
        await batch([], new Progress<BatchProgress>(), Ct);
        await _parseOperation.Received(1).RunAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Is<ParseFilenamesBatchOptions>(o => o.Context.OverwriteForeignComment), Arg.Any<IProgress<BatchProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DecliningTheForeignCommentQuestionStartsNoBatch_H1()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        Workspace.SetWriteFormats(["cbl"]);
        ForeignCommentOn("Scanned by Hans");
        _ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(call => Task.FromResult(call.ArgAt<string>(0) != "Vorhandene Archivkommentare"));

        await _actions.ParseFilenameAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Theory]
    [InlineData("", false, "cbl")]
    [InlineData("a ComicBookInfo block", true, "cbl")]
    [InlineData("Scanned by Hans", false, "cr")]
    public async Task NoQuestionWhenNothingForeignWouldBeReplaced_H1(string comment, bool hasCbl, string format)
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        Workspace.SetWriteFormats([format]);
        ForeignCommentOn(comment, hasCbl);

        await _actions.ParseFilenameAsync();

        await _ui.DidNotReceive().ConfirmAsync("Vorhandene Archivkommentare", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        Assert.NotNull(_enqueued);
    }

    [Fact]
    public async Task ParseFilenameOfSeveralFilesStartsAJob()
    {
        await SelectManyAsync("a.cbz", "b.cbz");

        await _actions.ParseFilenameAsync();

        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.ParseFilenames, _enqueued.Kind);
    }

    [Fact]
    public async Task NoSelectionNeverThrows()
    {
        await _actions.RenameAsync();
        await _actions.ConvertAsync();
        await _actions.CopyTagsAsync();
        await _actions.CopyPathAsync();

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }
}
