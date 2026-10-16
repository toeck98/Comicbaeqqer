#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using Bunit;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Components.Projects;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Projects;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class SmartProjectEditModelTests
{
    [Fact]
    public void ConditionRoundTripsThroughTheModel()
    {
        var expression = FilterExpression.And(
            FilterExpression.Condition(FilterField.Series, FilterOperator.Contains, "bat"),
            FilterExpression.Not(FilterExpression.Or(
                FilterExpression.Condition(FilterField.Year, FilterOperator.Between, "1990", "1999"),
                FilterExpression.Condition(FilterField.Genre, FilterOperator.InList, null, null, ["a", "b"]),
                FilterExpression.Condition(FilterField.Contributor, FilterOperator.Is, "Tim Sale", "Penciller"),
                FilterExpression.Condition(FilterField.HasComicInfo, FilterOperator.Is, "false"),
                FilterExpression.Condition(FilterField.Language, FilterOperator.IsEmpty))));
        var back = FilterNodeModel.FromExpression(expression).ToExpression();
        Assert.Equal(expression.ToJson(), back.ToJson());
    }

    [Fact]
    public void FileSizeIsEditedInMegabytes()
    {
        var model = FilterNodeModel.FromExpression(FilterExpression.Condition(FilterField.FileSize, FilterOperator.GreaterThan, "52428800"));
        Assert.Equal("50", model.Value);
        model.Value = "1.5";
        Assert.Equal("1572864", model.ToExpression().Value);

        var between = FilterNodeModel.NewCondition();
        between.SetField(FilterField.FileSize);
        between.SetOperator(FilterOperator.Between);
        between.Value = "1";
        between.Value2 = "2";
        var e = between.ToExpression();
        Assert.Equal(["1048576", "2097152"], new[] { e.Value, e.Value2 });
        Assert.Empty(e.Validate());
    }

    [Fact]
    public void SettingTheFieldKeepsOrResetsTheOperator()
    {
        var model = FilterNodeModel.NewCondition();
        Assert.Equal(FilterOperator.Contains, model.Operator);
        model.SetField(FilterField.Genre);
        Assert.Equal(FilterOperator.Contains, model.Operator);
        model.SetField(FilterField.Year);
        Assert.Equal(FilterOperator.Is, model.Operator);
        model.SetOperator(FilterOperator.GreaterThan);
        model.SetField(FilterField.PageCount);
        Assert.Equal(FilterOperator.GreaterThan, model.Operator);
        model.SetField(FilterField.ReadOnly);
        Assert.Equal(OperandShape.Bool, model.Shape);
        Assert.Equal("true", model.Value);
        Assert.Empty(model.ToExpression().Validate());
    }

    [Theory]
    [InlineData(FilterField.Series, FilterOperator.IsEmpty, OperandShape.None)]
    [InlineData(FilterField.Series, FilterOperator.Contains, OperandShape.Single)]
    [InlineData(FilterField.Year, FilterOperator.Between, OperandShape.Two)]
    [InlineData(FilterField.Genre, FilterOperator.InList, OperandShape.List)]
    [InlineData(FilterField.Contributor, FilterOperator.Is, OperandShape.Credit)]
    [InlineData(FilterField.Contributor, FilterOperator.IsEmpty, OperandShape.None)]
    [InlineData(FilterField.Modified, FilterOperator.InLastDays, OperandShape.Single)]
    public void OperandShapes(FilterField field, FilterOperator op, OperandShape expected)
    {
        var model = FilterNodeModel.NewCondition();
        model.SetField(field);
        model.SetOperator(op);
        Assert.Equal(expected, model.Shape);
    }

    [Fact]
    public void ListValuesAreSplitAtSemicolons()
    {
        var model = FilterNodeModel.NewCondition();
        model.SetField(FilterField.Characters);
        model.SetOperator(FilterOperator.InList);
        model.ValuesText = "Batman; Doe, John ;; Robin";
        Assert.Equal(["Batman", "Doe, John", "Robin"], model.ToExpression().Values);
    }

    [Fact]
    public void ClearingTheOperandWhenTheOperatorNeedsNone()
    {
        var model = FilterNodeModel.NewCondition();
        model.Value = "x";
        model.SetOperator(FilterOperator.IsEmpty);
        var e = model.ToExpression();
        Assert.Null(e.Value);
        Assert.Empty(e.Validate());
    }

    [Fact]
    public void EveryFieldAndOperatorHasAGermanLabel()
    {
        foreach (var field in Enum.GetValues<FilterField>())
        {
            Assert.False(string.IsNullOrWhiteSpace(FilterLabels.Field(field)));
        }

        foreach (var op in Enum.GetValues<FilterOperator>())
        {
            Assert.False(string.IsNullOrWhiteSpace(FilterLabels.Operator(op)));
        }

        Assert.Equal("Serie", FilterLabels.Field(FilterField.Series));
        Assert.Equal("Mitwirkende", FilterLabels.Field(FilterField.Contributor));
        Assert.Equal("enthält", FilterLabels.Operator(FilterOperator.Contains));
        Assert.Equal("in den letzten (Tagen)", FilterLabels.Operator(FilterOperator.InLastDays));
        Assert.DoesNotContain(FilterField.Genre, FilterLabels.SortableFields);
        Assert.Contains(FilterField.Series, FilterLabels.SortableFields);
    }

    [Fact]
    public void EditModelBuildsTheDefinition()
    {
        var model = new SmartProjectEditModel { Name = "X" };
        var c = FilterNodeModel.NewCondition();
        c.Value = "bat";
        model.Root.Children.Add(c);
        model.Scope.Add(new ScopeRowModel { RootName = " Comics ", FolderPath = "\\DC\\Batman\\", Recursive = false });
        model.Scope.Add(new ScopeRowModel { RootName = "" });
        model.Sort.Add(new SortRowModel { Field = FilterField.Year, Descending = true });
        model.GroupBy = FilterField.Publisher;
        var definition = model.ToDefinition();
        Assert.Empty(definition.Validate());
        Assert.Equal(new SmartScopeEntry("Comics", "DC/Batman", false), Assert.Single(definition.Scope));
        Assert.Equal(new SmartSortKey(FilterField.Year, true), Assert.Single(definition.Sort));
        Assert.Equal(FilterField.Publisher, definition.GroupBy);

        var again = SmartProjectEditModel.From("X", null, definition);
        Assert.Equal(definition.ToJson(), again.ToDefinition().ToJson());
    }

    [Fact]
    public void PresetsFillTheEditorAndStayValid()
    {
        foreach (var preset in FilterPresets.All)
        {
            var model = new SmartProjectEditModel();
            model.ApplyPreset(preset);
            Assert.Equal(FilterNodeKind.Group, model.Root.Kind);
            var definition = model.ToDefinition();
            Assert.Empty(definition.Validate());
            Assert.Equal(preset.Filter.ToJson(), FilterNodeModel.FromExpression(preset.Filter).ToExpression().ToJson());
        }
    }

    [Fact]
    public void AnEmptyEditorMatchesEverything()
    {
        Assert.Empty(new SmartProjectEditModel().ToDefinition().Validate());
    }
}

