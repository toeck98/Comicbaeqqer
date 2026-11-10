using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Web.Tests.Explorer;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Web.Components.History;
using ComicBaeqqer.Web.Components.Pages;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.History;

public sealed class HistoryTextTests
{
    [Fact]
    public void FolderCreatedByAFilingHasItsOwnName()
    {
        // plan 12 12.3: the entry the undo uses to remove folders the filing created
        var entry = new ChangeLogEntry
        {
            Id = 1,
            TimestampUtc = DateTimeOffset.UtcNow,
            Action = ChangeAction.Other,
            State = ChangeState.Done,
            Message = ComicBaeqqer.Tagging.Library.LibraryFilingService.FolderMarker,
            Before = new ChangePath("Lib", "Comics/Saga"),
        };

        Assert.Equal("Ordner in Bibliothek angelegt", HistoryText.Action(entry));
        Assert.Equal("Sonstiges", HistoryText.Action(entry with { Message = "something else" }));
    }

    [Fact]
    public void EveryActionExceptOtherHasItsOwnGermanName()
    {
        // Regression R6: the page operation actions showed up as "Sonstiges" in the filter and the list.
        var names = Enum.GetValues<ChangeAction>().Select(HistoryText.Action).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal("Sonstiges", HistoryText.Action(ChangeAction.Other));
    }
}

/// <summary>bUnit tests of the change log UI (editor tab "Verlauf", global page, restore panel) on the real change log and real archives.</summary>
public sealed class HistoryUiTests : HistoryHostBase
{
    private readonly BunitContext _ctx = new();
    private readonly IWorkspace _workspace = Substitute.For<IWorkspace>();
    private readonly IWorkspaceActions _actions = Substitute.For<IWorkspaceActions>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IJobService _jobs = Substitute.For<IJobService>();

