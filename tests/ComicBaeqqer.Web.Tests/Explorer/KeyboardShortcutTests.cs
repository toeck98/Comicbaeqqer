using Bunit;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Pure shortcut table (plan 07 7.7): resolution per context, tooltips, help rows.</summary>
public sealed class ShortcutTableTests
{
    [Theory]
    [InlineData("s", true, false, false, ShortcutContext.Other, ShortcutAction.Save)]
    [InlineData("S", true, false, false, ShortcutContext.Text, ShortcutAction.Save)]
    [InlineData("Enter", true, false, false, ShortcutContext.Text, ShortcutAction.SaveAndNext)]
    [InlineData("Enter", true, false, false, ShortcutContext.Popup, ShortcutAction.SaveAndNext)]
    [InlineData("k", true, false, false, ShortcutContext.Text, ShortcutAction.FieldJump)]
    [InlineData("ArrowDown", false, true, false, ShortcutContext.Other, ShortcutAction.NextFile)]
    [InlineData("ArrowDown", false, true, false, ShortcutContext.Text, ShortcutAction.NextFile)]
    [InlineData("ArrowUp", false, true, false, ShortcutContext.Text, ShortcutAction.PreviousFile)]
    [InlineData("?", false, false, true, ShortcutContext.Other, ShortcutAction.Help)]
    [InlineData("?", false, false, false, ShortcutContext.Other, ShortcutAction.Help)]
    public void KeysResolveToTheirAction(string key, bool ctrl, bool alt, bool shift, ShortcutContext context, ShortcutAction expected) =>
        Assert.Equal(expected, Shortcuts.Resolve(key, ctrl, alt, shift, context));

    [Theory]
    [InlineData("?", false, false, true, ShortcutContext.Text)] // typing a question mark in a field
    [InlineData("?", false, false, true, ShortcutContext.Popup)]
    [InlineData("ArrowDown", false, true, false, ShortcutContext.Popup)] // Alt+Down opens drop downs
    [InlineData("ArrowUp", false, true, false, ShortcutContext.Popup)]
    [InlineData("s", true, false, true, ShortcutContext.Other)] // Ctrl+Shift+S is not ours
    [InlineData("s", false, false, false, ShortcutContext.Other)] // plain typing
    [InlineData("s", true, true, false, ShortcutContext.Other)]
    [InlineData("k", false, false, false, ShortcutContext.Other)]
    [InlineData("ArrowDown", false, false, false, ShortcutContext.Other)] // plain arrows belong to the list
    [InlineData("ArrowDown", true, true, false, ShortcutContext.Other)]
    [InlineData("a", true, false, false, ShortcutContext.Other)] // Ctrl+A belongs to the list
    [InlineData("?", true, false, false, ShortcutContext.Other)]
    [InlineData("", true, false, false, ShortcutContext.Other)]
    public void KeysThatMeanSomethingElseAreIgnored(string key, bool ctrl, bool alt, bool shift, ShortcutContext context) =>
        Assert.Null(Shortcuts.Resolve(key, ctrl, alt, shift, context));

    [Theory]
    [InlineData("s", true, false)]
    [InlineData("Enter", true, false)]
    [InlineData("ArrowDown", false, true)]
    [InlineData("k", true, false)]
    [InlineData("?", false, false)]
    public void NothingIsActiveInAModalDialog(string key, bool ctrl, bool alt) =>
        Assert.Null(Shortcuts.Resolve(key, ctrl, alt, false, ShortcutContext.Modal));

    [Theory]
    [InlineData("other", ShortcutContext.Other)]
    [InlineData("text", ShortcutContext.Text)]
    [InlineData("popup", ShortcutContext.Popup)]
    [InlineData("modal", ShortcutContext.Modal)]
    [InlineData("unknown", ShortcutContext.Popup)]
    [InlineData(null, ShortcutContext.Popup)]
    public void ContextNamesAreParsedRestrictively(string? name, ShortcutContext expected) => Assert.Equal(expected, Shortcuts.ParseContext(name));

    [Fact]
    public void TooltipsCarryTheShortcut()
    {
        Assert.Equal("Speichern (Strg+S)", Shortcuts.Tip("Speichern", ShortcutAction.Save));
        Assert.Equal("Schreibgeschützt (Speichern: Strg+S)", Shortcuts.Tip("Speichern", ShortcutAction.Save, "Schreibgeschützt"));
        Assert.All(Enum.GetValues<ShortcutAction>(), a => Assert.NotEmpty(Shortcuts.KeysOf(a)));
    }

