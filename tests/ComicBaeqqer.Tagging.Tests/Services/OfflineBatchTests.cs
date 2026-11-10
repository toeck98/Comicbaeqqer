#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Batch Rename/Convert/RemoveTags/CopyTags/ParseFilenames/ApplyCbl (spec 07 §6, spec 09 §10, GD-30..GD-33, CLI-2/3, SRC-04/07, KI-REQ-01/03).
public sealed class OfflineBatchTests
{
    private static RenameOperation Rename(TaggingHarness h, List<FileEvent>? events = null)
    {
        events ??= [];
        h.Events.Subscribe(events.Add);
        var renamer = new FileRenamer(new MetadataTemplateFormatter(), h.Policy);
        return new RenameOperation(h.Service, renamer, h.Factory, new SafeFileOperations(h.Policy), new PathLockProvider(), h.Events);
    }

    private static RenameBatchOptions RenameOptions(TaggingHarness h, string template = "{series} #{issue}", bool dryRun = false) => new()
    {
        Context = h.Context() with { DryRun = dryRun },
        Renamer = new FileRenamerOptions { Template = template, IssueZeroPadding = 3 },
    };

    private static string Tagged(TaggingHarness h, string name, string series = "Saga", string issue = "1") =>
        h.BuildZip(name, 2, ("ComicInfo.xml", TaggingHarness.Xml(series, null, issue)));