public sealed class SmartProjectComponentTests : ProjectComponentTestBase
{
    private readonly ISmartProjectService _smart = Substitute.For<ISmartProjectService>();

    public SmartProjectComponentTests()
    {
        _smart.Presets.Returns(FilterPresets.All);
        Services.AddSingleton(_smart);
        Services.AddSingleton(_factory);
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Project>());
    }

    private readonly IFileSetFactory _factory = Substitute.For<IFileSetFactory>();
    private bool _providers;

    private void Providers()
    {
        if (!_providers)
        {
            _providers = true;
            Render<MudBlazor.MudPopoverProvider>();
        }
    }

    private static Project SmartProject(string name = "Smart", int hits = 7) =>
        new() { Id = Guid.NewGuid(), Name = name, ItemCount = hits, Kind = ProjectKind.Smart, FilterJson = new SmartProjectDefinition().ToJson() };

    private IRenderedComponent<SmartProjectPage> OpenNew()
    {
        Providers();
        return Track(Render<SmartProjectPage>());
    }

    private async Task<IRenderedComponent<SmartProjectPage>> OpenExistingAsync(Project project, SmartProjectDefinition definition)
    {
        Providers();
        Env.Store.GetProjectAsync(project.Id, Arg.Any<CancellationToken>()).Returns(project);
        _smart.GetDefinitionAsync(project.Id, Arg.Any<CancellationToken>()).Returns(definition);
        var page = Track(Render<SmartProjectPage>(p => p.Add(c => c.ProjectId, project.Id)));
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        return page;
    }

    [Fact]
    public async Task NewProjectStartsWithAnEmptyFilterAndCannotBeSavedWithoutAName()
    {
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        Assert.Equal("Neues intelligentes Projekt", page.Find("[data-testid='smart-title']").TextContent);
        Assert.NotEmpty(page.FindAll("[data-testid='filter-empty']"));
        Assert.True(page.Find("[data-testid='smart-save']").HasAttribute("disabled"));
        Assert.Empty(page.FindAll("[data-testid='smart-convert']"));

        page.Find("[data-testid='smart-name']").Input("Meine Batman-Hefte");
        Assert.False(page.Find("[data-testid='smart-save']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ConditionsCanBeBuiltAndPreviewed()
    {
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='filter-add-condition']").Click();
        Assert.Single(page.FindAll("[data-testid='filter-condition']"));

        page.Find("[data-testid='filter-value']").Input("bat");
        page.Find("[data-testid='filter-add-condition']").Click();
        var second = page.FindAll("[data-testid='filter-condition']")[1];
        second.QuerySelector("[data-testid='filter-field']")!.Change(nameof(FilterField.Year));
        page = Track(page);
        second = page.FindAll("[data-testid='filter-condition']")[1];
        second.QuerySelector("[data-testid='filter-operator']")!.Change(nameof(FilterOperator.Between));
        second = page.FindAll("[data-testid='filter-condition']")[1];
        second.QuerySelector("[data-testid='filter-value']")!.Input("1990");
        second = page.FindAll("[data-testid='filter-condition']")[1];
        second.QuerySelector("[data-testid='filter-value2']")!.Input("1999");

        var hits = new[] { Row("a/x.cbz"), Row("a/y.cbz") };
        SmartProjectDefinition? seen = null;
        _smart.PreviewAsync(Arg.Do<SmartProjectDefinition>(d => seen = d), Arg.Any<CancellationToken>())
            .Returns(new SmartProjectResult(hits, [], 3));
        page.Find("[data-testid='smart-preview-run']").Click();

        await Eventually(() => Assert.Equal("2 Treffer", page.Find("[data-testid='smart-hit-count']").TextContent));
        Assert.Contains("3 Dateien werden noch neu indiziert", page.Find("[data-testid='smart-pending']").TextContent, StringComparison.Ordinal);
        Assert.Equal(2, page.FindAll("[data-testid='smart-hits'] li").Count);

        Assert.NotNull(seen);
        Assert.Equal(FilterNodeKind.Group, seen.Filter.Kind);
        Assert.Equal(2, seen.Filter.Children.Count);
        Assert.Equal(FilterField.Series, seen.Filter.Children[0].Field);
        Assert.Equal("bat", seen.Filter.Children[0].Value);
        Assert.Equal(FilterOperator.Between, seen.Filter.Children[1].Operator);
        Assert.Equal(["1990", "1999"], [seen.Filter.Children[1].Value, seen.Filter.Children[1].Value2]);
    }

    private static IndexEntry Row(string path) => new() { Location = new FileLocation("Comics", path), Version = new FileVersion(1, DateTime.UtcNow) };

    [Fact]
    public async Task InvalidFilterShowsErrorsAndBlocksSaveAndPreview()
    {
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='smart-name']").Input("X");
        page.Find("[data-testid='filter-add-condition']").Click();
        Assert.NotEmpty(page.FindAll("[data-testid='smart-errors']"));
        Assert.True(page.Find("[data-testid='smart-save']").HasAttribute("disabled"));
        Assert.True(page.Find("[data-testid='smart-preview-run']").HasAttribute("disabled"));

        page.Find("[data-testid='filter-operator']").Change(nameof(FilterOperator.Regex));
        page.Find("[data-testid='filter-value']").Input("([");
        Assert.Contains("regular expression", page.Find("[data-testid='smart-errors']").TextContent, StringComparison.Ordinal);

        page.Find("[data-testid='filter-value']").Input("^bat");
        Assert.Empty(page.FindAll("[data-testid='smart-errors']"));
        Assert.False(page.Find("[data-testid='smart-save']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task PresetFillsTheFilterAndTheName()
    {
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='smart-preset']").Change("no-year");
        Assert.NotEmpty(page.FindAll("[data-testid='filter-condition']"));
        Assert.Equal("Ohne Jahr", page.Find("[data-testid='smart-name']").GetAttribute("value"));
        Assert.Empty(page.FindAll("[data-testid='smart-errors']"));
    }

    [Fact]
    public async Task NestedGroupsCanBeAddedAndRemoved()
    {
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='filter-add-group']").Click();
        Assert.Equal(2, page.FindAll("[data-testid='filter-group']").Count);
        Assert.Equal("1", page.FindAll("[data-testid='filter-group']")[1].GetAttribute("data-depth"));
        page.FindAll("[data-testid='filter-add-condition']")[1].Click();
        Assert.Single(page.FindAll("[data-testid='filter-condition']"));
        page.FindAll("[data-testid='filter-mode']")[1].Change(nameof(FilterGroupMode.Or));
        page.FindAll("[data-testid='filter-remove']")[0].Click(); // the nested group's remove button
        Assert.Single(page.FindAll("[data-testid='filter-group']"));
        Assert.Empty(page.FindAll("[data-testid='filter-condition']"));
    }

    [Fact]
    public async Task ScopeAndSortRowsAreEditable()
    {
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='smart-scope-add']").Click();
        Assert.Equal("Comics", page.Find("[data-testid='smart-scope-root']").GetAttribute("value") ?? "Comics");
        page.Find("[data-testid='smart-scope-folder']").Input("DC/Batman");
        page.Find("[data-testid='smart-scope-recursive']").Change(false);
        page.Find("[data-testid='smart-sort-add']").Click();
        page.Find("[data-testid='smart-sort-field']").Change(nameof(FilterField.Year));
        page.Find("[data-testid='smart-sort-desc']").Change(true);
        page.Find("[data-testid='smart-group']").Change(nameof(FilterField.Publisher));
        page.Find("[data-testid='smart-name']").Input("N");

        _smart.CreateSmartAsync(default!, default, default, default, default!, default).ReturnsForAnyArgs(SmartProject("N"));
        page.Find("[data-testid='smart-save']").Click();
        await Eventually(() => _smart.ReceivedWithAnyArgs(1).CreateSmartAsync(default!, default, default, default, default!, default));
        var call = _smart.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(ISmartProjectService.CreateSmartAsync));
        var definition = (SmartProjectDefinition)call.GetArguments()[4]!;
        Assert.Equal(new SmartScopeEntry("Comics", "DC/Batman", false), Assert.Single(definition.Scope));
        Assert.Equal(new SmartSortKey(FilterField.Year, true), Assert.Single(definition.Sort));
        Assert.Equal(FilterField.Publisher, definition.GroupBy);

        page.Find("[data-testid='smart-scope-remove']").Click();
        page.Find("[data-testid='smart-sort-remove']").Click();
        Assert.Empty(page.FindAll("[data-testid='smart-scope-row']"));
        Assert.Empty(page.FindAll("[data-testid='smart-sort-row']"));
    }

    [Fact]
    public async Task SavingANewProjectCreatesItAndOpensIt()
    {
        User.GetProjectOwnerAsync().Returns("tim");
        var created = SmartProject("Neu");
        _smart.CreateSmartAsync(default!, default, default, default, default!, default).ReturnsForAnyArgs(created);
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='smart-name']").Input("  Neu ");
        page.Find("[data-testid='smart-description']").Input("Beschreibung");
        page.Find("[data-testid='filter-add-condition']").Click();
        page.Find("[data-testid='filter-value']").Input("bat");

        page.Find("[data-testid='smart-save']").Click();

        await Eventually(() => _smart.Received(1).CreateSmartAsync("Neu", "Beschreibung", "tim", false, Arg.Is<SmartProjectDefinition>(d => d.Filter.Children.Count == 1), Arg.Any<CancellationToken>()));
        await Eventually(() => Assert.EndsWith("/projekt/" + created.Id, Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaveFailureShowsAnError()
    {
        _smart.CreateSmartAsync(default!, default, default, default, default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("kaputt"));
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='smart-name']").Input("Neu");
        page.Find("[data-testid='smart-save']").Click();
        await Eventually(() => Ui.Received(1).ShowErrorAsync("Intelligentes Projekt", Arg.Is<string>(m => m.Contains("kaputt")), Arg.Any<string?>()));
    }

    [Fact]
    public async Task EditingLoadsTheDefinitionAndSavesNameAndFilter()
    {
        var project = SmartProject("Alt");
        var definition = new SmartProjectDefinition { Filter = FilterExpression.And(FilterExpression.Condition(FilterField.Publisher, FilterOperator.Is, "Marvel")), Scope = [new SmartScopeEntry("Comics", "Marvel", true)] };
        _smart.UpdateDefinitionAsync(project.Id, Arg.Any<SmartProjectDefinition>(), Arg.Any<CancellationToken>()).Returns(project);
        var page = await OpenExistingAsync(project, definition);

        Assert.Equal("Intelligentes Projekt bearbeiten", page.Find("[data-testid='smart-title']").TextContent);
        Assert.Equal("Alt", page.Find("[data-testid='smart-name']").GetAttribute("value"));
        Assert.Equal("Marvel", page.Find("[data-testid='filter-value']").GetAttribute("value"));
        Assert.Equal("Marvel", page.Find("[data-testid='smart-scope-folder']").GetAttribute("value"));
        Assert.NotEmpty(page.FindAll("[data-testid='smart-convert']"));

        page.Find("[data-testid='smart-name']").Input("Neu benannt");
        page.Find("[data-testid='filter-value']").Input("DC");
        page.Find("[data-testid='smart-save']").Click();

        await Eventually(() => { _ = Env.Store.Received(1).UpdateAsync(project.Id, "Neu benannt", null, Arg.Any<bool>(), Arg.Any<CancellationToken>()); });
        await Eventually(() => _smart.Received(1).UpdateDefinitionAsync(project.Id, Arg.Is<SmartProjectDefinition>(d => d.Filter.Children[0].Value == "DC"), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public async Task UnknownOrManualProjectShowsNotFound()
    {
        var id = Guid.NewGuid();
        Env.Store.GetProjectAsync(id, Arg.Any<CancellationToken>()).Returns(new Project { Id = id, Name = "Manuell" });
        Providers();
        var page = Track(Render<SmartProjectPage>(p => p.Add(c => c.ProjectId, id)));
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-notfound']")));
    }

    [Fact]
    public async Task ConvertAsksForConfirmationThenConverts()
    {
        var project = SmartProject();
        _smart.ConvertToManualAsync(project.Id, Arg.Any<CancellationToken>()).Returns(project with { Kind = ProjectKind.Manual });
        var page = await OpenExistingAsync(project, new SmartProjectDefinition());

        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        page.Find("[data-testid='smart-convert']").Click();
        await Eventually(() => Ui.ReceivedWithAnyArgs(1).ConfirmAsync(default!, default!, default!, default!, default));
        await _smart.DidNotReceiveWithAnyArgs().ConvertToManualAsync(default, default);

        Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        page.Find("[data-testid='smart-convert']").Click();
        await Eventually(() => _smart.Received(1).ConvertToManualAsync(project.Id, Arg.Any<CancellationToken>()));
        await Eventually(() => Assert.EndsWith("/projekt/" + project.Id, Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreviewFailureIsShown()
    {
        _smart.PreviewAsync(default!, default).ThrowsAsyncForAnyArgs(new IOException("gesperrt"));
        var page = OpenNew();
        await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='smart-editor']")));
        page.Find("[data-testid='smart-preview-run']").Click();
        await Eventually(() => Assert.Contains("gesperrt", page.Find("[data-testid='smart-preview-error']").TextContent, StringComparison.Ordinal));
    }

    // ---- projects panel ----

    [Fact]
    public async Task PanelShowsSmartProjectsWithHitCountAndFilterButton()
    {
        var smart = SmartProject("Ohne Jahr", 42);
        Env.Store.GetProjectsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([smart, new Project { Id = Guid.NewGuid(), Name = "Normal", ItemCount = 3 }]);
        var panel = RenderWithProviders<ProjectsPanel>();

        await Eventually(() => Assert.Equal(2, panel.FindAll("[data-testid='project-row']").Count));
        var rows = panel.FindAll("[data-testid='project-row']");
        var smartRow = rows.Single(r => r.TextContent.Contains("Ohne Jahr", StringComparison.Ordinal));
        var normalRow = rows.Single(r => r.TextContent.Contains("Normal", StringComparison.Ordinal));
        Assert.Equal("42", smartRow.QuerySelector("[data-testid='project-count']")!.TextContent.Trim());
        Assert.Equal("Treffer", smartRow.QuerySelector("[data-testid='project-count']")!.GetAttribute("title"));
        Assert.NotNull(smartRow.QuerySelector("[data-testid='project-smart-badge']"));
        Assert.NotNull(smartRow.QuerySelector("[data-testid='project-edit-filter']"));
        Assert.Null(normalRow.QuerySelector("[data-testid='project-smart-badge']"));
        Assert.Null(normalRow.QuerySelector("[data-testid='project-edit-filter']"));

        smartRow.QuerySelector("[data-testid='project-edit-filter']")!.Click();
        Assert.EndsWith("/intelligentes-projekt/" + smart.Id, Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PanelNewSmartProjectButtonOpensTheEditor()
    {
        var panel = RenderWithProviders<ProjectsPanel>();
        await Eventually(() => Assert.NotEmpty(panel.FindAll("[data-testid='project-new-smart']")));
        panel.Find("[data-testid='project-new-smart']").Click();
        Assert.EndsWith("/intelligentes-projekt/neu", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    // ---- project page of a smart project ----

    [Fact]
    public async Task SmartProjectPageOffersFilterEditingAndConversionInsteadOfRemoval()
    {
        var a = Env.Touch("Comics", "a.cbz");
        Providers();
        ProjectFileSet? set = null;
        _factory.CreateProjectSet(Arg.Any<Guid>()).Returns(_ => set = Env.CreateSet());
        var items = new[] { Env.Item(a, 0) };
        Env.Store.GetItemsAsync(Env.ProjectId, Arg.Any<CancellationToken>()).Returns(items);
        Env.Index.GetAsync(Arg.Any<IReadOnlyCollection<(FileLocation, FileVersion)>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<FileLocation, IndexEntry>(FileLocation.Comparer));
        Env.Store.GetProjectAsync(Env.ProjectId, Arg.Any<CancellationToken>()).Returns(Env.Project("Smart", 1) with { Kind = ProjectKind.Smart });
        var page = Track(Render<ProjectPage>(p => p.Add(c => c.ProjectId, Env.ProjectId)));

        try
        {
            await Eventually(() => Assert.NotEmpty(page.FindAll("[data-testid='project-edit-filter']")));
            Assert.NotEmpty(page.FindAll("[data-testid='project-convert']"));
            Assert.Empty(page.FindAll("[data-testid='project-remove']"));
            Assert.NotEmpty(page.FindAll("[data-testid='project-smart-hint']"));

            // The page may re-render between lookup and click (background refresh); retry until the click lands.
            var nav = Services.GetRequiredService<NavigationManager>();
            var target = "/intelligentes-projekt/" + Env.ProjectId;
            for (var attempt = 0; attempt < 20 && !nav.Uri.EndsWith(target, StringComparison.Ordinal); attempt++)
            {
                try
                {
                    await page.Find("[data-testid='project-edit-filter']").ClickAsync(new());
                }
                catch (Exception ex) when (ex is ArgumentException or Bunit.Rendering.UnknownEventHandlerIdException)
                {
                    // re-rendered; look up again
                }

                await Task.Delay(50);
            }

            Assert.EndsWith(target, nav.Uri, StringComparison.Ordinal);

            _smart.ConvertToManualAsync(Env.ProjectId, Arg.Any<CancellationToken>()).Returns(Env.Project("Smart", 1));
            Ui.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
            page.Find("[data-testid='project-convert']").Click();
            await Eventually(() => _smart.Received(1).ConvertToManualAsync(Env.ProjectId, Arg.Any<CancellationToken>()));
        }
        finally
        {
            if (set is not null)
            {
                await set.DisposeAsync();
            }
        }
    }
}