    [Fact]
    public void HelpListsEveryDocumentShortcutAndTheListKeys()
    {
        foreach (var action in Enum.GetValues<ShortcutAction>())
        {
            Assert.Contains(Shortcuts.All, s => s.Keys == Shortcuts.KeysOf(action));
        }

        foreach (var keys in new[] { "Enter", "Leertaste", "Strg+A", "Esc" })
        {
            Assert.Contains(Shortcuts.All, s => s.Keys == keys);
        }

        Assert.Equal(Shortcuts.All.Count, Shortcuts.All.Select(s => (s.Scope, s.Keys)).Distinct().Count());
    }

    [Fact]
    public void ShortcutsDoNotCollideWithEachOther()
    {
        var combos = new (string Key, bool Ctrl, bool Alt)[] { ("s", true, false), ("Enter", true, false), ("k", true, false), ("ArrowDown", false, true), ("ArrowUp", false, true), ("?", false, false) };
        var actions = combos.Select(c => Shortcuts.Resolve(c.Key, c.Ctrl, c.Alt, false, ShortcutContext.Other)).ToList();
        Assert.Equal(actions.Count, actions.Distinct().Count());
    }
}

/// <summary>Field jump palette search (Ctrl+K).</summary>
public sealed class FieldJumpTargetTests
{
    [Fact]
    public void PrefixOfTheLabelRanksFirst()
    {
        Assert.Equal("Verlag", FieldJumpTargets.Filter("verl")[0].Label);
        Assert.Equal("Genres", FieldJumpTargets.Filter("Genre")[0].Label);
    }

    [Fact]
    public void EnglishAliasesAndUmlautsFindFields()
    {
        Assert.Equal("Verlag", FieldJumpTargets.Filter("publisher")[0].Label);
        Assert.Equal("Anzahl Bände", FieldJumpTargets.Filter("baende")[0].Label);
        Assert.Equal("Anzahl Bände", FieldJumpTargets.Filter("bande")[0].Label);
    }

    [Fact]
    public void EmptyQueryReturnsEverythingAndNoMatchNothing()
    {
        Assert.Equal(FieldJumpTargets.All.Count, FieldJumpTargets.Filter("  ").Count);
        Assert.Empty(FieldJumpTargets.Filter("zzzzqq"));
    }

    [Fact]
    public void WordStartBeatsSubstring()
    {
        var hits = FieldJumpTargets.Filter("arc").Select(t => t.Label).ToList();
        Assert.Contains("Story-Arcs", hits);
        Assert.Equal("Story-Arcs", hits[0]);
    }

    [Fact]
    public void TargetsAreUniqueAndTabsAreKnown()
    {
        Assert.Equal(FieldJumpTargets.All.Count, FieldJumpTargets.All.Select(t => t.Label).Distinct().Count());
        Assert.All(FieldJumpTargets.All, t => Assert.Contains(t.Tab, new[] { "Details", "Mitwirkende", "Notizen/Sonstiges", "Seiten", "Verlauf" }));
        Assert.Equal(FieldJumpTargets.All.Count(t => t.TestId is not null), FieldJumpTargets.All.Where(t => t.TestId is not null).Select(t => t.TestId).Distinct().Count());
    }
}

/// <summary>The keyboard host: Ctrl+S, Ctrl+Enter, Alt+Down/Up, Ctrl+K palette, help; guards and the tooltips of the editor buttons.</summary>
public sealed class KeyboardShortcutHostTests : EditorUiTestBase
{
    private readonly ShortcutHub _hub = new();
    private readonly IFileBrowserService _browser = Substitute.For<IFileBrowserService>();
    private int _moved;

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton(_browser);

    private IRenderedComponent<KeyboardShortcuts> RenderHost()
    {
        _hub.MoveFile = d =>
        {
            _moved += d;
            return Task.CompletedTask;
        };
        return Render<KeyboardShortcuts>(ps => ps.AddCascadingValue(_hub));
    }

    private Task Press(IRenderedComponent<KeyboardShortcuts> cut, string key, bool ctrl = false, bool alt = false, string context = "other") =>
        cut.InvokeAsync(() => cut.Instance.OnShortcutAsync(key, ctrl, alt, false, context));

