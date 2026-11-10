using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Web.Components.Duplicates;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

// Plan 07 7.11: duplicate finder page (German UI).
public sealed class DuplicatesPageTests : ProjectComponentTestBase
{
    private readonly IDuplicateSearchService _search = Substitute.For<IDuplicateSearchService>();
    private readonly IDuplicateFinder _finder = Substitute.For<IDuplicateFinder>();
    private readonly IDuplicateIgnoreStore _ignores = Substitute.For<IDuplicateIgnoreStore>();

    public DuplicatesPageTests()
    {
        UseRealJobService();
        Services.AddSingleton(_search);
        Services.AddSingleton(_finder);
        Services.AddSingleton(_ignores);
        User.GetUserNameAsync().Returns("tim");
        _ignores.ListAsync(Arg.Any<CancellationToken>()).Returns([]);
    }

    private static DuplicateMember Member(string name, bool recommended, int pages, long size = 5_000_000, bool canRemove = true, string root = "Comics") => new()
    {
        Location = new FileLocation(root, "DC/" + name),
        FullPath = "/srv/" + root + "/DC/" + name,
        Format = ArchiveFormat.Zip,
        FormatName = name.EndsWith("cbr", StringComparison.Ordinal) ? "CBR" : "CBZ",
        SizeBytes = size,
        PageCount = pages,
        Width = 1200,
        Height = 1800,
        TagCompleteness = 0.5,
        HasIssueId = recommended,
        ModifiedUtc = new DateTimeOffset(2024, 3, 1, 10, 0, 0, TimeSpan.Zero),
        ReadOnly = !canRemove,
        CanRemove = canRemove,
        Recommended = recommended,
        Reasons = recommended ? [DuplicateReason.MorePages, DuplicateReason.HasIssueId] : [],
    };

    private static DuplicateGroup Group(string key = "g1", bool blockedOther = false) => new()
    {
        Key = key,
        Levels = DuplicateLevel.SamePages | DuplicateLevel.SameIssue,
        Confidence = 0.7,
        Members = [Member("Batman 1 good.cbz", true, 24), Member("Batman 1 old.cbr", false, 22, 3_000_000, canRemove: !blockedOther)],
        Differences = new HashSet<DuplicateField> { DuplicateField.Pages, DuplicateField.Size, DuplicateField.Format, DuplicateField.Name },
    };

    private IRenderedComponent<DuplicatesPage> Open(DuplicateSearchState? state)
    {
        Render<MudBlazor.MudPopoverProvider>();
        _search.Current.Returns(state);
        return Track(Render<DuplicatesPage>());
    }

    private static DuplicateSearchState Done(params DuplicateGroup[] groups) => new() { Id = Guid.NewGuid(), Groups = groups, FilesExamined = 10, Phase = "Done" };

    private static DuplicateRemovalPlan Plan(string keep, params (string Path, bool Allowed)[] items) =>
        new(keep, [.. items.Select(i => new DuplicateRemovalItem(i.Path, i.Allowed, i.Allowed ? null : "Access denied: read-only share", 3_000_000))], items.Where(i => i.Allowed).Sum(_ => 3_000_000L), true, null);

    [Fact]
    public void ShowsGroupsSideBySideWithLevelsConfidenceDifferencesAndRecommendation()
    {
        var page = Open(Done(Group()));

        Assert.Contains("1 Gruppe (10 Dateien untersucht)", page.Find("[data-testid='dups-summary']").TextContent);
        Assert.Equal("gleiche Seiten, gleiches Heft", page.Find("[data-testid='dups-levels-g1']").TextContent);
        Assert.Equal("Sicherheit 70 %", page.Find("[data-testid='dups-conf-g1']").TextContent);
        Assert.Equal(2, page.FindAll("[data-testid='dups-path-g1']").Count);
        Assert.Contains("Comics: DC/Batman 1 good.cbz", page.FindAll("[data-testid='dups-path-g1']")[0].TextContent);
        Assert.Contains("mehr Seiten, Comic-Vine-ID vorhanden", page.Find("[data-testid='dups-reco-g1']").TextContent);
        Assert.Equal(2, page.FindAll("img[src*='/api/thumb']").Count);
        Assert.Contains("1200 × 1800", page.Markup);
        Assert.Contains("4.8 MB", page.Markup);

        // only differing rows are highlighted
        var highlighted = page.FindAll("tr.cb-dups-diff").Select(r => r.QuerySelector("th")!.TextContent).ToList();
        Assert.Contains("Seiten", highlighted);
        Assert.Contains("Größe", highlighted);
        Assert.Contains("Format", highlighted);
        Assert.DoesNotContain("Auflösung", highlighted);

        // the recommended file is preselected as the one to keep
        Assert.True(page.Find("[data-testid='dups-keep-g1-Batman 1 good.cbz']").HasAttribute("checked"));
        Assert.False(page.Find("[data-testid='dups-keep-g1-Batman 1 old.cbr']").HasAttribute("checked"));
    }

