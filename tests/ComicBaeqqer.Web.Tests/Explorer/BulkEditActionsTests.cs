#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Bulk edit action: conversion question, preview dialog, job, undo (plan 04 "Vorschau", "Anwenden", "Rückgängig machen").</summary>
public sealed class BulkEditActionsTests : EditorWorkspaceTestBase
{
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();
    private readonly IBulkEditService _bulk = Substitute.For<IBulkEditService>();
    private readonly IUndoJournal _journal = Substitute.For<IUndoJournal>();
    private readonly WorkspaceActions _actions;
    private JobRequest? _enqueued;

    public BulkEditActionsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        services.AddSingleton(_bulk);
        services.AddSingleton(_journal);
        _actions = new WorkspaceActions(Workspace, _jobs, _dialogs, _ui, services.BuildServiceProvider());
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        _jobs.Enqueue(Arg.Any<JobRequest>()).Returns(call =>
        {
            _enqueued = call.Arg<JobRequest>();
            return new JobSnapshot { Id = _enqueued.Id, Title = _enqueued.Title, Kind = _enqueued.Kind, State = JobState.Queued };
        });
    }

    private async Task<IReadOnlyList<FileEntry>> SelectManyAsync(params string[] names)
    {
        var entries = names.Select(n => Entry(n)).ToList();
        await Workspace.SetSelectionAsync(entries, Ct);
        return entries;
    }

    private static BulkEditSpec Spec() => new() { Edits = [new FieldEdit { Field = MetadataField.Publisher, Mode = FieldEditMode.Set, Value = "Carlsen" }] };

    private void PreviewApproves(IReadOnlyCollection<string>? excluded = null) =>
        _dialogs.ShowBulkEditPreviewAsync(Arg.Any<BulkEditPreviewRequest>())
            .Returns(call => Task.FromResult<BulkEditPreviewResult?>(new BulkEditPreviewResult(call.Arg<BulkEditPreviewRequest>().Spec, call.Arg<BulkEditPreviewRequest>().Files, excluded ?? [])));

    [Fact]
    public async Task SingleSelectionOnlyShowsAHint()
    {
        await SelectAsync();

        await _actions.BulkEditAsync(Spec());

        await _ui.Received(1).ShowMessageAsync("Massenbearbeitung", Arg.Is<string>(s => s.Contains("mehrere")), Arg.Any<Severity>());
        await _dialogs.DidNotReceiveWithAnyArgs().ShowBulkEditPreviewAsync(default!);
    }

    [Fact]
    public async Task AnEmptySpecIsRejected()
    {
        await SelectManyAsync("a.cbz", "b.cbz");

        await _actions.BulkEditAsync(new BulkEditSpec());

        await _dialogs.DidNotReceiveWithAnyArgs().ShowBulkEditPreviewAsync(default!);
        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task ApprovedPreviewStartsABulkEditJobThatAppliesTheApprovedFiles()
    {
        var entries = await SelectManyAsync("a.cbz", "b.cbz", "c.cbz");
        var excluded = new[] { entries[1].FullPath! };
        PreviewApproves(excluded);
        _bulk.ApplyAsync(default, default!, default!, default!, default!, default, default)
            .ReturnsForAnyArgs(Task.FromResult(new BatchResult { Kind = BatchKind.BulkEdit, Files = [], Outcome = BatchOutcome.Succeeded, StartedUtc = DateTimeOffset.UtcNow, FinishedUtc = DateTimeOffset.UtcNow }));

        await _actions.BulkEditAsync(Spec());

        Assert.NotNull(_enqueued);
        Assert.Equal(BatchKind.BulkEdit, _enqueued.Kind);
        Assert.Equal(entries.Select(e => e.FullPath), _enqueued.Paths);
        await _enqueued.Run(_enqueued.Paths, new Progress<BatchProgress>(), Ct);
        await _bulk.Received(1).ApplyAsync(_enqueued.Id, Arg.Is<IReadOnlyList<BulkEditTarget>>(f => f.Count == 3), Arg.Is<BulkEditSpec>(s => s.Edits.Count == 1),
            Arg.Is<IReadOnlyCollection<string>>(x => x.Single() == excluded[0]), Arg.Any<TaggingContext>(), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellingThePreviewStartsNoJob()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        _dialogs.ShowBulkEditPreviewAsync(default!).ReturnsForAnyArgs(Task.FromResult<BulkEditPreviewResult?>(null));

        await _actions.BulkEditAsync(Spec());

        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task CbrFilesTriggerTheConversionQuestionAndDecliningWritesNothing()
    {
        await SelectManyAsync("a.cbz", "old.cbr");
        _dialogs.ShowConversionConfirmAsync(default!).ReturnsForAnyArgs(Task.FromResult<ConversionConfirmResult?>(null));

        await _actions.BulkEditAsync(Spec());

        await _dialogs.Received(1).ShowConversionConfirmAsync(Arg.Is<ConversionConfirmRequest>(r => r.FileNames.SequenceEqual(new[] { "old.cbr" })));
        await _dialogs.DidNotReceiveWithAnyArgs().ShowBulkEditPreviewAsync(default!);
        _jobs.DidNotReceiveWithAnyArgs().Enqueue(default!);
    }

    [Fact]
    public async Task ConfirmedConversionAllowsConversionInThePreviewContext()
    {
        await SelectManyAsync("a.cbz", "old.cbr");
        _dialogs.ShowConversionConfirmAsync(default!).ReturnsForAnyArgs(Task.FromResult<ConversionConfirmResult?>(new ConversionConfirmResult(ConversionTargetFormat.Cbz, false)));
        PreviewApproves();

        await _actions.BulkEditAsync(Spec());

        await _dialogs.Received(1).ShowBulkEditPreviewAsync(Arg.Is<BulkEditPreviewRequest>(r => r.Context.AllowConversion && r.Files.Count == 2));
        Assert.NotNull(_enqueued);
    }

    [Fact]
    public async Task WithoutCbrFilesNoConversionQuestionIsAsked()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        PreviewApproves();

        await _actions.BulkEditAsync(Spec());

        await _dialogs.DidNotReceiveWithAnyArgs().ShowConversionConfirmAsync(default!);
        await _dialogs.Received(1).ShowBulkEditPreviewAsync(Arg.Is<BulkEditPreviewRequest>(r => !r.Context.AllowConversion));
    }

    [Fact]
    public async Task ServiceFailuresAreReportedNotThrown()
    {
        await SelectManyAsync("a.cbz", "b.cbz");
        _dialogs.ShowBulkEditPreviewAsync(default!).ThrowsAsyncForAnyArgs(new InvalidOperationException("boom"));

        await _actions.BulkEditAsync(Spec());

        await _ui.Received(1).ShowErrorAsync("Massenbearbeitung fehlgeschlagen", "boom", Arg.Any<string?>());
    }

    // ---- undo ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task UndoWithoutAJournalExplainsWhy()
    {
        var id = Guid.NewGuid();
        _journal.CanUndo(id).Returns(false);

        await _actions.UndoJobAsync(id);

        await _journal.DidNotReceiveWithAnyArgs().UndoAsync(default, default!, default, default);
        await _ui.Received(1).ShowMessageAsync("Rückgängig", Arg.Is<string>(s => s.Contains("Journal")), Arg.Any<Severity>());
    }

    [Fact]
    public async Task DecliningTheUndoConfirmationRestoresNothing()
    {
        var id = Guid.NewGuid();
        _journal.CanUndo(id).Returns(true);
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(false));

        await _actions.UndoJobAsync(id);

        await _journal.DidNotReceiveWithAnyArgs().UndoAsync(default, default!, default, default);
    }

    [Fact]
    public async Task UndoRestoresAndReportsTheOutcome()
    {
        var id = Guid.NewGuid();
        _journal.CanUndo(id).Returns(true);
        _journal.UndoAsync(id, Arg.Any<Func<IReadOnlyList<string>, Task<bool>>>(), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UndoResult([FileResult.Ok("a.cbz"), FileResult.Ok("b.cbz")])));

        await _actions.UndoJobAsync(id);

        _ui.Received(1).Notify(Arg.Is<string>(s => s.Contains("2 Datei(en) wiederhergestellt")), NotificationLevel.Success);
    }

    [Fact]
    public async Task UndoFailuresAreShownWithTheirMessages()
    {
        var id = Guid.NewGuid();
        _journal.CanUndo(id).Returns(true);
        _journal.UndoAsync(id, Arg.Any<Func<IReadOnlyList<string>, Task<bool>>>(), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UndoResult([FileResult.Ok("a.cbz"), new FileResult("b.cbz", OperationStatus.WriteFailed, "'b.cbz' is locked")])));

        await _actions.UndoJobAsync(id);

        _ui.Received(1).Notify(Arg.Is<string>(s => s.Contains("1 fehlgeschlagen")), NotificationLevel.Warning);
        await _ui.Received(1).ShowErrorAsync("Rückgängig teilweise fehlgeschlagen", Arg.Is<string>(s => s.Contains("locked")), Arg.Any<string?>());
    }

    [Fact]
    public async Task ChangedFilesAreConfirmedBeforeTheyAreRestored()
    {
        var id = Guid.NewGuid();
        _journal.CanUndo(id).Returns(true);
        Func<IReadOnlyList<string>, Task<bool>>? confirm = null;
        _journal.UndoAsync(id, Arg.Do<Func<IReadOnlyList<string>, Task<bool>>>(f => confirm = f), Arg.Any<IProgress<BatchProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UndoResult([])));

        await _actions.UndoJobAsync(id);
        var answer = await confirm!(["x/a.cbz"]);

        Assert.True(answer);
        await _ui.Received().ConfirmAsync("Dateien seither geändert", Arg.Is<string>(s => s.Contains("a.cbz")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
    }
}
