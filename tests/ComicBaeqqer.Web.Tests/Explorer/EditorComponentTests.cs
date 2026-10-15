using AngleSharp.Dom;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Base of the editor component tests: real workspace + real ComicInfo format, substituted tagging, dialogs and actions.</summary>
public abstract class EditorUiTestBase : BunitContext, IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cb-ui-" + Guid.NewGuid().ToString("N"));

    protected EditorUiTestBase()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Directory.CreateDirectory(_directory);
        Formats = CreateFormats();
        Services.AddMudServices();
        Services.AddLogging();
        Settings.Current.Returns(new AppSettings());
        Tagging.ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new LocalMetadataResult { Path = call.ArgAt<string>(0), Metadata = Loaded() }));
        Workspace = new WorkspaceState(Tagging, Formats, Settings);
        Services.AddSingleton<IWorkspace>(Workspace);
        Services.AddSingleton(Actions);
        Services.AddSingleton(Ui);
        Services.AddSingleton(Launcher);
        Services.AddSingleton(Formats);
        Services.AddSingleton(Settings);
        Services.AddSingleton<IImageUrlBuilder>(new ImageUrlBuilder());
        ConfigureServices(Services);
        Popovers = Render<MudPopoverProvider>();
    }

    /// <summary>Hook for derived tests to register more services before the first render (must not use instance state).</summary>
    protected virtual void ConfigureServices(IServiceCollection services)
    {
    }

    protected IRenderedComponent<MudPopoverProvider> Popovers { get; }

    protected ITaggingService Tagging { get; } = Substitute.For<ITaggingService>();

    protected ISettingsStore Settings { get; } = Substitute.For<ISettingsStore>();

    protected IMetadataFormatRegistry Formats { get; }

    protected virtual IMetadataFormatRegistry CreateFormats() => new MetadataFormatRegistry([new ComicInfoFormat()]);

    protected WorkspaceState Workspace { get; }

    protected IWorkspaceActions Actions { get; } = Substitute.For<IWorkspaceActions>();

    protected IUiDialogService Ui { get; } = Substitute.For<IUiDialogService>();

    protected IDialogLauncher Launcher { get; } = Substitute.For<IDialogLauncher>();

    protected static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    protected static GenericMetadata Loaded()
    {
        var md = new GenericMetadata { Series = "Batman", Issue = "1", Year = 2020, Description = "<p>Hello</p>" };
        md.Credits.Add(new Credit("Frank Miller", "Writer"));
        md.Credits.Add(new Credit("Jim Lee", "Penciller"));
        return md;
    }

    protected FileEntry Entry(string name = "a.cbz")
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, "x");
        return new FileEntry { Name = name, Location = new FileLocation("Test", name), FullPath = path, Version = FileVersion.Of(path) };
    }

    protected async Task SelectAsync(string name = "a.cbz") =>
        await Workspace.SetSelectionAsync([Entry(name)], Ct);

    protected IRenderedComponent<MetadataEditor> RenderEditor() => Render<MetadataEditor>();

    protected static void WaitUntil(IRenderedComponent<MetadataEditor> cut, Action assertion) => cut.WaitForAssertion(assertion);

    protected static IElement Input(IRenderedComponent<MetadataEditor> cut, string field) => cut.Find($"[data-testid='field-{field}']");

    protected static void OpenTab(IRenderedComponent<MetadataEditor> cut, int index) => cut.FindAll(".mud-tab")[index].Click();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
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

/// <summary>Metadata editor tabs, validation, dirty marker, greyed fields (spec 08 §1.2, §1.5-§1.7, §1.10-§1.12, §7).</summary>
public sealed class MetadataEditorComponentTests : EditorUiTestBase
{
    [Fact]
    public void WithoutASelectionAHintIsShown()
    {
        var cut = RenderEditor();

        Assert.Contains("Keine Datei ausgewählt", cut.Find("[data-testid='editor-empty']").TextContent);
    }

    [Fact]
    public async Task ASelectedFileShowsItsValuesInTheDetailsTab()
    {
        await SelectAsync();
        var cut = RenderEditor();

        WaitUntil(cut, () => Assert.Equal("Batman", Input(cut, "Series").GetAttribute("value")));
        Assert.Equal("1", Input(cut, "Issue").GetAttribute("value"));
        Assert.Equal("2020", Input(cut, "Year").GetAttribute("value"));
        Assert.Equal("a.cbz", cut.Find("[data-testid='editor-title']").TextContent.Trim());
    }

