using AngleSharp.Dom;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Components.Layout;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Credit editor dialog (spec 08 §7, GM-38, GM-39), opened through the real DialogLauncher.</summary>
public abstract class CreditDialogTestBase : EditorUiTestBase
{
    protected CreditDialogTestBase()
    {
        Provider = Render<MudDialogProvider>();
    }

    protected IRenderedComponent<MudDialogProvider> Provider { get; }

    protected Task<Credit?> Open(Credit? credit, params string[] writeFormats) =>
        new DialogLauncher(Services.GetRequiredService<IDialogService>()).ShowCreditEditorAsync(new CreditEditorRequest(credit is null ? "Neue Mitwirkende" : "Mitwirkende bearbeiten", credit, writeFormats));

    protected IElement El(string testId) => Provider.Find($"[data-testid='{testId}']");

    protected void WaitOpen() => Provider.WaitForAssertion(() => Assert.NotEmpty(Provider.FindAll("[data-testid='credit-role']")));
}

/// <summary>Credit dialog against a write format that stores every credit column (language and primary editable).</summary>
public sealed class CreditEditorFullSupportTests : CreditDialogTestBase
{
    protected override IMetadataFormatRegistry CreateFormats()
    {
        var registry = Substitute.For<IMetadataFormatRegistry>();
        registry.SupportedFieldsOf(Arg.Any<IEnumerable<string>>()).Returns(new HashSet<MetadataField> { MetadataField.CreditLanguage, MetadataField.CreditPrimary, MetadataField.CreditPerson, MetadataField.CreditRole });
        return registry;
    }

    [Fact]
    public async Task ExistingCreditIsPrefilledAndEditedAsACopy()
    {
        var original = new Credit("Frank Miller", "Writer", true, "en");
        var task = Open(original, "cr");
        WaitOpen();

        Assert.Equal("Frank Miller", El("credit-person").GetAttribute("value"));
        Assert.Equal("Writer", El("credit-role").GetAttribute("value"));
        Assert.Equal("English", El("credit-language").GetAttribute("value"));
        El("credit-person").Input("F. Miller");
        El("credit-ok").Click();

        var credit = await task;
        Assert.Equal("F. Miller", credit!.Person);
        Assert.Equal("en", credit.Language);
        Assert.True(credit.Primary);
        Assert.Equal("Frank Miller", original.Person); // the caller's instance is untouched
    }

    [Fact]
    public async Task TypedLanguageTextWinsOverThePreviouslySelectedOne_GM38()
    {
        var task = Open(new Credit("A", "Writer", false, "en"), "cr");
        WaitOpen();

        El("credit-language").Input("German");
        El("credit-ok").Click();

        Assert.Equal("de", (await task)!.Language);
    }

    [Fact]
    public async Task UnknownLanguageTextIsKeptAsTyped()
    {
        var task = Open(new Credit("A", "Writer"), "cr");
        WaitOpen();

        El("credit-language").Input("Elvish");
        El("credit-ok").Click();

        Assert.Equal("Elvish", (await task)!.Language);
    }
}

public sealed class CreditEditorDialogTests : CreditDialogTestBase
{
    private IRenderedComponent<MudDialogProvider> _provider => Provider;

