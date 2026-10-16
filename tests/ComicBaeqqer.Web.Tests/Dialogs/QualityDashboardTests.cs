#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Projects;
using ComicBaeqqer.Web.Services.Projects;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class QualityDashboardLogicTests : IDisposable
{
    private readonly ProjectTestEnv _env = new();
    private readonly ISmartProjectEvaluator _evaluator = Substitute.For<ISmartProjectEvaluator>();
    private readonly IMetadataIndex _index = Substitute.For<IMetadataIndex>();
    private readonly IProjectStore _store = Substitute.For<IProjectStore>();
    private readonly ISmartProjectService _smart = Substitute.For<ISmartProjectService>();
    private readonly QualityDashboard _dashboard;

    public QualityDashboardLogicTests()
    {
        _dashboard = new QualityDashboard(_evaluator, _index, _env.Policy, _store, _smart);
        _index.CountCoverageAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns((0, 0));
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), Arg.Any<IReadOnlyDictionary<FileLocation, string>?>(), Arg.Any<CancellationToken>())
            .Returns(new SmartProjectResult([], [], 0));
    }

    public void Dispose() => _env.Dispose();

    private static IndexEntry Entry(string path, bool hasTags = true, string? error = null, string? series = "S", string? language = "en", bool cover = true, string root = "Comics") => new()
    {
        Location = new FileLocation(root, path),
        Version = new FileVersion(1000, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        HasTags = hasTags,
        ReadError = error,
        Series = series,
        Issue = "1",
        IssueNumber = 1,
        Year = 2000,
        Publisher = "P",
        Language = language,
        HasFrontCover = cover,
        PageCount = 20,
        SourceIssueId = "1",
    };

    [Fact]
    public void ChecksAreAllQualityPresetsFromSection74()
    {
        Assert.Equal(13, QualityDashboard.Checks.Count);
        Assert.All(new[] { "no-comicinfo", "no-series", "no-number", "no-year", "no-publisher", "no-source-id", "extension-mismatch", "unreadable", "password-protected", "read-only", "suspicious-page-count", "no-front-cover", "no-language" },
            id => Assert.NotNull(FilterPresets.Find(id)));
    }

    [Fact]
    public async Task CountScopeReportsCountsPercentAndIndexedText()
    {
        _evaluator.CountAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(ci =>
        {
            var definition = ci.Arg<SmartProjectDefinition>();
            return definition.Filter.Children.Count == 0 && definition.Filter.Kind == FilterNodeKind.Group ? 200 : 50;
        });
        _index.CountCoverageAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns((40, 0));
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult([], [], 10));

        var report = await _dashboard.ComputeAsync(QualityScope.Everything, null, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(13, report.Tiles.Count);
        Assert.All(report.Tiles, t =>
        {
            Assert.Equal(50, t.Count);
            Assert.Equal(25.0, t.Percent);
        });
        Assert.Equal(200, report.Indexed);
        Assert.Equal(50, report.NotIndexed);
        Assert.Equal("200 von 250 Dateien indiziert", report.IndexedText);
        Assert.True(report.Incomplete);
    }

    [Fact]
    public async Task OnlyEnabledChecksAreComputed()
    {
        _evaluator.CountAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(4);
        var report = await _dashboard.ComputeAsync(QualityScope.Everything, ["no-series", "NO-YEAR"], Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(["no-series", "no-year"], report.Tiles.Select(t => t.Check.Id));

        var none = await _dashboard.ComputeAsync(QualityScope.Everything, [], Xunit.TestContext.Current.CancellationToken);
        Assert.Empty(none.Tiles);
    }

    [Fact]
    public async Task EmptyIndexHasZeroPercentWithoutDividingByZero()
    {
        _evaluator.CountAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(0);
        var report = await _dashboard.ComputeAsync(QualityScope.Everything, null, Xunit.TestContext.Current.CancellationToken);
        Assert.All(report.Tiles, t => Assert.Equal(0, t.Percent));
        Assert.Equal("0 von 0 Dateien indiziert", report.IndexedText);
        Assert.False(report.Incomplete);
    }

    [Fact]
    public async Task FolderScopeIsPassedAsRecursiveScopeEntryAndCoverageOfThatShare()
    {
        _evaluator.CountAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(1);
        await _dashboard.ComputeAsync(new QualityScope(QualityScopeKind.Folder, "Comics", "/DC/Batman/"), ["no-series"], Xunit.TestContext.Current.CancellationToken);

        await _evaluator.Received().CountAsync(
            Arg.Is<SmartProjectDefinition>(d => d.Scope.Count == 1 && d.Scope[0] == new SmartScopeEntry("Comics", "DC/Batman", true)),
            null,
            Arg.Any<CancellationToken>());
        await _index.Received().CountCoverageAsync(Arg.Is<IReadOnlyCollection<string>>(r => r.Count == 1 && r.First() == "Comics"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SelectionScopeEvaluatesChecksOverTheSelectedFilesOnly()
    {
        var a = Entry("a.cbz", hasTags: false, series: null, language: null, cover: false);
        var b = Entry("sub/b.cbz");
        var c = Entry("other.cbz", hasTags: false); // not selected
        var bad = Entry("bad.cbz", error: "Cannot read file: broken");
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult([a, b, c, bad], [], 0));
        var scope = new QualityScope(QualityScopeKind.Selection, Files: [a.Location, b.Location, bad.Location, new FileLocation("Comics", "missing.cbz")]);

        var report = await _dashboard.ComputeAsync(scope, ["no-comicinfo", "no-series", "no-language", "unreadable", "no-front-cover"], Xunit.TestContext.Current.CancellationToken);

        var counts = report.Tiles.ToDictionary(t => t.Check.Id, t => t.Count);
        Assert.Equal(1, counts["no-comicinfo"]);
        Assert.Equal(1, counts["no-series"]);
        Assert.Equal(1, counts["no-language"]);
        Assert.Equal(1, counts["unreadable"]);
        Assert.Equal(0, counts["no-front-cover"]); // "a" has no ComicInfo, so it is not reported twice
        Assert.Equal(3, report.Indexed);
        Assert.Equal(1, report.NotIndexed); // missing.cbz is not indexed
        Assert.Equal("3 von 4 Dateien indiziert", report.IndexedText);
        await _evaluator.Received().EvaluateAsync(
            Arg.Is<SmartProjectDefinition>(d => d.Scope.All(s => !s.Recursive)),
            null,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProjectScopeUsesTheProjectFilesAndIgnoresPlaceholders()
    {
        var id = Guid.NewGuid();
        var a = Entry("a.cbz", hasTags: false);
        _store.GetItemsAsync(id, Arg.Any<CancellationToken>()).Returns(
        [
            new ProjectItem { ItemId = Guid.NewGuid(), ProjectId = id, Location = a.Location },
            new ProjectItem { ItemId = Guid.NewGuid(), ProjectId = id, Placeholder = new ProjectPlaceholder("S", "1", null, null, []) },
        ]);
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult([a, Entry("zzz.cbz")], [], 0));

        var report = await _dashboard.ComputeAsync(new QualityScope(QualityScopeKind.Project, ProjectId: id), ["no-comicinfo"], Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(1, report.Tiles[0].Count);
        Assert.Equal(100.0, report.Tiles[0].Percent);
        Assert.Equal(1, report.Indexed);
        Assert.Equal(0, report.NotIndexed);
    }

    [Fact]
    public async Task EmptySelectionNeverQueriesTheIndex()
    {
        var report = await _dashboard.ComputeAsync(new QualityScope(QualityScopeKind.Selection, Files: []), null, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(0, report.TotalFiles);
        Assert.All(report.Tiles, t => Assert.Equal(0, t.Count));
        await _evaluator.DidNotReceive().EvaluateAsync(Arg.Any<SmartProjectDefinition>(), Arg.Any<IReadOnlyDictionary<FileLocation, string>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetHitsUsesTheCheckFilter()
    {
        var hit = Entry("x.cbz", hasTags: false);
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult([hit], [], 0));
        var hits = await _dashboard.GetHitsAsync(QualityScope.Everything, "no-comicinfo", Xunit.TestContext.Current.CancellationToken);
        Assert.Single(hits);
        await _evaluator.Received().EvaluateAsync(
            Arg.Is<SmartProjectDefinition>(d => d.Filter.ToJson() == FilterPresets.Find("no-comicinfo")!.Filter.ToJson()),
            null,
            Arg.Any<CancellationToken>());
        await Assert.ThrowsAsync<ArgumentException>(() => _dashboard.GetHitsAsync(QualityScope.Everything, "nope", Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ProblemProjectHoldsTheHitsOfAllEnabledChecksAndIsNullWithoutProblems()
    {
        var project = new Project { Id = Guid.NewGuid(), Name = "P" };
        _store.CreateAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(project);
        var a = Entry("a.cbz");
        var b = Entry("b.cbz");
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult([a, b], [], 0));

        var created = await _dashboard.CreateProjectAsync(QualityScope.Everything, ["no-series", "no-year"], " Probleme ", "tim", Xunit.TestContext.Current.CancellationToken);

        Assert.Same(project, created);
        await _store.Received().AddFilesAsync(project.Id, Arg.Is<IReadOnlyList<FileLocation>>(l => l.Count == 2 && l[0] == a.Location), Arg.Any<CancellationToken>());
        // The query is the OR of the enabled checks.
        await _evaluator.Received().EvaluateAsync(
            Arg.Is<SmartProjectDefinition>(d => d.Filter.Mode == FilterGroupMode.Or && d.Filter.Children.Count == 2),
            null,
            Arg.Any<CancellationToken>());

        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult([], [], 0));
        _store.ClearReceivedCalls();
        Assert.Null(await _dashboard.CreateProjectAsync(QualityScope.Everything, null, "Leer", null, Xunit.TestContext.Current.CancellationToken));
        await _store.DidNotReceive().CreateAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoEnabledCheckMeansNoProblemFiles()
    {
        var hits = await _dashboard.GetProblemFilesAsync(QualityScope.Everything, [], Xunit.TestContext.Current.CancellationToken);
        Assert.Empty(hits);
        await _evaluator.Received().EvaluateAsync(
            Arg.Is<SmartProjectDefinition>(d => d.Filter.Kind == FilterNodeKind.Condition && d.Filter.Field == FilterField.FileSize),
            null,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SmartProjectIsOnlyOfferedForExpressibleScopes()
    {
        var project = new Project { Id = Guid.NewGuid(), Name = "Ohne Serie" };
        _smart.CreateSmartAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<SmartProjectDefinition>(), Arg.Any<CancellationToken>()).Returns(project);

        var created = await _dashboard.CreateSmartProjectForCheckAsync(new QualityScope(QualityScopeKind.Folder, "Comics", "DC"), "no-series", null, Xunit.TestContext.Current.CancellationToken);
        Assert.Same(project, created);
        await _smart.Received().CreateSmartAsync(
            Arg.Is<string>(n => n == "Ohne Serie"),
            Arg.Any<string?>(),
            Arg.Is<string?>(o => o == null),
            Arg.Any<bool>(),
            Arg.Is<SmartProjectDefinition>(d => d.Scope.Count == 1 && d.Scope[0].FolderPath == "DC"),
            Arg.Any<CancellationToken>());
        Assert.Null(await _dashboard.CreateSmartProjectForCheckAsync(new QualityScope(QualityScopeKind.Selection, Files: []), "no-series", null, Xunit.TestContext.Current.CancellationToken));
    }
}

public sealed class QualityDashboardPageTests : ProjectComponentTestBase
{
    private readonly ISmartProjectEvaluator _evaluator = Substitute.For<ISmartProjectEvaluator>();
    private readonly IMetadataIndex _index = Substitute.For<IMetadataIndex>();

    public QualityDashboardPageTests()
    {
        Services.AddSingleton(_evaluator);
        Services.AddSingleton(_index);
        Services.AddSingleton(Substitute.For<ISmartProjectService>());
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Project>());
        _index.CountCoverageAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns((5, 0));
        _evaluator.CountAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(ci =>
            ci.Arg<SmartProjectDefinition>().Filter.ToJson() == FilterPresets.Find("no-series")!.Filter.ToJson() ? 3 : ci.Arg<SmartProjectDefinition>().Filter.Children.Count == 0 ? 10 : 0);
        _evaluator.EvaluateAsync(Arg.Any<SmartProjectDefinition>(), null, Arg.Any<CancellationToken>()).Returns(new SmartProjectResult(
            [new IndexEntry { Location = new FileLocation("Comics", "DC/a.cbz"), Version = new FileVersion(1, DateTime.UtcNow) }], [], 0));
    }

    private async Task<IRenderedComponent<QualityDashboardPage>> OpenAsync()
    {
        Render<MudBlazor.MudPopoverProvider>();
        var page = Track(Render<QualityDashboardPage>());
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='quality-tile-no-series']")));
        return page;
    }

    [Fact]
    public async Task ShowsTilesCountsAndIndexedLine()
    {
        var page = await OpenAsync();
        Assert.Equal(13, page.FindAll("[data-testid^='quality-tile-']").Count);
        Assert.Equal("3", page.Find("[data-testid='quality-count-no-series']").TextContent);
        Assert.Contains("10 von 15 Dateien indiziert", page.Find("[data-testid='quality-indexed']").TextContent);
        Assert.Contains("Indizierung läuft", page.Find("[data-testid='quality-indexed']").TextContent);
    }

    [Fact]
    public async Task SwitchingACheckOffRemovesItsTile()
    {
        var page = await OpenAsync();
        page.Find("[data-testid='quality-toggle-no-series']").Change(false);
        Assert.Empty(page.FindAll("[data-testid='quality-tile-no-series']"));
        Assert.Equal(12, page.FindAll("[data-testid^='quality-tile-']").Count);

        page.Find("[data-testid='quality-toggle-no-series']").Change(true);
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='quality-tile-no-series']")));
    }

    [Fact]
    public async Task ClickingATileListsTheAffectedFilesWithExplorerLinks()
    {
        var page = await OpenAsync();
        page.Find("[data-testid='quality-tile-no-series']").Click();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='quality-hit']")));
        var link = page.Find("[data-testid='quality-hit']");
        Assert.Equal("/explorer/Comics/DC", link.GetAttribute("href"));
        Assert.Contains("DC/a.cbz", link.TextContent);
        Assert.NotEmpty(page.FindAll("[data-testid='quality-create-smart']"));
    }

    [Fact]
    public async Task CreatingTheProblemProjectNavigatesToIt()
    {
        var project = new Project { Id = Guid.NewGuid(), Name = "Q" };
        Env.Store.CreateAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(project);
        var page = await OpenAsync();
        page.Find("[data-testid='quality-create-project']").Click();
        await Eventually(() => Assert.EndsWith("/projekt/" + project.Id, Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri));
        await Env.Store.Received().AddFilesAsync(project.Id, Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>());
    }
}
