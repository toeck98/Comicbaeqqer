#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Plan 07 §7.6: rename directly after tagging (editor save, auto-tag, bulk edit), combined preview, two separate step results.
public sealed class TagAndRenameServiceTests
{
    private static TagAndRenameService Create(TaggingHarness h, ITaggingService? tagging = null, List<FileEvent>? events = null)
    {
        if (events is not null)
        {
            h.Events.Subscribe(events.Add);
        }

        return new TagAndRenameService(
            tagging ?? h.Service,
            new FileRenamer(new MetadataTemplateFormatter(), h.Policy),
            h.Factory,
            new SafeFileOperations(h.Policy),
            new PathLockProvider(),
            h.Events,
            h.Policy);
    }

    private static TaggingContext Ctx(TaggingHarness h, string template = "{series} #{issue}", bool move = false)
    {
        var settings = new AppSettings();
        settings.FileRename.Template = template;
        settings.FileRename.Move = move;
        return h.Context(settings);
    }

    private static readonly TagRenameOptions On = new() { Enabled = true };

    private static GenericMetadata Meta(string series = "Saga", string issue = "1") => new() { Series = series, Issue = issue };

    [Fact]
    public async Task Save_WritesTagsThenRenames_AndReportsBothSteps()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var events = new List<FileEvent>();
        var result = await Create(h, events: events).SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal(OperationStatus.Success, result.TagStep.Status);
        Assert.Equal(OperationStatus.Success, result.RenameStep!.Status);
        Assert.Equal(h.P("Saga #001.cbz"), result.FinalPath);
        Assert.False(File.Exists(path));
        Assert.Contains("<Series>Saga</Series>", h.ReadEntry(result.FinalPath, "ComicInfo.xml"));
        var moved = Assert.Single(events, e => e.Kind == FileEventKind.Moved);
        Assert.Equal(path, moved.Path);
        Assert.Equal(result.FinalPath, moved.NewPath);
        Assert.Equal(result.FinalPath, result.ToFileResult().NewPath);
    }

    [Fact]
    public async Task Save_WithSwitchOff_OnlyWritesTags()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), new TagRenameOptions(), null, CancellationToken.None);
        Assert.Null(result.RenameStep);
        Assert.True(File.Exists(path));
        Assert.Equal(path, result.FinalPath);
    }

    [Fact]
    public async Task Save_UsesCustomTemplateInsteadOfSettings()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), On with { Template = "{series} - {issue}" }, null, CancellationToken.None);
        Assert.Equal(h.P("Saga - 001.cbz"), result.FinalPath);
    }

    [Fact]
    public async Task Save_MoveIntoSubFolderCreatesTargetFolder()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h, "{series}/{series} #{issue}"), On with { Move = true }, null, CancellationToken.None);
        Assert.Equal(Path.Combine(h.Root, "Saga", "Saga #001.cbz"), result.FinalPath);
        Assert.True(File.Exists(result.FinalPath));
    }

    [Fact]
    public async Task Save_InvalidTemplate_WritesNothingAndDoesNotRename()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), On with { Template = "{series" }, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.TagStep.Status);
        Assert.Equal("template-error", result.TagStep.Detail);
        Assert.Null(result.RenameStep);
        Assert.True(File.Exists(path));
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task Save_TagStepFails_RenameIsSkipped()
    {
        using var h = new TaggingHarness(readOnlyRoot: true);
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.TagStep.Status);
        Assert.Equal("tag-step-failed", result.RenameStep!.Detail);
        Assert.True(File.Exists(path));
        Assert.False(result.TagsKeptRenameFailed);
    }

    [Fact]
    public async Task Save_RenameFails_TagsAreKeptAndReportedSeparately()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var ops = Substitute.For<ISafeFileOperations>();
        ops.MoveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ConflictPolicy>(), Arg.Any<CancellationToken>())
            .Returns<Task<MoveResult>>(_ => throw new IOException("disk full"));
        var service = new TagAndRenameService(h.Service, new FileRenamer(new MetadataTemplateFormatter(), h.Policy), h.Factory, ops, new PathLockProvider(), h.Events, h.Policy);
        var result = await service.SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.TagStep.Status);
        Assert.Equal(OperationStatus.WriteFailed, result.RenameStep!.Status);
        Assert.True(result.TagsKeptRenameFailed);
        Assert.False(result.Succeeded);
        Assert.True(File.Exists(path));
        Assert.Contains("<Series>Saga</Series>", h.ReadEntry(path, "ComicInfo.xml"));
        Assert.Contains(result.ToFileResult().Warnings, w => w.Contains("tags were kept"));
        Assert.Equal(OperationStatus.Success, result.ToFileResult().Status);
    }

    [Fact]
    public async Task Save_TargetExists_FileGetsNumberAndNeverOverwrites()
    {
        using var h = new TaggingHarness();
        var other = h.BuildZip("Saga #001.cbz");
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.Equal("conflict-renamed", result.RenameStep!.Detail);
        Assert.True(File.Exists(other));
        Assert.NotEqual(other, result.FinalPath);
        Assert.True(File.Exists(result.FinalPath));
    }

    [Fact]
    public async Task Save_NameAlreadyGood_IsUnchangedSuccess()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("Saga #001.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal("unchanged", result.RenameStep!.Detail);
        Assert.Equal(path, result.FinalPath);
    }

    [Fact]
    public async Task Save_DryRun_ChangesNothingAndReportsPlannedName()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h) with { DryRun = true }, On, null, CancellationToken.None);
        Assert.True(File.Exists(path));
        Assert.Equal("dry-run", result.RenameStep!.Detail);
        Assert.Equal(h.P("Saga #001.cbz"), result.RenameStep.NewPath);
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task Save_PassesExpectedVersionToTagStep_ModifiedFileIsNotRenamed()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var stale = new FileVersion(1, DateTime.UnixEpoch);
        var result = await Create(h).SaveAndRenameAsync(path, Meta(), Ctx(h), On, stale, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.TagStep.Status);
        Assert.True(File.Exists(path));
        Assert.Equal("tag-step-failed", result.RenameStep!.Detail);
    }

    [Fact]
    public async Task Save_VerificationFails_NoRename()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var tagging = Substitute.For<ITaggingService>();
        tagging.SaveMetadataAsync(path, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(FileResult.Ok(path));
        tagging.ReadLocalMetadataAsync(path, Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LocalMetadataResult { Path = path, Metadata = new GenericMetadata(), HasTags = false });
        var result = await Create(h, tagging).SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.Equal("verify-failed", result.RenameStep!.Detail);
        Assert.True(File.Exists(path));
        Assert.True(result.TagsKeptRenameFailed);
    }

    [Fact]
    public async Task Save_AfterConversion_RenamesTheConvertedFile()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var converted = h.BuildZip("x-conv.cbz");
        var tagging = Substitute.For<ITaggingService>();
        tagging.SaveMetadataAsync(path, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>())
            .Returns(FileResult.Ok(path) with { NewPath = converted, Detail = "converted" });
        tagging.ReadLocalMetadataAsync(converted, Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LocalMetadataResult { Path = converted, Metadata = Meta(), HasTags = true });
        var result = await Create(h, tagging).SaveAndRenameAsync(path, Meta(), Ctx(h), On, null, CancellationToken.None);
        Assert.Equal(h.P("Saga #001.cbz"), result.FinalPath);
        Assert.True(File.Exists(result.FinalPath));
    }

    // ---- Auto-tag / bulk edit -------------------------------------------------------------------------------

    [Fact]
    public async Task AutoTag_RenamesFromTheWrittenTags()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "7")));
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(path, Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new AutoTagFileResult(path, OperationStatus.Success) { FormatsWritten = ["cr"] });
        tagging.ReadLocalMetadataAsync(path, Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LocalMetadataResult { Path = path, Metadata = Meta("Saga", "7"), HasTags = true });
        var result = await Create(h, tagging).AutoTagAndRenameAsync(path, Ctx(h), new AutoTagOptions(), On, null, CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal(h.P("Saga #007.cbz"), result.FinalPath);
    }

    [Fact]
    public async Task AutoTag_NoMatch_NothingIsRenamed()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var tagging = Substitute.For<ITaggingService>();
        tagging.AutoTagFileAsync(path, Arg.Any<TaggingContext>(), Arg.Any<AutoTagOptions>(), Arg.Any<IProgress<AutoTagFileProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new AutoTagFileResult(path, OperationStatus.NoMatch));
        var result = await Create(h, tagging).AutoTagAndRenameAsync(path, Ctx(h), new AutoTagOptions(), On, null, CancellationToken.None);
        Assert.Equal(OperationStatus.NoMatch, result.TagStep.Status);
        Assert.Equal("tag-step-failed", result.RenameStep!.Detail);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task RenameAfterTags_RenamesFromTagsOnDisk_BulkEdit()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "2")));
        var result = await Create(h).RenameAfterTagsAsync(path, Ctx(h), On, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(h.P("Saga #002.cbz"), result.NewPath);
    }

    [Fact]
    public async Task RenameAfterTags_WithoutTags_FailsWithVerifyDetail()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var result = await Create(h).RenameAfterTagsAsync(path, Ctx(h), On, CancellationToken.None);
        Assert.Equal("verify-failed", result.Detail);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task RenameAfterTags_Disabled_IsSkipped()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "2")));
        var result = await Create(h).RenameAfterTagsAsync(path, Ctx(h), new TagRenameOptions(), CancellationToken.None);
        Assert.Equal("disabled", result.Detail);
        Assert.True(File.Exists(path));
    }

    // ---- Preview --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_ShowsTagDiffAndNewName()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Old", null, "1")));
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta("New", "1"))], Ctx(h), On, CancellationToken.None);
        var item = Assert.Single(preview.Items);
        var series = Assert.Single(item.TagChanges, c => c.Field == "Series");
        Assert.Equal("Old", series.Before);
        Assert.Equal("New", series.After);
        Assert.DoesNotContain(item.TagChanges, c => c.Field == "Issue");
        Assert.True(item.WillRename);
        Assert.Equal(h.P("New #001.cbz"), item.Rename!.TargetPath);
        Assert.Empty(item.Warnings);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Preview_WithSwitchOff_HasNoRenameTarget()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta())], Ctx(h), new TagRenameOptions(), CancellationToken.None);
        var item = Assert.Single(preview.Items);
        Assert.Null(item.Rename);
        Assert.False(item.WillRename);
    }

    [Fact]
    public async Task Preview_InvalidTemplate_IsReportedAndBlocks()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta())], Ctx(h), On with { Template = "{series" }, CancellationToken.None);
        Assert.NotNull(preview.TemplateError);
        Assert.Equal(ComicBaeqqer.Core.Templates.TemplateErrorCode.MissingCloseBrace, preview.TemplateErrorDetail?.Code);
        Assert.Equal(preview.TemplateError, preview.TemplateErrorDetail?.Message);
        var item = Assert.Single(preview.Items);
        Assert.True(item.Blocked);
        Assert.Contains(item.Warnings, w => w.Kind == TagRenameWarningKind.Invalid);
    }

    [Fact]
    public async Task Preview_TwoFilesSameTarget_SecondIsCollision()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz");
        var b = h.BuildZip("b.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(a, Meta()), new TagRenameInput(b, Meta())], Ctx(h), On, CancellationToken.None);
        Assert.DoesNotContain(preview.Items[0].Warnings, w => w.Kind == TagRenameWarningKind.Collision);
        Assert.Contains(preview.Items[1].Warnings, w => w.Kind == TagRenameWarningKind.Collision);
    }

    [Fact]
    public async Task Preview_ExistingTarget_IsCollisionWarning()
    {
        using var h = new TaggingHarness();
        h.BuildZip("Saga #001.cbz");
        var path = h.BuildZip("x.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta())], Ctx(h), On, CancellationToken.None);
        Assert.Contains(preview.Items[0].Warnings, w => w.Kind == TagRenameWarningKind.Collision);
    }

    [Fact]
    public async Task Preview_TooLongName_IsShortenedToAValidName()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta(new string('a', 5000)))], Ctx(h), On, CancellationToken.None);
        var item = preview.Items[0];
        Assert.True(item.WillRename);
        Assert.InRange(Path.GetFileName(item.Rename!.TargetPath!).Length, 1, 255);
    }

    [Fact]
    public async Task Preview_ReadOnlyRoot_IsWarnedAndNotRenamed()
    {
        using var h = new TaggingHarness(readOnlyRoot: true);
        var path = h.BuildZip("x.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta())], Ctx(h), On, CancellationToken.None);
        var item = preview.Items[0];
        Assert.False(item.Writable);
        Assert.False(item.WillRename);
        Assert.Contains(item.Warnings, w => w.Kind == TagRenameWarningKind.ReadOnly);
    }

    [Fact]
    public async Task Preview_MoveToOtherFolder_IsFlagged()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("x.cbz");
        var preview = await Create(h).PreviewAsync([new TagRenameInput(path, Meta())], Ctx(h, "{series}/{series} #{issue}"), On with { Move = true }, CancellationToken.None);
        var item = preview.Items[0];
        Assert.True(item.MovesFolder);
        Assert.Equal(Path.Combine(h.Root, "Saga", "Saga #001.cbz"), item.Rename!.TargetPath);
    }

    // ---- Batch second step ----------------------------------------------------------------------------------

    private static BatchResult MakeBatch(params FileResult[] files) => new()
    {
        Kind = BatchKind.BulkEdit,
        Files = files,
        Outcome = BatchOutcome.Succeeded,
    };

    [Fact]
    public async Task BatchStep_RenamesWrittenFilesOnlyAndMergesNewPaths()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "1")));
        var b = h.BuildZip("b.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "2")));
        var c = h.BuildZip("c.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "3")));
        var batch = MakeBatch(FileResult.Ok(a), FileResult.Ok(b) with { Detail = "unchanged" }, FileResult.Fail(c, OperationStatus.WriteFailed, "x"));
        var result = await TagRenameBatch.RenameWrittenAsync(Create(h), batch, Ctx(h), On, CancellationToken.None);
        Assert.Equal(h.P("Saga #001.cbz"), result.Result.Files[0].NewPath);
        Assert.Null(result.Result.Files[1].NewPath);
        Assert.Null(result.Result.Files[2].NewPath);
        Assert.Single(result.RenameSteps);
        Assert.True(File.Exists(b));
        Assert.Equal(0, result.RenameProblems);
    }

    [Fact]
    public async Task BatchStep_FailedRenameKeepsSuccessAndAddsWarning()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz"); // no tags: verification fails
        var result = await TagRenameBatch.RenameWrittenAsync(Create(h), MakeBatch(FileResult.Ok(a)), Ctx(h), On, CancellationToken.None);
        var file = Assert.Single(result.Result.Files);
        Assert.Equal(OperationStatus.Success, file.Status);
        Assert.Contains(file.Warnings, w => w.Contains("tags were kept"));
        Assert.Equal(1, result.RenameProblems);
    }

    [Fact]
    public async Task BatchStep_Disabled_ReturnsInputUnchanged()
    {
        using var h = new TaggingHarness();
        var a = h.BuildZip("a.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("Saga", null, "1")));
        var batch = MakeBatch(FileResult.Ok(a));
        var result = await TagRenameBatch.RenameWrittenAsync(Create(h), batch, Ctx(h), new TagRenameOptions(), CancellationToken.None);
        Assert.Same(batch, result.Result);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void WasWritten_AutoTagWithoutFormatsIsNot()
    {
        Assert.False(TagRenameBatch.WasWritten(new AutoTagFileResult("p", OperationStatus.Success)));
        Assert.True(TagRenameBatch.WasWritten(new AutoTagFileResult("p", OperationStatus.Success) { FormatsWritten = ["cr"] }));
    }

    [Fact]
    public void FromSettings_ReadsSwitchAndTemplate()
    {
        var settings = new AppSettings();
        Assert.False(TagAndRenameService.FromSettings(settings).Enabled);
        settings.FileRename.RenameAfterTagging = true;
        settings.FileRename.RenameAfterTaggingTemplate = "{series}";
        var options = TagAndRenameService.FromSettings(settings);
        Assert.True(options.Enabled);
        Assert.Equal("{series}", options.Template);
    }

    [Fact]
    public void RenamerOptions_UsesSettingsAndOverrides()
    {
        var settings = new AppSettings();
        settings.FileRename.Template = "{series}";
        settings.FileRename.OnlyMove = true;
        var ctx = new TaggingContext { Settings = settings };
        Assert.Equal("{series}", TagAndRenameService.RenamerOptions(ctx, new TagRenameOptions()).Template);
        Assert.Equal("{title}", TagAndRenameService.RenamerOptions(ctx, new TagRenameOptions { Template = "{title}" }).Template);
        Assert.True(TagAndRenameService.RenamerOptions(ctx, new TagRenameOptions { Move = false }).Move); // only-move forces move (GD-41)
    }
}