    [Fact]
    public async Task OkIsDisabledWhileNameOrRoleIsEmpty()
    {
        var task = Open(null, "cr");
        WaitOpen();
        Assert.True(El("credit-ok").HasAttribute("disabled"));

        El("credit-person").Input("  ");
        El("credit-role").Input("Writer");
        Assert.True(El("credit-ok").HasAttribute("disabled")); // whitespace only is empty

        El("credit-person").Input("Alan Moore");
        Assert.False(El("credit-ok").HasAttribute("disabled"));
        El("credit-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task OkReturnsTheTrimmedCredit()
    {
        var task = Open(null, "cr");
        WaitOpen();

        El("credit-person").Input("  Alan Moore ");
        El("credit-role").Input(" Writer");
        El("credit-ok").Click();

        var credit = await task;
        Assert.Equal(("Alan Moore", "Writer", false, ""), (credit!.Person, credit.Role, credit.Primary, credit.Language));
    }

    [Fact]
    public async Task LanguageAndPrimaryAreGreyedWhenTheWriteFormatsCannotStoreThem()
    {
        var task = Open(new Credit("A", "Writer", true, "en"), "cr"); // ComicInfo: neither
        WaitOpen();

        Assert.True(El("credit-language").HasAttribute("disabled"));
        Assert.True(_provider.Find("[data-testid='credit-primary'] input, input[data-testid='credit-primary']").HasAttribute("disabled"));
        Assert.Contains("nicht unterstützt", _provider.Markup);
        El("credit-cancel").Click();
        await task;
    }

    [Fact]
    public async Task ARoleTheFormatsCannotStoreIsFlaggedButAllowed()
    {
        var task = Open(null, "cr");
        WaitOpen();

        El("credit-role").Input("Sorcerer");

        _provider.WaitForAssertion(() => Assert.Contains("nicht gespeichert", _provider.Markup));
        El("credit-person").Input("Merlin");
        Assert.False(El("credit-ok").HasAttribute("disabled"));
        El("credit-ok").Click();
        Assert.Equal("Sorcerer", (await task)!.Role);
    }

    [Fact]
    public void BuildCreditTrimsAndResolvesTheTypedLanguage()
    {
        var credit = CreditEditorDialog.BuildCredit(" P ", " R ", "fra", true);

        Assert.Equal(("P", "R", true, "fr"), (credit.Person, credit.Role, credit.Primary, credit.Language));
    }
}

/// <summary>Cover and page viewer (spec 08 §4, GM-27, GM-28).</summary>
public sealed class CoverViewerComponentTests : EditorUiTestBase
{
    private static GenericMetadata WithPages(int count, bool reversed = false)
    {
        var md = new GenericMetadata { Series = "S" };
        for (var i = 0; i < count; i++)
        {
            md.Pages.Add(new PageInfo { ArchiveIndex = reversed ? count - 1 - i : i, DisplayIndex = i, Filename = $"{i}.png" });
        }

        md.PageCount = count;
        return md;
    }

    private async Task<IRenderedComponent<CoverViewer>> RenderWithPagesAsync(int pages, bool reversed = false)
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = WithPages(pages, reversed) }));
        await SelectAsync();
        return Render<CoverViewer>();
    }

    private static string Src(IRenderedComponent<CoverViewer> cut) => cut.Find("[data-testid='cover-img']").GetAttribute("src")!;

    [Fact]
    public void NothingSelectedRendersNothing()
    {
        Assert.Empty(Render<CoverViewer>().FindAll("[data-testid='cover-viewer']"));
    }

    [Fact]
    public async Task ShowsTheCoverThumbnailThroughTheEndpoint()
    {
        var cut = await RenderWithPagesAsync(3);

        Assert.Equal("/api/thumb?root=Test&path=a.cbz&w=400", Src(cut));
        Assert.Equal("Cover", cut.Find("[data-testid='cover-caption']").TextContent.Trim());
    }

    [Fact]
    public async Task NextAndPreviousBrowsePagesAndWrapAround()
    {
        var cut = await RenderWithPagesAsync(3);

        cut.Find("[data-testid='cover-next']").Click();
        Assert.Equal("/api/page?root=Test&path=a.cbz&index=0&w=800", Src(cut));
        Assert.Equal("Seite 1 (von 3)", cut.Find("[data-testid='cover-caption']").TextContent.Trim());

        cut.Find("[data-testid='cover-next']").Click();
        cut.Find("[data-testid='cover-next']").Click();
        Assert.Contains("index=2", Src(cut));
        cut.Find("[data-testid='cover-next']").Click(); // wraps to the first page
        Assert.Contains("index=0", Src(cut));

        cut.Find("[data-testid='cover-prev']").Click(); // wraps to the last page
        Assert.Contains("index=2", Src(cut));
    }

    [Fact]
    public async Task PageIndexIsTheArchiveIndexOfTheDisplayedPage()
    {
        var cut = await RenderWithPagesAsync(3, reversed: true);

        cut.Find("[data-testid='cover-next']").Click();

        Assert.Contains("index=2", Src(cut)); // first displayed page lives at archive index 2
    }

    [Fact]
    public async Task ASinglePageHidesTheNavigation()
    {
        var cut = await RenderWithPagesAsync(1);

        Assert.Empty(cut.FindAll("[data-testid='cover-next']"));
        Assert.Empty(cut.FindAll("[data-testid='cover-prev']"));
    }

    [Fact]
    public async Task ShrinkingPageCountClampsTheIndex_GM27()
    {
        var cut = await RenderWithPagesAsync(5);
        for (var i = 0; i < 5; i++)
        {
            cut.Find("[data-testid='cover-next']").Click();
        }

        Assert.Contains("index=4", Src(cut));
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = WithPages(2) }));

        await cut.InvokeAsync(() => Workspace.ReloadCurrentAsync(Ct));

        cut.WaitForAssertion(() => Assert.Contains("index=1", Src(cut)));
    }

    [Fact]
    public async Task SwitchingTheFileGoesBackToTheCover()
    {
        var cut = await RenderWithPagesAsync(3);
        cut.Find("[data-testid='cover-next']").Click();

        await cut.InvokeAsync(() => SelectAsync("b.cbz"));

        cut.WaitForAssertion(() => Assert.Contains("/api/thumb?root=Test&path=b.cbz", Src(cut)));
    }

    [Fact]
    public async Task UnreadablePagesShowAMarkerInsteadOfThePreviousImage_GM28()
    {
        var cut = await RenderWithPagesAsync(2);

        var onError = cut.Find("[data-testid='cover-img']").GetAttribute("onerror");

        Assert.NotNull(onError);
        Assert.Contains("Seite nicht lesbar", onError);
        Assert.Contains("this.src=", onError);
    }

    [Fact]
    public async Task BlurSettingBlursTheImage()
    {
        Settings.Current.General.Blur = true;
        var cut = await RenderWithPagesAsync(2);

        Assert.Contains("blur", cut.Find("[data-testid='cover-img']").GetAttribute("style"));
    }

    [Fact]
    public async Task DoubleClickOpensTheFullSizeImage()
    {
        var cut = await RenderWithPagesAsync(2);

        cut.Find("[data-testid='cover-img']").DoubleClick();

        cut.WaitForAssertion(() => Assert.Contains("/api/page?root=Test&path=a.cbz&index=0", cut.Find(".mud-overlay img").GetAttribute("src")));
        Assert.DoesNotContain("&w=", cut.Find(".mud-overlay img").GetAttribute("src"));
    }

    [Fact]
    public async Task PathsWithSpecialCharactersAreEscapedInTheUrl()
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = WithPages(2) }));
        await Workspace.SetSelectionAsync([new FileEntry { Name = "x", Location = new FileLocation("Test", "Dir & Co/a#1.cbz"), FullPath = Path.Combine(Path.GetTempPath(), "none.cbz") }], Ct);
        var cut = Render<CoverViewer>();

        Assert.Equal("/api/thumb?root=Test&path=Dir%20%26%20Co%2Fa%231.cbz&w=400", Src(cut));
    }
}

