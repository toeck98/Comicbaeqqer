using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

// Plan 07 §7.6: rename after saving - workspace integration and the German texts of the combined preview.
public sealed class TagRenameWebTests : EditorWorkspaceTestBase
{
    private WorkspaceState WithRename(ITagAndRenameService service, bool enabled)
    {
        var settings = new AppSettings();
        settings.FileRename.RenameAfterTagging = enabled;
        settings.FileRename.RenameAfterTaggingTemplate = "{series}";
        Settings.Current.Returns(settings);
        return new WorkspaceState(Tagging, Formats, Settings, tagAndRename: service);
    }

    [Fact]
    public async Task Save_WithSwitchOn_UsesTheCombinedFlowAndFollowsTheNewPath()
    {
        var service = Substitute.For<ITagAndRenameService>();
        var workspace = WithRename(service, enabled: true);
        var entry = Entry();
        await workspace.SetSelectionAsync([entry], Ct);
        var renamed = Path.Combine(Path.GetDirectoryName(entry.FullPath)!, "Batman.cbz");
        service.SaveAndRenameAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<TagRenameOptions>(), Arg.Any<FileVersion?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                File.Move(entry.FullPath!, renamed);
                return new TagRenameResult(entry.FullPath!, FileResult.Ok(entry.FullPath!), FileResult.Ok(entry.FullPath!) with { NewPath = renamed });
            });
        var md = workspace.EditedMetadata!.Clone();
        md.Title = "x";
        workspace.UpdateEditedMetadata(md);

        var result = await workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(renamed, result.NewPath);
        await Tagging.DidNotReceive().SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        await service.Received(1).SaveAndRenameAsync(entry.FullPath!, Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(),
            Arg.Is<TagRenameOptions>(o => o.Enabled && o.Template == "{series}"), Arg.Any<FileVersion?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_WithSwitchOff_UsesPlainSave()
    {
        var service = Substitute.For<ITagAndRenameService>();
        var workspace = WithRename(service, enabled: false);
        await workspace.SetSelectionAsync([Entry()], Ct);
        SaveReturns(FileResult.Ok("x"));
        var md = workspace.EditedMetadata!.Clone();
        md.Title = "x";
        workspace.UpdateEditedMetadata(md);

        await workspace.SaveCurrentAsync(false, null, Ct);

        await Tagging.Received(1).SaveMetadataAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>(), Arg.Any<FileVersion?>());
        await service.DidNotReceiveWithAnyArgs().SaveAndRenameAsync(default!, default!, default!, default!, default, default);
    }

    [Fact]
    public async Task Save_RenameFailed_TagsKeptShownAsWarning()
    {
        var service = Substitute.For<ITagAndRenameService>();
        var workspace = WithRename(service, enabled: true);
        var entry = Entry();
        await workspace.SetSelectionAsync([entry], Ct);
        service.SaveAndRenameAsync(Arg.Any<string>(), Arg.Any<GenericMetadata>(), Arg.Any<TaggingContext>(), Arg.Any<TagRenameOptions>(), Arg.Any<FileVersion?>(), Arg.Any<CancellationToken>())
            .Returns(new TagRenameResult(entry.FullPath!, FileResult.Ok(entry.FullPath!), FileResult.Fail(entry.FullPath!, OperationStatus.WriteFailed, "locked")));
        var md = workspace.EditedMetadata!.Clone();
        md.Title = "x";
        workspace.UpdateEditedMetadata(md);

        var result = await workspace.SaveCurrentAsync(false, null, Ct);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains(result.Warnings, w => w.Contains("locked"));
    }

    // ---- Preview texts --------------------------------------------------------------------------------------

    private static TagRenamePreviewItem Item(RenameTarget? target, bool writable = true, params TagRenameWarning[] warnings) =>
        new(target?.SourcePath ?? "/a/x.cbz", [new TagFieldChange("Series", "Old", "New"), new TagFieldChange("Title", null, "T")], target, warnings, writable, null);

    [Fact]
    public void ChangeText_ShowsGermanLabelAndOldNew()
    {
        Assert.Equal("Serie: Old → New", TagRenamePreviewLogic.ChangeText(new TagFieldChange("Series", "Old", "New")));
        Assert.Equal("Titel: (leer) → T", TagRenamePreviewLogic.ChangeText(new TagFieldChange("Title", null, "T")));
        Assert.Equal("Unbekannt: a → (leer)", TagRenamePreviewLogic.ChangeText(new TagFieldChange("Unbekannt", "a", "")));
    }

    [Fact]
    public void NewNameText_ShowsFolderOnlyWhenMoving()
    {
        var same = Item(new RenameTarget(Path.Combine("/a", "x.cbz"), Path.Combine("/a", "New.cbz"), false, false, false, null, []));
        Assert.Equal("New.cbz", TagRenamePreviewLogic.NewNameText(same));
        var moved = Item(new RenameTarget(Path.Combine("/a", "x.cbz"), Path.Combine("/a", "Sub", "New.cbz"), false, false, false, null, []));
        Assert.Contains("New.cbz", TagRenamePreviewLogic.NewNameText(moved));
        Assert.Contains("Sub", TagRenamePreviewLogic.NewNameText(moved));
        var unchanged = Item(new RenameTarget("/a/x.cbz", "/a/x.cbz", true, false, false, null, []));
        Assert.Equal("(Name bleibt gleich)", TagRenamePreviewLogic.NewNameText(unchanged));
        Assert.Equal("", TagRenamePreviewLogic.NewNameText(Item(null)));
    }

    [Theory]
    [InlineData(TagRenameWarningKind.TooLong, "zu lang")]
    [InlineData(TagRenameWarningKind.Collision, "existiert bereits")]
    [InlineData(TagRenameWarningKind.ReadOnly, "schreibgeschützt")]
    [InlineData(TagRenameWarningKind.Invalid, "Ungültig")]
    public void WarningText_IsGerman(TagRenameWarningKind kind, string expected) =>
        Assert.Contains(expected, TagRenamePreviewLogic.WarningText(new TagRenameWarning(kind, "detail")));

    [Fact]
    public void Summary_CountsRenamesAndWarnings()
    {
        var a = Item(new RenameTarget("/a/x.cbz", "/a/N.cbz", false, false, false, null, []));
        var b = Item(new RenameTarget("/a/y.cbz", "/a/N.cbz", false, false, true, null, []), true, new TagRenameWarning(TagRenameWarningKind.Collision, "c"));
        var preview = new TagRenamePreview([a, b], null);
        Assert.Equal("2 Datei(en), 2 werden umbenannt, 1 mit Warnung.", TagRenamePreviewLogic.Summary(preview));
        Assert.True(TagRenamePreviewLogic.CanConfirm(preview));
        Assert.False(TagRenamePreviewLogic.CanConfirm(new TagRenamePreview([a], "bad")));
        Assert.False(TagRenamePreviewLogic.CanConfirm(new TagRenamePreview([], null)));
    }
}
