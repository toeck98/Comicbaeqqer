using Bunit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Web.Components.Projects;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

// Plan 07 7.3: gap report page (German UI).
public sealed class GapReportPageTests : ProjectComponentTestBase
{
    private readonly IGapReportService _gaps = Substitute.For<IGapReportService>();

    public GapReportPageTests()
    {
        Services.AddSingleton(_gaps);
        _gaps.ExportText(Arg.Any<GapReport>()).Returns("Batman (1 missing): #2\n");
    }

    private static GapReport Report(bool complete = false) => new(
        [
            new GapSeries
            {
                VolumeId = "10",
                Name = "Batman",
                Known = 3,
                Owned = 2,
                MissingIssues = complete ? [] : [new GapIssue("2", "Second", "2020-05", "92")],
                Status = complete ? GapSeriesStatus.MarkedComplete : GapSeriesStatus.Gaps,
                MarkedComplete = complete,
            },
        ],
        [new GapUnassignedFile(new FileLocation("Comics", "DC/loose.cbz"), "Loose", "4", 1999)]);

    private IRenderedComponent<GapReportPage> Open()
    {
        Render<MudBlazor.MudPopoverProvider>();
        _gaps.BuildAsync(Arg.Any<GapReportRequest>(), Arg.Any<IProgress<GapProgress>?>(), Arg.Any<CancellationToken>()).Returns(Report());
        return Track(Render<GapReportPage>());
    }

    [Fact]
    public async Task RunShowsCountsStatusAndUnassignedFiles()
    {
        var page = Open();
        page.Find("[data-testid='gaps-run']").Click();

        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='gaps-row-10']")));
        Assert.Contains("1 Serien, 1 fehlende Hefte, 1 nicht zuordenbare Dateien", page.Find("[data-testid='gaps-summary']").TextContent);
        Assert.Equal("1", page.Find("[data-testid='gaps-missing-10']").TextContent);
        Assert.Contains("lückenhaft", page.Find("[data-testid='gaps-row-10']").TextContent);
        Assert.Contains("DC/loose.cbz", page.Find("[data-testid='gaps-unassigned-file']").TextContent);
    }

    [Fact]
    public async Task IgnoringAnIssueStoresItAndRebuildsFromTheCache()
    {
        var page = Open();
        page.Find("[data-testid='gaps-refresh']").Change(true);
        page.Find("[data-testid='gaps-run']").Click();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='gaps-row-10']")));
        _ = _gaps.Received(1).BuildAsync(Arg.Is<GapReportRequest>(r => r.RefreshFromSource), Arg.Any<IProgress<GapProgress>?>(), Arg.Any<CancellationToken>());

        page.Find("[data-testid='gaps-row-10'] button.cb-gaps-link").Click();
        page.Find("[data-testid='gaps-ignore-10-2']").Click();

        await Eventually(() =>
        {
            _gaps.Received(1).SetIssueIgnoredAsync("comicvine", "10", "2", true, Arg.Any<CancellationToken>());
            _ = _gaps.Received(1).BuildAsync(Arg.Is<GapReportRequest>(r => !r.RefreshFromSource), Arg.Any<IProgress<GapProgress>?>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task MarkingASeriesCompleteCallsTheService()
    {
        var page = Open();
        page.Find("[data-testid='gaps-run']").Click();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='gaps-row-10']")));

        page.Find("[data-testid='gaps-complete-10']").Click();

        await Eventually(() => _gaps.Received(1).SetSeriesCompleteAsync("comicvine", "10", true, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task CreatingTheProjectNavigatesToIt()
    {
        var project = new Project { Id = Guid.NewGuid(), Name = "Lücken" };
        _gaps.CreateProjectAsync(Arg.Any<GapReport>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(project);
        var page = Open();
        page.Find("[data-testid='gaps-run']").Click();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='gaps-row-10']")));

        page.Find("[data-testid='gaps-create-project']").Click();

        await Eventually(() => Assert.EndsWith("/projekt/" + project.Id, Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri));
    }

    [Fact]
    public async Task ShowsTextExportAndEnforcesVolumeInput()
    {
        var page = Open();
        page.Find("[data-testid='gaps-scope-kind']").Change("volumes");
        page.Find("[data-testid='gaps-run']").Click();
        Assert.Contains("mindestens eine Volume-ID", page.Find("[data-testid='gaps-error']").TextContent);

        page.Find("[data-testid='gaps-scope-volumes']").Input("4050-10, 11");
        page.Find("[data-testid='gaps-run']").Click();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='gaps-row-10']")));
        _ = _gaps.Received(1).BuildAsync(Arg.Is<GapReportRequest>(r => r.VolumeIds!.SequenceEqual(new[] { "4050-10", "11" })), Arg.Any<IProgress<GapProgress>?>(), Arg.Any<CancellationToken>());

        page.Find("[data-testid='gaps-export-text']").Click();
        Assert.Contains("Batman (1 missing): #2", page.Find("[data-testid='gaps-text']").TextContent);
    }

    [Fact]
    public async Task ProjectScopeOffersTheManualProjectsAndPassesTheSelection()
    {
        var manual = Proj("Mein Projekt");
        var smart = new Project { Id = Guid.NewGuid(), Name = "Schlau", Kind = ProjectKind.Smart };
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([manual, smart]);
        var page = Open();
        page.Find("[data-testid='gaps-scope-kind']").Change("project");

        var options = page.FindAll("[data-testid='gaps-scope-project'] option");
        Assert.Equal(["Mein Projekt"], options.Select(o => o.TextContent));
        page.Find("[data-testid='gaps-run']").Click();

        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='gaps-row-10']")));
        _ = _gaps.Received(1).BuildAsync(Arg.Is<GapReportRequest>(r => r.ProjectId == manual.Id), Arg.Any<IProgress<GapProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ProjectScopeWithoutProjectsShowsAHintAndDoesNotRun()
    {
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([]);
        var page = Open();
        page.Find("[data-testid='gaps-scope-kind']").Change("project");

        Assert.Contains("Keine Projekte", page.Find("[data-testid='gaps-scope-project-empty']").TextContent);
        page.Find("[data-testid='gaps-run']").Click();
        Assert.Contains("Projekt auswählen", page.Find("[data-testid='gaps-error']").TextContent);
    }
}