/// <summary>Read/write format selection (spec 08 §1.10, GM-25).</summary>
public sealed class FormatSelectorComponentTests : EditorUiTestBase
{
    protected override IMetadataFormatRegistry CreateFormats() => new MetadataFormatRegistry([new ComicInfoFormat(), Fake("x")]);

    private static IMetadataFormat Fake(string id)
    {
        var format = Substitute.For<IMetadataFormat>();
        format.Id.Returns(id);
        format.DisplayName.Returns("Fake " + id);
        format.ShortName.Returns(id.ToUpperInvariant());
        format.Enabled.Returns(true);
        format.SupportedFields.Returns(new HashSet<MetadataField> { MetadataField.Series });
        return format;
    }

    private IRenderedComponent<FormatSelector> RenderSelector()
    {
        var cut = Render<FormatSelector>();
        cut.Find("[data-testid='format-toggle']").Click();
        return cut;
    }

    private WorkspaceState _workspace => Workspace;

    [Fact]
    public void ToggleShowsTheFormatsAndTheCurrentSelectionInTheButton()
    {
        var cut = RenderSelector();

        Assert.Contains("Lesen: CR", cut.Find("[data-testid='format-toggle']").TextContent);
        Assert.Contains("Schreiben: CR", cut.Find("[data-testid='format-toggle']").TextContent);
        Assert.NotEmpty(Popovers.FindAll("[data-testid='read-row-cr']"));
        Assert.NotEmpty(Popovers.FindAll("[data-testid='read-row-x']"));
    }

    [Fact]
    public async Task ApplyingWithoutAChangeNeitherAsksNorReloads_GM25()
    {
        var cut = RenderSelector();
        await Select(_workspace);
        Tagging.ClearReceivedCalls();
        Actions.ClearReceivedCalls();

        Popovers.Find("[data-testid='format-apply']").Click();

        await Actions.DidNotReceive().ConfirmLeaveCurrentAsync();
        await Tagging.DidNotReceiveWithAnyArgs().ReadLocalMetadataAsync(default!, default!, default!, Ct);
    }

    private async Task Select(WorkspaceState workspace) =>
        await workspace.SetSelectionAsync([Entry()], Ct);