    [Fact]
    public async Task TypingMarksTheFileModifiedAndRevertingClearsTheMarker()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));

        Input(cut, "Series").Input("Superman");

        Assert.True(Workspace.IsDirty);
        Assert.Equal("Superman", Workspace.EditedMetadata!.Series);
        WaitUntil(cut, () => Assert.Contains("[geändert]", cut.Find("[data-testid='editor-title']").TextContent));

        Input(cut, "Series").Input("Batman");

        Assert.False(Workspace.IsDirty);
        WaitUntil(cut, () => Assert.DoesNotContain("[geändert]", cut.Find("[data-testid='editor-title']").TextContent));
    }

    [Fact]
    public async Task EditingKeepsFieldsWithoutAWidgetOfTheLoadedMetadata_GM04()
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c =>
        {
            var md = Loaded();
            md.SeriesAliases.Add("Bat");
            md.Price = 2.5m;
            md.IssueId = "77";
            return Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = md });
        });
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));

        Input(cut, "Title").Input("New title");

        var edited = Workspace.EditedMetadata!;
        Assert.Equal("New title", edited.Title);
        Assert.Equal(["Bat"], edited.SeriesAliases);
        Assert.Equal(2.5m, edited.Price);
        Assert.Equal("77", edited.IssueId);
    }

    [Fact]
    public async Task FieldsUnsupportedByTheWriteFormatsAreGreyedWithATooltipButNotHidden()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));

        var country = cut.Find("[data-field='Country']");
        Assert.Equal("Von den gewählten Schreibformaten nicht unterstützt", country.GetAttribute("title"));
        Assert.Contains("cb-field-unsupported", country.ClassList);
        Assert.NotNull(cut.Find("[data-field='Series']"));
        Assert.Null(cut.Find("[data-field='Series']").GetAttribute("title"));
        Assert.True(Input(cut, "VolumeCount").HasAttribute("disabled"));
        Assert.False(Input(cut, "Series").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ChangingTheWriteFormatsReEnablesAndGreysFieldsImmediately()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.False(Input(cut, "Series").HasAttribute("disabled")));

        await cut.InvokeAsync(() => Workspace.SetWriteFormats([]));

        WaitUntil(cut, () => Assert.True(Input(cut, "Series").HasAttribute("disabled")));
        Assert.Contains("Schreibformat", cut.Find("[data-testid='editor-no-write-format']").TextContent);
    }

    [Fact]
    public async Task InvalidNumbersShowInlineErrorsAndTheSummary()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Year")));

        Input(cut, "Year").Input("abc");
        Input(cut, "Month").Input("13");

        WaitUntil(cut, () => Assert.Contains("ganze Zahl", cut.Find("[data-field='Year']").TextContent));
        Assert.Contains("1 bis 12", cut.Find("[data-field='Month']").TextContent);
        Assert.Contains("Speichern nicht möglich", cut.Find("[data-testid='editor-validation']").TextContent);
    }

    [Fact]
    public async Task AlternateNumberAcceptsFreeText_GM09()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "AlternateNumber")));

        Input(cut, "AlternateNumber").Input("12.1A");

        Assert.Equal("12.1A", Workspace.EditedMetadata!.AlternateNumber);
        Assert.Empty(cut.FindAll("[data-testid='editor-validation']"));
    }

    [Fact]
    public async Task HtmlInTheSummaryIsShownAsTextNeverRendered_GM14()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));

        OpenTab(cut, 2);

        WaitUntil(cut, () => Assert.Contains("<p>Hello</p>", Input(cut, "Description").TextContent + Input(cut, "Description").GetAttribute("value")));
        Assert.Empty(cut.FindAll("[data-field='Description'] p"));
    }

    [Fact]
    public async Task NotesTabListsAreOnePerLineAndTagsAcceptCommas_GM16()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));
        OpenTab(cut, 2);
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Tags")));

        Input(cut, "Characters").Input("Bruce\nAlfred");
        Input(cut, "Tags").Input("a, b\nc");

        Assert.Equal(["Bruce", "Alfred"], Workspace.EditedMetadata!.Characters);
        Assert.Equal(["a", "b", "c"], Workspace.EditedMetadata.Tags);
    }

    [Fact]
    public async Task CommaInACharacterNameShowsAWarning_KI617()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));
        OpenTab(cut, 2);
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Characters")));

        Input(cut, "Characters").Input("Wayne, Bruce");

        WaitUntil(cut, () => Assert.Contains("Komma", cut.Find("[data-field='Characters']").TextContent));
        Assert.Empty(cut.FindAll("[data-testid='editor-validation']")); // a warning never blocks
    }

    // ---- web links ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WebLinksAreValidatedAndOnlyHttpLinksGetAnAnchor_GM07()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));

        cut.Find("[data-testid='weblink-add']").Click();
        cut.Find("[data-testid='weblink-row'] input").Input("javascript:alert(1)");

        WaitUntil(cut, () => Assert.Contains("ungültig", cut.Find("[data-testid='weblink-error']").TextContent));
        Assert.Empty(cut.FindAll("[data-testid='weblink-row'] a"));
        Assert.Contains("Speichern nicht möglich", cut.Find("[data-testid='editor-validation']").TextContent);

        cut.Find("[data-testid='weblink-row'] input").Input("https://example.org/x");

        WaitUntil(cut, () => Assert.Empty(cut.FindAll("[data-testid='weblink-error']")));
        var anchor = cut.Find("[data-testid='weblink-row'] a");
        Assert.Equal("https://example.org/x", anchor.GetAttribute("href"));
        Assert.Equal("_blank", anchor.GetAttribute("target"));
        Assert.Contains("noopener", anchor.GetAttribute("rel"));
        Assert.Contains("noreferrer", anchor.GetAttribute("rel"));
    }

    // ---- buttons ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ButtonsCallTheWorkspaceActions()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(cut.Find("[data-testid='editor-save']")));

        cut.Find("[data-testid='editor-save']").Click();
        cut.Find("[data-testid='editor-save-next']").Click();
        cut.Find("[data-testid='editor-remove-tags']").Click();

        await Actions.Received(1).SaveAsync();
        await Actions.Received(1).SaveAndNextAsync();
        await Actions.Received(1).RemoveTagsAsync();
    }

    [Fact]
    public async Task AFailingActionShowsAToastAndDoesNotCrash()
    {
        Actions.SaveAsync().Returns<Task>(_ => throw new InvalidOperationException("kaputt"));
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(cut.Find("[data-testid='editor-save']")));

        cut.Find("[data-testid='editor-save']").Click();

        Ui.Received().Notify(Arg.Is<string>(m => m.Contains("kaputt")), NotificationLevel.Error);
        Assert.NotNull(cut.Find("[data-testid='editor-save']"));
    }

    [Fact]
    public async Task ClearFormMakesTheFileDirty_GM12()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(cut.Find("[data-testid='editor-clear']")));

        cut.Find("[data-testid='editor-clear']").Click();

        Assert.True(Workspace.IsDirty);
        WaitUntil(cut, () => Assert.Equal("", Input(cut, "Series").GetAttribute("value") ?? ""));
        Assert.Contains("[geändert]", cut.Find("[data-testid='editor-title']").TextContent);
    }

    [Fact]
    public async Task ReloadAsksBeforeDroppingEditsAndCancelKeepsThem()
    {
        await SelectAsync();
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));
        Input(cut, "Series").Input("Edited");
        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(false));

        cut.Find("[data-testid='editor-reload']").Click();

        Assert.True(Workspace.IsDirty);
        await Tagging.Received(1).ReadLocalMetadataAsync(Arg.Any<string>(), Arg.Any<TaggingContext>(), Arg.Any<ReadMetadataOptions>(), Arg.Any<CancellationToken>());

        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(true));
        cut.Find("[data-testid='editor-reload']").Click();

        WaitUntil(cut, () => Assert.False(Workspace.IsDirty));
        WaitUntil(cut, () => Assert.Equal("Batman", Input(cut, "Series").GetAttribute("value")));
    }

    [Fact]
    public async Task SwitchingTheFileRebuildsTheForm()
    {
        await SelectAsync("a.cbz");
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.Equal("Batman", Input(cut, "Series").GetAttribute("value")));
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c => Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = new GenericMetadata { Series = "Hulk" } }));

        await cut.InvokeAsync(() => SelectAsync("b.cbz"));

        WaitUntil(cut, () => Assert.Equal("Hulk", Input(cut, "Series").GetAttribute("value")));
        Assert.Equal("b.cbz", cut.Find("[data-testid='editor-title']").TextContent.Trim());
    }

    [Fact]
    public async Task AReadFailureIsShownAsAnAlert()
    {
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c =>
            Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = new GenericMetadata(), Status = OperationStatus.ReadFailed, Message = "Failed to load tags from 'a.cbz'" }));
        await SelectAsync();

        var cut = RenderEditor();

        WaitUntil(cut, () => Assert.Contains("Failed to load tags", cut.Find("[data-testid='editor-read-error']").TextContent));
    }

    [Fact]
    public async Task SeveralFilesShowTheBulkEditorInsteadOfTheForm()
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);

        var cut = RenderEditor();

        Assert.Empty(cut.FindAll("[data-testid='editor-save']"));
        Assert.Empty(cut.FindAll("[data-testid='editor-empty']"));
    }

    // ---- credits tab --------------------------------------------------------------------------------------------------

    private IRenderedComponent<MetadataEditor> CreditsTab()
    {
        var cut = RenderEditor();
        WaitUntil(cut, () => Assert.NotNull(Input(cut, "Series")));
        OpenTab(cut, 1);
        WaitUntil(cut, () => Assert.NotNull(cut.Find("[data-testid='credits-tab']")));
        return cut;
    }

    private static string[] Rows(IRenderedComponent<MetadataEditor> cut) =>
        [.. cut.FindAll("[data-testid='credit-row']").Select(r => string.Join("|", r.QuerySelectorAll("td").Take(4).Select(c => c.TextContent.Trim())))];

    [Fact]
    public async Task CreditsAreListedWithRoleLanguageAndName()
    {
        await SelectAsync();

        var cut = CreditsTab();

        Assert.Equal(["|Writer||Frank Miller", "|Penciller||Jim Lee"], Rows(cut));
    }

    [Fact]
    public async Task UnsupportedCreditColumnsAreColouredAndRolesNotWrittenAreFlagged()
    {
        await SelectAsync();
        Tagging.ReadLocalMetadataAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(c =>
        {
            var md = new GenericMetadata();
            md.Credits.Add(new Credit("X", "Sorcerer", true, "en"));
            return Task.FromResult(new LocalMetadataResult { Path = "p", Metadata = md });
        });
        await Workspace.ReloadCurrentAsync(Ct);

        var cut = CreditsTab();

        var cells = cut.Find("[data-testid='credit-row']").QuerySelectorAll("td");
        Assert.Contains("cb-field-unsupported", cells[0].ClassList); // primary: ComicInfo cannot store it
        Assert.Contains("cb-field-unsupported", cells[1].ClassList); // role "Sorcerer" is not a ComicInfo role
        Assert.Contains("cb-field-unsupported", cells[2].ClassList); // language: not stored by ComicInfo
        Assert.Equal("English", cells[2].TextContent.Trim());        // shown as a name, stored as a code
        Assert.DoesNotContain("cb-field-unsupported", cells[3].ClassList);
    }

    [Fact]
    public async Task AddingACreditAppendsItAndMarksTheFileDirty()
    {
        await SelectAsync();
        Launcher.ShowCreditEditorAsync(default!).ReturnsForAnyArgs(Task.FromResult<Credit?>(new Credit("Alan Moore", "Writer", false, "")));
        var cut = CreditsTab();

        cut.Find("[data-testid='credit-add']").Click();

        WaitUntil(cut, () => Assert.Equal(3, Rows(cut).Length));
        Assert.Equal(3, Workspace.EditedMetadata!.Credits.Count);
        Assert.True(Workspace.IsDirty);
        await Launcher.Received(1).ShowCreditEditorAsync(Arg.Is<CreditEditorRequest>(r => r.Credit == null && r.WriteFormats.SequenceEqual(new[] { "cr" })));
    }

    [Fact]
    public async Task CancellingTheCreditEditorChangesNothing()
    {
        await SelectAsync();
        Launcher.ShowCreditEditorAsync(default!).ReturnsForAnyArgs(Task.FromResult<Credit?>(null));
        var cut = CreditsTab();

        cut.Find("[data-testid='credit-add']").Click();

        Assert.Equal(2, Rows(cut).Length);
        Assert.False(Workspace.IsDirty);
    }

    [Fact]
    public async Task ADuplicateIsMergedOnlyAfterConfirmationAndNeverAddedTwice_GH836()
    {
        await SelectAsync();
        Launcher.ShowCreditEditorAsync(default!).ReturnsForAnyArgs(Task.FromResult<Credit?>(new Credit("frank miller", "WRITER", true, "de")));
        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(false));
        var cut = CreditsTab();

        cut.Find("[data-testid='credit-add']").Click();
        Assert.Equal(2, Workspace.EditedMetadata!.Credits.Count);
        Assert.False(Workspace.IsDirty);
        await Ui.Received(1).ConfirmAsync("Doppelter Eintrag", Arg.Any<string>(), "Zusammenführen", "Abbrechen", false); // Merge / Cancel only, no "Duplicate" (GM-39)

        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(true));
        cut.Find("[data-testid='credit-add']").Click();

        WaitUntil(cut, () => Assert.True(Workspace.IsDirty));
        Assert.Equal(2, Workspace.EditedMetadata!.Credits.Count);
        var merged = Workspace.EditedMetadata.Credits.Single(c => c.Person == "Frank Miller");
        Assert.True(merged.Primary);
        Assert.Equal("de", merged.Language);
    }

    [Fact]
    public async Task EditingCreditOneIntoACopyOfCreditTwoMergesTheRightRows_GM05()
    {
        await SelectAsync();
        Launcher.ShowCreditEditorAsync(default!).ReturnsForAnyArgs(Task.FromResult<Credit?>(new Credit("Jim Lee", "Penciller", true)));
        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromResult(true));
        var cut = CreditsTab();

        cut.FindAll("[data-testid='credit-row'] button")[0].Click(); // edit first row (Frank Miller)

        WaitUntil(cut, () => Assert.Single(Workspace.EditedMetadata!.Credits));
        Assert.Equal("Jim Lee", Workspace.EditedMetadata!.Credits[0].Person);
        Assert.True(Workspace.EditedMetadata.Credits[0].Primary);
    }

    [Fact]
    public async Task EditingACreditPassesACopyAndAppliesTheResult()
    {
        await SelectAsync();
        Launcher.ShowCreditEditorAsync(default!).ReturnsForAnyArgs(Task.FromResult<Credit?>(new Credit("F. Miller", "Writer", false, "en")));
        var cut = CreditsTab();

        cut.FindAll("[data-testid='credit-row'] button")[0].Click();

        WaitUntil(cut, () => Assert.Equal("F. Miller", Workspace.EditedMetadata!.Credits[0].Person));
        await Launcher.Received(1).ShowCreditEditorAsync(Arg.Is<CreditEditorRequest>(r => r.Title == "Mitwirkende bearbeiten" && r.Credit!.Person == "Frank Miller"));
    }

    [Fact]
    public async Task RemovingACreditRemovesExactlyThatReference()
    {
        await SelectAsync();
        var cut = CreditsTab();

        cut.FindAll("[data-testid='credit-row']")[0].QuerySelectorAll("button")[1].Click();

        WaitUntil(cut, () => Assert.Equal(["|Penciller||Jim Lee"], Rows(cut)));
        Assert.True(Workspace.IsDirty);
    }

    [Fact]
    public async Task AFailingCreditDialogIsReportedAndDoesNotCrash()
    {
        await SelectAsync();
        Launcher.ShowCreditEditorAsync(default!).ThrowsAsyncForAnyArgs(new InvalidOperationException("dialog broke"));
        var cut = CreditsTab();

        cut.Find("[data-testid='credit-add']").Click();

        await Ui.Received(1).ShowErrorAsync("Fehler im Editor", Arg.Is<string>(m => m.Contains("dialog broke")), Arg.Any<string?>());
        Assert.Equal(2, Rows(cut).Length);
    }
}