    // ---- Rename -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_ComputesTargetsFromTags()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "x.cbz");
        var preview = await Rename(h).PreviewAsync([a], RenameOptions(h), CancellationToken.None);
        var item = Assert.Single(preview.Items);
        Assert.Null(preview.TemplateError);
        Assert.True(item.WillRename);
        Assert.Equal(h.P("Saga #001.cbz"), item.Target.TargetPath);
    }

    [Fact]
    public async Task Rename_MovesFilePublishesMovedAndReportsRealPath_CLI2()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "x.cbz");
        var events = new List<FileEvent>();
        var result = await Rename(h, events).RunAsync([a], RenameOptions(h), null, CancellationToken.None);
        var file = Assert.Single(result.Files);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
        Assert.Equal(OperationStatus.Success, file.Status);
        Assert.Equal(h.P("Saga #001.cbz"), file.NewPath);
        Assert.True(File.Exists(h.P("Saga #001.cbz")));
        Assert.False(File.Exists(a));
        Assert.Contains(events, e => e.Kind == FileEventKind.Moved && e.Path == a && e.NewPath == file.NewPath);
    }

    [Fact]
    public async Task Rename_ConflictGetsCounterAndReportsActualDestination_CLI3()
    {
        using var h = new TaggingHarness();
        var existing = Tagged(h, "Saga #001.cbz", "Other", "9");
        var a = Tagged(h, "x.cbz");
        var result = await Rename(h).RunAsync([a], RenameOptions(h), null, CancellationToken.None);
        var file = Assert.Single(result.Files);
        Assert.Equal(h.P("Saga #001 (1).cbz"), file.NewPath);
        Assert.Equal("conflict-renamed", file.Detail);
        Assert.True(File.Exists(existing));
    }

    [Fact]
    public async Task Rename_TwoSourcesSameTarget_SecondIsFlaggedAndBothSurvive()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var b = Tagged(h, "b.cbz");
        var op = Rename(h);
        var preview = await op.PreviewAsync([a, b], RenameOptions(h), CancellationToken.None);
        Assert.False(preview.Items[0].Target.Conflict);
        Assert.True(preview.Items[1].Target.Conflict);
        var result = await op.RunAsync([a, b], RenameOptions(h), null, CancellationToken.None);
        Assert.All(result.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.True(File.Exists(h.P("Saga #001.cbz")));
        Assert.True(File.Exists(h.P("Saga #001 (1).cbz")));
    }

    [Fact]
    public async Task Rename_CaseOnly_SRC07()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "saga.cbz", "SAGA", "1");
        var result = await Rename(h).RunAsync([a], RenameOptions(h, "{series}"), null, CancellationToken.None);
        var file = Assert.Single(result.Files);
        Assert.Equal(OperationStatus.Success, file.Status);
        Assert.Equal(["SAGA.cbz"], Directory.GetFiles(h.Root).Select(Path.GetFileName));
        Assert.DoesNotContain("(1)", file.NewPath);
    }

    [Fact]
    public async Task Rename_AlreadyGoodIsSuccessUnchanged()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "Saga #001.cbz");
        var result = await Rename(h).RunAsync([a], RenameOptions(h), null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        Assert.Equal("unchanged", result.Files[0].Detail);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task Rename_MissingFileIsSkippedAndOthersContinue()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "x.cbz");
        var missing = h.P("gone.cbz");
        var result = await Rename(h).RunAsync([missing, a], RenameOptions(h), null, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Files[0].Status);
        Assert.Equal("missing", result.Files[0].Detail);
        Assert.Equal(OperationStatus.Success, result.Files[1].Status);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
    }

    [Fact]
    public async Task Rename_TagReadErrorRowIsExcluded_GD32()
    {
        using var h = new TaggingHarness();
        var bad = h.BuildZip("bad.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"));
        var good = Tagged(h, "x.cbz");
        var op = Rename(h);
        var preview = await op.PreviewAsync([bad, good], RenameOptions(h), CancellationToken.None);
        Assert.NotNull(preview.Items[0].ReadError);
        Assert.False(preview.Items[0].WillRename);
        var result = await op.RunAsync([bad, good], RenameOptions(h), null, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Files[0].Status);
        Assert.Equal(OperationStatus.Success, result.Files[1].Status);
        Assert.True(File.Exists(bad));
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
    }

    [Fact]
    public async Task Rename_TemplateErrorDisablesWholeBatch_GD32()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "x.cbz");
        var op = Rename(h);
        var options = RenameOptions(h, "{series");
        var preview = await op.PreviewAsync([a], options, CancellationToken.None);
        Assert.NotNull(preview.TemplateError);
        Assert.Equal(ComicBaeqqer.Core.Templates.TemplateErrorCode.MissingCloseBrace, preview.TemplateErrorDetail?.Code);
        Assert.Equal(preview.TemplateError, preview.TemplateErrorDetail?.Message);
        var result = await op.RunAsync([a], options, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Failed, result.Outcome);
        Assert.Equal(OperationStatus.Skipped, result.Files[0].Status);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task Rename_ExecutesExactlyTheApprovedPreview_GD30()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "x.cbz");
        var op = Rename(h);
        var approved = await op.PreviewAsync([a], RenameOptions(h, "{series} approved"), CancellationToken.None);
        var options = RenameOptions(h, "{series} different") with { ApprovedPreview = approved };
        var result = await op.RunAsync([a], options, null, CancellationToken.None);
        Assert.Equal(h.P("Saga approved.cbz"), result.Files[0].NewPath);
        Assert.False(File.Exists(h.P("Saga different.cbz")));
    }

    [Fact]
    public async Task Rename_PathNotInApprovedPreviewIsSkipped()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var b = Tagged(h, "b.cbz", "Other", "2");
        var op = Rename(h);
        var approved = await op.PreviewAsync([a], RenameOptions(h), CancellationToken.None);
        var result = await op.RunAsync([a, b], RenameOptions(h) with { ApprovedPreview = approved }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        Assert.Equal("not-in-preview", result.Files[1].Detail);
        Assert.True(File.Exists(b));
    }

    [Fact]
    public async Task Rename_DryRunChangesNothing()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "x.cbz");
        var result = await Rename(h).RunAsync([a], RenameOptions(h, dryRun: true), null, CancellationToken.None);
        Assert.Equal("dry-run", result.Files[0].Detail);
        Assert.Equal(h.P("Saga #001.cbz"), result.Files[0].NewPath);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(h.P("Saga #001.cbz")));
    }

    [Fact]
    public async Task Rename_DestinationOutsideRootsIsIsolatedPerFile()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var b = Tagged(h, "b.cbz", "Other", "2");
        var options = RenameOptions(h) with { Directory = "../escape", Renamer = new FileRenamerOptions { Template = "{series} #{issue}", Move = true } };
        var result = await Rename(h).RunAsync([a, b], options, null, CancellationToken.None);
        Assert.All(result.Files, f => Assert.Equal(OperationStatus.Skipped, f.Status));
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.False(Directory.Exists(Path.Combine(h.Base, "escape")));
    }

    [Fact]
    public async Task Rename_MoveToSubfolderWithinRoot()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var options = RenameOptions(h) with { Directory = "sorted", Renamer = new FileRenamerOptions { Template = "{series} #{issue}", Move = true } };
        var result = await Rename(h).RunAsync([a], options, null, CancellationToken.None);
        Assert.Equal(Path.Combine(h.Root, "sorted", "Saga #001.cbz"), result.Files[0].NewPath);
        Assert.True(File.Exists(result.Files[0].NewPath));
    }

    [Fact]
    public async Task Rename_CancelledBatchReportsRemainingAsCancelled()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var result = await Rename(h).RunAsync([a], RenameOptions(h), null, cts.Token);
        Assert.Equal(BatchOutcome.Cancelled, result.Outcome);
        Assert.Equal(OperationStatus.Cancelled, result.Files[0].Status);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task Rename_ReportsProgressPerFile()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var reports = new List<BatchProgress>();
        await Rename(h).RunAsync([a], RenameOptions(h), new ImmediateProgress<BatchProgress>(reports.Add), CancellationToken.None);
        Assert.Contains(reports, r => r.Completed is not null && r.Index == 1 && r.Total == 1);
    }

    // ---- Convert ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Convert_DelegatesPerFileAndIsolatesFailures()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var b = Tagged(h, "b.cbz");
        var converter = Substitute.For<IArchiveConverter>();
        converter.ConvertAsync(a, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>()).Returns<Task<FileResult>>(_ => throw new IOException("disk full"));
        converter.ConvertAsync(b, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>()).Returns(FileResult.Ok(b) with { NewPath = "b2" });
        var options = new ConvertBatchOptions { Context = h.Context(), Conversion = new ArchiveConversionOptions { DeleteOriginal = true } };
        var result = await new ConvertOperation(converter).RunAsync([a, b], options, null, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Files[0].Status);
        Assert.Contains(a, result.Files[0].Message);
        Assert.Equal("b2", result.Files[1].NewPath);
        Assert.Equal(BatchOutcome.CompletedWithErrors, result.Outcome);
        await converter.Received(1).ConvertAsync(b, Arg.Is<ArchiveConversionOptions>(o => o.DeleteOriginal), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Convert_MissingAndDryRunDoNotCallTheConverterForWriting()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var converter = Substitute.For<IArchiveConverter>();
        converter.GetTargetPath(Arg.Any<string>(), Arg.Any<ArchiveConversionOptions>()).Returns("target.cbz");
        var options = new ConvertBatchOptions { Context = h.Context() with { DryRun = true } };
        var result = await new ConvertOperation(converter).RunAsync([h.P("gone.cbr"), a], options, null, CancellationToken.None);
        Assert.Equal("missing", result.Files[0].Detail);
        Assert.Equal("dry-run", result.Files[1].Detail);
        Assert.Equal("target.cbz", result.Files[1].NewPath);
        await converter.DidNotReceiveWithAnyArgs().ConvertAsync(default!, default!, default);
    }

    // ---- RemoveTags / CopyTags --------------------------------------------------------------------------------

    [Fact]
    public async Task RemoveTags_DefaultsToWriteFormatsAndRemoves()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var result = await new RemoveTagsOperation(h.Service).RunAsync([a, h.P("gone.cbz")], new RemoveTagsBatchOptions { Context = h.Context() }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        Assert.False(h.HasEntry(a, "ComicInfo.xml"));
        Assert.Equal("missing", result.Files[1].Detail);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
    }

    [Fact]
    public async Task RemoveTags_DoesNotModifyTheConfiguredFormatList_GM06()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")), ("cbi.xml", TaggingHarness.Xml("S")));
        var context = h.Context(null, "cr", "cbi");
        var formats = context.WriteFormats.ToList();
        await new RemoveTagsOperation(h.Service).RunAsync([a], new RemoveTagsBatchOptions { Context = context, Formats = ["cbi"] }, null, CancellationToken.None);
        Assert.Equal(formats, context.WriteFormats);
        Assert.True(h.HasEntry(a, "ComicInfo.xml"));
        Assert.False(h.HasEntry(a, "cbi.xml"));
    }

    [Fact]
    public async Task RemoveTags_DryRunKeepsTags()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var result = await new RemoveTagsOperation(h.Service).RunAsync([a], new RemoveTagsBatchOptions { Context = h.Context() with { DryRun = true } }, null, CancellationToken.None);
        Assert.Equal("dry-run", result.Files[0].Detail);
        Assert.True(h.HasEntry(a, "ComicInfo.xml"));
    }

    [Fact]
    public async Task CopyTags_CopiesToDestinationAndReportsMissing()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var options = new CopyTagsBatchOptions
        {
            Context = h.Context(null, "cr", "cbi"),
            Copy = new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] },
        };
        var result = await new CopyTagsOperation(h.Service).RunAsync([a, h.P("gone.cbz")], options, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        Assert.True(h.HasEntry(a, "cbi.xml"));
        Assert.Equal("missing", result.Files[1].Detail);
    }

    [Fact]
    public async Task CopyTags_SkipExistingIsSkippedNotFailed()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")), ("cbi.xml", TaggingHarness.Xml("Keep")));
        var options = new CopyTagsBatchOptions
        {
            Context = h.Context(null, "cr", "cbi"),
            Copy = new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"], SkipExisting = true },
        };
        var result = await new CopyTagsOperation(h.Service).RunAsync([a], options, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Files[0].Status);
        Assert.Contains("Keep", h.ReadEntry(a, "cbi.xml"));
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
    }

    // ---- ParseFilenames ---------------------------------------------------------------------------------------

    private static (ParseFilenamesOperation Op, IFilenameParser Parser) ParseOp(TaggingHarness h, GenericMetadata parsed)
    {
        var parser = Substitute.For<IFilenameParser>();
        parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<FilenameParserOptions>()).Returns(_ => parsed.Clone());
        return (new ParseFilenamesOperation(h.Service, parser), parser);
    }

    [Fact]
    public async Task ParseFilenames_FillsGapsAndKeepsExplicitTags_KIREQ01()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz", "FromTag", "");
        var (op, _) = ParseOp(h, new GenericMetadata { Series = "FromName", Issue = "7" });
        var result = await op.RunAsync([a], new ParseFilenamesBatchOptions { Context = h.Context() }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        var xml = h.ReadEntry(a, "ComicInfo.xml");
        Assert.Contains("<Series>FromTag</Series>", xml);
        Assert.Contains("<Number>7</Number>", xml);
    }

    [Fact]
    public async Task ParseFilenames_PreferFilenameOverlays()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz", "FromTag", "1");
        var (op, _) = ParseOp(h, new GenericMetadata { Series = "FromName", Issue = "7" });
        await op.RunAsync([a], new ParseFilenamesBatchOptions { Context = h.Context(), PreferFilename = true }, null, CancellationToken.None);
        var xml = h.ReadEntry(a, "ComicInfo.xml");
        Assert.Contains("<Series>FromName</Series>", xml);
        Assert.Contains("<Number>7</Number>", xml);
    }

    [Fact]
    public async Task ParseFilenames_UsesGivenParserOptionsAndFileName()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "My Comic 01.cbz");
        var (op, parser) = ParseOp(h, new GenericMetadata { Series = "X" });
        var parserOptions = new FilenameParserOptions { RemoveC2C = true };
        await op.RunAsync([a], new ParseFilenamesBatchOptions { Context = h.Context(), Parser = parserOptions }, null, CancellationToken.None);
        parser.Received(1).ExtractMetadata("My Comic 01.cbz", parserOptions);
    }

    [Fact]
    public async Task ParseFilenames_NothingParsedIsSkippedAndNothingWritten()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var before = h.ReadEntry(a, "ComicInfo.xml");
        var (op, _) = ParseOp(h, new GenericMetadata());
        var result = await op.RunAsync([a], new ParseFilenamesBatchOptions { Context = h.Context() }, null, CancellationToken.None);
        Assert.Equal("no-filename-data", result.Files[0].Detail);
        Assert.Equal(before, h.ReadEntry(a, "ComicInfo.xml"));
    }

    [Fact]
    public async Task ParseFilenames_BrokenTagsAreNeverOverwritten()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"));
        var (op, _) = ParseOp(h, new GenericMetadata { Series = "X" });
        var result = await op.RunAsync([a, h.P("gone.cbz")], new ParseFilenamesBatchOptions { Context = h.Context() }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Files[0].Status);
        Assert.Contains("BROKEN", h.ReadEntry(a, "ComicInfo.xml"));
        Assert.Equal("missing", result.Files[1].Detail);
    }

    // ---- ApplyCbl ---------------------------------------------------------------------------------------------

    private static ITaggingService CblTagging(string path, GenericMetadata md, List<GenericMetadata> saved, string[]? formatsRead = null)
    {
        var tagging = Substitute.For<ITaggingService>();
        tagging.ReadLocalMetadataAsync(path, Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LocalMetadataResult { Path = path, Metadata = md, FormatsRead = formatsRead ?? ["cr"], HasTags = true });
        tagging.SaveMetadataAsync(path, Arg.Do<GenericMetadata>(saved.Add), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(FileResult.Ok(path));
        return tagging;
    }

    [Fact]
    public async Task ApplyCbl_TransformsOnceAndSavesCopy()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var md = new GenericMetadata { Description = "D", Notes = "N" };
        var saved = new List<GenericMetadata>();
        var op = new ApplyCblOperation(CblTagging(a, md, saved));
        var options = new ApplyCblBatchOptions { Context = h.Context(), Cbl = new CblOptions { CopyNotesToComments = true } };
        var result = await op.RunAsync([a], options, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Files[0].Status);
        Assert.Equal("D\n\nN", Assert.Single(saved).Description);
        Assert.Equal("D", md.Description); // the read instance is untouched
    }

    [Fact]
    public async Task ApplyCbl_RunningTwiceDoesNotGrowTheDescription_C3()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var saved = new List<GenericMetadata>();
        var options = new ApplyCblBatchOptions { Context = h.Context(), Cbl = new CblOptions { CopyNotesToComments = true } };
        await new ApplyCblOperation(CblTagging(a, new GenericMetadata { Description = "D", Notes = "N" }, saved)).RunAsync([a], options, null, CancellationToken.None);
        var second = new List<GenericMetadata>();
        await new ApplyCblOperation(CblTagging(a, saved[0], second)).RunAsync([a], options, null, CancellationToken.None);
        Assert.Equal(saved[0].Description, second[0].Description);
    }

    [Fact]
    public async Task ApplyCbl_FileWithoutTagsAndMissingFileAreSkipped()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var saved = new List<GenericMetadata>();
        var op = new ApplyCblOperation(CblTagging(a, new GenericMetadata(), saved, formatsRead: []));
        var options = new ApplyCblBatchOptions { Context = h.Context(), Cbl = new CblOptions { CopyNotesToComments = true } };
        var result = await op.RunAsync([a, h.P("gone.cbz")], options, null, CancellationToken.None);
        Assert.Equal("no-tags", result.Files[0].Detail);
        Assert.Equal("missing", result.Files[1].Detail);
        Assert.Empty(saved);
    }

    [Fact]
    public async Task ApplyCbl_NoSwitchEnabledFailsTheBatchWithoutTouchingFiles()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var tagging = Substitute.For<ITaggingService>();
        var result = await new ApplyCblOperation(tagging).RunAsync([a], new ApplyCblBatchOptions { Context = h.Context(), Cbl = new CblOptions() }, null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Failed, result.Outcome);
        Assert.Equal("no-transform", result.Files[0].Detail);
        await tagging.DidNotReceiveWithAnyArgs().SaveMetadataAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ApplyCbl_ReadFailureIsReportedPerFile()
    {
        using var h = new TaggingHarness();
        var a = Tagged(h, "a.cbz");
        var b = Tagged(h, "b.cbz");
        var tagging = Substitute.For<ITaggingService>();
        tagging.ReadLocalMetadataAsync(a, Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LocalMetadataResult { Path = a, Metadata = new GenericMetadata(), Status = OperationStatus.ReadFailed, Message = "broken" });
        tagging.ReadLocalMetadataAsync(b, Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LocalMetadataResult { Path = b, Metadata = new GenericMetadata { Notes = "N" }, FormatsRead = ["cr"] });
        tagging.SaveMetadataAsync(b, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>()).Returns(FileResult.Ok(b));
        var options = new ApplyCblBatchOptions { Context = h.Context(), Cbl = new CblOptions { CopyNotesToComments = true } };
        var result = await new ApplyCblOperation(tagging).RunAsync([a, b], options, null, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Files[0].Status);
        Assert.Equal(OperationStatus.Success, result.Files[1].Status);
    }

    private sealed class ImmediateProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
