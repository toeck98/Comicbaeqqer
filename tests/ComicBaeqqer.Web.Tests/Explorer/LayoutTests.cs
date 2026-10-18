using Bunit;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Web.Components.Layout;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Layout;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>LayoutState: tolerant loading, clamping, serialization (plan 08 8.5).</summary>
public sealed class LayoutStateTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("42")]
    [InlineData("{")]
    [InlineData("null")]
    public void UnusableDocumentsGiveTheDefault(string? json) => Assert.Equal(LayoutState.Default, LayoutJson.Parse(json));

    [Fact]
    public void ValuesAreClampedIntoTheirLimits()
    {
        var state = LayoutJson.Parse("""{"leftWidth": 5, "rightWidth": 99999}""");
        Assert.Equal(LayoutLimits.LeftMin, state.LeftWidth);
        Assert.Equal(LayoutLimits.RightMax, state.RightWidth);

        state = LayoutJson.Parse("""{"leftWidth": -40, "rightWidth": 1e30}""");
        Assert.Equal(LayoutLimits.LeftMin, state.LeftWidth);
        Assert.Equal(LayoutLimits.RightMax, state.RightWidth);
    }

    [Fact]
    public void WrongTypesFallBackPerProperty()
    {
        var state = LayoutJson.Parse("""{"leftWidth": "wide", "rightWidth": 500, "leftCollapsed": "yes", "rightCollapsed": true, "rootsCollapsed": 1}""");
        Assert.Equal(LayoutLimits.LeftDefault, state.LeftWidth);
        Assert.Equal(500, state.RightWidth);
        Assert.False(state.LeftCollapsed);
        Assert.True(state.RightCollapsed);
        Assert.False(state.RootsCollapsed);
    }

    [Fact]
    public void UnknownPropertiesAndNewerVersionsAreTolerated()
    {
        var state = LayoutJson.Parse("""{"version": 99, "leftWidth": 410, "futureThing": {"a": 1}}""");
        Assert.Equal(410, state.LeftWidth);
        Assert.Equal(LayoutLimits.CurrentVersion, state.Version);
    }

    [Fact]
    public void RootsHeightIsClampedAndRoundTrips()
    {
        Assert.Equal(LayoutLimits.RootsMax, LayoutJson.Parse("""{"rootsHeight": 1e9}""").RootsHeight);
        Assert.Equal(LayoutLimits.RootsMin, LayoutJson.Parse("""{"rootsHeight": -1}""").RootsHeight);
        Assert.Equal(LayoutLimits.RootsDefault, LayoutJson.Parse("""{"rootsHeight": "tall"}""").RootsHeight);
        var state = new LayoutState { RootsHeight = 321 };
        Assert.Equal(321, LayoutJson.Parse(LayoutJson.Serialize(state)).RootsHeight);
    }

    [Fact]
    public void RoundTripKeepsEveryField()
    {
        var state = new LayoutState { LeftWidth = 333, RightWidth = 555, LeftCollapsed = true, RightCollapsed = true, RootsCollapsed = true, ProjectsCollapsed = true };
        Assert.Equal(state, LayoutJson.Parse(LayoutJson.Serialize(state)));
    }

    [Fact]
    public void SerializingClampsOutOfRangeStates()
    {
        var text = LayoutJson.Serialize(new LayoutState { LeftWidth = 10_000, RightWidth = 1 });
        var parsed = LayoutJson.Parse(text);
        Assert.Equal(LayoutLimits.LeftMax, parsed.LeftWidth);
        Assert.Equal(LayoutLimits.RightMin, parsed.RightWidth);
    }

    [Fact]
    public void WideWindowsKeepTheStoredLayout()
    {
        var state = new LayoutState { LeftWidth = 320, RightWidth = 420, RightCollapsed = true };
        var e = EffectiveLayout.Compute(state, 1920);
        Assert.Equal((320, 420, false, true, false), (e.LeftWidth, e.RightWidth, e.LeftCollapsed, e.RightCollapsed, e.Narrow));
        Assert.Equal(e, EffectiveLayout.Compute(state, null)); // unknown viewport counts as wide
        Assert.Equal(e, EffectiveLayout.Compute(state, 0));
    }

    [Fact]
    public void NarrowWindowsCollapseBothSideColumnsWithoutChangingTheStoredLayout()
    {
        var state = new LayoutState { LeftWidth = 320, RightWidth = 420 };
        var e = EffectiveLayout.Compute(state, LayoutLimits.NarrowBreakpoint - 1);
        Assert.True(e.Narrow);
        Assert.True(e.LeftCollapsed);
        Assert.True(e.RightCollapsed);
        Assert.False(state.LeftCollapsed);
        Assert.Equal(320, state.LeftWidth);
        Assert.False(EffectiveLayout.Compute(state, LayoutLimits.NarrowBreakpoint).Narrow);
    }

    [Fact]
    public void TooWideColumnsShrinkProportionallyButNotBelowTheirMinimum()
    {
        var state = new LayoutState { LeftWidth = 600, RightWidth = 800 };
        var e = EffectiveLayout.Compute(state, 1100);
        Assert.True(e.LeftWidth < 600 && e.RightWidth < 800);
        Assert.True(e.LeftWidth >= LayoutLimits.LeftMin && e.RightWidth >= LayoutLimits.RightMin);
        Assert.True(e.LeftWidth > 0 && e.LeftWidth / (double)e.RightWidth is > 0.5 and < 1.0); // roughly the 600:800 ratio
    }

    [Fact]
    public void CollapsedColumnsDoNotCountWhenFitting()
    {
        var state = new LayoutState { LeftWidth = 600, RightWidth = 800, RightCollapsed = true };
        var e = EffectiveLayout.Compute(state, 1100);
        Assert.Equal(600, e.LeftWidth);
    }

    [Fact]
    public void NarrowWindowsKeepTheStoredWidthsForTheOverlays()
    {
        var state = new LayoutState { LeftWidth = 600, RightWidth = 850 };
        foreach (var width in new[] { 375, 700, LayoutLimits.NarrowBreakpoint - 1 })
        {
            var e = EffectiveLayout.Compute(state, width);
            Assert.Equal((600, 850), (e.LeftWidth, e.RightWidth));
            Assert.Contains("--cb-left:600px;--cb-right:850px;", e.Variables());
        }
    }

    [Fact]
    public void CollapsedColumnsKeepTheStoredWidthWhileTheOtherOneShrinks()
    {
        var state = new LayoutState { LeftWidth = 600, RightWidth = 900, LeftCollapsed = true };
        var e = EffectiveLayout.Compute(state, 1000);
        Assert.Equal(600, e.LeftWidth); // used by the left overlay
        Assert.True(e.RightWidth < 900);
    }

    [Fact]
    public void GridColumnsUseVariablesAndRails()
    {
        Assert.Equal("var(--cb-left) 8px minmax(0,1fr) 8px var(--cb-right)", EffectiveLayout.Compute(LayoutState.Default, 1920).GridColumns());
        Assert.Equal("44px 0px minmax(0,1fr) 0px 44px", EffectiveLayout.Compute(new LayoutState { LeftCollapsed = true, RightCollapsed = true }, 1920).GridColumns());
        Assert.Equal("--cb-left:300px;--cb-right:380px;", EffectiveLayout.Compute(LayoutState.Default, 1920).Variables());
    }
}

