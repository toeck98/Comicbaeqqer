using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Bulk editor UI (plan 04 "Gruppe auswählen", "Felder bearbeiten", "Variablen einfügen", "Vorlagen").</summary>
public sealed class BulkEditorComponentTests : EditorUiTestBase
{
    private readonly IBulkEditService _bulk = Substitute.For<IBulkEditService>();
    private readonly IBulkEditPresetStore _presets = Substitute.For<IBulkEditPresetStore>();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_bulk);
        services.AddSingleton(_presets);
        _presets.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<BulkEditPreset>>([]));
        _bulk.PreviewAsync(Arg.Any<IReadOnlyList<BulkEditTarget>>(), Arg.Any<BulkEditSpec>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var files = call.ArgAt<IReadOnlyList<BulkEditTarget>>(0);
                var inputs = files.Select((t, i) => new BulkEditFile(t.Path, null, MetadataFor(i), null, i, null)).ToList();
                return Task.FromResult(new BulkEditPreview([], [], new Dictionary<string, string>(), inputs));
            });
    }

    private static GenericMetadata MetadataFor(int index) => new() { Series = index == 0 ? "Batman" : "Superman", Year = 2020, Genres = ["Action"] };

    private async Task<IRenderedComponent<MetadataEditor>> RenderBulkAsync()
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);
        var cut = RenderEditor();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-field-Series']")));
        return cut;
    }

    private static AngleSharp.Dom.IElement BulkInput(IRenderedComponent<MetadataEditor> cut, string field) => cut.Find($"[data-testid='bulk-input-{field}']");

    [Fact]
    public async Task ReplacesTheSingleEditorAndShowsTheHeaderWithTheFileCount()
    {
        var cut = await RenderBulkAsync();

        Assert.Equal("Massenbearbeitung – 2 Dateien", cut.Find("[data-testid='bulk-header']").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid='field-Series']"));
    }

    [Fact]
    public async Task MixedValuesShowThePlaceholderAndATooltipWithTheTopValues()
    {
        var cut = await RenderBulkAsync();

        var series = BulkInput(cut, "Series");
        Assert.Equal("‹verschiedene›", series.GetAttribute("placeholder"));
        Assert.Equal("", series.GetAttribute("value") ?? "");
        var wrapper = cut.Find("[data-testid='bulk-field-Series'] div[title]");
        Assert.Contains("Batman (1)", wrapper.GetAttribute("title"));
        Assert.Contains("Superman (1)", wrapper.GetAttribute("title"));
    }

    [Fact]
    public async Task EqualValuesAreShownInTheField()
    {
        var cut = await RenderBulkAsync();

        Assert.Equal("2020", BulkInput(cut, "Year").GetAttribute("value"));
    }

    [Fact]
    public async Task OnlyTouchedFieldsAreSentAndUntouchedOnesStayOut()
    {
        var cut = await RenderBulkAsync();
        Assert.True(cut.Find("[data-testid='bulk-apply']").HasAttribute("disabled"));
        Assert.Equal("0 Feld(er) geändert", cut.Find("[data-testid='bulk-touched-count']").TextContent.Trim());

        BulkInput(cut, "Publisher").Input("Carlsen");
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid='bulk-field-Publisher']").GetAttribute("data-touched")));
        Assert.Equal("false", cut.Find("[data-testid='bulk-field-Series']").GetAttribute("data-touched"));
        cut.Find("[data-testid='bulk-apply']").Click();

        var spec = Assert.Single(Actions.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(IWorkspaceActions.BulkEditAsync)).GetArguments()[0] as BulkEditSpec;
        var edit = Assert.Single(spec!.Edits);
        Assert.Equal((MetadataField.Publisher, FieldEditMode.Set, "Carlsen"), (edit.Field, edit.Mode, edit.Value));
    }

    private async Task<(IRenderedComponent<MetadataEditor> Cut, ComicBaeqqer.Web.Components.Shell.ShortcutHub Hub)> RenderBulkWithHubAsync()
    {
        var hub = new ComicBaeqqer.Web.Components.Shell.ShortcutHub();
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);
        var cut = Render<MetadataEditor>(ps => ps.AddCascadingValue(hub));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-field-Series']")));
        return (cut, hub);
    }

    [Fact]
    public async Task TheShortcutAppliesTheTouchedFieldsLikeTheButton()
    {
        var (cut, hub) = await RenderBulkWithHubAsync();
        Assert.NotNull(hub.BulkApply);
        Assert.Contains("Strg+S", cut.Find("[data-testid='bulk-apply']").GetAttribute("title"));

        BulkInput(cut, "Publisher").Input("Carlsen");
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid='bulk-field-Publisher']").GetAttribute("data-touched")));
        await cut.InvokeAsync(() => hub.BulkApply!());

        var spec = Assert.Single(Actions.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(IWorkspaceActions.BulkEditAsync)).GetArguments()[0] as BulkEditSpec;
        Assert.Equal(MetadataField.Publisher, Assert.Single(spec!.Edits).Field);
    }

    [Fact]
    public async Task TheShortcutDoesNothingWithoutChangesOrWithASpecError()
    {
        var (cut, hub) = await RenderBulkWithHubAsync();

        await cut.InvokeAsync(() => hub.BulkApply!());
        BulkInput(cut, "Title").Input("{serie}");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-spec-errors']")));
        await cut.InvokeAsync(() => hub.BulkApply!());

        Assert.DoesNotContain(Actions.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(IWorkspaceActions.BulkEditAsync));
    }

    [Fact]
    public async Task FieldJumpTargetsPointAtTheBulkFieldContainers()
    {
        var (cut, hub) = await RenderBulkWithHubAsync();

        var targets = hub.BulkFieldTargets!();

        var publisher = Assert.Single(targets, t => t.TestId == "bulk-field-Publisher");
        Assert.Equal("Verlag", publisher.Label);
        Assert.All(targets, t => Assert.NotEmpty(cut.FindAll($"[data-testid='{t.TestId}']")));
    }

    [Fact]
    public async Task TheHubIsReleasedWhenTheBulkEditorIsDisposed()
    {
        var (cut, hub) = await RenderBulkWithHubAsync();

        await Workspace.SetSelectionAsync([Entry("a.cbz")], Ct);

        cut.WaitForAssertion(() =>
        {
            Assert.Null(hub.BulkApply);
            Assert.Null(hub.BulkFieldTargets);
        });
    }

    [Fact]
    public async Task TheResetCrossUntouchesAFieldAgain()
    {
        var cut = await RenderBulkAsync();
        BulkInput(cut, "Publisher").Input("Carlsen");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-reset-Publisher']")));

        cut.Find("[data-testid='bulk-reset-Publisher']").Click();

        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find("[data-testid='bulk-field-Publisher']").GetAttribute("data-touched")));
        Assert.Empty(cut.FindAll("[data-testid='bulk-reset-Publisher']"));
        Assert.True(cut.Find("[data-testid='bulk-apply']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task CounterOptionsAppearOnceAFieldUsesN()
    {
        var cut = await RenderBulkAsync();
        Assert.Empty(cut.FindAll("[data-testid='bulk-counter']"));

        BulkInput(cut, "Title").Input("Teil {n:03}");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-counter']")));
        Assert.NotEmpty(cut.FindAll("[data-testid='bulk-counter-start']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='bulk-counter-order']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='bulk-counter-restart']"));
        BulkInput(cut, "Title").Input("Plain");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='bulk-counter']")));
    }

    [Fact]
    public async Task ASpecErrorBlocksApplyAndIsShown()
    {
        var cut = await RenderBulkAsync();

        BulkInput(cut, "Title").Input("{serie}");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-spec-errors']")));
        Assert.True(cut.Find("[data-testid='bulk-apply']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ClearModeTouchesTheFieldWithoutAValue()
    {
        var cut = await RenderBulkAsync();

        cut.Find("[data-testid='bulk-mode-Publisher'] button").Click();
        Popovers.WaitForAssertion(() => Assert.NotEmpty(Popovers.FindAll("[data-testid='bulk-mode-Publisher-Clear']")));
        Popovers.Find("[data-testid='bulk-mode-Publisher-Clear']").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-clear-Publisher']")));
        cut.WaitForElement("[data-testid='bulk-apply']", TimeSpan.FromSeconds(10)).Click();
        cut.WaitForAssertion(() => Assert.Single(Actions.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(IWorkspaceActions.BulkEditAsync)), TimeSpan.FromSeconds(10));
        var spec = (BulkEditSpec)Actions.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IWorkspaceActions.BulkEditAsync)).GetArguments()[0]!;
        Assert.Equal(FieldEditMode.Clear, Assert.Single(spec.Edits).Mode);
    }

    [Fact]
    public async Task ListFieldsOfferAddRemoveReplaceAndClear()
    {
        var cut = await RenderBulkAsync();

        cut.Find("[data-testid='bulk-mode-Genres'] button").Click();

        Popovers.WaitForAssertion(() => Assert.Equal(4, Popovers.FindAll("[data-testid^='bulk-mode-Genres-']").Count));
        Assert.NotEmpty(Popovers.FindAll("[data-testid='bulk-mode-Genres-ListAdd']"));
        Assert.NotEmpty(Popovers.FindAll("[data-testid='bulk-mode-Genres-ListRemove']"));
    }

    [Fact]
    public async Task TheVariableMenuInsertsAtTheEndWhenNoCursorIsKnown()
    {
        var cut = await RenderBulkAsync();
        BulkInput(cut, "Title").Input("Teil ");

        cut.Find("[data-testid='bulk-var-Title'] button").Click();
        Popovers.WaitForAssertion(() => Assert.NotEmpty(Popovers.FindAll("[data-testid='bulk-var-Title-n']")));
        Popovers.Find("[data-testid='bulk-var-Title-n']").Click();

        cut.WaitForAssertion(() => Assert.Equal("Teil {n}", BulkInput(cut, "Title").GetAttribute("value")));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='bulk-counter']")));
    }

    [Fact]
    public async Task PageListAndInternalFieldsAreNotOffered()
    {
        var cut = await RenderBulkAsync();

        Assert.Empty(cut.FindAll("[data-testid='bulk-field-Pages']"));
        Assert.Empty(cut.FindAll("[data-testid='bulk-field-IssueId']"));
    }

    [Fact]
    public async Task PresetsCanBeSavedWithTheTouchedFields()
    {
        var cut = await RenderBulkAsync();
        BulkInput(cut, "Publisher").Input("Carlsen");
        cut.Find("[data-testid='bulk-preset-name']").Input("Verlag Carlsen");

        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid='bulk-preset-save']").HasAttribute("disabled")));
        cut.Find("[data-testid='bulk-preset-save']").Click();

        cut.WaitForAssertion(() => _presets.Received(1).SaveAsync("Verlag Carlsen",
            Arg.Is<BulkEditSpec>(s => s.Edits.Count == 1 && s.Edits[0].Field == MetadataField.Publisher && s.Edits[0].Value == "Carlsen"), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task StoredPresetsAreListedAndLoadingOneTouchesItsFields()
    {
        _presets.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<BulkEditPreset>>(
            [new BulkEditPreset("Durchnummerieren", new BulkEditSpec { Edits = [new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Set, Value = "Band {n}" }] }, DateTimeOffset.UtcNow)]));
        var cut = await RenderBulkAsync();
        Assert.NotEmpty(cut.FindAll("[data-testid='bulk-preset-select']"));

        cut.Find("[data-testid='bulk-preset-select']").Closest(".mud-input-control")!.MouseDown();
        Popovers.WaitForAssertion(() => Assert.NotEmpty(Popovers.FindAll(".mud-list-item")));
        Popovers.Find(".mud-list-item").Click();
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid='bulk-preset-load']").HasAttribute("disabled")));
        cut.Find("[data-testid='bulk-preset-load']").Click();

        cut.WaitForAssertion(() => Assert.Equal("Band {n}", BulkInput(cut, "Title").GetAttribute("value")));
        Assert.Equal("true", cut.Find("[data-testid='bulk-field-Title']").GetAttribute("data-touched"));
        Assert.NotEmpty(cut.FindAll("[data-testid='bulk-counter']"));
    }

    [Fact]
    public async Task ReadFailureIsShownInsteadOfCrashing()
    {
        _bulk.PreviewAsync(Arg.Any<IReadOnlyList<BulkEditTarget>>(), Arg.Any<BulkEditSpec>(), Arg.Any<TaggingContext>(), Arg.Any<CancellationToken>())
            .Returns<Task<BulkEditPreview>>(_ => throw new IOException("kaputt"));
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);

        var cut = RenderEditor();

        cut.WaitForAssertion(() => Assert.Contains("kaputt", cut.Find("[data-testid='bulk-load-error']").TextContent));
    }
}
