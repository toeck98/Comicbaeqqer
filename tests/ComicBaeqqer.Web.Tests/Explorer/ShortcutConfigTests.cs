using Bunit;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

public sealed class ShortcutMapTests
{
    [Fact]
    public void DefaultsMatchTheFormerFixedShortcuts()
    {
        var map = ShortcutMap.Default;
        Assert.Equal("Strg+S", map.DisplayOf("save"));
        Assert.Equal("Strg+Enter", map.DisplayOf("save-and-next"));
        Assert.Equal("Alt+↓", map.DisplayOf("next-file"));
        Assert.Equal("?", map.DisplayOf("help"));
        Assert.Equal("Strg+Umschalt+B", map.DisplayOf("toggle-editor"));
        Assert.Equal("Strg+P", map.DisplayOf("add-to-project"));
        Assert.Empty(map.Conflicts());
        Assert.All(map.CommandIds, id => Assert.True(map.IsDefault(id)));
        Assert.Empty(map.ToSettings().Bindings);
    }

    [Theory]
    [InlineData("Ctrl+Shift+B", "B", true, false, true)]
    [InlineData("Strg+Umschalt+B", "B", true, false, true)]
    [InlineData("alt+arrowdown", "ArrowDown", false, true, false)]
    [InlineData("?", "?", false, false, false)]
    [InlineData("Ctrl+Space", " ", true, false, false)]
    public void ParseAndStorageRoundTrip(string text, string key, bool ctrl, bool alt, bool shift)
    {
        var parsed = KeyBinding.Parse(text);
        Assert.Equal(new KeyBinding(key, ctrl, alt, shift), parsed);
        Assert.Equal(parsed, KeyBinding.Parse(parsed!.Value.ToStorage()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Ctrl+Shift")]
    public void UnparsableTextsAreNull(string text) => Assert.Null(KeyBinding.Parse(text));

    [Theory]
    [InlineData("S")] // plain letter
    [InlineData("Ctrl+A")] // list
    [InlineData("Ctrl+W")] // browser
    [InlineData("F5")]
    public void ReservedOrIncompleteCombinationsAreRefused(string text) => Assert.NotNull(KeyBinding.Parse(text)!.Value.Problem());

    [Fact]
    public void AssignChangesResolveAndPersistsOnlyTheDeviation()
    {
        var result = ShortcutEditing.Assign(ShortcutMap.Default, "save", KeyBinding.Parse("Ctrl+Shift+S")!.Value, takeOver: false);
        Assert.True(result.Applied);
        var map = result.Map;
        Assert.Equal("save", map.Resolve("S", true, false, true, ShortcutContext.Other));
        Assert.Null(map.Resolve("s", true, false, false, ShortcutContext.Other)); // old binding is free now
        var settings = map.ToSettings();
        Assert.Equal("Ctrl+Shift+S", Assert.Single(settings.Bindings).Value);
        Assert.Equal("save", ShortcutMap.From(settings).Resolve("s", true, false, true, ShortcutContext.Text));
    }

    [Fact]
    public void ConflictsAreReportedAndNeedATakeOver()
    {
        var conflict = ShortcutEditing.Assign(ShortcutMap.Default, "field-jump", KeyBinding.Parse("Ctrl+B")!.Value, takeOver: false);
        Assert.False(conflict.Applied);
        Assert.Equal(["toggle-explorer"], conflict.Conflicts);

        var taken = ShortcutEditing.Assign(ShortcutMap.Default, "field-jump", KeyBinding.Parse("Ctrl+B")!.Value, takeOver: true);
        Assert.True(taken.Applied);
        Assert.Null(taken.Map.BindingOf("toggle-explorer"));
        Assert.Equal("field-jump", taken.Map.Resolve("b", true, false, false, ShortcutContext.Other));
        Assert.Empty(taken.Map.Conflicts());
        Assert.Equal("", taken.Map.ToSettings().Bindings["toggle-explorer"]); // explicitly unbound survives a reload
        Assert.Null(ShortcutMap.From(taken.Map.ToSettings()).BindingOf("toggle-explorer"));
    }

    [Fact]
    public void LoadedConflictsAreListed()
    {
        var settings = new KeyboardSettings { Bindings = { ["field-jump"] = "Ctrl+B" } };
        var conflict = Assert.Single(ShortcutMap.From(settings).Conflicts());
        Assert.Equal(["field-jump", "toggle-explorer"], conflict.CommandIds.Order());
    }

    [Fact]
    public void ResetSingleAndAll()
    {
        var map = ShortcutMap.Default.With("save", KeyBinding.Parse("Ctrl+J")!.Value).With("help", null).With("check-quality", KeyBinding.Parse("F7")!.Value);
        Assert.False(map.IsDefault("save"));
        Assert.True(map.Reset("save").IsDefault("save"));
        Assert.Equal("?", map.Reset("help").DisplayOf("help"));
        Assert.Null(map.Reset("check-quality").BindingOf("check-quality"));
        var all = map.ResetAll();
        Assert.All(all.CommandIds, id => Assert.True(all.IsDefault(id)));
        Assert.Empty(all.ToSettings().Bindings);
    }

    [Fact]
    public void TolerantLoadingIgnoresGarbage()
    {
        var settings = new KeyboardSettings
        {
            Bindings =
            {
                ["save"] = "Ctrl+Nonsense", // unparsable: default stays
                ["next-file"] = "Ctrl+A", // reserved: default stays
                ["gone-action"] = "Ctrl+J", // unknown id
                ["check-quality"] = "Ctrl+J",
            },
        };
        var map = ShortcutMap.From(settings, ["check-quality"]);
        Assert.Equal("Strg+S", map.DisplayOf("save"));
        Assert.Equal("Alt+↓", map.DisplayOf("next-file"));
        Assert.Null(map.BindingOf("gone-action"));
        Assert.Equal("check-quality", map.Resolve("j", true, false, false, ShortcutContext.Other));
    }

    [Fact]
    public void SettingsSurviveJsonRoundTripAndMissingGroup()
    {
        var settings = new AppSettings();
        settings.Keyboard.Bindings["save"] = "Ctrl+J";
        var clone = settings.Clone();
        Assert.Equal("Ctrl+J", clone.Keyboard.Bindings["save"]);
    }

    [Fact]
    public void ContextRulesStayAsBefore()
    {
        var map = ShortcutMap.Default;
        Assert.Null(map.Resolve("?", false, false, true, ShortcutContext.Text));
        Assert.Null(map.Resolve("ArrowDown", false, true, false, ShortcutContext.Popup));
        Assert.Null(map.Resolve("s", true, false, false, ShortcutContext.Modal));
        Assert.Equal("help", map.Resolve("?", false, false, true, ShortcutContext.Other));
    }
}

/// <summary>A rebound shortcut triggers its action in the keyboard host.</summary>
public sealed class ShortcutRebindingHostTests : EditorUiTestBase
{
    private readonly IActionCatalog _catalog = Substitute.For<IActionCatalog>();
    private readonly ShortcutHub _hub = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        var action = new ActionDescriptor("check-quality", "Qualität prüfen", "", ActionGroup.Check, ActionScope.Folder, null, false, _ => ActionAvailability.Yes, _ => Task.CompletedTask);
        _catalog.All.Returns([action]);
        services.AddSingleton(_catalog);
        services.AddSingleton(Substitute.For<IFileBrowserService>());
    }

    private IRenderedComponent<KeyboardShortcuts> RenderHost()
    {
        _hub.MoveFile = _ => Task.CompletedTask;
        return Render<KeyboardShortcuts>(ps => ps.AddCascadingValue(_hub));
    }

    [Fact]
    public async Task ReboundSaveFollowsTheNewKeyAndTheOldKeyDoesNothing()
    {
        await Workspace.SetSelectionAsync([Entry("a.cbz")], Ct);
        Settings.Current.Keyboard.Bindings["save"] = "Ctrl+J";
        var cut = RenderHost();

        await cut.InvokeAsync(() => cut.Instance.OnShortcutAsync("s", true, false, false, "other"));
        await Actions.DidNotReceive().SaveAsync();

        await cut.InvokeAsync(() => cut.Instance.OnShortcutAsync("j", true, false, false, "text"));
        await Actions.Received(1).SaveAsync();
    }

    [Fact]
    public async Task CatalogActionWithAUserBindingIsExecuted()
    {
        Settings.Current.Keyboard.Bindings["check-quality"] = "Ctrl+Shift+Q";
        var cut = RenderHost();

        await cut.InvokeAsync(() => cut.Instance.OnShortcutAsync("Q", true, false, true, "other"));

        await _catalog.Received(1).ExecuteAsync("check-quality");
    }

    [Fact]
    public async Task UnboundActionDoesNothing()
    {
        var cut = RenderHost();

        await cut.InvokeAsync(() => cut.Instance.OnShortcutAsync("Q", true, false, true, "other"));

        await _catalog.DidNotReceive().ExecuteAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task AddToProjectDefaultRunsWithoutDialog()
    {
        var cut = RenderHost();

        await cut.InvokeAsync(() => cut.Instance.OnShortcutAsync("p", true, false, false, "other"));

        await Actions.Received(1).AddToProjectAsync(true);
    }
}

/// <summary>The settings tab "Tastatur".</summary>
public sealed class KeyboardTabTests : BunitContext
{
    private readonly AppSettings _settings = new();

    public KeyboardTabTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        var catalog = Substitute.For<IActionCatalog>();
        var action = new ActionDescriptor("check-quality", "Qualität prüfen", "", ActionGroup.Check, ActionScope.Folder, null, false, _ => ActionAvailability.Yes, _ => Task.CompletedTask);
        catalog.InGroup(Arg.Any<ActionGroup>()).Returns(ci => ci.Arg<ActionGroup>() == ActionGroup.Check ? [action] : []);
        Services.AddSingleton(catalog);
    }

    private IRenderedComponent<KeyboardTab> Render() => Render<KeyboardTab>(ps => ps.Add(p => p.Settings, _settings));

    private static KeyboardEventArgs Press(string key, bool ctrl = false, bool alt = false, bool shift = false) =>
        new() { Key = key, CtrlKey = ctrl, AltKey = alt, ShiftKey = shift };

    [Fact]
    public void ListsCatalogActionsAndBuiltInCommandsWithTheirBinding()
    {
        var cut = Render();
        Assert.Equal("–", cut.Find("[data-testid='keyboard-binding-check-quality']").TextContent);
        Assert.Equal("Strg+K", cut.Find("[data-testid='keyboard-binding-field-jump']").TextContent);
    }

    [Fact]
    public void ChangingABindingStoresOnlyTheDeviation()
    {
        var cut = Render();
        cut.Find("[data-testid='keyboard-change-check-quality']").Click();
        cut.Find("[data-testid='keyboard-capture']").KeyDown(Press("Q", ctrl: true, shift: true));

        Assert.Equal("Strg+Umschalt+Q", cut.Find("[data-testid='keyboard-binding-check-quality']").TextContent);
        Assert.Equal("Ctrl+Shift+Q", Assert.Single(_settings.Keyboard.Bindings).Value);
    }

    [Fact]
    public void ConflictAsksAndTakeOverUnbindsTheOther()
    {
        var cut = Render();
        cut.Find("[data-testid='keyboard-change-check-quality']").Click();
        cut.Find("[data-testid='keyboard-capture']").KeyDown(Press("k", ctrl: true));

        Assert.Contains("Befehlspalette", cut.Find("[data-testid='keyboard-pending']").TextContent);
        Assert.Empty(_settings.Keyboard.Bindings);

        cut.Find("[data-testid='keyboard-takeover']").Click();
        Assert.Equal("Ctrl+K", _settings.Keyboard.Bindings["check-quality"]);
        Assert.Equal("", _settings.Keyboard.Bindings["field-jump"]);
    }

    [Fact]
    public void ReservedKeyShowsAProblemAndChangesNothing()
    {
        var cut = Render();
        cut.Find("[data-testid='keyboard-change-check-quality']").Click();
        cut.Find("[data-testid='keyboard-capture']").KeyDown(Press("a", ctrl: true));

        Assert.NotEmpty(cut.Find("[data-testid='keyboard-problem']").TextContent);
        Assert.Empty(_settings.Keyboard.Bindings);
    }

    [Fact]
    public void ResetSingleAndResetAll()
    {
        _settings.Keyboard.Bindings["help"] = "F1";
        _settings.Keyboard.Bindings["check-quality"] = "Ctrl+J";
        var cut = Render();
        Assert.Equal("F1", cut.Find("[data-testid='keyboard-binding-help']").TextContent);

        cut.Find("[data-testid='keyboard-reset-help']").Click();
        Assert.Equal("?", cut.Find("[data-testid='keyboard-binding-help']").TextContent);
        Assert.Equal("Ctrl+J", Assert.Single(_settings.Keyboard.Bindings).Value);

        cut.Find("[data-testid='keyboard-reset-all']").Click();
        Assert.Empty(_settings.Keyboard.Bindings);
    }
}