    [Fact]
    public async Task CtrlSSavesTheOpenFile_AlsoInsideATextInput()
    {
        await SelectAsync();
        var cut = RenderHost();

        await Press(cut, "s", ctrl: true, context: "text");

        await Actions.Received(1).SaveAsync();
        await Actions.DidNotReceive().SaveAndNextAsync();
    }

    [Fact]
    public async Task CtrlEnterSavesAndMovesOn()
    {
        await SelectAsync();
        var cut = RenderHost();

        await Press(cut, "Enter", ctrl: true, context: "text");

        await Actions.Received(1).SaveAndNextAsync();
    }

    [Fact]
    public async Task SaveDoesNothingWithoutAFile()
    {
        var cut = RenderHost();

        await Press(cut, "s", ctrl: true);
        await Press(cut, "Enter", ctrl: true);

        await Actions.DidNotReceive().SaveAsync();
        await Actions.DidNotReceive().SaveAndNextAsync();
    }

    [Fact]
    public async Task SaveDoesNothingForSeveralFiles()
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);
        var cut = RenderHost();

        await Press(cut, "s", ctrl: true);

        await Actions.DidNotReceive().SaveAsync();
    }

    [Theory]
    [InlineData("s")]
    [InlineData("Enter")]
    public async Task InBulkModeSaveAndSaveAndNextOpenThePreviewOfTheBulkEditor(string key)
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);
        var applied = 0;
        _hub.BulkApply = () =>
        {
            applied++;
            return Task.CompletedTask;
        };
        var cut = RenderHost();

        await Press(cut, key, ctrl: true, context: "text");

        Assert.Equal(1, applied);
        await Actions.DidNotReceive().SaveAsync();
        await Actions.DidNotReceive().SaveAndNextAsync();
    }

    [Fact]
    public async Task InBulkModeFieldJumpOffersTheBulkFields()
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz"), Entry("b.cbz")], Ct);
        _hub.BulkFieldTargets = () => [new FieldJumpTarget("Verlag", "bulk-field-Publisher", "", "Publisher"), new FieldJumpTarget("Serie", "bulk-field-Series", "", "Series")];
        var module = JSInterop.SetupModule("./Components/Shell/KeyboardShortcuts.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var provider = Render<MudDialogProvider>();
        var cut = RenderHost();

        var pending = Press(cut, "k", ctrl: true);
        provider.WaitForAssertion(() => Assert.Equal(2, provider.FindAll("[data-testid='jump-item']").Count));
        provider.Find("input[data-testid='jump-query']").Input("verl");
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        await pending;

        var call = Assert.Single(module.Invocations["jumpToField"]);
        Assert.Equal("bulk-field-Publisher", call.Arguments[0]);
    }

    [Fact]
    public void HelpListsTheBulkEditShortcuts()
    {
        Assert.Contains(Shortcuts.All, s => s.Scope == "Massenbearbeitung" && s.Keys.Contains("Strg+S"));
        Assert.Contains(Shortcuts.All, s => s.Scope == "Massenbearbeitung" && s.Keys == "Strg+K");
    }

    [Fact]
    public async Task SaveDoesNothingForAReadOnlyShare()
    {
        await SelectAsync();
        _browser.GetRoots().Returns([new ComicBaeqqer.Core.FileSystem.FileRoot("Test", "/data/test", true)]);
        var cut = RenderHost();

        await Press(cut, "s", ctrl: true);

        await Actions.DidNotReceive().SaveAsync();
    }

    [Fact]
    public async Task AltArrowsMoveThroughTheList_NotInPopups()
    {
        var cut = RenderHost();

        await Press(cut, "ArrowDown", alt: true, context: "text");
        await Press(cut, "ArrowDown", alt: true);
        await Press(cut, "ArrowUp", alt: true);
        await Press(cut, "ArrowDown", alt: true, context: "popup"); // opens the drop down instead

        Assert.Equal(1, _moved);
    }

    [Fact]
    public async Task NothingRunsWhileAModalIsOpen()
    {
        await SelectAsync();
        var cut = RenderHost();

        await Press(cut, "s", ctrl: true, context: "modal");
        await Press(cut, "ArrowDown", alt: true, context: "modal");

        await Actions.DidNotReceive().SaveAsync();
        Assert.Equal(0, _moved);
    }

    [Fact]
    public async Task AFailingActionIsReportedNotThrown()
    {
        await SelectAsync();
        Actions.SaveAsync().Returns(Task.FromException(new InvalidOperationException("boom")));
        var cut = RenderHost();

        await Press(cut, "s", ctrl: true);

        Ui.Received(1).Notify(Arg.Is<string>(m => m.Contains("boom")), NotificationLevel.Error);
    }

    [Fact]
    public async Task QuestionMarkOpensTheHelpDialogWithAllShortcuts()
    {
        var provider = Render<MudDialogProvider>();
        var cut = RenderHost();

        await Press(cut, "?");

        provider.WaitForAssertion(() =>
        {
            var text = provider.Markup;
            Assert.Contains("Tastenkürzel", text);
            Assert.Contains("Strg+S", text);
            Assert.Contains("Strg+Enter", text);
            Assert.Contains("Alt+↓", text);
            Assert.Contains("Strg+K", text);
            Assert.Contains("Leertaste", text);
        });
    }

    [Fact]
    public async Task QuestionMarkInsideAnInputIsTyping()
    {
        var provider = Render<MudDialogProvider>();
        var cut = RenderHost();

        await Press(cut, "?", context: "text");

        Assert.DoesNotContain("Tastenkürzel", provider.Markup);
    }

    [Fact]
    public async Task FieldJumpPaletteFiltersAndJumpsOnEnter()
    {
        await SelectAsync();
        var module = JSInterop.SetupModule("./Components/Shell/KeyboardShortcuts.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var provider = Render<MudDialogProvider>();
        var cut = RenderHost();

        var pending = Press(cut, "k", ctrl: true, context: "text");
        provider.WaitForAssertion(() => Assert.NotEmpty(provider.FindAll("[data-testid='jump-query']")));
        Assert.True(provider.FindAll("[data-testid='jump-item']").Count > 20);

        provider.Find("input[data-testid='jump-query']").Input("verl");
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        await pending;

        var call = Assert.Single(module.Invocations["jumpToField"]);
        Assert.Equal("field-Publisher", call.Arguments[0]);
        Assert.Equal("Details", call.Arguments[1]);
    }

    [Fact]
    public async Task PaletteArrowKeysChangeTheTarget()
    {
        await SelectAsync();
        var module = JSInterop.SetupModule("./Components/Shell/KeyboardShortcuts.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var provider = Render<MudDialogProvider>();
        var cut = RenderHost();

        var pending = Press(cut, "k", ctrl: true);
        provider.WaitForAssertion(() => Assert.NotEmpty(provider.FindAll("[data-testid='jump-query']")));
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        await pending;

        Assert.Equal("field-Issue", Assert.Single(module.Invocations["jumpToField"]).Arguments[0]);
    }

    [Fact]
    public async Task PaletteWithoutAnOpenFileOffersNoFields()
    {
        var provider = Render<MudDialogProvider>();
        var cut = RenderHost();

        var pending = Press(cut, "k", ctrl: true);

        provider.WaitForAssertion(() => Assert.NotEmpty(provider.FindAll("[data-testid='jump-query']")));
        Assert.Empty(provider.FindAll("[data-testid='jump-item']"));
        provider.Find("input[data-testid='jump-query']").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        _ = pending;
    }

    [Fact]
    public async Task SaveButtonsShowTheirShortcutInTheTooltip()
    {
        await SelectAsync();
        var cut = RenderEditor();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Strg+S", cut.Find("[data-testid='editor-save']").GetAttribute("title"));
            Assert.Contains("Strg+Enter", cut.Find("[data-testid='editor-save-next']").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task EveryFieldTargetExistsInTheRenderedTabs()
    {
        await SelectAsync();
        var cut = RenderEditor();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='field-Series']")));
        foreach (var id in FieldJumpTargets.All.Where(t => t.TestId is not null && t.Tab == "Details").Select(t => t.TestId!))
        {
            Assert.True(cut.FindAll($"[data-testid='{id}']").Count > 0, "missing in Details tab: " + id);
        }

        OpenTab(cut, 2);
        foreach (var id in FieldJumpTargets.All.Where(t => t.TestId is not null && t.Tab == "Notizen/Sonstiges").Select(t => t.TestId!))
        {
            Assert.True(cut.FindAll($"[data-testid='{id}']").Count > 0, "missing in Notes tab: " + id);
        }
    }

    [Fact]
    public async Task EditorFieldsKeepTheNaturalTabOrder()
    {
        await SelectAsync();
        var cut = RenderEditor();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='field-Series']")));
        // no positive tabindex anywhere: Tab/Shift+Tab follow the DOM order (series, number, title, publisher, ...)
        Assert.DoesNotContain(cut.FindAll("[tabindex]"), e => int.TryParse(e.GetAttribute("tabindex"), out var i) && i > 0);
        var order = cut.FindAll("[data-testid^='field-']").Select(e => e.GetAttribute("data-testid")!).ToList();
        Assert.True(order.IndexOf("field-Series") < order.IndexOf("field-Issue"));
        Assert.True(order.IndexOf("field-Issue") < order.IndexOf("field-Title"));
        Assert.True(order.IndexOf("field-Title") < order.IndexOf("field-Publisher"));
    }

    [Fact]
    public async Task EscapeInAFieldDiscardsItsEdit()
    {
        await SelectAsync();
        var cut = RenderEditor();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='field-Series']")));
        var input = () => cut.Find("input[data-testid='field-Series'], [data-testid='field-Series'] input");

        input().Input("Superman");
        cut.WaitForAssertion(() => Assert.True(Workspace.IsDirty));

        input().KeyDown(new KeyboardEventArgs { Key = "Escape" });

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Batman", input().GetAttribute("value"));
            Assert.False(Workspace.IsDirty);
        });
    }

    [Fact]
    public async Task EscapeInAnUntouchedFieldChangesNothing()
    {
        await SelectAsync();
        var cut = RenderEditor();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='field-Series']")));

        cut.Find("input[data-testid='field-Series'], [data-testid='field-Series'] input").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.False(Workspace.IsDirty);
    }
}