    public HistoryUiTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private void Wire(string? currentFile = null, bool withLog = true)
    {
        _ctx.Services.AddMudServices();
        _ctx.Services.AddLogging();
        if (withLog)
        {
            _ctx.Services.AddSingleton(Log);
        }

        _ctx.Services.AddSingleton(Archives);
        _ctx.Services.AddSingleton(Service);
        _ctx.Services.AddSingleton(Factory.Services.GetRequiredService<IMetadataFormatRegistry>());
        _ctx.Services.AddSingleton(Factory.Services.GetRequiredService<IFileAccessPolicy>());
        _ctx.Services.AddSingleton(_workspace);
        _ctx.Services.AddSingleton(_actions);
        _ctx.Services.AddSingleton(_ui);
        _ctx.Services.AddSingleton(_jobs);
        var browser = Substitute.For<IFileBrowserService>();
        browser.GetRoots().Returns(Factory.Services.GetRequiredService<IFileAccessPolicy>().Roots);
        _ctx.Services.AddSingleton(browser);
        if (currentFile is not null)
        {
            _workspace.Current.Returns(new FileEntry { Name = Path.GetFileName(currentFile), FullPath = currentFile });
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task TabListsChangesNewestFirstWithFieldSummary()
    {
        var path = Comic();
        await SaveAsync(path, m => { m.Series = "Saga"; m.Publisher = "Image"; });
        await SaveAsync(path, m => m.Publisher = "Marvel");
        Wire(path);

        var cut = _ctx.Render<HistoryTab>();

        var summaries = cut.FindAll("[data-testid=history-summary]").Select(e => e.TextContent).ToList();
        Assert.Equal(2, summaries.Count);
        Assert.Contains("Verlag: Image → Marvel", summaries[0]);
        Assert.Contains("Serie: (leer) → Saga", summaries[1]);
        Assert.All(cut.FindAll("[data-testid=history-action]"), a => Assert.Equal("Tags speichern", a.TextContent));
    }

    [Fact]
    public void TabWithoutChangesShowsAHint()
    {
        var path = Comic();
        Wire(path);

        var cut = _ctx.Render<HistoryTab>();

        Assert.NotNull(cut.Find("[data-testid=history-empty]"));
    }

    [Fact]
    public void TabWithoutAChangeLogDegradesGracefully()
    {
        Wire(Comic(), withLog: false);

        var cut = _ctx.Render<HistoryTab>();

        Assert.NotNull(cut.Find("[data-testid=history-unavailable]"));
    }

    [Fact]
    public async Task DetailShowsAllFieldsAndTheWholeVersionButtonNamesTheTime()
    {
        var path = Comic();
        await SaveAsync(path, m => { m.Series = "Saga"; m.Publisher = "Image"; });
        Wire(path);
        var cut = _ctx.Render<HistoryTab>();

        cut.Find("[data-testid=history-head], .cb-history-head").Click();

        Assert.Equal(2, cut.FindAll("[data-testid=history-field]").Count);
        var entry = Assert.Single(await EntriesAsync(path));
        Assert.Equal(HistoryText.WholeLabel(entry), cut.Find("[data-testid=history-restore-whole]").TextContent.Trim());
        Assert.StartsWith("Auf Stand vor ", HistoryText.WholeLabel(entry));
    }

    [Fact]
    public async Task RestoringSelectedFieldsShowsAPreviewAndWritesOnlyThoseFields()
    {
        var path = Comic();
        await SaveAsync(path, m => { m.Series = "Saga"; m.Publisher = "Image"; });
        await SaveAsync(path, m => { m.Series = "Other"; m.Publisher = "Marvel"; });
        Wire(path);
        var cut = _ctx.Render<HistoryTab>();
        cut.FindAll(".cb-history-head")[0].Click();

        cut.Find("[data-testid=history-field][data-field=Publisher] input").Change(true);
        cut.Find("[data-testid=history-restore-fields]").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=restore-line]")));
        var line = cut.Find("[data-testid=restore-line]");
        Assert.Equal("Marvel", line.QuerySelector("[data-testid=restore-current]")!.TextContent);
        Assert.Equal("Image", line.QuerySelector("[data-testid=restore-then]")!.TextContent);

        cut.Find("[data-testid=restore-apply]").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=restore-panel]")));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid=history-row]").Count));
        var md = await ReadAsync(path);
        Assert.Equal(("Image", "Other"), (md.Publisher, md.Series));
        await _workspace.Received(1).ReloadCurrentAsync(Arg.Any<CancellationToken>());
        Assert.Contains(cut.FindAll("[data-testid=history-action]"), a => a.TextContent == "Wiederherstellung");
    }

    [Fact]
    public async Task ConflictHintIsShownWhenTheFieldChangedAgain()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Publisher = "A");
        await SaveAsync(path, m => m.Publisher = "B");
        await SaveAsync(path, m => m.Publisher = "C");
        Wire(path);
        var cut = _ctx.Render<HistoryTab>();
        // newest first: index 1 is the change A -> B
        cut.WaitForAssertion(() => Assert.True(cut.FindAll(".cb-history-head").Count > 1), TimeSpan.FromSeconds(10));
        cut.FindAll(".cb-history-head")[1].Click();
        cut.WaitForElement("[data-testid=history-field][data-field=Publisher] input", TimeSpan.FromSeconds(10)).Change(true);

        cut.WaitForElement("[data-testid=history-restore-fields]", TimeSpan.FromSeconds(10)).Click();

        cut.WaitForAssertion(() => Assert.Contains("noch einmal geändert, aktueller Wert: C", cut.Find("[data-testid=restore-conflict]").TextContent), TimeSpan.FromSeconds(10));
        // conflicting lines start unchecked: the user decides
        Assert.False(cut.Find("[data-testid=restore-line-check]").HasAttribute("checked"));
        Assert.True(cut.Find("[data-testid=restore-apply]").HasAttribute("disabled"));
        cut.Find("[data-testid=restore-line-check]").Change(true);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=restore-apply]").HasAttribute("disabled")), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task WholeVersionRestoreAsksForConfirmationWhenTheFileChangedAfterwards()
    {
        var path = Comic();
        await SaveAsync(path, m => m.Publisher = "A");
        await SaveAsync(path, m => m.Publisher = "B");
        await SaveAsync(path, m => m.Publisher = "C");
        Wire(path);
        var cut = _ctx.Render<HistoryTab>();
        cut.FindAll(".cb-history-head")[1].Click();

        cut.Find("[data-testid=history-restore-whole]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=restore-changed-since]")));
        cut.Find("[data-testid=restore-force]").Change(true);
        cut.Find("[data-testid=restore-apply]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=restore-panel]")));
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll("[data-testid=history-row]").Count));
        Assert.Equal("A", (await ReadAsync(path)).Publisher);
    }

    [Fact]
    public async Task TrashItemsCanBeBroughtBackFromTheTab()
    {
        var path = Comic("conv.cbz");
        var original = Path.Combine(BaseDirectory, "src.cbr");
        File.WriteAllText(original, "RAR");
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Convert, PathBefore = path, Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashFile, null, "conv.cbr", SourcePath: original)] }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);
        Wire(path);
        var cut = _ctx.Render<HistoryTab>();
        cut.Find(".cb-history-head").Click();

        cut.Find("[data-testid=history-trash-restore]").Click();

        cut.WaitForAssertion(() => Assert.True(File.Exists(Path.Combine(RootDirectory, "conv.cbr"))));
        _ui.Received().Notify(Arg.Any<string>(), NotificationLevel.Success);
    }

    // ------------------------------------------------------------------ global page

    private async Task<Guid> JobEditAsync(string path, string publisher)
    {
        var job = Guid.NewGuid();
        using (Log.BeginScope(new ChangeLogScope { JobId = job, User = "tim" }))
        {
            await SaveAsync(path, m => m.Publisher = publisher);
        }

        return job;
    }

    [Fact]
    public async Task PageGroupsEntriesByJobAndOffersJobUndo()
    {
        var a = Comic("a.cbz");
        var b = Comic("b.cbz");
        await SaveAsync(a, m => m.Publisher = "Alt");
        var job = await JobEditAsync(a, "Neu");
        await JobEditAsync(b, "Neu");
        _jobs.Get(job).Returns(new JobSnapshot { Id = job, Title = "Massenbearbeitung X", Kind = ComicBaeqqer.Tagging.Batch.BatchKind.BulkEdit, State = JobState.Succeeded });
        Wire();

        var cut = _ctx.Render<ChangeLogPage>();

        var groups = cut.FindAll("[data-testid=changelog-group]");
        Assert.Equal(3, groups.Count);
        Assert.Contains(groups, g => g.QuerySelector("[data-testid=cl-group-title]")!.TextContent.StartsWith("Massenbearbeitung X"));
        Assert.Contains(groups, g => g.QuerySelector("[data-testid=cl-group-title]")!.TextContent == "Ohne Job");
        var undo = groups.First(g => g.GetAttribute("data-job") == job.ToString()).QuerySelector("[data-testid=cl-job-undo]")!;
        undo.Click();
        await _actions.Received(1).UndoJobAsync(job);
    }

    [Fact]
    public async Task FilingJobOffersJobUndoEvenWithoutTagEntries()
    {
        // R8: a pure "In Bibliothek verschieben" job has no tag entries, but the change log still takes it back.
        var path = Comic("filed.cbz");
        var job = Guid.NewGuid();
        using (Log.BeginScope(new ChangeLogScope { JobId = job, User = "tim" }))
        {
            var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.MoveToLibrary, PathBefore = path }, Ct);
            await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);
        }

        Wire();
        var cut = _ctx.Render<ChangeLogPage>();

        var group = cut.FindAll("[data-testid=changelog-group]").First(g => g.GetAttribute("data-job") == job.ToString());
        group.QuerySelector("[data-testid=cl-job-undo]")!.Click();
        await _actions.Received(1).UndoJobAsync(job);
    }

    [Fact]
    public async Task SortJobOffersJobUndo()
    {
        // Plan 14: a pure "In Ordner einsortieren" job has no tag entries, but the change log takes it back.
        var path = Comic("sorted.cbz");
        var job = Guid.NewGuid();
        using (Log.BeginScope(new ChangeLogScope { JobId = job, User = "tim" }))
        {
            var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.SortIntoFolder, PathBefore = path }, Ct);
            await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);
        }

        Wire();
        var cut = _ctx.Render<ChangeLogPage>();

        var group = cut.FindAll("[data-testid=changelog-group]").First(g => g.GetAttribute("data-job") == job.ToString());
        Assert.Equal("In Ordner einsortiert", group.QuerySelector("[data-testid=cl-row-action]")!.TextContent);
        group.QuerySelector("[data-testid=cl-job-undo]")!.Click();
        await _actions.Received(1).UndoJobAsync(job);
    }

    [Fact]
    public async Task CopyJobIntoLibraryOffersJobUndoAndIsLabelledAsCopy()
    {
        // R10: the copies of "Ganzen Ordner mitnehmen" (Kopieren) are logged as "other" with a marker; the page must still offer the undo.
        var path = Comic("copied.cbz");
        var job = Guid.NewGuid();
        using (Log.BeginScope(new ChangeLogScope { JobId = job, User = "tim" }))
        {
            var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Other, PathBefore = path, Message = ComicBaeqqer.Tagging.Library.LibraryFilingService.CopyMarker + "src.cbz" }, Ct);
            await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path, Message = ComicBaeqqer.Tagging.Library.LibraryFilingService.CopyMarker + "src.cbz" }, Ct);
        }

        Wire();
        var cut = _ctx.Render<ChangeLogPage>();

        var group = cut.FindAll("[data-testid=changelog-group]").First(g => g.GetAttribute("data-job") == job.ToString());
        Assert.Equal("In Bibliothek kopiert", group.QuerySelector("[data-testid=cl-row-action]")!.TextContent);
        group.QuerySelector("[data-testid=cl-job-undo]")!.Click();
        await _actions.Received(1).UndoJobAsync(job);
    }

    [Fact]
    public async Task PageFiltersByActionUserAndJob()
    {
        var a = Comic("a.cbz");
        await SaveAsync(a, m => m.Publisher = "Alt");
        var job = await JobEditAsync(a, "Neu");
        Wire();
        var cut = _ctx.Render<ChangeLogPage>();
        Assert.Equal(2, cut.FindAll("[data-testid=changelog-row]").Count);

        cut.Find("[data-testid=cl-user]").Change("tim");
        cut.Find("[data-testid=cl-apply]").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=changelog-row]")));

        cut.Find("[data-testid=cl-user]").Change("");
        cut.Find("[data-testid=cl-job]").Change(job.ToString());
        cut.Find("[data-testid=cl-apply]").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=changelog-row]")));

        cut.Find("[data-testid=cl-job]").Change("");
        cut.Find("[data-testid=cl-action]").Change(nameof(ChangeAction.Rename));
        cut.Find("[data-testid=cl-apply]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=changelog-empty]")));
    }

    [Fact]
    public async Task PageFiltersByTimeAndFolder()
    {
        var sub = Path.Combine(RootDirectory, "sub");
        Directory.CreateDirectory(sub);
        var a = Comic("a.cbz");
        var b = TestArchives.CreateCbz(Path.Combine(sub, "b.cbz"), 2);
        await SaveAsync(a, m => m.Publisher = "A");
        await SaveAsync(b, m => m.Publisher = "B");
        Wire();
        var cut = _ctx.Render<ChangeLogPage>();

        cut.Find("[data-testid=cl-root]").Change("Test");
        cut.Find("[data-testid=cl-folder]").Change("sub");
        cut.Find("[data-testid=cl-apply]").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=changelog-row]")));
        Assert.Equal("b.cbz", cut.Find("[data-testid=cl-row-file]").TextContent);

        cut.Find("[data-testid=cl-folder]").Change("");
        cut.Find("[data-testid=cl-to]").Change(DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd"));
        cut.Find("[data-testid=cl-apply]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=changelog-empty]")));

        cut.Find("[data-testid=cl-to]").Change(DateTime.Today.ToString("yyyy-MM-dd"));
        cut.Find("[data-testid=cl-from]").Change(DateTime.Today.ToString("yyyy-MM-dd"));
        cut.Find("[data-testid=cl-apply]").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid=changelog-row]").Count));
    }

    [Fact]
    public async Task OneFieldOfAWholeJobIsRestoredForManyFilesAtOnce()
    {
        var a = Comic("a.cbz");
        var b = Comic("b.cbz");
        await SaveAsync(a, m => { m.Publisher = "Alt A"; m.Series = "S"; });
        await SaveAsync(b, m => { m.Publisher = "Alt B"; m.Series = "S"; });
        var job = Guid.NewGuid();
        using (Log.BeginScope(new ChangeLogScope { JobId = job }))
        {
            await SaveAsync(a, m => { m.Publisher = "Neu"; m.Series = "T"; });
            await SaveAsync(b, m => { m.Publisher = "Neu"; m.Series = "T"; });
        }

        Wire();
        var cut = _ctx.Render<ChangeLogPage>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("[data-testid=changelog-group]"), g => g.GetAttribute("data-job") == job.ToString()), TimeSpan.FromSeconds(10));
        var group = cut.FindAll("[data-testid=changelog-group]").First(g => g.GetAttribute("data-job") == job.ToString());
        group.QuerySelector("[data-testid=cl-group-select]")!.Change(true);
        cut.WaitForAssertion(() => Assert.Equal("2 Einträge ausgewählt", cut.Find("[data-testid=cl-selected-count]").TextContent), TimeSpan.FromSeconds(10));

        cut.WaitForElement("[data-testid=cl-field-check][data-field=Publisher]", TimeSpan.FromSeconds(10)).Change(true);
        cut.WaitForElement("[data-testid=cl-restore-fields]", TimeSpan.FromSeconds(10)).Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid=restore-line]").Count), TimeSpan.FromSeconds(10));
        cut.Find("[data-testid=restore-apply]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=cl-restorebar]")), TimeSpan.FromSeconds(10));
        var mdA = await ReadAsync(a);
        var mdB = await ReadAsync(b);
        Assert.Equal(("Alt A", "T"), (mdA.Publisher, mdA.Series));
        Assert.Equal(("Alt B", "T"), (mdB.Publisher, mdB.Series));
    }

    [Fact]
    public async Task PageShowsTheFieldDiffInTheDetailAndTrashItems()
    {
        var path = Comic("conv.cbz");
        await SaveAsync(path, m => m.Publisher = "Alt");
        var original = Path.Combine(BaseDirectory, "src.cbr");
        File.WriteAllText(original, "RAR");
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Convert, PathBefore = path, Blobs = [new ChangeBlobInput(ChangeBlobKind.TrashFile, null, "conv.cbr", SourcePath: original)] }, Ct);
        await Log.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = path }, Ct);
        Wire();
        var cut = _ctx.Render<ChangeLogPage>();

        cut.FindAll(".cb-cl-click")[0].Click();
        Assert.NotNull(cut.Find("[data-testid=cl-trash]"));
        cut.FindAll(".cb-cl-click")[1].Click();

        Assert.Contains("Verlag", cut.Find("[data-testid=cl-detail-fields]").TextContent);
        Assert.Contains("Alt", cut.Find("[data-testid=cl-detail-field]").TextContent);
    }

    [Fact]
    public async Task EntriesCanBeShownUngrouped()
    {
        var a = Comic("a.cbz");
        await SaveAsync(a, m => m.Publisher = "Alt");
        await JobEditAsync(a, "Neu");
        Wire();
        var cut = _ctx.Render<ChangeLogPage>();
        Assert.Equal(2, cut.FindAll("[data-testid=changelog-group]").Count);

        cut.Find("[data-testid=cl-group]").Change(false);

        Assert.Single(cut.FindAll("[data-testid=changelog-group]"));
        Assert.Equal(2, cut.FindAll("[data-testid=changelog-row]").Count);
    }

    [Fact]
    public void PageWithoutAChangeLogShowsAWarning()
    {
        Wire(withLog: false);

        var cut = _ctx.Render<ChangeLogPage>();

        Assert.NotNull(cut.Find("[data-testid=changelog-unavailable]"));
    }

    [Fact]
    public void RestorePanelReportsAnUnavailableFile()
    {
        var path = Comic();
        Wire();
        var cut = _ctx.Render<RestorePanel>(p => p.Add(x => x.Request, new RestoreRequest { EntryIds = [999999] }));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=restore-nothing]")), TimeSpan.FromSeconds(10));
    }
}
