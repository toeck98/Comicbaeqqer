using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Tests.Data;

/// <summary>Smart projects in the project store: creation, items, guards, status, conversion, duplication, refresh (plan 07 section 7.5).</summary>
public sealed class SmartProjectStoreTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private readonly SmartProjectEvaluator _evaluator;
    private readonly ProjectStore _store;

    public SmartProjectStoreTests()
    {
        _evaluator = new SmartProjectEvaluator(_f.Database, new FixedTime(SmartData.Now), _f.Index, null, null, NullLogger<SmartProjectEvaluator>.Instance, TimeSpan.FromMilliseconds(50));
        _store = new ProjectStore(_f.Database, _f.Policy, _f.Events, TimeProvider.System, _f.Index, NullLogger<ProjectStore>.Instance, _evaluator);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _store.Dispose();
        _evaluator.Dispose();
        _f.Dispose();
    }

    private static FilterExpression Series(string value) => FilterExpression.Condition(FilterField.Series, FilterOperator.Is, value);

    private async Task SeedAsync()
    {
        var rows = new List<(string Path, string Series, int Number, int Year)>
        {
            ("a/batman 10.cbz", "Batman", 10, 1990),
            ("a/batman 2.cbz", "Batman", 2, 1990),
            ("b/superman 1.cbz", "Superman", 1, 2001),
            ("b/batman 5.cbz", "Batman", 5, 2005),
        };
        await _f.Index.StoreManyAsync(
            [.. rows.Select((r, i) => SmartData.Build(1, seed: i)[0] with
            {
                Location = new FileLocation("Lib", r.Path),
                Series = r.Series,
                Issue = r.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                IssueNumber = r.Number,
                Year = r.Year,
                ReadError = null,
            })],
            Ct);
    }

    private Task<Project> NewSmart(FilterExpression? filter = null, string name = "Smart") =>
        _store.CreateSmartAsync(name, "desc", null, false, new SmartProjectDefinition { Filter = filter ?? Series("Batman") }, Ct);

    private async Task<string[]> Paths(Guid id) => (await _store.GetItemsAsync(id, Ct)).Select(i => i.Location!.RelativePath).ToArray();

    [Fact]
    public async Task SchemaV2AddsKindAndFilterColumns()
    {
        await _store.GetProjectsAsync(null, Ct);
        Assert.Equal("2", await _f.ScalarAsync("SELECT version FROM schema_versions WHERE component = 'projects'"));
        Assert.Equal("3", await _f.ScalarAsync("SELECT version FROM schema_versions WHERE component = 'metadata-index'"));
        Assert.Equal("manual", await _f.ScalarAsync("SELECT COALESCE((SELECT kind FROM projects LIMIT 1), 'manual')"));
    }

    [Fact]
    public async Task ExistingProjectsStayManualAfterTheMigration()
    {
        var manual = await _store.CreateAsync("Normal", null, null, false, Ct);
        Assert.Equal(ProjectKind.Manual, manual.Kind);
        Assert.Null(manual.FilterJson);
        Assert.Equal("manual", await _f.ScalarAsync($"SELECT kind FROM projects WHERE id = '{manual.Id:D}'"));
    }

    [Fact]
    public async Task CreateSmartProjectListsHitsInTheDefinedOrder()
    {
        await SeedAsync();
        var project = await NewSmart();
        Assert.Equal(ProjectKind.Smart, project.Kind);
        Assert.Equal(3, project.ItemCount);
        Assert.NotNull(project.FilterJson);

        var items = await _store.GetItemsAsync(project.Id, Ct);
        Assert.Equal(["a/batman 2.cbz", "b/batman 5.cbz", "a/batman 10.cbz"], items.Select(i => i.Location!.RelativePath));
        Assert.Equal([0, 1, 2], items.Select(i => i.SortOrder));
        Assert.All(items, i => Assert.Null(i.Placeholder));
        Assert.Equal(items.Select(i => i.ItemId), (await _store.GetItemsAsync(project.Id, Ct)).Select(i => i.ItemId));
        Assert.Equal(3, items.Select(i => i.ItemId).Distinct().Count());

        var listed = Assert.Single(await _store.GetProjectsAsync(null, Ct));
        Assert.Equal(3, listed.ItemCount);
        Assert.Equal(ProjectKind.Smart, listed.Kind);
        Assert.Equal(3, (await _store.GetProjectAsync(project.Id, Ct))!.ItemCount);

        var definition = await _store.GetDefinitionAsync(project.Id, Ct);
        Assert.Equal(Series("Batman").ToJson(), definition!.Filter.ToJson());
    }

    [Fact]
    public async Task InvalidDefinitionIsRejectedAndNothingIsCreated()
    {
        var bad = new SmartProjectDefinition { Filter = FilterExpression.Condition(FilterField.Series, FilterOperator.Regex, "([") };
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => _store.CreateSmartAsync("Bad", null, null, false, bad, Ct));
        Assert.Contains("regular expression", ex.Message, StringComparison.Ordinal);
        Assert.Empty(await _store.GetProjectsAsync(null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.PreviewAsync(bad, Ct));
    }

    [Fact]
    public async Task ManualOperationsAreRejectedForSmartProjects()
    {
        await SeedAsync();
        var smart = await NewSmart();
        var location = new FileLocation("Lib", "a/batman 2.cbz");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.AddFilesAsync(smart.Id, [location], Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.AddPlaceholdersAsync(smart.Id, [(new ProjectPlaceholder("X", "1", null, null, []), 0)], Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.RemoveItemsAsync(smart.Id, [Guid.NewGuid()], Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.ReorderAsync(smart.Id, [], Ct));
        Assert.Equal(3, (await _store.GetItemsAsync(smart.Id, Ct)).Count);

        var manual = await _store.CreateAsync("Manual", null, null, false, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.UpdateDefinitionAsync(manual.Id, new SmartProjectDefinition(), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.ConvertToManualAsync(manual.Id, Ct));
        Assert.Null(await _store.GetDefinitionAsync(manual.Id, Ct));
        Assert.Null(await _store.GetDefinitionAsync(Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.ConvertToManualAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task HitsFollowTheIndexAndChangedIsRaised()
    {
        await SeedAsync();
        var project = await NewSmart();
        Assert.Equal(3, project.ItemCount);

        var raised = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Changed += id => raised.TrySetResult(id);
        var extra = SmartData.Build(1, seed: 77)[0] with { Location = new FileLocation("Lib", "c/batman 99.cbz"), Series = "Batman", Issue = "99", IssueNumber = 99, ReadError = null };
        await _f.Index.StoreManyAsync([extra], Ct);

        Assert.Equal(project.Id, await raised.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(4, (await _store.GetProjectAsync(project.Id, Ct))!.ItemCount);
        Assert.Equal("c/batman 99.cbz", (await Paths(project.Id)).Last());
    }

    [Fact]
    public async Task UpdateDefinitionChangesHitsAndRaisesChanged()
    {
        await SeedAsync();
        var project = await NewSmart();
        var raised = 0;
        _store.Changed += _ => Interlocked.Increment(ref raised);
        var updated = await _store.UpdateDefinitionAsync(project.Id, new SmartProjectDefinition { Filter = Series("Superman"), Sort = [new SmartSortKey(FilterField.Year, true)] }, Ct);
        Assert.Equal(1, updated.ItemCount);
        Assert.Equal(["b/superman 1.cbz"], await Paths(project.Id));
        Assert.True(raised >= 1);
        await Assert.ThrowsAsync<ArgumentException>(() => _store.UpdateDefinitionAsync(project.Id, new SmartProjectDefinition { Filter = FilterExpression.Condition(FilterField.Year, FilterOperator.Is, "x") }, Ct));
        Assert.Equal(["b/superman 1.cbz"], await Paths(project.Id));
    }

    [Fact]
    public async Task ConvertToManualFreezesTheHitList()
    {
        await SeedAsync();
        var project = await NewSmart();
        var before = await Paths(project.Id);
        var converted = await _store.ConvertToManualAsync(project.Id, Ct);
        Assert.Equal(ProjectKind.Manual, converted.Kind);
        Assert.Null(converted.FilterJson);
        Assert.Equal(3, converted.ItemCount);
        Assert.Equal(before, await Paths(project.Id));
        Assert.Null(await _store.GetDefinitionAsync(project.Id, Ct));

        // The index changes no longer influence the project, and manual editing works now.
        var extra = SmartData.Build(1, seed: 78)[0] with { Location = new FileLocation("Lib", "d/batman 100.cbz"), Series = "Batman", Issue = "100", IssueNumber = 100, ReadError = null };
        await _f.Index.StoreManyAsync([extra], Ct);
        await Task.Delay(300, Ct);
        Assert.Equal(before, await Paths(project.Id));
        var added = await _store.AddFilesAsync(project.Id, [new FileLocation("Lib", "d/batman 100.cbz")], Ct);
        Assert.Equal(1, added.Added);
        Assert.Equal(4, (await _store.GetProjectAsync(project.Id, Ct))!.ItemCount);
        var items = await _store.GetItemsAsync(project.Id, Ct);
        Assert.Equal(before.Concat(["d/batman 100.cbz"]), items.Select(i => i.Location!.RelativePath));
    }

    [Fact]
    public async Task ConvertingAnEmptySmartProjectGivesAnEmptyManualProject()
    {
        var project = await NewSmart(Series("Nobody"));
        var converted = await _store.ConvertToManualAsync(project.Id, Ct);
        Assert.Equal(ProjectKind.Manual, converted.Kind);
        Assert.Equal(0, converted.ItemCount);
    }

    [Fact]
    public async Task StatusesOfJobsAreRememberedAndUsableInFilters()
    {
        await SeedAsync();
        var project = await NewSmart();
        var target = new FileLocation("Lib", "a/batman 2.cbz");
        await _store.UpdateStatusesAsync(project.Id, [(target, new FileResult("x", OperationStatus.WriteFailed, "boom"))], Ct);

        var item = (await _store.GetItemsAsync(project.Id, Ct)).Single(i => i.Location!.Equals(target));
        Assert.Equal(OperationStatus.WriteFailed, item.LastStatus);
        Assert.Equal("boom", item.LastMessage);
        Assert.Equal(3, (await _store.GetItemsAsync(project.Id, Ct)).Count); // status rows do not become members

        // "Status der letzten Aktion" as a filter: a smart project of all failed files.
        var failed = await _store.CreateSmartAsync("Failed", null, null, false, new SmartProjectDefinition { Filter = FilterExpression.Condition(FilterField.LastStatus, FilterOperator.Is, "WriteFailed") }, Ct);
        Assert.Equal(0, failed.ItemCount); // statuses are per project

        await _store.UpdateStatusesAsync(failed.Id, [(target, new FileResult("x", OperationStatus.WriteFailed, null))], Ct);
        Assert.Equal(["a/batman 2.cbz"], await Paths(failed.Id));
        Assert.Equal(1, (await _store.GetProjectAsync(failed.Id, Ct))!.ItemCount);

        // After converting, the status travels with the item.
        var converted = await _store.ConvertToManualAsync(project.Id, Ct);
        Assert.Equal(3, converted.ItemCount);
        Assert.Equal(OperationStatus.WriteFailed, (await _store.GetItemsAsync(project.Id, Ct)).Single(i => i.Location!.Equals(target)).LastStatus);
    }

    [Fact]
    public async Task DuplicateOfASmartProjectIsSmartWithoutStatuses()
    {
        await SeedAsync();
        var project = await NewSmart();
        var target = new FileLocation("Lib", "a/batman 2.cbz");
        await _store.UpdateStatusesAsync(project.Id, [(target, new FileResult("x", OperationStatus.Success, null))], Ct);
        var copy = await _store.DuplicateAsync(project.Id, "Copy", null, Ct);
        Assert.Equal(ProjectKind.Smart, copy.Kind);
        Assert.Equal(3, copy.ItemCount);
        Assert.All(await _store.GetItemsAsync(copy.Id, Ct), i => Assert.Null(i.LastStatus));
        Assert.Equal((await Paths(project.Id)), await Paths(copy.Id));
    }

    [Fact]
    public async Task DeleteRemovesTheProject()
    {
        await SeedAsync();
        var project = await NewSmart();
        await _store.DeleteAsync(project.Id, Ct);
        Assert.Null(await _store.GetProjectAsync(project.Id, Ct));
        Assert.Empty(await _store.GetItemsAsync(project.Id, Ct));
    }

    [Fact]
    public async Task ScopeLimitsASmartProject()
    {
        await SeedAsync();
        var project = await _store.CreateSmartAsync("Scoped", null, null, false, new SmartProjectDefinition { Scope = [new SmartScopeEntry("Lib", "b", false)] }, Ct);
        Assert.Equal(["b/batman 5.cbz", "b/superman 1.cbz"], await Paths(project.Id));
    }

    [Fact]
    public async Task CsvExportListsTheHits()
    {
        await SeedAsync();
        var project = await NewSmart();
        using var stream = new MemoryStream();
        await _store.ExportCsvAsync(project.Id, stream, Ct);
        var text = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("batman 2.cbz", text, StringComparison.Ordinal);
        Assert.Contains("batman 10.cbz", text, StringComparison.Ordinal);
        Assert.DoesNotContain("superman", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreviewEvaluatesWithoutAProject()
    {
        await SeedAsync();
        var result = await _store.PreviewAsync(new SmartProjectDefinition { Filter = FilterExpression.Condition(FilterField.Year, FilterOperator.LessThan, "2000") }, Ct);
        Assert.Equal(2, result.Hits.Count);
        Assert.Empty(await _store.GetProjectsAsync(null, Ct));
    }

    [Fact]
    public void PresetsAreExposed()
    {
        Assert.Same(FilterPresets.All, _store.Presets);
    }

    [Fact]
    public async Task ProjectsFromBeforeSmartProjectsKeepWorkingWithoutAnEvaluator()
    {
        using var plain = new ProjectStore(_f.Database, _f.Policy, _f.Events, TimeProvider.System, _f.Index, NullLogger<ProjectStore>.Instance);
        await SeedAsync();
        var smart = await NewSmart();
        var read = await plain.GetProjectAsync(smart.Id, Ct);
        Assert.Equal(ProjectKind.Smart, read!.Kind);
        Assert.Empty(await plain.GetItemsAsync(smart.Id, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => plain.PreviewAsync(new SmartProjectDefinition(), Ct));
    }
}