/// <summary>SQLite storage in comicbaeqqer.db, table user_layouts with the fixed key "server".</summary>
public sealed class UserLayoutStoreTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "cbq-layout-" + Guid.NewGuid().ToString("N"));
    private readonly AppDatabase _database;
    private readonly UserLayoutStore _store;

    public UserLayoutStoreTests()
    {
        var paths = new AppPaths(_base, _base);
        paths.EnsureCreated();
        _database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        _store = new UserLayoutStore(_database, new FakeTimeProvider());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_base, true);
        }
        catch (IOException)
        {
            // temp folder
        }
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task NothingStoredGivesTheDefault() => Assert.Equal(LayoutState.Default, await _store.LoadAsync(null, Ct));

    [Fact]
    public async Task SavedLayoutIsLoadedAgainAndOverwritten()
    {
        await _store.SaveAsync(new LayoutState { LeftWidth = 350, LeftCollapsed = true }, null, Ct);
        await _store.SaveAsync(new LayoutState { LeftWidth = 360, RightCollapsed = true }, null, Ct);

        var loaded = await _store.LoadAsync(null, Ct);

        Assert.Equal(360, loaded.LeftWidth);
        Assert.False(loaded.LeftCollapsed);
        Assert.True(loaded.RightCollapsed);
    }

    [Fact]
    public async Task ServerWideKeyIsUsedForBlankUsers()
    {
        await _store.SaveAsync(new LayoutState { LeftWidth = 333 }, "  ", Ct);

        Assert.Equal(333, (await _store.LoadAsync(null, Ct)).LeftWidth);
        await using var connection = await _database.OpenConnectionAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT user_key FROM user_layouts";
        Assert.Equal("server", await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task UsersCanBeStoredSeparatelyLater()
    {
        await _store.SaveAsync(new LayoutState { LeftWidth = 250 }, "anna", Ct);
        await _store.SaveAsync(new LayoutState { LeftWidth = 450 }, null, Ct);

        Assert.Equal(250, (await _store.LoadAsync("anna", Ct)).LeftWidth);
        Assert.Equal(450, (await _store.LoadAsync(null, Ct)).LeftWidth);
        Assert.Equal(LayoutState.Default, await _store.LoadAsync("bob", Ct));
    }

    [Fact]
    public async Task ResetRemovesTheStoredLayout()
    {
        await _store.SaveAsync(new LayoutState { LeftWidth = 350 }, null, Ct);

        await _store.ResetAsync(null, Ct);

        Assert.Equal(LayoutState.Default, await _store.LoadAsync(null, Ct));
    }

    [Fact]
    public async Task CorruptedOrHostileRowsStillLoad()
    {
        await _store.SaveAsync(LayoutState.Default, null, Ct); // creates the table
        await using (var connection = await _database.OpenConnectionAsync(Ct))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """UPDATE user_layouts SET layout_json = '{"leftWidth": 1, "rightWidth": 100000, "leftCollapsed": 7}'""";
            await command.ExecuteNonQueryAsync(Ct);
        }

        var loaded = await _store.LoadAsync(null, Ct);

        Assert.Equal(LayoutLimits.LeftMin, loaded.LeftWidth);
        Assert.Equal(LayoutLimits.RightMax, loaded.RightWidth);
        Assert.False(loaded.LeftCollapsed);
    }

    [Fact]
    public async Task StoresShareTheDatabaseFileAndAreIndependentInstances()
    {
        await _store.SaveAsync(new LayoutState { RightWidth = 700 }, null, Ct);
        var second = new UserLayoutStore(_database);

        Assert.Equal(700, (await second.LoadAsync(null, Ct)).RightWidth);
    }
}

