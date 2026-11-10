using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Save flow, dirty guard, save-and-next and tag removal (spec 08 §1.7, §1.14, §2.2, GM-01, GM-02, plan 01/02).</summary>
public sealed class EditorActionsTests : EditorWorkspaceTestBase, IAsyncDisposable
{
    private readonly JobService _jobs = new(Substitute.For<ComicBaeqqer.Tagging.Projects.IProjectStore>(), Substitute.For<IFileAccessPolicy>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<JobService>.Instance);
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IDialogLauncher _dialogs = Substitute.For<IDialogLauncher>();
    private readonly WorkspaceActions _actions;

    public EditorActionsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(Tagging);
        _jobs.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        _actions = new WorkspaceActions(Workspace, _jobs, _dialogs, _ui, services.BuildServiceProvider());
        Settings.Current.General.PromptOnSave = false;
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Cancel));
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.StopAsync(CancellationToken.None);
        _jobs.Dispose();
    }

    private async Task<FileEntry> DirtyFileAsync(string name = "a.cbz")
    {
        var entry = await SelectAsync(name);
        Edit(m => m.Series = "Edited");
        SaveReturns(FileResult.Ok(entry.FullPath!));
        return entry;
    }

    // ---- save ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SaveWritesWithoutAPromptWhenPromptOnSaveIsOff()
    {
        var entry = await DirtyFileAsync();

        await _actions.SaveAsync();

        await Tagging.Received(1).SaveMetadataAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        await _ui.DidNotReceiveWithAnyArgs().ConfirmWithDontAskAgainAsync(default!, default!);
        _ui.Received().Notify(Arg.Is<string>(s => s.StartsWith("Gespeichert")), NotificationLevel.Success);
    }

    [Fact]
    public async Task DecliningTheSavePromptWritesNothingAndKeepsThePromptEnabled_GM02()
    {
        Settings.Current.General.PromptOnSave = true;
        await DirtyFileAsync();
        _ui.ConfirmWithDontAskAgainAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult((false, false)));

        await _actions.SaveAsync();

        await Tagging.DidNotReceiveWithAnyArgs().SaveMetadataAsync(default!, default!, default!, Ct, default);
        await Settings.DidNotReceiveWithAnyArgs().SaveAsync(default!, Ct);
        Assert.True(Settings.Current.General.PromptOnSave);
    }

    [Fact]
    public async Task DontAskAgainIsPersistedOnlyTogetherWithAYes_GM02()
    {
        Settings.Current.General.PromptOnSave = true;
        await DirtyFileAsync();
        _ui.ConfirmWithDontAskAgainAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult((true, true)));
        Settings.SaveAsync(default!, Ct).ReturnsForAnyArgs(Task.FromResult(new SettingsValidationResult(new Dictionary<string, string>())));

        await _actions.SaveAsync();

        await Settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => !s.General.PromptOnSave), Arg.Any<CancellationToken>());
        await Tagging.ReceivedWithAnyArgs(1).SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task SavePromptMentionsTheWriteFormats()
    {
        Settings.Current.General.PromptOnSave = true;
        await DirtyFileAsync();
        _ui.ConfirmWithDontAskAgainAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult((true, false)));

        await _actions.SaveAsync();

        await _ui.Received(1).ConfirmWithDontAskAgainAsync("Tags speichern", Arg.Is<string>(m => m.Contains("cr") && m.Contains("a.cbz")), Arg.Any<string>());
    }

    [Fact]
    public async Task ForeignArchiveCommentIsReplacedOnlyAfterTheUserConfirms_R8()
    {
        var entry = await DirtyFileAsync();
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(call => Task.FromResult(call.ArgAt<TaggingContext>(2).OverwriteForeignComment
                ? FileResult.Ok(entry.FullPath!)
                : FileResult.Fail(entry.FullPath!, OperationStatus.Skipped, "foreign comment") with { Detail = "foreign-comment" }));

        await _actions.SaveAsync();

        await _ui.Received(1).ConfirmAsync("Vorhandener Archivkommentar", Arg.Is<string>(m => m.Contains("a.cbz") && m.Contains("ComicBookLover")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        await Tagging.Received(2).SaveMetadataAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        await Tagging.Received(1).SaveMetadataAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Is<TaggingContext>(c => c.OverwriteForeignComment), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        Assert.False(Workspace.OverwriteForeignComment); // the confirmation never outlives the save
        _ui.Received().Notify(Arg.Is<string>(s => s.StartsWith("Gespeichert")), NotificationLevel.Success);
    }

    [Fact]
    public async Task DecliningTheForeignCommentQuestionLeavesTheFileAlone_R8()
    {
        var entry = await DirtyFileAsync();
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.Skipped, "foreign comment") with { Detail = "foreign-comment" });
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(false));

        await _actions.SaveAsync();

        await Tagging.Received(1).SaveMetadataAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        Assert.False(Workspace.OverwriteForeignComment);
        await _ui.DidNotReceiveWithAnyArgs().ShowErrorAsync(default!, default!, default);
    }

    [Fact]
    public async Task SaveWithoutASelectionToldsTheUserInsteadOfDoingNothing()
    {
        await _actions.SaveAsync();

        _ui.Received().Notify(Arg.Any<string>(), NotificationLevel.Warning);
    }

    [Fact]
    public async Task SaveWithoutWriteFormatsShowsAMessage()
    {
        await DirtyFileAsync();
        Workspace.SetWriteFormats([]);

        await _actions.SaveAsync();

        await _ui.Received(1).ShowMessageAsync("Speichern nicht möglich", Arg.Is<string>(m => m.Contains("Schreibformat")), Severity.Warning);
    }

    [Fact]
    public async Task InvalidValuesShowAMessageAndWriteNothing_GM07()
    {
        await DirtyFileAsync();
        Edit(m => m.WebLinks = [new WebLink("nope", null)]);

        await _actions.SaveAsync();

        await _ui.Received(1).ShowMessageAsync("Speichern nicht möglich", Arg.Is<string>(m => m.Contains("Weblink")), Severity.Warning);
        await Tagging.DidNotReceiveWithAnyArgs().SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task FailedSaveShowsTheErrorWithTheFileAndKeepsTheEdits()
    {
        var entry = await DirtyFileAsync();
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, $"Cannot write '{entry.FullPath}'"));

        await _actions.SaveAsync();

        await _ui.Received(1).ShowErrorAsync("Speichern fehlgeschlagen", Arg.Is<string>(m => m.Contains("a.cbz")), Arg.Any<string?>());
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task ConflictReloadDropsTheEditsAndDoesNotWrite()
    {
        var entry = await DirtyFileAsync();
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, "changed") with { Detail = "modified-externally" });
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Discard)); // fallback mapping: Verwerfen = neu laden

        await _actions.SaveAsync();

        Assert.False(Workspace.IsDirty);
        Assert.Equal("Batman", Workspace.EditedMetadata!.Series);
        await Tagging.ReceivedWithAnyArgs(1).SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task ConflictOverwriteSavesAgainWithoutTheVersionCheck()
    {
        var entry = await DirtyFileAsync();
        var calls = 0;
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(c => Task.FromResult(c.ArgAt<FileVersion?>(4) is not null
                ? FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, "changed") with { Detail = "modified-externally" }
                : FileResult.Ok(entry.FullPath!)))
            .AndDoes(_ => calls++);
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Save)); // fallback mapping: Speichern = trotzdem speichern

        await _actions.SaveAsync();

        Assert.Equal(2, calls);
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task ConflictCancelKeepsEverything()
    {
        var entry = await DirtyFileAsync();
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, "changed") with { Detail = "modified-externally" });

        await _actions.SaveAsync(); // default answer of the substitute: Cancel

        Assert.True(Workspace.IsDirty);
        await Tagging.ReceivedWithAnyArgs(1).SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task ReadOnlyFailureDoesNotShowTheServerPathInTheHeadline()
    {
        var entry = await DirtyFileAsync();
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.Skipped, $"Cannot write tags to '{entry.FullPath}': root is read-only") with { Detail = "read-only" });

        await _actions.SaveAsync();

        await _ui.Received(1).ShowErrorAsync("Speichern fehlgeschlagen", Arg.Is<string>(m => m.Contains("a.cbz") && !m.Contains(entry.FullPath!) && m.Contains("schreibgeschützt")), Arg.Any<string?>());
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task UnreadableExistingTagsAskBeforeTheyAreReplacedSrc14()
    {
        var id = Workspace.WriteFormats[0];
        Tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult(new LocalMetadataResult { Path = c.ArgAt<string>(0), Metadata = new GenericMetadata(), FormatErrors = new Dictionary<string, string> { [id] = "bad xml" } }));
        var entry = await DirtyFileAsync();
        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(false));

        var declined = await _actions.SaveCoreAsync(false);

        Assert.False(declined);
        await Tagging.DidNotReceiveWithAnyArgs().SaveMetadataAsync(default!, default!, default!, Ct, default);

        _ui.ConfirmAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(true));
        SaveReturns(FileResult.Ok(entry.FullPath!));
        var accepted = await _actions.SaveCoreAsync(false);

        Assert.True(accepted);
        await Tagging.ReceivedWithAnyArgs(1).SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task NeedsConversionAsksAndRetriesWithTheConfirmedConversion()
    {
        var entry = await DirtyFileAsync("old.cbr");
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(c => Task.FromResult(c.ArgAt<TaggingContext>(2).AllowConversion
                ? FileResult.Ok(entry.FullPath!)
                : FileResult.Fail(entry.FullPath!, OperationStatus.Unsupported, "convert") with { Detail = "needs-conversion" }));
        _dialogs.ShowConversionConfirmAsync(default!).ReturnsForAnyArgs(Task.FromResult<ConversionConfirmResult?>(new ConversionConfirmResult(ConversionTargetFormat.Cb7, false)));

        await _actions.SaveAsync();

        await _dialogs.Received(1).ShowConversionConfirmAsync(Arg.Is<ConversionConfirmRequest>(r => r.FileNames.SequenceEqual(new[] { "old.cbr" })));
        await Tagging.Received(1).SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Is<TaggingContext>(c => c.AllowConversion && c.ConversionTarget == ConversionTargetFormat.Cb7), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task DecliningTheConversionKeepsTheEdits()
    {
        var entry = await DirtyFileAsync("old.cbr");
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.Unsupported, "convert") with { Detail = "needs-conversion" });
        _dialogs.ShowConversionConfirmAsync(default!).ReturnsForAnyArgs(Task.FromResult<ConversionConfirmResult?>(null));

        await _actions.SaveAsync();

        Assert.True(Workspace.IsDirty);
        await Tagging.ReceivedWithAnyArgs(1).SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    // ---- dirty guard --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GuardWithACleanFormNeverAsks()
    {
        await SelectAsync();

        Assert.True(await _actions.ConfirmLeaveCurrentAsync());

        await _ui.DidNotReceiveWithAnyArgs().AskSaveDiscardCancelAsync(default!, default!);
    }

    [Fact]
    public async Task GuardDiscardAllowsLeavingAndCancelBlocks()
    {
        await DirtyFileAsync();
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Discard));
        Assert.True(await _actions.ConfirmLeaveCurrentAsync());

        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Cancel));
        Assert.False(await _actions.ConfirmLeaveCurrentAsync());
    }

    [Fact]
    public async Task GuardSaveAwaitsTheWholeSaveAndContinuesOnlyOnSuccess_GM01()
    {
        var entry = await DirtyFileAsync();
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Save));
        var gate = new TaskCompletionSource<FileResult>();
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>()).Returns(gate.Task);

        var guard = _actions.ConfirmLeaveCurrentAsync();
        await Task.Delay(50, Ct);
        Assert.False(guard.IsCompleted); // still saving: the caller must not switch the file yet

        gate.SetResult(FileResult.Ok(entry.FullPath!));
        Assert.True(await guard);
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task GuardSaveThatFailsBlocksLeaving_GM01()
    {
        var entry = await DirtyFileAsync();
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Save));
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, "disk full"));

        Assert.False(await _actions.ConfirmLeaveCurrentAsync());
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task GuardSaveDoesNotAskTheSecondConfirmationQuestion()
    {
        Settings.Current.General.PromptOnSave = true;
        await DirtyFileAsync();
        _ui.AskSaveDiscardCancelAsync(default!, default!).ReturnsForAnyArgs(Task.FromResult(DirtyDecision.Save));

        Assert.True(await _actions.ConfirmLeaveCurrentAsync());

        await _ui.DidNotReceiveWithAnyArgs().ConfirmWithDontAskAgainAsync(default!, default!);
    }

    // ---- save and next ------------------------------------------------------------------------------------------------

    private IFileSet SetOf(params FileEntry[] entries)
    {
        var set = Substitute.For<IFileSet>();
        set.Entries.Returns(entries);
        Workspace.SetFileSetAsync(set, Ct).GetAwaiter().GetResult();
        return set;
    }

    [Fact]
    public async Task SaveAndNextSavesAndSelectsTheFollowingFile()
    {
        var a = Entry("a.cbz");
        var b = Entry("b.cbz");
        SetOf(a, b);
        await Workspace.SetSelectionAsync([a], Ct);
        Edit(m => m.Series = "x");
        SaveReturns(FileResult.Ok(a.FullPath!));

        await _actions.SaveAndNextAsync();
        await _actions.BackgroundSaveCompletion;

        Assert.Equal("b.cbz", Workspace.Current!.Name);
        Assert.False(Workspace.IsDirty);
        await Tagging.Received(1).SaveMetadataAsync(a.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        _ui.Received().Notify(Arg.Is<string>(t => t.StartsWith("Gespeichert: a.cbz")), NotificationLevel.Success);
    }

    [Fact]
    public async Task SaveAndNextMovesOnWithoutWaitingForTheWrite_J2()
    {
        var a = Entry("a.cbz");
        var b = Entry("b.cbz");
        SetOf(a, b);
        await Workspace.SetSelectionAsync([a], Ct);
        Edit(m => m.Series = "x");
        var write = new TaskCompletionSource<FileResult>();
        var started = new TaskCompletionSource();
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(_ =>
            {
                started.TrySetResult();
                return write.Task;
            });

        await _actions.SaveAndNextAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal("b.cbz", Workspace.Current!.Name); // moved on although the write is still running
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(_actions.BackgroundSaveCompletion.IsCompleted);
        _ui.DidNotReceive().Notify(Arg.Is<string>(t => t.StartsWith("Gespeichert")), Arg.Any<NotificationLevel>());

        write.SetResult(FileResult.Ok(a.FullPath!));
        await _actions.BackgroundSaveCompletion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        _ui.Received().Notify(Arg.Is<string>(t => t.StartsWith("Gespeichert: a.cbz")), NotificationLevel.Success);
        Assert.Equal("b.cbz", Workspace.Current!.Name);
    }

    [Fact]
    public async Task TheSavedFileIsReadOnlyAndShowsSavingUntilTheWriteIsDone_J2()
    {
        var entry = await DirtyFileAsync();
        var write = new TaskCompletionSource<FileResult>();
        var started = new TaskCompletionSource();
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(_ =>
            {
                started.TrySetResult();
                return write.Task;
            });

        var save = _actions.SaveAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(Workspace.IsCurrentSaving);
        Assert.True(Workspace.IsBusy);
        Edit(m => m.Series = "ignored"); // the form is read-only
        Assert.Equal("Edited", Workspace.EditedMetadata!.Series);
        Assert.True(await _actions.ConfirmLeaveCurrentAsync()); // being saved is not "unsaved changes"
        await _ui.DidNotReceiveWithAnyArgs().AskSaveDiscardCancelAsync(default!, default!);

        write.SetResult(FileResult.Ok(entry.FullPath!));
        await save.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(Workspace.IsCurrentSaving);
        Assert.False(Workspace.IsBusy);
        Assert.False(Workspace.IsDirty); // reloaded
    }

    [Fact]
    public async Task SaveAndNextOnTheLastFileStaysAndTellsTheUser()
    {
        var a = Entry("a.cbz");
        SetOf(a);
        await Workspace.SetSelectionAsync([a], Ct);
        SaveReturns(FileResult.Ok(a.FullPath!));

        await _actions.SaveAndNextAsync();
        await _actions.BackgroundSaveCompletion;

        Assert.Equal("a.cbz", Workspace.Current!.Name);
        _ui.Received().Notify(Arg.Is<string>(s => s.Contains("letzte")), NotificationLevel.Info);
    }

    [Fact]
    public async Task AFailedPlainSaveKeepsTheFormChanges_J2()
    {
        var a = Entry("a.cbz");
        SetOf(a);
        await Workspace.SetSelectionAsync([a], Ct);
        Edit(m => m.Series = "x");
        SaveReturns(FileResult.Fail(a.FullPath!, OperationStatus.WriteFailed, "no"));

        Assert.False(await _actions.SaveCoreAsync(askConfirmation: false));

        Assert.False(Workspace.IsCurrentSaving);
        Assert.True(Workspace.IsDirty);
        Assert.Equal("x", Workspace.EditedMetadata!.Series);
        await _ui.Received(1).ShowErrorAsync("Speichern fehlgeschlagen", Arg.Is<string>(m => m.Contains("a.cbz")), Arg.Any<string?>());
    }

    [Fact]
    public async Task AFailedSaveAndNextRestoresTheChangesWhenTheFileIsSelectedAgain_J2()
    {
        var a = Entry("a.cbz");
        var b = Entry("b.cbz");
        SetOf(a, b);
        await Workspace.SetSelectionAsync([a], Ct);
        Edit(m => m.Series = "x");
        SaveReturns(FileResult.Fail(a.FullPath!, OperationStatus.WriteFailed, "no"));

        await _actions.SaveAndNextAsync();
        await _actions.BackgroundSaveCompletion;

        Assert.Equal("b.cbz", Workspace.Current!.Name); // moved on at once
        await _ui.Received(1).ShowErrorAsync("Speichern fehlgeschlagen", Arg.Is<string>(m => m.Contains("a.cbz")), Arg.Any<string?>());
        await Workspace.SetSelectionAsync([a], Ct);
        Assert.True(Workspace.IsDirty);
        Assert.Equal("x", Workspace.EditedMetadata!.Series);
    }

    // ---- delete tags --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RemoveTagsDeletesTheWriteFormatTagsOfTheCurrentFileAfterConfirmation()
    {
        var entry = await SelectAsync();
        Tagging.RemoveTagsAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromResult(FileResult.Ok(entry.FullPath!)));

        await _actions.RemoveTagsAsync();

        await Tagging.Received(1).RemoveTagsAsync(entry.FullPath!, Arg.Is<IReadOnlyList<string>>(f => f.SequenceEqual(new[] { "cr" })), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>());
        await Tagging.Received(2).ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>()); // reloaded
        await _ui.Received(1).ConfirmAsync("Tags löschen", Arg.Any<string>(), "Löschen", "Abbrechen", true);
    }

    [Fact]
    public async Task RemoveTagsCancelledByTheUserDoesNothing()
    {
        await SelectAsync();
        _ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(false));

        await _actions.RemoveTagsAsync();

        await Tagging.DidNotReceiveWithAnyArgs().RemoveTagsAsync(default!, default!, default!, Ct);
    }

    [Fact]
    public async Task RemoveTagsWarnsThatTheUnsavedFormIsLost()
    {
        await DirtyFileAsync();
        _ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(false));

        await _actions.RemoveTagsAsync();

        await _ui.Received(1).ConfirmAsync("Tags löschen", Arg.Is<string>(m => m.Contains("Ungespeicherte")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task RemoveTagsOfAReadOnlyFileIsReportedNotHidden_GM17()
    {
        var entry = await SelectAsync();
        Tagging.RemoveTagsAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromResult(FileResult.Fail(entry.FullPath!, OperationStatus.Skipped, $"'{entry.FullPath}' is read-only")));

        await _actions.RemoveTagsAsync();

        await _ui.Received(1).ShowErrorAsync("Tags löschen fehlgeschlagen", Arg.Is<string>(m => m.Contains("read-only")), Arg.Any<string?>());
    }

    [Fact]
    public async Task RemoveTagsThatThrowIsReportedAndNeverCrashes()
    {
        await SelectAsync();
        Tagging.RemoveTagsAsync(default!, default!, default!, Ct).ThrowsAsyncForAnyArgs(new IOException("locked"));

        await _actions.RemoveTagsAsync();

        await _ui.Received(1).ShowErrorAsync("Tags löschen fehlgeschlagen", Arg.Is<string>(m => m.Contains("locked")), Arg.Any<string?>());
    }

    [Fact]
    public async Task RemoveTagsForSeveralFilesExplainsInsteadOfFailing()
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);

        await _actions.RemoveTagsAsync();

        await _ui.Received(1).ShowMessageAsync("Tags löschen", Arg.Any<string>(), Severity.Info);
        await Tagging.DidNotReceiveWithAnyArgs().RemoveTagsAsync(default!, default!, default!, Ct);
    }

    [Fact]
    public async Task RemoveTagsWithoutWriteFormatsShowsAMessage()
    {
        await SelectAsync();
        Workspace.SetWriteFormats([]);

        await _actions.RemoveTagsAsync();

        await _ui.Received(1).ShowMessageAsync("Kein Schreibformat gewählt", Arg.Any<string>(), Severity.Info);
    }
}
