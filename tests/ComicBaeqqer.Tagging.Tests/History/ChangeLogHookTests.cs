#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Tests.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.ChangeLogging;

// Plan 07 7.1: every write path creates a change log entry BEFORE the write (marked not-executed on failure).
public sealed class ChangeLogHookTests
{
    private static GenericMetadata Meta(string series, string? title, string? issue) => new() { Series = series, Title = title, Issue = issue };

    private static async Task<IReadOnlyList<ChangeLogEntry>> AllAsync(HistoryRig rig) =>
        await rig.Log.QueryAsync(new ChangeLogQuery { OldestFirst = true }, CancellationToken.None);

    [Fact]
    public async Task SaveMetadataRecordsOneEntryWithFieldsPathAndTheOriginalTagFileByteExact()
    {
        using var rig = new HistoryRig();
        var xml = "<ComicInfo>\r\n  <Series>Saga</Series><Number>1</Number><!-- keep --></ComicInfo>";
        var path = rig.Harness.BuildZip("a.cbz", 2, ("ComicInfo.xml", xml));

        var result = await rig.Service.SaveMetadataAsync(path, Meta("Sagas", "First", "2"), rig.Context(), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.SaveTags, entry.Action);
        Assert.Equal(ChangeState.Done, entry.State);
        Assert.Equal(new ChangePath("Lib", "a.cbz"), entry.Before);
        Assert.Equal(new ChangePath("Lib", "a.cbz"), entry.After);
        Assert.Equal(["cr"], entry.Formats);
        Assert.NotNull(entry.VersionAfter);
        Assert.Equal(FileVersion.Of(path), entry.VersionAfter);
        var fields = await rig.Log.GetFieldsAsync(entry.Id, CancellationToken.None);
        Assert.Contains(new ChangeFieldValue("Series", "Saga", "Sagas"), fields);
        Assert.Contains(new ChangeFieldValue("Title", null, "First"), fields);
        Assert.Contains(new ChangeFieldValue("Issue", "1", "2"), fields);
        Assert.Equal(3, fields.Count);
        var blob = Assert.Single(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None));
        Assert.Equal(ChangeBlobKind.OriginalTags, blob.Kind);
        Assert.Equal(HistoryArea.Log, blob.Area);
        Assert.Equal(Encoding.UTF8.GetBytes(xml), await rig.Log.ReadBlobAsync(blob.Id, CancellationToken.None));
    }

    [Fact]
    public async Task SaveMetadataOnAFileWithoutTagsRecordsAnEntryWithoutBlobAndAllFieldsAsAdded()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("a.cbz", 2);

        await rig.Service.SaveMetadataAsync(path, Meta("Saga", null, "5"), rig.Context(), CancellationToken.None);

        var entry = Assert.Single(await AllAsync(rig));
        Assert.Empty(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None));
        var fields = await rig.Log.GetFieldsAsync(entry.Id, CancellationToken.None);
        Assert.Contains(new ChangeFieldValue("Series", null, "Saga"), fields);
        Assert.Contains(new ChangeFieldValue("Issue", null, "5"), fields);
    }

    [Fact]
    public async Task TheEntryExistsAsPendingWhileTheWriteRunsAndAFailedWriteIsMarkedNotExecuted()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz");
        ChangeState? stateDuringWrite = null;

        var result = await rig.Log.RecordTagWriteAsync(rig.Harness.Factory, path, ChangeAction.SaveTags, ["cr"], async () =>
        {
            stateDuringWrite = (await AllAsync(rig)).Single().State;
            return FileResult.Fail(path, OperationStatus.WriteFailed, "disk full");
        }, CancellationToken.None);

        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Equal(ChangeState.Pending, stateDuringWrite);
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeState.NotExecuted, entry.State);
        Assert.Equal("disk full", entry.Message);
        Assert.Empty(await rig.Log.GetFieldsAsync(entry.Id, CancellationToken.None));
    }

    [Fact]
    public async Task AnExceptionInTheWriteMarksTheEntryNotExecutedAndRethrows()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz");

        await Assert.ThrowsAsync<IOException>(() => rig.Log.RecordTagWriteAsync(rig.Harness.Factory, path, ChangeAction.SaveTags, ["cr"], () => throw new IOException("boom"), CancellationToken.None));

        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeState.NotExecuted, entry.State);
        Assert.Equal("boom", entry.Message);
    }

    [Fact]
    public async Task IfTheEntryCannotBeStoredTheWriteIsNotPerformed()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz");
        var log = Substitute.For<IChangeLog>();
        log.BeginAsync(Arg.Any<ChangeLogRequest>(), Arg.Any<CancellationToken>()).Returns<ChangeLogHandle>(_ => throw new IOException("db locked"));
        var wrote = false;

        var result = await log.RecordTagWriteAsync(rig.Harness.Factory, path, ChangeAction.SaveTags, ["cr"], () =>
        {
            wrote = true;
            return Task.FromResult(FileResult.Ok(path));
        }, CancellationToken.None);

        Assert.False(wrote);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("db locked", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANullChangeLogJustRunsTheWrite()
    {
        using var rig = new HistoryRig();
        IChangeLog? none = null;
        var result = await none.RecordTagWriteAsync(rig.Harness.Factory, "x", ChangeAction.SaveTags, ["cr"], () => Task.FromResult(FileResult.Ok("x")), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
    }

    [Fact]
    public async Task SkippedWritesLeaveNoEntry()
    {
        using var rig = new HistoryRig(readOnlyRoot: true);
        var path = rig.Tagged("a.cbz");

        var result = await rig.Service.SaveMetadataAsync(path, Meta("X", null, "1"), rig.Context(), CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Empty(await AllAsync(rig));
    }

    [Fact]
    public async Task DryRunLeavesNoEntry()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz");
        await rig.Service.SaveMetadataAsync(path, Meta("X", null, "1"), rig.Context() with { DryRun = true }, CancellationToken.None);
        Assert.Empty(await AllAsync(rig));
    }

    [Fact]
    public async Task RemoveTagsRecordsTheOriginalAndTheRemovedFields()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz", "Saga", "Title", "3");
        var original = rig.RawEntry(path, "ComicInfo.xml");

        var result = await rig.Service.RemoveTagsAsync(path, ["cr"], rig.Context(), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.RemoveTags, entry.Action);
        var fields = await rig.Log.GetFieldsAsync(entry.Id, CancellationToken.None);
        Assert.Contains(new ChangeFieldValue("Title", "Title", null), fields);
        Assert.Contains(new ChangeFieldValue("Series", "Saga", null), fields);
        var blob = Assert.Single(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None));
        Assert.Equal(original, await rig.Log.ReadBlobAsync(blob.Id, CancellationToken.None));
        Assert.Null(rig.RawEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task RemoveTagsThatAreNotThereLeaveNoEntry()
    {
        using var rig = new HistoryRig();
        var path = rig.Harness.BuildZip("a.cbz");
        var result = await rig.Service.RemoveTagsAsync(path, ["cr"], rig.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Empty(await AllAsync(rig));
    }

    [Fact]
    public async Task CopyTagsIsRecordedAsCopyTagsForTheDestinationFormat()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz", "Saga", "T", "4");

        var result = await rig.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, rig.Context("cr", "cbi"), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.CopyTags, entry.Action);
        Assert.Equal(["cbi"], entry.Formats);
        Assert.Empty(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None)); // the destination had no tags
        Assert.Contains(await rig.Log.GetFieldsAsync(entry.Id, CancellationToken.None), f => f.Field == "Series" && f.After == "Saga");
    }

    [Fact]
    public async Task ApplyMatchAndAutoTagAreRecordedWithTheirOwnActions()
    {
        using var rig = new HistoryRig();
        rig.Online.SourceReturns(OnlineRig.Online());
        var a = rig.Tagged("a.cbz", "Local", null, "7");
        var b = rig.Tagged("b.cbz", "Local", null, "8");
        rig.Online.IdentifierReturns(IdentificationOutcome.SingleGoodMatch, OperationStatus.Success, OnlineRig.Candidate("1001"));

        var applied = await rig.Service.ApplyMatchAsync(a, new OnlineMatchRef("comicvine", "1001"), rig.Context(), new ApplyMatchOptions(), CancellationToken.None);
        var auto = await rig.Service.AutoTagFileAsync(b, rig.Context(), new AutoTagOptions { UseStoredIssueId = false }, null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, applied.Status);
        Assert.Equal(OperationStatus.Success, auto.Status);
        var entries = await AllAsync(rig);
        Assert.Equal([ChangeAction.ApplyMatch, ChangeAction.AutoTag], entries.Select(e => e.Action));
        Assert.Contains(await rig.Log.GetFieldsAsync(entries[0].Id, CancellationToken.None), f => f.Field == "Series" && f.Before == "Local" && f.After == "Saga");
    }

    [Fact]
    public async Task ScopeSuppliesJobUserAndActionOverride()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz");
        var job = Guid.NewGuid();

        using (rig.Log.BeginScope(new ChangeLogScope { JobId = job, User = "anna", ActionOverride = ChangeAction.BulkEdit }))
        {
            await rig.Service.SaveMetadataAsync(path, Meta("Other", null, "9"), rig.Context(), CancellationToken.None);
        }

        await rig.Service.SaveMetadataAsync(path, Meta("Third", null, "9"), rig.Context(), CancellationToken.None);
        var entries = await AllAsync(rig);
        Assert.Equal(job, entries[0].JobId);
        Assert.Equal("anna", entries[0].User);
        Assert.Equal(ChangeAction.BulkEdit, entries[0].Action);
        Assert.Null(entries[1].JobId);
        Assert.Equal("", entries[1].User);
        Assert.Equal(ChangeAction.SaveTags, entries[1].Action);
        Assert.Null(ChangeLogContext.Current);
    }

    [Fact]
    public async Task NestedScopesInheritUnsetValues()
    {
        using var rig = new HistoryRig();
        var job = Guid.NewGuid();
        using (rig.Log.BeginScope(new ChangeLogScope { JobId = job, User = "u" }))
        using (ChangeLogContext.Push(new ChangeLogScope { ActionOverride = ChangeAction.ParseFilename }))
        {
            var current = ChangeLogContext.Current!;
            Assert.Equal(job, current.JobId);
            Assert.Equal("u", current.User);
            Assert.Equal(ChangeAction.ParseFilename, current.ActionOverride);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task ParseFilenamesAndApplyCblUseTheirActions()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("Saga 03.cbz", "Old", null, "1");
        rig.Harness.Parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>()).Returns(new GenericMetadata { Series = "Saga", Issue = "3" });
        var op = new ParseFilenamesOperation(rig.Service, rig.Harness.Parser);

        var batch = await op.RunAsync([path], new ParseFilenamesBatchOptions { Context = rig.Context(), PreferFilename = true }, null, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, batch.Outcome);
        Assert.Equal(ChangeAction.ParseFilename, Assert.Single(await AllAsync(rig)).Action);
    }

    [Fact]
    public async Task RenameIsRecordedWithBeforeAndAfterPathAndTheFileIsFoundUnderItsOldName()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("x.cbz", "Saga", null, "1");
        var renamer = new FileRenamer(new MetadataTemplateFormatter(), rig.Harness.Policy);
        var op = new RenameOperation(rig.Service, renamer, rig.Harness.Factory, new SafeFileOperations(rig.Harness.Policy), new PathLockProvider(), rig.Harness.Events, rig.Log);

        var batch = await op.RunAsync([path], new RenameBatchOptions { Context = rig.Context(), Renamer = new FileRenamerOptions { Template = "{series} #{issue}", IssueZeroPadding = 3 } }, null, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, batch.Outcome);
        var newPath = rig.P("Saga #001.cbz");
        Assert.True(File.Exists(newPath));
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.Rename, entry.Action);
        Assert.Equal(ChangeState.Done, entry.State);
        Assert.Equal(new ChangePath("Lib", "x.cbz"), entry.Before);
        Assert.Equal(new ChangePath("Lib", "Saga #001.cbz"), entry.After);
        // path history: the old name resolves to the new one, and a query by either name finds the entry
        Assert.Equal(newPath, await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "x.cbz"), null, CancellationToken.None));
        Assert.Single(await rig.Log.QueryAsync(new ChangeLogQuery { FilePath = path }, CancellationToken.None));
        Assert.Single(await rig.Log.QueryAsync(new ChangeLogQuery { FilePath = newPath }, CancellationToken.None));
    }

    [Fact]
    public async Task ARenameWithoutChangeLeavesNoEntry()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("Saga #001.cbz", "Saga", null, "1");
        var renamer = new FileRenamer(new MetadataTemplateFormatter(), rig.Harness.Policy);
        var op = new RenameOperation(rig.Service, renamer, rig.Harness.Factory, new SafeFileOperations(rig.Harness.Policy), new PathLockProvider(), rig.Harness.Events, rig.Log);
        await op.RunAsync([path], new RenameBatchOptions { Context = rig.Context(), Renamer = new FileRenamerOptions { Template = "{series} #{issue}", IssueZeroPadding = 3 } }, null, CancellationToken.None);
        Assert.Empty(await AllAsync(rig));
    }

    // ---- conversion (decorator) ------------------------------------------------------------------------------

    private static (ChangeLoggingArchiveConverter Converter, string Folder) FolderComic(HistoryRig rig)
    {
        var inner = new ArchiveConverter(rig.Harness.Factory, Substitute.For<ComicBaeqqer.Core.Archives.SevenZip.ISevenZipRunner>(), new SafeFileOperations(rig.Harness.Policy), new PathLockProvider(), rig.Harness.Events);
        var folder = rig.P("Comic Folder");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "001.png"), TaggingHarness.Png(100, 150));
        File.WriteAllBytes(Path.Combine(folder, "002.png"), TaggingHarness.Png(101, 151));
        return (new ChangeLoggingArchiveConverter(inner, rig.Log, rig.Settings, rig.Harness.Policy, rig.Harness.Events), folder);
    }

    [Fact]
    public async Task ConversionMovesTheOriginalToTheTrashInsteadOfDeletingIt()
    {
        using var rig = new HistoryRig();
        var (converter, folder) = FolderComic(rig);
        var events = new List<FileEvent>();
        rig.Harness.Events.Subscribe(events.Add);

        var result = await converter.ConvertAsync(folder, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(File.Exists(result.NewPath));
        Assert.False(Directory.Exists(folder));
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeAction.Convert, entry.Action);
        Assert.Equal(ChangeState.Done, entry.State);
        Assert.Equal(new ChangePath("Lib", "Comic Folder"), entry.Before);
        Assert.Equal(new ChangePath("Lib", "Comic Folder.cbz"), entry.After);
        var blob = Assert.Single(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None));
        Assert.Equal(ChangeBlobKind.TrashFile, blob.Kind);
        Assert.Equal(HistoryArea.Trash, blob.Area);
        Assert.True(blob.SizeBytes > 0);
        var trashed = await rig.Log.GetBlobPathAsync(blob.Id, CancellationToken.None);
        Assert.True(Directory.Exists(trashed));
        Assert.True(File.Exists(Path.Combine(trashed!, "001.png")));
        Assert.Contains(events, e => e.Kind == FileEventKind.Moved && e.Path == folder && e.NewPath == result.NewPath);
        var usage = await rig.Log.GetUsageAsync(CancellationToken.None);
        Assert.Equal(blob.SizeBytes, usage.TrashBytes);
    }

    [Fact]
    public async Task ConversionWithoutDeletingTheOriginalDoesNotUseTheTrash()
    {
        using var rig = new HistoryRig();
        var (converter, folder) = FolderComic(rig);

        var result = await converter.ConvertAsync(folder, new ArchiveConversionOptions { DeleteOriginal = false }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(Directory.Exists(folder));
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Empty(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ConversionWithTheTrashDisabledDeletesTheOriginalAsBefore()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.KeepTrash = false;
        var (converter, folder) = FolderComic(rig);

        var result = await converter.ConvertAsync(folder, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(Directory.Exists(folder));
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Empty(await rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ConversionWithTheScopeSkippingTheTrashDeletesTheOriginal()
    {
        using var rig = new HistoryRig();
        var (converter, folder) = FolderComic(rig);
        using (rig.Log.BeginScope(new ChangeLogScope { SkipTrash = true }))
        {
            var result = await converter.ConvertAsync(folder, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);
            Assert.Equal(OperationStatus.Success, result.Status);
        }

        Assert.False(Directory.Exists(folder));
        Assert.Equal(0, (await rig.Log.GetUsageAsync(CancellationToken.None)).TrashBytes);
    }

    [Fact]
    public async Task AConversionThatIsSkippedLeavesNoEntry()
    {
        using var rig = new HistoryRig();
        var inner = new ArchiveConverter(rig.Harness.Factory, Substitute.For<ComicBaeqqer.Core.Archives.SevenZip.ISevenZipRunner>(), new SafeFileOperations(rig.Harness.Policy), new PathLockProvider(), rig.Harness.Events);
        var converter = new ChangeLoggingArchiveConverter(inner, rig.Log, rig.Settings, rig.Harness.Policy, rig.Harness.Events);
        var zip = rig.Tagged("already.cbz");

        var result = await converter.ConvertAsync(zip, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Empty(await AllAsync(rig));
        Assert.True(File.Exists(zip));
    }

    [Fact]
    public async Task AFailedConversionIsMarkedNotExecuted()
    {
        using var rig = new HistoryRig();
        var inner = Substitute.For<IArchiveConverter>();
        inner.ConvertAsync(Arg.Any<string>(), Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
            .Returns(ci => FileResult.Fail(ci.Arg<string>(), OperationStatus.WriteFailed, "no space"));
        var converter = new ChangeLoggingArchiveConverter(inner, rig.Log, rig.Settings, rig.Harness.Policy, rig.Harness.Events);
        var zip = rig.Tagged("a.cbz");

        var result = await converter.ConvertAsync(zip, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);

        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        var entry = Assert.Single(await AllAsync(rig));
        Assert.Equal(ChangeState.NotExecuted, entry.State);
        Assert.Equal("no space", entry.Message);
        Assert.True(File.Exists(zip));
        // DeleteOriginal was withheld from the converter, the original is only moved after success
        await inner.Received(1).ConvertAsync(zip, Arg.Is<ArchiveConversionOptions>(o => !o.DeleteOriginal), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheDecoratorIsRegisteredAroundTheConverterAndRegistrationIsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<IArchiveConverter>());
        services.AddComicBaeqqerChangeLog();
        services.AddComicBaeqqerChangeLog();
        Assert.Equal(1, services.Count(d => d.ServiceType == typeof(IArchiveConverter)));
        Assert.Single(services, d => d.ServiceType == typeof(IChangeLog));
        await Task.CompletedTask;
    }
}