    [Fact]
    public void FullServerPathsAreNeverRendered()
    {
        var page = Open(Done(Group()));

        Assert.DoesNotContain("/srv/", page.Markup);
    }

    [Fact]
    public void ProgressiveResultsAreShownWhileTheSearchRuns()
    {
        var state = new DuplicateSearchState { Id = Guid.NewGuid(), Running = true, Phase = "SamePages", Done = 3, Total = 10, Groups = [Group()] };

        var page = Open(state);

        Assert.Contains("Gleiche Seiten (Fingerabdrücke)", page.Find("[data-testid='dups-progress']").TextContent);
        Assert.Contains("3 von 10", page.Find("[data-testid='dups-progress']").TextContent);
        Assert.Contains("bisher 1 Gruppen", page.Find("[data-testid='dups-progress']").TextContent);
        Assert.NotEmpty(page.FindAll("[data-testid='dups-group-g1']"));
        Assert.Empty(page.FindAll("[data-testid='dups-start']"));
        page.Find("[data-testid='dups-cancel']").Click();
        _search.Received(1).Cancel();
    }

    [Fact]
    public void StartingTheSearchPassesTheChosenLevelsAndWeights()
    {
        _finder.EnumerateFiles(Arg.Any<IEnumerable<string>>(), Arg.Any<bool>()).Returns(["/srv/a.cbz", "/srv/b.cbz"]);
        var page = Open(null);
        page.Find("[data-testid='dups-level-cover']").Change(true);
        page.Find("[data-testid='dups-level-issue']").Change(false);
        page.Find("[data-testid='dups-cover-distance']").Change("6");
        page.Find("[data-testid='dups-weight-pages']").Change("9.5");

        page.Find("[data-testid='dups-start']").Click();

        page.WaitForAssertion(() => _search.Received(1).Start(
            Arg.Is<IReadOnlyList<string>>(p => p.Count == 2),
            Arg.Is<DuplicateOptions>(o => o.Levels == (DuplicateLevel.IdenticalFile | DuplicateLevel.SamePages | DuplicateLevel.SameCover) && o.CoverDistance == 6 && o.Weights.Pages == 9.5)));
    }

    [Fact]
    public void StartingWithoutAnyLevelOrFilesShowsAGermanError()
    {
        _finder.EnumerateFiles(Arg.Any<IEnumerable<string>>(), Arg.Any<bool>()).Returns([]);
        var page = Open(null);

        page.Find("[data-testid='dups-start']").Click();
        page.WaitForAssertion(() => Assert.Contains("keine Comic-Dateien", page.Find("[data-testid='dups-error']").TextContent));

        page.Find("[data-testid='dups-level-identical']").Change(false);
        page.Find("[data-testid='dups-level-pages']").Change(false);
        page.Find("[data-testid='dups-level-issue']").Change(false);
        page.Find("[data-testid='dups-start']").Click();
        page.WaitForAssertion(() => Assert.Contains("mindestens eine Erkennungsstufe", page.Find("[data-testid='dups-error']").TextContent));
        _search.DidNotReceive().Start(Arg.Any<IReadOnlyList<string>>(), Arg.Any<DuplicateOptions>());
    }

    [Fact]
    public void RemovalAsksForConfirmationWithTheListAndOnlyThenMovesToTheTrash()
    {
        var group = Group();
        var keep = group.Members[0].FullPath;
        var other = group.Members[1].FullPath;
        _finder.PlanRemovalAsync(keep, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Plan(keep, (other, true)));
        _finder.RemoveAsync(Arg.Any<IReadOnlyList<DuplicateRemovalRequest>>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new DuplicateRemovalResult(Guid.NewGuid(), [new FileResult(other, OperationStatus.Success, "ok") { Detail = "trashed" }], false));
        var page = Open(Done(group));

        page.Find("[data-testid='dups-remove-g1']").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid='dups-confirm']")));
        _finder.DidNotReceive().RemoveAsync(Arg.Any<IReadOnlyList<DuplicateRemovalRequest>>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>());
        Assert.Contains("Comics: DC/Batman 1 good.cbz", page.Find("[data-testid='dups-confirm']").TextContent);
        Assert.Contains("Comics: DC/Batman 1 old.cbr", page.Find("[data-testid='dups-confirm-item']").TextContent);
        Assert.Contains("Papierkorb: 2.9 MB", page.Find("[data-testid='dups-confirm-total']").TextContent);