/// <summary>LayoutController: in-memory state, debounced save (500 ms), reset, failure tolerance.</summary>
public sealed class LayoutControllerTests
{
    private readonly IUserLayoutStore _store = Substitute.For<IUserLayoutStore>();
    private readonly FakeTimeProvider _time = new();

    private LayoutController Create() => new(_store, _time);

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task ChangesAreSavedOnceAfterTheQuietPeriod()
    {
        var controller = Create();
        controller.SetLeftWidth(320);
        controller.SetLeftWidth(340);
        controller.SetRightCollapsed(true);

        _time.Advance(TimeSpan.FromMilliseconds(499));
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, Ct);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        await Eventually(() => _store.Received(1).SaveAsync(Arg.Is<LayoutState>(s => s.LeftWidth == 340 && s.RightCollapsed), null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task EachNewChangeRestartsTheTimer()
    {
        var controller = Create();
        controller.SetLeftWidth(320);
        _time.Advance(TimeSpan.FromMilliseconds(400));
        controller.SetLeftWidth(330);
        _time.Advance(TimeSpan.FromMilliseconds(400));
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, Ct);

        _time.Advance(TimeSpan.FromMilliseconds(100));

        await Eventually(() => _store.Received(1).SaveAsync(Arg.Is<LayoutState>(s => s.LeftWidth == 330), null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task UnchangedValuesDoNotScheduleASave()
    {
        var controller = Create();
        controller.SetLeftWidth(LayoutLimits.LeftDefault);
        controller.SetLeftCollapsed(false);

        _time.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(30, Ct);

        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, Ct);
    }

    [Fact]
    public void ValuesAreClampedAndChangedIsRaised()
    {
        var controller = Create();
        var raised = 0;
        controller.Changed += () => raised++;

        controller.SetRightWidth(10_000);
        controller.SetRightWidth(10_000); // no change, no event

        Assert.Equal(LayoutLimits.RightMax, controller.State.RightWidth);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task FlushWritesImmediately()
    {
        var controller = Create();
        controller.SetProjectsCollapsed(true);

        await controller.FlushAsync(Ct);

        await _store.Received(1).SaveAsync(Arg.Is<LayoutState>(s => s.ProjectsCollapsed), null, Arg.Any<CancellationToken>());
        _time.Advance(TimeSpan.FromSeconds(2));
        await Task.Delay(30, Ct);
        await _store.Received(1).SaveAsync(Arg.Any<LayoutState>(), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadsTheStoredLayoutOnce()
    {
        _store.LoadAsync(null, Arg.Any<CancellationToken>()).Returns(new LayoutState { LeftWidth = 411, RightCollapsed = true });
        var controller = Create();

        await controller.EnsureLoadedAsync(Ct);
        await controller.EnsureLoadedAsync(Ct);

        Assert.Equal(411, controller.State.LeftWidth);
        Assert.True(controller.State.RightCollapsed);
        await _store.Received(1).LoadAsync(null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadFailureKeepsTheDefault()
    {
        _store.LoadAsync(null, Arg.Any<CancellationToken>()).Returns<LayoutState>(_ => throw new IOException("db gone"));
        var controller = Create();

        await controller.EnsureLoadedAsync(Ct);

        Assert.Equal(LayoutState.Default, controller.State);
    }

    [Fact]
    public async Task SaveFailureDoesNotThrow()
    {
        _store.SaveAsync(default!, default, Ct).ReturnsForAnyArgs(_ => throw new IOException("locked"));
        var controller = Create();
        controller.SetLeftWidth(350);

        await controller.FlushAsync(Ct);

        Assert.Equal(350, controller.State.LeftWidth);
    }

    [Fact]
    public async Task ResetRestoresTheDefaultAndDeletesTheStoredLayout()
    {
        var controller = Create();
        controller.SetLeftWidth(350);
        controller.SetLeftCollapsed(true);

        await controller.ResetAsync(Ct);

        Assert.Equal(LayoutState.Default, controller.State);
        await _store.Received(1).ResetAsync(null, Arg.Any<CancellationToken>());
        _time.Advance(TimeSpan.FromSeconds(2)); // the pending save is gone
        await Task.Delay(30, Ct);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, Ct);
    }

    [Fact]
    public async Task ChangesBeforeTheLoadFinishedAreNotOverwritten()
    {
        _store.LoadAsync(null, Arg.Any<CancellationToken>()).Returns(new LayoutState { LeftWidth = 500 });
        var controller = Create();
        controller.SetLeftWidth(222);

        await controller.EnsureLoadedAsync(Ct);

        Assert.Equal(222, controller.State.LeftWidth);
    }

    [Fact]
    public void ViewportWidthDrivesTheEffectiveLayoutButNotTheStoredOne()
    {
        var controller = Create();
        controller.SetLeftWidth(333);

        controller.SetViewportWidth(700);

        Assert.True(controller.Effective.LeftCollapsed);
        Assert.False(controller.State.LeftCollapsed);
        Assert.Equal(333, controller.State.LeftWidth);

        controller.SetViewportWidth(1800);
        Assert.False(controller.Effective.LeftCollapsed);
    }

    [Fact]
    public async Task DisposeFlushesAPendingChange()
    {
        var controller = Create();
        controller.SetRightWidth(500);

        controller.Dispose();

        await Eventually(() => _store.Received(1).SaveAsync(Arg.Is<LayoutState>(s => s.RightWidth == 500), null, Arg.Any<CancellationToken>()));
    }

    private static async Task Eventually(Func<Task> assertion)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                await assertion();
                return;
            }
            catch (Exception) when (DateTime.UtcNow < end)
            {
                await Task.Delay(20, Xunit.TestContext.Current.CancellationToken);
            }
        }
    }
}

/// <summary>Splitter component and the keyboard shortcuts of the layout.</summary>
public sealed class SplitterAndShortcutTests : ExplorerComponentTestBase
{
    [Fact]
    public void SplitterIsAnAccessibleSeparator()
    {
        var cut = Render<Splitter>(p => p.Add(s => s.Variable, "--cb-left").Add(s => s.Value, 300).Add(s => s.Min, 200).Add(s => s.Max, 600).Add(s => s.Default, 300).Add(s => s.TestId, "sp"));

        var bar = cut.Find("[data-testid='sp']");
        Assert.Equal("separator", bar.GetAttribute("role"));
        Assert.Equal("vertical", bar.GetAttribute("aria-orientation"));
        Assert.Equal("300", bar.GetAttribute("aria-valuenow"));
        Assert.Equal("200", bar.GetAttribute("aria-valuemin"));
        Assert.Equal("600", bar.GetAttribute("aria-valuemax"));
        Assert.Equal("0", bar.GetAttribute("tabindex"));
    }

    [Fact]
    public void HorizontalSplitterReportsItsOrientation()
    {
        var cut = Render<Splitter>(p => p.Add(s => s.Variable, "--x").Add(s => s.Orientation, SplitterOrientation.Horizontal));

        Assert.Equal("horizontal", cut.Find("[role=separator]").GetAttribute("aria-orientation"));
        Assert.Contains("cb-splitter-h", cut.Find("[role=separator]").ClassList);
    }

    [Fact]
    public async Task CommitIsClampedAndReportedOnce()
    {
        var values = new List<int>();
        var cut = Render<Splitter>(p => p.Add(s => s.Variable, "--cb-left").Add(s => s.Min, 200).Add(s => s.Max, 600)
            .Add(s => s.ValueChanged, (int v) => values.Add(v)));

        await cut.InvokeAsync(() => cut.Instance.OnCommit(350));
        await cut.InvokeAsync(() => cut.Instance.OnCommit(9000));
        await cut.InvokeAsync(() => cut.Instance.OnCommit(-5));

        Assert.Equal([350, 600, 200], values);
    }

    [Fact]
    public void SplitterLoadsItsModuleAndDisposesCleanly()
    {
        var cut = Render<Splitter>(p => p.Add(s => s.Variable, "--cb-left"));

        JSInterop.VerifyInvoke("import");
        cut.Dispose();
    }

    [Theory]
    [InlineData("b", true, false, false, ShortcutContext.Other, ShortcutAction.ToggleExplorer)]
    [InlineData("B", true, false, false, ShortcutContext.Text, ShortcutAction.ToggleExplorer)]
    [InlineData("B", true, false, true, ShortcutContext.Other, ShortcutAction.ToggleEditor)]
    [InlineData("b", true, false, true, ShortcutContext.Popup, ShortcutAction.ToggleEditor)]
    public void CtrlBTogglesTheColumns(string key, bool ctrl, bool alt, bool shift, ShortcutContext context, ShortcutAction expected) =>
        Assert.Equal(expected, Shortcuts.Resolve(key, ctrl, alt, shift, context));

    [Theory]
    [InlineData("b", false, false, false, ShortcutContext.Other)]
    [InlineData("b", true, true, false, ShortcutContext.Other)]
    [InlineData("b", true, false, false, ShortcutContext.Modal)]
    [InlineData("b", false, true, false, ShortcutContext.Other)]
    public void OtherBKeysAreIgnored(string key, bool ctrl, bool alt, bool shift, ShortcutContext context) =>
        Assert.Null(Shortcuts.Resolve(key, ctrl, alt, shift, context));

    [Fact]
    public void ShortcutHelpListsTheNewKeys()
    {
        Assert.Contains(Shortcuts.All, s => s.Keys == "Strg+B");
        Assert.Contains(Shortcuts.All, s => s.Keys == "Strg+Umschalt+B");
    }
}

/// <summary>The workspace frame with collapsible columns, rail, overlay and persisted state.</summary>
public sealed class WorkspaceFrameLayoutTests : ExplorerComponentTestBase
{
    private readonly IUserLayoutStore _store = Substitute.For<IUserLayoutStore>();
    private readonly FakeTimeProvider _time = new();
    private readonly LayoutController _controller;

    public WorkspaceFrameLayoutTests()
    {
        _store.LoadAsync(null, Arg.Any<CancellationToken>()).Returns(LayoutState.Default);
        _controller = new LayoutController(_store, _time);
        Services.AddSingleton(_controller);
    }

    private IRenderedComponent<WorkspaceFrame> Frame() => RenderWithProviders<WorkspaceFrame>();

    private static void Select(WorkspaceState workspace)
    {
        typeof(WorkspaceState).GetProperty(nameof(WorkspaceState.Current))!.GetSetMethod(true)!.Invoke(workspace, [FakeFileSet.File("a.cbz")]);
        typeof(WorkspaceState).GetMethod("RaiseChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(workspace, null);
    }

    [Fact]
    public void WideDefaultShowsBothColumnsSplittersAndNoRail()
    {
        var cut = Frame();

        Assert.NotNull(cut.Find("[data-testid='splitter-left']"));
        Assert.NotNull(cut.Find("[data-testid='splitter-right']"));
        Assert.Empty(cut.FindAll("[data-testid='left-rail']"));
        Assert.Empty(cut.FindAll("[data-testid='right-rail']"));
        Assert.Contains("--cb-left:300px", cut.Find("[data-cb-layout]").GetAttribute("style"));
        Assert.Contains("grid-template-columns:var(--cb-left) 8px minmax(0,1fr) 8px var(--cb-right)", cut.Find("[data-cb-layout]").GetAttribute("style"));
    }

    [Fact]
    public void RootsSplitterAppearsOnlyWhileBothSectionsAreOpenAndDrivesTheHeight()
    {
        _controller.SetRootsHeight(333);
        var cut = Frame();

        Assert.NotNull(cut.Find("[data-testid='splitter-roots']"));
        Assert.Contains("--cb-roots:333px", cut.Find("[data-cb-layout]").GetAttribute("style"));

        cut.Find("[data-testid='toggle-projects']").Click();
        Assert.Empty(cut.FindAll("[data-testid='splitter-roots']"));
    }

    [Fact]
    public void StoredWidthsDriveTheCssVariables()
    {
        _controller.SetLeftWidth(410);
        _controller.SetRightWidth(520);

        var cut = Frame();

        var style = cut.Find("[data-cb-layout]").GetAttribute("style")!;
        Assert.Contains("--cb-left:410px", style);
        Assert.Contains("--cb-right:520px", style);
    }

    [Fact]
    public void CollapsingTheLeftColumnShowsTheRailAndKeepsTheTreeMounted()
    {
        var cut = Frame();

        cut.Find("[data-testid='collapse-left']").Click();

        Assert.NotNull(cut.Find("[data-testid='left-rail']"));
        Assert.Empty(cut.FindAll("[data-testid='splitter-left']"));
        Assert.Contains("cb-hidden", cut.Find("[data-testid='left-column']").ClassList);
        Assert.NotNull(cut.Find("[data-testid='left-column'] .cb-tree, [data-testid='left-column'] .cb-placeholder"));
        Assert.True(_controller.State.LeftCollapsed);
        Assert.StartsWith("44px 0px", GridColumns(cut));
    }

    [Fact]
    public void RailExpandButtonRestoresTheColumn()
    {
        _controller.SetLeftCollapsed(true);
        var cut = Frame();

        cut.Find("[data-testid='rail-expand']").Click();

        Assert.Empty(cut.FindAll("[data-testid='left-rail']"));
        Assert.False(_controller.State.LeftCollapsed);
    }

    [Fact]
    public void RailIconsOpenTheAreaAsOverlayAndTheSecondClickClosesIt()
    {
        _controller.SetLeftCollapsed(true);
        var cut = Frame();

        cut.Find("[data-testid='rail-roots']").Click();

        var column = cut.Find("[data-testid='left-column']");
        Assert.Contains("cb-overlay", column.ClassList);
        Assert.Contains("cb-hidden", cut.Find("[data-testid='section-projects']").ClassList); // only the chosen area
        Assert.DoesNotContain("cb-hidden", cut.Find("[data-testid='section-roots']").ClassList);
        Assert.NotNull(cut.Find("[data-testid='overlay-scrim']"));

        cut.Find("[data-testid='rail-roots']").Click();

        Assert.DoesNotContain("cb-overlay", cut.Find("[data-testid='left-column']").ClassList);
        Assert.Empty(cut.FindAll("[data-testid='overlay-scrim']"));
    }

    [Fact]
    public void SwitchingTheRailAreaShowsTheOtherSection()
    {
        _controller.SetLeftCollapsed(true);
        var cut = Frame();
        cut.Find("[data-testid='rail-roots']").Click();

        cut.Find("[data-testid='rail-projects']").Click();

        Assert.Contains("cb-hidden", cut.Find("[data-testid='section-roots']").ClassList);
        Assert.DoesNotContain("cb-hidden", cut.Find("[data-testid='section-projects']").ClassList);
    }

    [Fact]
    public async Task ScrimClickAndEscapeCloseTheOverlay()
    {
        _controller.SetLeftCollapsed(true);
        var cut = Frame();
        cut.Find("[data-testid='rail-roots']").Click();

        cut.Find("[data-testid='overlay-scrim']").Click();
        Assert.DoesNotContain("cb-overlay", cut.Find("[data-testid='left-column']").ClassList);

        cut.Find("[data-testid='rail-roots']").Click();
        await cut.InvokeAsync(() => cut.Instance.OnEscapeAsync());
        Assert.DoesNotContain("cb-overlay", cut.Find("[data-testid='left-column']").ClassList);
    }

    [Fact]
    public void RailLinksNavigate()
    {
        _controller.SetLeftCollapsed(true);
        var cut = Frame();
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();

        cut.Find("[data-testid='rail-duplicates']").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("/dubletten", nav.Uri)); // location-changing handlers complete asynchronously
        cut.Find("[data-testid='rail-dashboard']").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("/qualitaet", nav.Uri)); // location-changing handlers complete asynchronously
        cut.Find("[data-testid='rail-review']").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("/bildpruefung", nav.Uri)); // location-changing handlers complete asynchronously
    }

    [Fact]
    public void LeftSectionsCollapseIndependentlyAndAreStored()
    {
        var cut = Frame();

        cut.Find("[data-testid='toggle-roots']").Click();

        Assert.True(_controller.State.RootsCollapsed);
        Assert.False(_controller.State.ProjectsCollapsed);
        Assert.Equal("false", cut.Find("[data-testid='toggle-roots']").GetAttribute("aria-expanded"));
        Assert.Equal("true", cut.Find("[data-testid='toggle-projects']").GetAttribute("aria-expanded"));
        Assert.Contains("cb-hidden", cut.Find("[data-testid='section-roots'] > div:last-child").ClassList);

        cut.Find("[data-testid='toggle-roots']").Click();
        Assert.False(_controller.State.RootsCollapsed);
    }

    [Fact]
    public async Task CtrlBTogglesTheLeftColumnAndCtrlShiftBTheRightOne()
    {
        var cut = Frame();
        var keys = cut.FindComponent<KeyboardShortcuts>().Instance;

        await cut.InvokeAsync(() => keys.ExecuteAsync(ShortcutAction.ToggleExplorer));
        Assert.True(_controller.State.LeftCollapsed);
        Assert.NotNull(cut.Find("[data-testid='left-rail']"));

        await cut.InvokeAsync(() => keys.ExecuteAsync(ShortcutAction.ToggleExplorer));
        Assert.False(_controller.State.LeftCollapsed);

        await cut.InvokeAsync(() => keys.ExecuteAsync(ShortcutAction.ToggleEditor));
        Assert.True(_controller.State.RightCollapsed);
        Assert.NotNull(cut.Find("[data-testid='right-rail']"));
        Assert.StartsWith("var(--cb-left) 8px minmax(0,1fr) 0px 44px", GridColumns(cut));
    }

    [Fact]
    public void CollapsedEditorShowsAHintWhenAFileIsSelectedAndDoesNotReopen()
    {
        _controller.SetRightCollapsed(true);
        var cut = Frame();
        Assert.Empty(cut.FindAll("[data-testid='editor-collapsed-hint']"));

        Select(Workspace);
        cut.Render();

        Assert.Contains("Editor ist eingeklappt", cut.Find("[data-testid='editor-collapsed-hint']").TextContent);
        Assert.True(_controller.State.RightCollapsed);

        cut.Find("[data-testid='editor-open']").Click();

        Assert.False(_controller.State.RightCollapsed);
        Assert.Empty(cut.FindAll("[data-testid='editor-collapsed-hint']"));
    }

    [Fact]
    public async Task NarrowViewportCollapsesBothColumnsWithoutChangingTheStoredLayout()
    {
        _controller.SetLeftWidth(333);
        var cut = Frame();

        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(700));

        Assert.NotNull(cut.Find("[data-testid='left-rail']"));
        Assert.NotNull(cut.Find("[data-testid='right-rail']"));
        Assert.False(_controller.State.LeftCollapsed);
        Assert.Equal(333, _controller.State.LeftWidth);

        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(1800));
        Assert.Empty(cut.FindAll("[data-testid='left-rail']"));
        Assert.Contains("--cb-left:333px", cut.Find("[data-cb-layout]").GetAttribute("style"));
    }

