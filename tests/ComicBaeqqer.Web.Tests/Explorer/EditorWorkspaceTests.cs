using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Shared setup of the editor tests: a real file on disk (version stamp), a substituted tagging service and the real ComicInfo format.</summary>
public abstract class EditorWorkspaceTestBase : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cb-ws-" + Guid.NewGuid().ToString("N"));

    protected EditorWorkspaceTestBase()
    {
        Directory.CreateDirectory(_directory);
        Settings.Current.Returns(new AppSettings());
        Tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new LocalMetadataResult { Path = call.ArgAt<string>(0), Metadata = Loaded() }));
        Workspace = new WorkspaceState(Tagging, Formats, Settings);
    }

    protected ITaggingService Tagging { get; } = Substitute.For<ITaggingService>();

    protected ISettingsStore Settings { get; } = Substitute.For<ISettingsStore>();

    protected IMetadataFormatRegistry Formats { get; } = new MetadataFormatRegistry([new ComicInfoFormat(), new ComicBookInfoFormat()]);

    protected WorkspaceState Workspace { get; }

    protected static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    protected static GenericMetadata Loaded() => new() { Series = "Batman", Issue = "1", Year = 2020 };

    protected FileEntry Entry(string name = "a.cbz")
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, "x");
        return new FileEntry { Name = name, Location = new FileLocation("Test", name), FullPath = path, Version = FileVersion.Of(path) };
    }

    protected async Task<FileEntry> SelectAsync(string name = "a.cbz")
    {
        var entry = Entry(name);
        await Workspace.SetSelectionAsync([entry], Ct);
        return entry;
    }

    protected void Edit(Action<GenericMetadata> change)
    {
        var md = Workspace.EditedMetadata!.Clone();
        change(md);
        Workspace.UpdateEditedMetadata(md);
    }

    protected void SaveReturns(FileResult result) =>
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(Task.FromResult(result));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}

/// <summary>Load, dirty tracking, save and formats of the workspace (spec 08 §1.6-§1.8, §1.10, §1.14, plan 02).</summary>
public sealed class EditorWorkspaceTests : EditorWorkspaceTestBase
{
    [Fact]
    public async Task SelectingOneFileLoadsItAndTakesTheVersionStampBeforeReading()
    {
        var entry = await SelectAsync();

        Assert.Same(entry.Location, Workspace.Current!.Location);
        Assert.Equal("Batman", Workspace.LoadedMetadata!.Series);
        Assert.Equal("Batman", Workspace.EditedMetadata!.Series);
        Assert.NotSame(Workspace.LoadedMetadata, Workspace.EditedMetadata);
        Assert.Equal(FileVersion.Of(entry.FullPath!), Workspace.LoadedVersion);
        Assert.False(Workspace.IsDirty);
        Assert.False(Workspace.IsBusy);
        Assert.NotNull(Workspace.CurrentReadResult);
    }