/// <summary>File list: Enter opens the focused file, the hub moves through the displayed order and asks the dirty question.</summary>
public sealed class FileListShortcutTests : ExplorerComponentTestBase
{
    private ShortcutHub Hub { get; } = new();

    private IRenderedComponent<FileList> RenderList(params FileEntry[] files)
    {
        var set = new FakeFileSet { Entries = files };
        Workspace.SetFileSetAsync(set, Xunit.TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        Actions.ConfirmLeaveCurrentAsync().Returns(true);
        Render<MudPopoverProvider>();
        return Track(Render<FileList>(ps => ps.AddCascadingValue(Hub)));
    }

    [Fact]
    public async Task EnterOpensTheFocusedRowAloneAndFocusesTheEditor()
    {
        var module = JSInterop.SetupModule("./Components/Shell/FileList.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = RenderList(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"), FakeFileSet.File("c.cbz"));

        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("ArrowDown", false, false));
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("ArrowDown", true, false)); // Ctrl: focus b without selecting
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("Enter", false, false));

        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
        Assert.NotEmpty(module.Invocations["focusEditor"]);
    }

    [Fact]
    public async Task SpaceMarksAndCtrlASelectsAll()
    {
        var cut = RenderList(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));

        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("ArrowDown", true, false));
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync(" ", false, false));
        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("a", true, false));
        Assert.Equal(2, Workspace.Selection.Count);
    }

    [Fact]
    public async Task HubMovesToTheNextAndPreviousFile()
    {
        var cut = RenderList(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"), FakeFileSet.File("c.cbz"));
        Assert.NotNull(Hub.MoveFile);
        await cut.InvokeAsync(() => cut.Instance.OnKeyAsync("ArrowDown", false, false));

        await Hub.MoveFile!(1);
        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
        await Hub.MoveFile!(1);
        await Hub.MoveFile!(1); // stays on the last file
        Assert.Equal(["c.cbz"], Workspace.Selection.Select(e => e.Name));
        await Hub.MoveFile!(-1);
        Assert.Equal(["b.cbz"], Workspace.Selection.Select(e => e.Name));
    }

    [Fact]
    public async Task HubMoveWithoutAFocusStartsAtTheEnds()
    {
        RenderList(FakeFileSet.File("a.cbz"), FakeFileSet.File("b.cbz"));

        await Hub.MoveFile!(1);

        Assert.Equal(["a.cbz"], Workspace.Selection.Select(e => e.Name));
    }

    [Fact]
    public async Task HubUnregistersWhenTheListIsDisposed()
    {
        var cut = RenderList(FakeFileSet.File("a.cbz"));
        Assert.NotNull(Hub.MoveFile);

        await cut.Instance.DisposeAsync();

        Assert.Null(Hub.MoveFile);
    }
}