    [Fact]
    public async Task AddingAReadFormatReloadsTheCurrentFileWithTheNewOrder()
    {
        var cut = RenderSelector();
        await Select(_workspace);
        Tagging.ClearReceivedCalls();

        Popovers.Find("[data-testid='read-row-x'] input").Change(true);
        Popovers.Find("[data-testid='format-apply']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["cr", "x"], _workspace.ReadFormats));
        await Tagging.Received(1).ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Is<TaggingContext>(c => c.ReadFormats.SequenceEqual(new[] { "cr", "x" })), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReorderingMovesAFormatAndAppliesTheNewOrder()
    {
        var cut = RenderSelector();
        await Select(_workspace);
        Popovers.Find("[data-testid='read-row-x'] input").Change(true);

        Popovers.Find("[data-testid='read-row-x'] button[title='Nach oben']").Click();
        Popovers.Find("[data-testid='format-apply']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["x", "cr"], _workspace.ReadFormats));
    }

    [Fact]
    public async Task ChangingReadFormatsWithUnsavedEditsAsksFirstAndCancelKeepsEverything()
    {
        var cut = RenderSelector();
        await Select(_workspace);
        var md = _workspace.EditedMetadata!.Clone();
        md.Series = "Edited";
        _workspace.UpdateEditedMetadata(md);
        Actions.ConfirmLeaveCurrentAsync().Returns(Task.FromResult(false));

        Popovers.Find("[data-testid='read-row-x'] input").Change(true);
        Popovers.Find("[data-testid='format-apply']").Click();

        await Actions.Received(1).ConfirmLeaveCurrentAsync();
        Assert.Equal(["cr"], _workspace.ReadFormats);
        Assert.True(_workspace.IsDirty);

        Actions.ConfirmLeaveCurrentAsync().Returns(Task.FromResult(true));
        cut.Find("[data-testid='format-toggle']").Click();
        Popovers.Find("[data-testid='read-row-x'] input").Change(true);
        Popovers.Find("[data-testid='format-apply']").Click();

        cut.WaitForAssertion(() => Assert.Equal(["cr", "x"], _workspace.ReadFormats));
    }

    [Fact]
    public void WriteFormatsApplyImmediatelyAndAWarningAppearsWhenNoneIsLeft()
    {
        var cut = RenderSelector();

        Popovers.Find("[data-testid='write-cr'] input, input[data-testid='write-cr']").Change(false);

        Assert.Empty(_workspace.WriteFormats);
        cut.WaitForAssertion(() => Assert.Contains("mindestens ein Schreibformat", Popovers.Markup));

        Popovers.Find("[data-testid='write-x'] input, input[data-testid='write-x']").Change(true);
        Assert.Equal(["x"], _workspace.WriteFormats);
        Assert.Contains(MetadataField.Series, _workspace.EnabledFields);
        Assert.DoesNotContain(MetadataField.Title, _workspace.EnabledFields);
    }
}

/// <summary>Leaving the page with unsaved edits asks first (NavigationLock in the WorkspaceFrame).</summary>
public sealed class WorkspaceFrameNavigationTests : ExplorerComponentTestBase
{
    private static void MarkDirty(WorkspaceState workspace) =>
        typeof(WorkspaceState).GetProperty(nameof(IWorkspace.IsDirty))!.GetSetMethod(true)!.Invoke(workspace, [true]);

    private IRenderedComponent<WorkspaceFrame> RenderFrame() => RenderWithProviders<WorkspaceFrame>();

    [Fact]
    public void NavigatingAwayWhileDirtyAsksAndCancelStaysOnThePage()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/explorer/Test");
        RenderFrame();
        MarkDirty(Workspace);
        Actions.ConfirmLeaveCurrentAsync().Returns(Task.FromResult(false));

        nav.NavigateTo("/explorer/Other");

        Actions.Received(1).ConfirmLeaveCurrentAsync();
        Assert.EndsWith("/explorer/Test", nav.Uri);
    }

    [Fact]
    public void NavigatingAwayWhileDirtyContinuesWhenTheUserSavedOrDiscarded()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/explorer/Test");
        RenderFrame();
        MarkDirty(Workspace);
        Actions.ConfirmLeaveCurrentAsync().Returns(Task.FromResult(true));

        nav.NavigateTo("/explorer/Other");

        Assert.EndsWith("/explorer/Other", nav.Uri);
    }

    [Fact]
    public void ACleanFormNeverAsks()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/explorer/Test");
        RenderFrame();

        nav.NavigateTo("/explorer/Other");

        Actions.DidNotReceive().ConfirmLeaveCurrentAsync();
        Assert.EndsWith("/explorer/Other", nav.Uri);
    }

    [Fact]
    public void ChangingOnlyTheQueryOnTheSamePageKeepsTheEditsWithoutAsking()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/explorer/Test");
        RenderFrame();
        MarkDirty(Workspace);

        nav.NavigateTo("/explorer/Test?filter=x");

        Actions.DidNotReceive().ConfirmLeaveCurrentAsync();
        Assert.EndsWith("filter=x", nav.Uri);
    }
}