        page.Find("[data-testid='dups-confirm-yes']").Click();

        page.WaitForAssertion(() =>
        {
            _finder.Received(1).RemoveAsync(
                Arg.Is<IReadOnlyList<DuplicateRemovalRequest>>(r => r.Count == 1 && r[0].KeepPath == keep && r[0].RemovePaths.Count == 1 && r[0].RemovePaths[0] == other && r[0].TagTakeOver == null),
                Arg.Any<IProgress<DuplicateProgress>?>(),
                Arg.Any<CancellationToken>());
            _search.Received(1).RemoveGroups(Arg.Is<IEnumerable<string>>(k => k.Single() == "g1"));
            Assert.Contains("1 Dateien in den Papierkorb verschoben", page.Find("[data-testid='dups-result']").TextContent);
        });
    }

    [Fact]
    public void CancellingTheConfirmationChangesNothing()
    {
        var group = Group();
        _finder.PlanRemovalAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Plan(group.Members[0].FullPath, (group.Members[1].FullPath, true)));
        var page = Open(Done(group));
        page.Find("[data-testid='dups-remove-g1']").Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid='dups-confirm']")));

        page.Find("[data-testid='dups-confirm-no']").Click();

        Assert.Empty(page.FindAll("[data-testid='dups-confirm']"));
        _finder.DidNotReceive().RemoveAsync(Arg.Any<IReadOnlyList<DuplicateRemovalRequest>>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ChoosingAnotherFileToKeepSwapsKeepAndRemoval()
    {
        var group = Group();
        var good = group.Members[0].FullPath;
        var old = group.Members[1].FullPath;
        _finder.PlanRemovalAsync(old, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Plan(old, (good, true)));
        var page = Open(Done(group));

        page.Find("[data-testid='dups-keep-g1-Batman 1 old.cbr']").Change(true);
        page.Find("[data-testid='dups-remove-g1']").Click();

        page.WaitForAssertion(() =>
        {
            _finder.Received(1).PlanRemovalAsync(old, Arg.Is<IReadOnlyList<string>>(r => r.Count == 1 && r[0] == good), Arg.Any<CancellationToken>());
            Assert.Contains("Comics: DC/Batman 1 old.cbr", page.Find("[data-testid='dups-confirm']").TextContent);
        });
    }

    [Fact]
    public void BlockedFilesAreListedAsKeptAndAnImpossibleRemovalCannotBeConfirmed()
    {
        var group = Group(blockedOther: true);
        _finder.PlanRemovalAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Plan(group.Members[0].FullPath, (group.Members[1].FullPath, false)));
        var page = Open(Done(group));

        page.Find("[data-testid='dups-remove-g1']").Click();

        page.WaitForAssertion(() => Assert.Contains("bleibt erhalten: Freigabe ist schreibgeschützt", page.Find("[data-testid='dups-confirm-item']").TextContent));
        Assert.True(page.Find("[data-testid='dups-confirm-yes']").HasAttribute("disabled"));
    }

    [Fact]
    public void ExceededTrashLimitIsWarnedAbout()
    {
        var group = Group();
        var plan = Plan(group.Members[0].FullPath, (group.Members[1].FullPath, true)) with { TrashFits = false };
        _finder.PlanRemovalAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(plan);
        var page = Open(Done(group));

        page.Find("[data-testid='dups-remove-g1']").Click();

        page.WaitForAssertion(() => Assert.Contains("Limit des Papierkorbs", page.Find("[data-testid='dups-confirm-total']").TextContent));
        Assert.True(page.Find("[data-testid='dups-confirm-yes']").HasAttribute("disabled"));
    }

    [Fact]
    public void SelectedGroupsAreRemovedTogetherWithTheirRecommendation()
    {
        var g1 = Group("g1");
        var g2 = Group("g2");
        _finder.PlanRemovalAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => Plan(call.Arg<string>(), (call.Arg<IReadOnlyList<string>>()[0], true)));
        var page = Open(Done(g1, g2));

        page.Find("[data-testid='dups-select-all']").Change(true);
        page.Find("[data-testid='dups-remove-selected']").Click();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("[data-testid='dups-confirm-item']").Count));
        _ = _finder.Received(2).PlanRemovalAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TagTakeOverShowsFieldsPerSourceAndPassesTheSelectionToTheRemoval()
    {
        var group = Group();
        var keep = group.Members[0].FullPath;
        var other = group.Members[1].FullPath;
        _finder.PreviewTagTakeOverAsync(keep, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(new TagTakeOverPreview(
            keep,
            [
                new TagTakeOverField(MetadataField.Title, "Titel", [new TagTakeOverCandidate(other, "The Long Halloween")]),
                new TagTakeOverField(MetadataField.Publisher, "Verlag", [new TagTakeOverCandidate(other, "DC")]),
            ],
            []));
        _finder.PlanRemovalAsync(keep, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Plan(keep, (other, true)));
        var page = Open(Done(group));

        page.Find("[data-testid='dups-takeover-btn-g1']").Click();
        page.WaitForAssertion(() => Assert.Contains("The Long Halloween", page.Find("[data-testid='dups-takeover-g1']").TextContent));
        page.Find("[data-testid='dups-takeover-use-Publisher']").Change(false);
        page.Find("[data-testid='dups-remove-g1']").Click();
        page.WaitForAssertion(() => Assert.Contains("1 Tag-Felder", page.Find("[data-testid='dups-confirm']").TextContent));
        page.Find("[data-testid='dups-confirm-yes']").Click();

        page.WaitForAssertion(() => _finder.Received(1).RemoveAsync(
            Arg.Is<IReadOnlyList<DuplicateRemovalRequest>>(r => r[0].TagTakeOver != null && r[0].TagTakeOver!.Count == 1 && r[0].TagTakeOver![0].Field == MetadataField.Title && r[0].TagTakeOver![0].SourcePath == other),
            Arg.Any<IProgress<DuplicateProgress>?>(),
            Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void TakeOverWithNothingMissingSaysSo()
    {
        var group = Group();
        _finder.PreviewTagTakeOverAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(new TagTakeOverPreview(group.Members[0].FullPath, [], []));
        var page = Open(Done(group));

        page.Find("[data-testid='dups-takeover-btn-g1']").Click();

        page.WaitForAssertion(() => Assert.Contains("keine Werte", page.Find("[data-testid='dups-takeover-g1']").TextContent));
    }

    [Fact]
    public void NotADuplicateStoresTheGroupAndHidesIt()
    {
        var group = Group();
        _finder.MarkNotDuplicateAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new DuplicateRemovalResult(Guid.NewGuid(), [], false));
        var page = Open(Done(group));

        page.Find("[data-testid='dups-ignore-g1']").Click();

        page.WaitForAssertion(() =>
        {
            _finder.Received(1).MarkNotDuplicateAsync(Arg.Is<IReadOnlyList<string>>(p => p.Count == 2), "tim", Arg.Any<CancellationToken>());
            _search.Received(1).RemoveGroups(Arg.Is<IEnumerable<string>>(k => k.Single() == "g1"));
        });
    }

    [Fact]
    public void IgnoreListCanBeShownAndEntriesRemoved()
    {
        var entry = new DuplicateIgnore(5, new FileLocation("Comics", "a.cbz"), new FileLocation("Comics", "b.cbz"), DateTimeOffset.UtcNow, "tim");
        IReadOnlyList<DuplicateIgnore> current = [entry];
        _ignores.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => current);
        _ignores.RemoveAsync(Arg.Any<IReadOnlyList<long>>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            current = [];
            return 1;
        });
        var page = Open(null);

        page.Find("[data-testid='dups-ignore-list-toggle']").Click();
        page.WaitForAssertion(() => Assert.Contains("Comics: a.cbz ↔ Comics: b.cbz", page.Find("[data-testid='dups-ignore-5']").TextContent));
        page.Find("[data-testid='dups-ignore-remove-5']").Click();

        page.WaitForAssertion(() =>
        {
            _ignores.Received(1).RemoveAsync(Arg.Is<IReadOnlyList<long>>(ids => ids.Single() == 5), Arg.Any<CancellationToken>());
            Assert.Contains("Keine Einträge", page.Find("[data-testid='dups-ignores']").TextContent);
        });
    }

    [Fact]
    public void CoverCompareShowsLargeCoversSideBySide()
    {
        var page = Open(Done(Group()));

        page.Find("[data-testid='dups-compare-btn-g1']").Click();

        Assert.Equal(2, page.FindAll("[data-testid='dups-compare-g1'] img").Count);
        Assert.Contains("w=480", page.Find("[data-testid='dups-compare-g1'] img").GetAttribute("src"));
    }

    [Fact]
    public void ProjectAndCsvButtonsAreOnlyEnabledWithResults()
    {
        var empty = Open(Done());
        Assert.True(empty.Find("[data-testid='dups-export-csv']").HasAttribute("disabled"));
        Assert.True(empty.Find("[data-testid='dups-create-project']").HasAttribute("disabled"));
        Assert.Contains("0 Gruppen", empty.Find("[data-testid='dups-summary']").TextContent);
    }

    [Fact]
    public void ProjectAndCsvButtonsAreEnabledWithResults()
    {
        var filled = Open(Done(Group()));

        Assert.False(filled.Find("[data-testid='dups-export-csv']").HasAttribute("disabled"));
        Assert.False(filled.Find("[data-testid='dups-create-project']").HasAttribute("disabled"));
    }

    [Fact]
    public void CreatingTheProjectNavigatesToIt()
    {
        var id = Guid.NewGuid();
        _finder.CreateProjectAsync(Arg.Any<IReadOnlyList<DuplicateGroup>>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new ComicBaeqqer.Tagging.Projects.Project { Id = id, Name = "Dubletten" });
        var page = Open(Done(Group()));

        page.Find("[data-testid='dups-create-project']").Click();

        page.WaitForAssertion(() => Assert.EndsWith("/projekt/" + id, Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri));
    }

    [Fact]
    public void CancelledSearchIsMarkedAsPartialResult()
    {
        var state = Done(Group()) with { Cancelled = true, Phase = "Cancelled" };

        var page = Open(state);

        Assert.Contains("Suche abgebrochen, Teilergebnis", page.Find("[data-testid='dups-summary']").TextContent);
    }

    [Fact]
    public void FailedSearchShowsTheError()
    {
        var page = Open(new DuplicateSearchState { Id = Guid.NewGuid(), Phase = "Failed", Error = "disk gone" });

        Assert.Contains("disk gone", page.Find("[data-testid='dups-search-error']").TextContent);
    }

    // ---- texts ----

    [Theory]
    [InlineData(DuplicateLevel.IdenticalFile, "identische Datei")]
    [InlineData(DuplicateLevel.SameCover, "gleiches Cover")]
    [InlineData(DuplicateLevel.IdenticalFile | DuplicateLevel.SameIssue, "identische Datei, gleiches Heft")]
    public void LevelTexts(DuplicateLevel levels, string expected) => Assert.Equal(expected, DuplicateTexts.Levels(levels));

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(5L * 1024 * 1024, "5.0 MB")]
    public void SizeTextsAreInvariant(long bytes, string expected) => Assert.Equal(expected, DuplicateTexts.Size(bytes));

    [Fact]
    public void EveryReasonFieldAndPhaseHasAGermanText()
    {
        foreach (var reason in Enum.GetValues<DuplicateReason>())
        {
            Assert.DoesNotContain(reason.ToString(), DuplicateTexts.Reason(reason), StringComparison.Ordinal);
        }

        foreach (var field in Enum.GetValues<DuplicateField>())
        {
            Assert.False(string.IsNullOrWhiteSpace(DuplicateTexts.Field(field)));
        }

        Assert.Equal("gleichwertig, nach Dateigröße und Datum gewählt", DuplicateTexts.Reasons([]));
        Assert.Equal("Fertig", DuplicateTexts.Phase("Done"));
    }

    [Fact]
    public void TheRemovalRunsAsAJobOfTheGeneralJobList()
    {
        var group = Group();
        var keep = group.Members[0].FullPath;
        var other = group.Members[1].FullPath;
        _finder.PlanRemovalAsync(keep, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Plan(keep, (other, true)));
        _finder.RemoveAsync(Arg.Any<IReadOnlyList<DuplicateRemovalRequest>>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new DuplicateRemovalResult(Guid.NewGuid(), [new FileResult(other, OperationStatus.Success, "ok") { Detail = "trashed" }], false));
        var page = Open(Done(group));
        page.Find("[data-testid='dups-remove-g1']").Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid='dups-confirm']")));

        page.Find("[data-testid='dups-confirm-yes']").Click();

        page.WaitForAssertion(() => Assert.Contains("1 Dateien in den Papierkorb verschoben", page.Find("[data-testid='dups-result']").TextContent));
        var job = Assert.Single(Services.GetRequiredService<ComicBaeqqer.Web.Services.IJobService>().GetJobs());
        Assert.Equal(ComicBaeqqer.Tagging.Batch.BatchKind.RemoveDuplicates, job.Kind);
        Assert.Equal("Dubletten entfernen (1 Datei)", job.Title);
        Assert.Equal([other], job.Paths);
        Assert.Equal(ComicBaeqqer.Web.Services.JobState.Succeeded, job.State);
    }
}