    [Fact]
    public async Task LoadingUsesTheReadFormatsOfTheSession()
    {
        Workspace.Settings.Current.Ui.ReadTags = ["cr"];
        await SelectAsync();

        await Tagging.Received(1).ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Is<TaggingContext>(c => c.ReadFormats.SequenceEqual(new[] { "cr" })), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditingMarksDirtyAndRevertingClearsItAgain()
    {
        await SelectAsync();

        Edit(m => m.Series = "Superman");
        Assert.True(Workspace.IsDirty);

        Edit(m => m.Series = "Batman");
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task UpdateEditedMetadataStoresACopy()
    {
        await SelectAsync();
        var md = Workspace.EditedMetadata!.Clone();
        md.Series = "X";

        Workspace.UpdateEditedMetadata(md);
        md.Series = "mutated later";

        Assert.Equal("X", Workspace.EditedMetadata!.Series);
    }

    [Fact]
    public async Task ClearFormOnALoadedFileIsDirty_GM12()
    {
        await SelectAsync();

        Workspace.ClearForm();

        Assert.True(Workspace.IsDirty);
        Assert.True(Workspace.EditedMetadata!.IsEmpty);
    }

    [Fact]
    public async Task ClearFormOnAnEmptyFileIsNotDirty()
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = new GenericMetadata() }));
        await SelectAsync();

        Workspace.ClearForm();

        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public void EditingWithoutALoadedFileIsIgnored()
    {
        Workspace.UpdateEditedMetadata(new GenericMetadata { Series = "x" });
        Workspace.ClearForm();

        Assert.Null(Workspace.EditedMetadata);
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task SelectingTheSameFileAgainKeepsTheEdits()
    {
        var entry = await SelectAsync();
        Edit(m => m.Series = "Edited");

        await Workspace.SetSelectionAsync([entry with { State = FileEntryState.Indexed }], Ct);

        Assert.True(Workspace.IsDirty);
        Assert.Equal("Edited", Workspace.EditedMetadata!.Series);
        await Tagging.Received(1).ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SelectingAnotherFileLoadsItAndResetsDirty()
    {
        await SelectAsync("a.cbz");
        Edit(m => m.Series = "Edited");

        await SelectAsync("b.cbz");

        Assert.False(Workspace.IsDirty);
        Assert.Equal("b.cbz", Workspace.Current!.Name);
    }

    [Fact]
    public async Task SeveralFilesSwitchToBulkModeWithoutAnEditorModel()
    {
        await SelectAsync();

        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);

        Assert.True(Workspace.IsBulkMode);
        Assert.Null(Workspace.Current);
        Assert.Null(Workspace.EditedMetadata);
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task NavigatingToAnotherFileSetClearsTheEditor()
    {
        await SelectAsync();
        Edit(m => m.Series = "x");

        await Workspace.SetFileSetAsync(Substitute.For<IFileSet>(), Ct);

        Assert.Null(Workspace.Current);
        Assert.Null(Workspace.EditedMetadata);
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task AFailingReadIsReportedAndLeavesAnEmptyEditableModel()
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ThrowsAsyncForAnyArgs(new InvalidOperationException("boom"));

        await SelectAsync();

        Assert.Equal(OperationStatus.ReadFailed, Workspace.CurrentReadResult!.Status);
        Assert.Contains("boom", Workspace.CurrentReadResult.Message);
        Assert.True(Workspace.EditedMetadata!.IsEmpty);
        Assert.False(Workspace.IsBusy);
    }

    [Fact]
    public async Task ANullReadResultNeverCrashes()
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromResult<LocalMetadataResult>(null!));

        await SelectAsync();

        Assert.Equal(OperationStatus.ReadFailed, Workspace.CurrentReadResult!.Status);
    }

    [Fact]
    public async Task ALateResultOfASupersededLoadIsDiscarded()
    {
        var gate = new TaskCompletionSource<LocalMetadataResult>();
        Tagging.ReadLocalMetadataAsync(Arg.Is<string>(p => p.EndsWith("slow.cbz")), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(gate.Task);
        var slow = Entry("slow.cbz");
        var first = Workspace.SetSelectionAsync([slow], Ct);

        await SelectAsync("fast.cbz");
        gate.SetResult(new LocalMetadataResult { Path = "slow", Metadata = new GenericMetadata { Series = "SLOW" } });
        await first;

        Assert.Equal("fast.cbz", Workspace.Current!.Name);
        Assert.Equal("Batman", Workspace.LoadedMetadata!.Series);
        Assert.False(Workspace.IsBusy);
    }

    [Fact]
    public async Task ReloadRereadsAndDropsTheEdits()
    {
        await SelectAsync();
        Edit(m => m.Series = "x");

        await Workspace.ReloadCurrentAsync(Ct);

        Assert.False(Workspace.IsDirty);
        Assert.Equal("Batman", Workspace.EditedMetadata!.Series);
    }

    // ---- save ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SuccessfulSaveWritesTheEditedCopyRereadsAndClearsDirty()
    {
        var entry = await SelectAsync();
        Edit(m => m.Series = "Superman");
        var loadedVersion = Workspace.LoadedVersion;
        SaveReturns(FileResult.Ok(entry.FullPath!));
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = new GenericMetadata { Series = "Superman" } }));

        var result = await Workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(Workspace.IsDirty);
        Assert.Equal("Superman", Workspace.LoadedMetadata!.Series);
        await Tagging.Received(1).SaveMetadataAsync(entry.FullPath!, Arg.Is<GenericMetadata>(m => m.Series == "Superman"), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), loadedVersion);
        Assert.False(Workspace.IsBusy);
    }

    [Fact]
    public async Task SaveWithoutForcePassesTheLoadedVersionAndForceSkipsTheCheck()
    {
        var entry = await SelectAsync();
        SaveReturns(FileResult.Ok(entry.FullPath!));

        await Workspace.SaveCurrentAsync(true, null, Ct);

        await Tagging.Received(1).SaveMetadataAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), null);
    }

    [Fact]
    public async Task ConcurrentChangeIsReturnedAndKeepsTheEdits()
    {
        var entry = await SelectAsync();
        Edit(m => m.Series = "Superman");
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, "modified") with { Detail = "modified-externally" });

        var result = await Workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal("modified-externally", result.Detail);
        Assert.True(Workspace.IsDirty);
        Assert.Equal("Superman", Workspace.EditedMetadata!.Series);
    }

    [Fact]
    public async Task SaveOverUnreadableExistingTagsNeedsConfirmationSrc14()
    {
        var id = new ComicInfoFormat().Id;
        Workspace.SetWriteFormats([id]);
        Tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new LocalMetadataResult
            {
                Path = call.ArgAt<string>(0),
                Metadata = new GenericMetadata(),
                FormatErrors = new Dictionary<string, string> { [id] = "not well-formed" },
            }));
        var entry = await SelectAsync();
        Edit(m => m.Series = "Superman");
        SaveReturns(FileResult.Ok(entry.FullPath!));

        var blocked = await Workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal("unreadable-tags", blocked.Detail);
        Assert.NotEqual(OperationStatus.Success, blocked.Status);
        await Tagging.DidNotReceive().SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());

        var confirmed = await Workspace.SaveCurrentAsync(true, null, Ct);
        Assert.Equal(OperationStatus.Success, confirmed.Status);
    }

    [Fact]
    public async Task SaveWithoutAFileOrWriteFormatsIsNeverASilentNoOp()
    {
        var none = await Workspace.SaveCurrentAsync(false, null, Ct);
        Assert.Equal("no-file", none.Detail);

        await SelectAsync();
        Workspace.SetWriteFormats([]);
        var noFormat = await Workspace.SaveCurrentAsync(false, null, Ct);
        Assert.Equal(OperationStatus.Skipped, noFormat.Status);
        Assert.Equal("no-write-formats", noFormat.Detail);
        await Tagging.DidNotReceiveWithAnyArgs().SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task InvalidValuesBlockTheSaveBeforeAnythingIsWritten_GM07()
    {
        await SelectAsync();
        Edit(m => m.WebLinks = [new WebLink("not a url", null)]);

        var result = await Workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal("invalid", result.Detail);
        Assert.Contains("Weblink", result.Message);
        await Tagging.DidNotReceiveWithAnyArgs().SaveMetadataAsync(default!, default!, default!, Ct, default);
    }

    [Fact]
    public async Task NeedsConversionIsReportedWithoutConfirmationAndAllowedWithIt()
    {
        var entry = await SelectAsync();
        SaveReturns(FileResult.Fail(entry.FullPath!, OperationStatus.Unsupported, "convert") with { Detail = "needs-conversion" });
        var first = await Workspace.SaveCurrentAsync(false, null, Ct);
        Assert.Equal("needs-conversion", first.Detail);
        await Tagging.Received(1).SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Is<TaggingContext>(c => !c.AllowConversion), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());

        SaveReturns(FileResult.Ok(entry.FullPath!));
        await Workspace.SaveCurrentAsync(false, new ConversionConfirmResult(ConversionTargetFormat.Cb7, true), Ct);

        await Tagging.Received(1).SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(),
            Arg.Is<TaggingContext>(c => c.AllowConversion && c.ConversionTarget == ConversionTargetFormat.Cb7 && c.DeleteOriginalAfterConversion == true), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
    }

    [Fact]
    public async Task ConversionMovesTheCurrentFileToTheNewPath()
    {
        var entry = await SelectAsync("old.cbr");
        var newPath = Path.Combine(Path.GetDirectoryName(entry.FullPath!)!, "old.cbz");
        File.WriteAllText(newPath, "converted");
        SaveReturns(FileResult.Ok(entry.FullPath!) with { NewPath = newPath, Detail = "converted" });

        var result = await Workspace.SaveCurrentAsync(false, new ConversionConfirmResult(ConversionTargetFormat.Cbz, false), Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("old.cbz", Workspace.Current!.Name);
        Assert.Equal(newPath, Workspace.Current.FullPath);
        Assert.Equal("old.cbz", Workspace.Selection.Single().Name);
        Assert.False(Workspace.IsDirty);
        Assert.Equal(FileVersion.Of(newPath), Workspace.LoadedVersion);
    }

    [Fact]
    public async Task ASaveThatThrowsBecomesAFailedResult()
    {
        var entry = await SelectAsync();
        Tagging.SaveMetadataAsync(default!, default!, default!, Ct, default).ThrowsAsyncForAnyArgs(new IOException("disk full"));

        var result = await Workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("disk full", result.Message);
        Assert.False(Workspace.IsBusy);
        Assert.Equal(entry.Name, Workspace.Current!.Name);
    }

    [Fact]
    public async Task AFailedRereadAfterTheSaveIsAWarningNotAFailure()
    {
        var entry = await SelectAsync();
        SaveReturns(FileResult.Ok(entry.FullPath!));
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = new GenericMetadata(), Status = OperationStatus.ReadFailed, Message = "unreadable" }));

        var result = await Workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains(result.Warnings, w => w.Contains("unreadable"));
    }

    [Fact]
    public async Task TwoConcurrentSavesDoNotWriteTwice()
    {
        var entry = await SelectAsync();
        var gate = new TaskCompletionSource<FileResult>();
        Tagging.SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>()).Returns(gate.Task);

        var first = Workspace.SaveCurrentAsync(false, null, Ct);
        var second = await Workspace.SaveCurrentAsync(false, null, Ct);
        gate.SetResult(FileResult.Ok(entry.FullPath!));
        await first;

        Assert.Equal("busy", second.Detail);
        await Tagging.Received(1).SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
    }

    // ---- formats ------------------------------------------------------------------------------------------------------

    [Fact]
    public void EnabledFieldsFollowTheWriteFormats()
    {
        Assert.Contains(MetadataField.Series, Workspace.EnabledFields);
        Assert.DoesNotContain(MetadataField.Country, Workspace.EnabledFields); // not stored by ComicInfo (spec 08 §1.3)
        Assert.DoesNotContain(MetadataField.VolumeCount, Workspace.EnabledFields);

        Workspace.SetWriteFormats([]);

        Assert.Empty(Workspace.EnabledFields);
    }

    [Fact]
    public void UnknownFormatIdsAreIgnored()
    {
        Workspace.SetWriteFormats(["cr", "nope", "cr", ""]);

        Assert.Equal(["cr"], Workspace.WriteFormats);
    }

    [Fact]
    public async Task ChangingTheReadFormatsReloadsButTheSameListDoesNot_GM25()
    {
        await SelectAsync();
        Tagging.ClearReceivedCalls();

        await Workspace.SetReadFormatsAsync(["cr"], Ct);
        await Tagging.DidNotReceiveWithAnyArgs().ReadLocalMetadataAsync(default!, default!, default!, Ct);

        await Workspace.SetReadFormatsAsync([], Ct);
        await Tagging.ReceivedWithAnyArgs(1).ReadLocalMetadataAsync(default!, default!, default!, Ct);
        Assert.Empty(Workspace.ReadFormats);
    }

    [Fact]
    public void ContextCarriesFormatsSettingsAndConfirmedConversion()
    {
        var plain = Workspace.CreateContext();
        Assert.False(plain.AllowConversion);
        Assert.False(plain.DryRun);
        Assert.Equal(["cr"], plain.WriteFormats);

        var conv = Workspace.CreateContext(dryRun: true, new ConversionConfirmResult(ConversionTargetFormat.Cb7, true));
        Assert.True(conv.DryRun);
        Assert.True(conv.AllowConversion);
        Assert.Equal(ConversionTargetFormat.Cb7, conv.ConversionTarget);
        Assert.True(conv.DeleteOriginalAfterConversion);
        Assert.Same(Settings.Current, conv.Settings);
    }

    [Fact]
    public void ContextListsAreCopiesOfTheSessionState()
    {
        var context = Workspace.CreateContext();

        Workspace.SetWriteFormats([]);

        Assert.Equal(["cr"], context.WriteFormats);
    }
}