    [Fact]
    public async Task NarrowViewportToggleOpensTheOverlayInsteadOfChangingTheStoredFlag()
    {
        var cut = Frame();
        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(700));
        var keys = cut.FindComponent<KeyboardShortcuts>().Instance;

        await cut.InvokeAsync(() => keys.ExecuteAsync(ShortcutAction.ToggleExplorer));

        Assert.Contains("cb-overlay", cut.Find("[data-testid='left-column']").ClassList);
        Assert.False(_controller.State.LeftCollapsed);

        cut.Find("[data-testid='rail-editor']").Click();
        Assert.Contains("cb-overlay", cut.Find("[data-testid='right-column']").ClassList);
        Assert.DoesNotContain("cb-overlay", cut.Find("[data-testid='left-column']").ClassList);
    }

    [Fact]
    public async Task EditorOverlaySpansTheWorkspaceAndHasADragHandle()
    {
        _controller.SetRightWidth(500);
        var cut = Frame();
        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(900));
        Assert.Empty(cut.FindAll("[data-testid='overlay-splitter-right']"));

        cut.Find("[data-testid='rail-editor']").Click();

        var column = cut.Find("[data-testid='right-column']");
        Assert.Contains("cb-overlay", column.ClassList);
        Assert.Contains("cb-overlay-right", column.ClassList);
        Assert.DoesNotContain("cb-col-right", column.ClassList); // a grid column would make the 44px rail the containing block
        Assert.Contains("cb-col-right", cut.Find("[data-testid='right-rail']").ClassList);
        Assert.Contains("--cb-right:500px", cut.Find("[data-cb-layout]").GetAttribute("style")); // stored width, not shrunk

        var bar = cut.Find("[data-testid='overlay-splitter-right']");
        Assert.Equal("Breite von Vorschau und Editor", bar.GetAttribute("aria-label"));
        Assert.Equal("separator", bar.GetAttribute("role"));
        Assert.Equal("500", bar.GetAttribute("aria-valuenow"));
        Assert.Equal(LayoutLimits.RightMin.ToString(System.Globalization.CultureInfo.InvariantCulture), bar.GetAttribute("aria-valuemin"));
        Assert.Equal("836", bar.GetAttribute("aria-valuemax")); // window 900 - 64
        Assert.Contains("cb-overlay-handle-right", bar.ParentElement!.ClassList);
        Assert.Empty(cut.FindAll("[data-testid='overlay-splitter-left']"));
    }

    [Fact]
    public async Task EditorOverlayHandleStoresTheClampedWidth()
    {
        var cut = Frame();
        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(700));
        cut.Find("[data-testid='rail-editor']").Click();
        var handle = cut.FindComponents<Splitter>().Single(s => s.Instance.TestId == "overlay-splitter-right");
        Assert.True(handle.Instance.Invert);
        Assert.Equal(LayoutLimits.RightDefault, handle.Instance.Default);
        Assert.Equal(64, handle.Instance.OverlayMargin);

        await cut.InvokeAsync(() => handle.Instance.OnCommit(450));
        Assert.Equal(450, _controller.State.RightWidth);
        Assert.Contains("cb-overlay", cut.Find("[data-testid='right-column']").ClassList); // still open after the drag

        await cut.InvokeAsync(() => handle.Instance.OnCommit(5000));
        Assert.Equal(700 - 64, _controller.State.RightWidth); // window width minus rail and margin

        await cut.InvokeAsync(() => handle.Instance.OnCommit(10));
        Assert.Equal(LayoutLimits.RightMin, _controller.State.RightWidth);
    }

    [Fact]
    public async Task OverlayHandleNeverGoesBelowTheMinimumOnTinyWindows()
    {
        var cut = Frame();
        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(300));
        cut.Find("[data-testid='rail-editor']").Click();
        var handle = cut.FindComponents<Splitter>().Single(s => s.Instance.TestId == "overlay-splitter-right");

        await cut.InvokeAsync(() => handle.Instance.OnCommit(800));

        Assert.Equal(LayoutLimits.RightMin, _controller.State.RightWidth);
    }

    [Fact]
    public async Task LeftOverlaySpansTheWorkspaceAndItsHandleStoresTheClampedWidth()
    {
        var cut = Frame();
        await cut.InvokeAsync(() => cut.Instance.OnViewportAsync(375));
        cut.Find("[data-testid='rail-projects']").Click();

        var column = cut.Find("[data-testid='left-column']");
        Assert.Contains("cb-overlay-left", column.ClassList);
        Assert.DoesNotContain("cb-col-left", column.ClassList);
        var bar = cut.Find("[data-testid='overlay-splitter-left']");
        Assert.Equal("Breite der Seitenleiste", bar.GetAttribute("aria-label"));
        Assert.Contains("cb-overlay-handle-left", bar.ParentElement!.ClassList);
        var handle = cut.FindComponents<Splitter>().Single(s => s.Instance.TestId == "overlay-splitter-left");
        Assert.False(handle.Instance.Invert);
        Assert.Equal(LayoutLimits.LeftDefault, handle.Instance.Default);

        await cut.InvokeAsync(() => handle.Instance.OnCommit(250));
        Assert.Equal(250, _controller.State.LeftWidth);
        await cut.InvokeAsync(() => handle.Instance.OnCommit(LayoutLimits.LeftMax));
        Assert.Equal(375 - 64, _controller.State.LeftWidth);
        await cut.InvokeAsync(() => handle.Instance.OnCommit(0));
        Assert.Equal(LayoutLimits.LeftMin, _controller.State.LeftWidth);
    }

    [Fact]
    public void OverlayOfAColumnCollapsedInAWideWindowUsesTheColumnLimits()
    {
        _controller.SetRightCollapsed(true);
        var cut = Frame();
        cut.Find("[data-testid='rail-editor']").Click();

        Assert.DoesNotContain("cb-col-right", cut.Find("[data-testid='right-column']").ClassList);
        var handle = cut.FindComponents<Splitter>().Single(s => s.Instance.TestId == "overlay-splitter-right");
        Assert.Equal(LayoutLimits.RightMax, handle.Instance.Max); // unknown viewport: only the column maximum
        Assert.Single(cut.FindComponents<Splitter>(), s => s.Instance.TestId == "splitter-left"); // wide splitters unchanged
        Assert.Empty(cut.FindAll("[data-testid='splitter-right']"));
        Assert.Null(cut.FindComponents<Splitter>().Single(s => s.Instance.TestId == "splitter-left").Instance.OverlayMargin);
    }

    [Fact]
    public void CollapsedColumnsWithoutOverlayKeepTheirColumnClassAndHaveNoHandle()
    {
        _controller.SetRightCollapsed(true);
        _controller.SetLeftCollapsed(true);
        var cut = Frame();

        Assert.Contains("cb-col-right", cut.Find("[data-testid='right-column']").ClassList);
        Assert.Contains("cb-hidden", cut.Find("[data-testid='right-column']").ClassList);
        Assert.Contains("cb-col-left", cut.Find("[data-testid='left-column']").ClassList);
        Assert.Empty(cut.FindAll(".cb-overlay-handle"));
    }

    [Fact]
    public async Task WidthChangesFromTheSplitterAreStoredAndSavedAfterTheDelay()
    {
        var cut = Frame();
        var splitter = cut.FindComponents<Splitter>().First(s => s.Instance.TestId == "splitter-left");

        await cut.InvokeAsync(() => splitter.Instance.OnCommit(420));

        Assert.Equal(420, _controller.State.LeftWidth);
        Assert.Contains("--cb-left:420px", cut.Find("[data-cb-layout]").GetAttribute("style"));
        _time.Advance(LayoutController.DefaultSaveDelay);
        Eventually(() => _store.Received(1).SaveAsync(Arg.Is<LayoutState>(s => s.LeftWidth == 420), null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task ResetFromTheMenuRestoresTheDefaultLayout()
    {
        _controller.SetLeftWidth(450);
        _controller.SetLeftCollapsed(true);
        var frame = Frame();
        var menu = Render<LayoutMenu>();

        var reset = typeof(LayoutMenu).GetMethod("ResetAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        await menu.InvokeAsync(() => (Task)reset.Invoke(menu.Instance, null)!);

        Assert.Equal(LayoutState.Default, _controller.State);
        Assert.Empty(frame.FindAll("[data-testid='left-rail']"));
        await _store.Received(1).ResetAsync(null, Arg.Any<CancellationToken>());
    }

    private static string GridColumns(IRenderedComponent<WorkspaceFrame> cut)
    {
        var style = cut.Find("[data-cb-layout]").GetAttribute("style")!;
        return style[(style.IndexOf("grid-template-columns:", StringComparison.Ordinal) + "grid-template-columns:".Length)..].TrimEnd(';');
    }

    private static void Eventually(Func<Task> assertion)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                assertion().GetAwaiter().GetResult();
                return;
            }
            catch (Exception) when (DateTime.UtcNow < end)
            {
                Thread.Sleep(20);
            }
        }
    }
}
