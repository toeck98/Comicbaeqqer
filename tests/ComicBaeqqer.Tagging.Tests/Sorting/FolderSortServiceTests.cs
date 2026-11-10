#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Sorting;

namespace ComicBaeqqer.Tagging.Tests.Sorting;

// Plan 14 (package S1): sorting tagged files into folders by their tags where they lie.
public sealed class FolderSortServiceTests
{
    private static FolderSortRow Row(FolderSortPlan plan, string path) => plan.Rows.Single(r => r.Source == path);

    // ------------------------------------------------------------------------------------------------ folder template

    [Fact]
    public async Task OneLevel_MovesTheFileIntoTheSeriesFolderAndKeepsItsName()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("batman_01.cbz", "Batman");
        var job = Guid.NewGuid();

        var plan = await rig.PreviewAsync(rig.Request(path));
        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.WillMove, row.Status);
        Assert.Equal(rig.InDown("Batman/batman_01.cbz"), row.Target);
        Assert.Equal(rig.Down, row.BaseFolder);
        Assert.Equal([rig.InDown("Batman")], row.NewFolders);
        Assert.True(row.Selected);

        var run = await rig.Service.ExecuteAsync(plan, job, null, CancellationToken.None);

        Assert.Equal(1, run.Moved);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(rig.InDown("Batman/batman_01.cbz")));
        var entries = await rig.EntriesAsync(job);
        var move = Assert.Single(entries, e => e.Action == ChangeAction.SortIntoFolder);
        Assert.Equal(ChangeState.Done, move.State);
        Assert.Contains(entries, FolderSortService.IsCreatedFolderEntry);
        Assert.Contains(rig.Filing.Seen, e => e.Kind == Core.FileSystem.FileEventKind.Moved && e.Path == path);
    }

    [Fact]
    public async Task SeveralLevels_FromTheTemplate()
    {
        using var rig = new SortRig();
        rig.Settings.FolderSort.FolderTemplate = "{publisher}/{series} ({volume})";
        var path = rig.Tagged("b.cbz", "Batman", moreTags: "<Publisher>DC</Publisher><Volume>2016</Volume>");

        var plan = await rig.PreviewAsync(rig.Request(path));

        var row = Row(plan, path);
        Assert.Equal(rig.InDown("DC/Batman (2016)/b.cbz"), row.Target);
        Assert.Equal([rig.InDown("DC"), rig.InDown("DC/Batman (2016)")], row.NewFolders);
        await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);
        Assert.True(File.Exists(rig.InDown("DC/Batman (2016)/b.cbz")));
    }

    [Fact]
    public async Task TemplateOfTheRequestWinsOverTheSetting()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("b.cbz", "Batman", moreTags: "<Publisher>DC</Publisher>");

        var plan = await rig.PreviewAsync(rig.Request(path) with { FolderTemplate = "{publisher}" });

        Assert.Equal("{publisher}", plan.FolderTemplate);
        Assert.Equal(rig.InDown("DC/b.cbz"), Row(plan, path).Target);
    }

    [Fact]
    public async Task InvalidCharactersInTheTagsGiveOneCleanFolder()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("x.cbz", "AC/DC: Live?");

        var plan = await rig.PreviewAsync(rig.Request(path));

        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.WillMove, row.Status);
        var folder = Assert.Single(row.NewFolders);
        Assert.Equal(rig.Down, Path.GetDirectoryName(folder));
        Assert.Equal(-1, Path.GetFileName(folder).IndexOfAny(Path.GetInvalidFileNameChars()));
        Assert.DoesNotContain('/', Path.GetFileName(folder));
        await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);
        Assert.True(File.Exists(row.Target));
    }

    [Fact]
    public async Task InvalidTemplateIsReportedPerRowAndOnce()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("x.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path) with { FolderTemplate = "{series" });

        Assert.NotNull(plan.TemplateError);
        Assert.Equal(ComicBaeqqer.Core.Templates.TemplateErrorCode.MissingCloseBrace, plan.TemplateErrorDetail?.Code);
        Assert.Equal(plan.TemplateError, plan.TemplateErrorDetail?.Message);
        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.Error, row.Status);
        Assert.Equal(FolderSortErrorKind.TemplateInvalid, row.ErrorKind);
        Assert.False(row.Selected);
    }

    [Fact]
    public async Task AlsoRename_UsesTheFileNameOfTheRenameTemplateWithoutNestingItsFolders()
    {
        using var rig = new SortRig(); // rename template "{series}/{series} #{issue}"
        var path = rig.Tagged("saga_01.cbz", "Saga", "1");

        var plan = await rig.PreviewAsync(rig.Request(path) with { AlsoRename = true });

        Assert.Equal(rig.InDown("Saga/Saga #001.cbz"), Row(plan, path).Target);
        Assert.True(plan.AlsoRename);
    }

    // ---------------------------------------------------------------------------------------------------- base folder

    [Fact]
    public async Task Base_IsTheDownloadFolderAndEmptiedSubFoldersAreRemoved()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("new/sub/a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path));

        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
        Assert.False(Directory.Exists(rig.InDown("new")));
        Assert.Contains(rig.InDown("new/sub"), run.RemovedFolders);
        Assert.Contains(rig.InDown("new"), run.RemovedFolders);
        Assert.True(Directory.Exists(rig.Down));
    }

    [Fact]
    public async Task Base_IsTheDeepestOfNestedDownloadFolders()
    {
        using var rig = new SortRig();
        rig.Filing.UseCategoryFolders();
        var path = rig.Tagged("Comics/incoming/a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path));

        Assert.Equal(rig.InDown("Comics"), Row(plan, path).BaseFolder);
        Assert.Equal(rig.InDown("Comics/Saga/a.cbz"), Row(plan, path).Target);
    }

    [Fact]
    public async Task Base_IsTheTargetFolderOfTheLibrary()
    {
        using var rig = new SortRig();
        var path = rig.TaggedInLib("Comics/misc/a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path));

        Assert.True(File.Exists(rig.InLib("Comics/Saga/a.cbz")));
        Assert.False(Directory.Exists(rig.InLib("Comics/misc")));
        Assert.True(Directory.Exists(rig.InLib("Comics")));
        Assert.Equal(1, run.Moved);
    }

    [Fact]
    public async Task Base_IsTheOwnFolderOutsideDownloadAndTargetFolders()
    {
        using var rig = new SortRig();
        var path = rig.TaggedInLib("Other/a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path));

        Assert.Equal(rig.InLib("Other"), Row(plan, path).BaseFolder);
        Assert.Equal(rig.InLib("Other/Saga/a.cbz"), Row(plan, path).Target);
    }

    [Fact]
    public async Task Base_TheRootOfAShareIsValid()
    {
        using var rig = new SortRig();
        rig.Settings.Library.DownloadFolders = [];
        rig.Settings.Library.Targets = [];
        var inRoot = rig.TaggedInLib("a.cbz", "Saga");
        var elsewhere = rig.Tagged("deep/b.cbz", "Hulk");

        var own = await rig.SortAsync(rig.Request(inRoot));
        var custom = await rig.SortAsync(rig.Request(elsewhere) with { BaseFolder = FolderSortBase.Custom, CustomBaseFolder = rig.Lib });

        Assert.Equal(1, own.Moved);
        Assert.True(File.Exists(rig.InLib("Saga/a.cbz")));
        Assert.Equal(1, custom.Moved);
        Assert.True(File.Exists(rig.InLib("Hulk/b.cbz")));
        Assert.True(Directory.Exists(rig.Lib));
        Assert.True(Directory.Exists(rig.Down)); // the emptied share root is never removed
    }

    [Fact]
    public async Task Base_OwnFolderOption()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("x/a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path) with { BaseFolder = FolderSortBase.OwnFolder });

        Assert.Equal(1, run.Moved);
        Assert.True(File.Exists(rig.InDown("x/Saga/a.cbz")));
    }

    [Fact]
    public async Task Base_CustomFolderMustExist()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path) with { BaseFolder = FolderSortBase.Custom, CustomBaseFolder = rig.InLib("missing") });

        Assert.Equal(FolderSortErrorKind.BaseNotWritable, Row(plan, path).ErrorKind);
    }

    // -------------------------------------------------------------------------------------------------- already sorted

    [Fact]
    public async Task AlreadySorted_NothingHappens()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("Saga/a.cbz", "Saga");
        var job = Guid.NewGuid();

        var plan = await rig.PreviewAsync(rig.Request(path));
        Assert.Equal(FolderSortStatus.AlreadySorted, Row(plan, path).Status);
        Assert.False(Row(plan, path).Selected);
        var run = await rig.Service.ExecuteAsync(plan, job, null, CancellationToken.None);

        Assert.Equal("unchanged", Assert.Single(run.Batch.Files).Detail);
        Assert.True(File.Exists(path));
        Assert.DoesNotContain(await rig.EntriesAsync(job), e => e.Action == ChangeAction.SortIntoFolder);
    }

    [Fact]
    public async Task AlreadySorted_AfterRenameWithAFolderPart()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("Saga/Saga #001.cbz", "Saga"); // where "rename after tagging" with "{series}/{series} #{issue}" put it

        var plan = await rig.PreviewAsync(rig.Request(path));

        Assert.Equal(FolderSortStatus.AlreadySorted, Row(plan, path).Status);
    }

    [Fact]
    public async Task AlreadySorted_TheSecondRunChangesNothing()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");
        await rig.SortAsync(rig.Request(path));
        var sorted = rig.InDown("Saga/a.cbz");

        var second = await rig.PreviewAsync(rig.Request(sorted));
        var own = await rig.PreviewAsync(rig.Request(sorted) with { BaseFolder = FolderSortBase.OwnFolder });

        Assert.Equal(FolderSortStatus.AlreadySorted, Row(second, sorted).Status);
        Assert.Equal(FolderSortStatus.AlreadySorted, Row(own, sorted).Status); // never "Saga/Saga"
        Assert.Equal(0, second.MovingCount);
    }

    [Fact]
    public async Task AlreadySorted_IgnoresCaseAndUnicodeForm()
    {
        using var rig = new SortRig();
        var decomposed = "Café Comics";
        var path = rig.Tagged($"{decomposed.ToLowerInvariant()}/a.cbz", "Café Comics");

        var plan = await rig.PreviewAsync(rig.Request(path));

        Assert.Equal(FolderSortStatus.AlreadySorted, Row(plan, path).Status);
    }

    // ------------------------------------------------------------------------------------------- existing and similar

    [Fact]
    public async Task ExistingFolderInAnotherCasingIsReused()
    {
        using var rig = new SortRig();
        Directory.CreateDirectory(rig.InDown("batman (2016)"));
        var path = rig.Tagged("new/a.cbz", "Batman (2016)");

        var plan = await rig.PreviewAsync(rig.Request(path));

        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.WillMove, row.Status);
        Assert.Equal(rig.InDown("batman (2016)/a.cbz"), row.Target);
        Assert.Empty(row.NewFolders);
        Assert.False(row.CreatesFolder);
    }

    [Fact]
    public async Task SimilarFolderIsOnlySuggested()
    {
        using var rig = new SortRig();
        Directory.CreateDirectory(rig.InDown("The Saga (2012)"));
        var path = rig.Tagged("a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path));

        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.SimilarFolder, row.Status);
        Assert.Equal([rig.InDown("The Saga (2012)")], row.SimilarFolders);
        Assert.Equal(rig.InDown("Saga/a.cbz"), row.Target);
        Assert.True(row.Selected);
        Assert.Contains("The Saga (2012)", FolderSortText.StatusText(row), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SimilarFolderIsUsedWhenChosen()
    {
        using var rig = new SortRig();
        Directory.CreateDirectory(rig.InDown("The Saga (2012)"));
        var path = rig.Tagged("a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path) with { SimilarChoices = new Dictionary<string, string> { [path] = rig.InDown("The Saga (2012)") } });
        await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);

        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.WillMove, row.Status);
        Assert.Equal(rig.InDown("The Saga (2012)"), row.UsedSimilarFolder);
        Assert.True(File.Exists(rig.InDown("The Saga (2012)/a.cbz")));
        Assert.False(Directory.Exists(rig.InDown("Saga")));
    }

    // ---------------------------------------------------------------------------------------------------- missing data

    [Fact]
    public async Task MissingSeries_IsNotMoved()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "");

        var run = await rig.SortAsync(rig.Request(path));

        Assert.True(File.Exists(path));
        Assert.Equal("missing-data", Assert.Single(run.Batch.Files).Detail);
        var plan = await rig.PreviewAsync(rig.Request(path));
        Assert.Equal(FolderSortStatus.MissingData, Row(plan, path).Status);
        Assert.Equal([FilingFields.Series], Row(plan, path).MissingFields);
        Assert.Equal("fehlende Angaben: Serie", FolderSortText.Reason(Row(plan, path)));
        Assert.Empty(Directory.EnumerateDirectories(rig.Down)); // no folder "Unbekannt"
    }

    [Fact]
    public async Task RequiredFieldsFromTheSettings()
    {
        using var rig = new SortRig();
        rig.Settings.FolderSort.RequiredFields = [FilingFields.Series, FilingFields.Publisher];
        var path = rig.Tagged("a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path));

        Assert.Equal([FilingFields.Publisher], Row(plan, path).MissingFields);
        Assert.Equal("fehlende Angaben: Verlag", FolderSortText.Reason(Row(plan, path)));
    }

    [Fact]
    public async Task EmptyFolderName_IsMissingData()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path) with { FolderTemplate = "{publisher}", RequiredFields = [] });

        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.MissingData, row.Status);
        Assert.True(row.EmptyFolderName);
        Assert.Equal("fehlende Angaben: Ordnername leer", FolderSortText.Reason(row));
    }

    // -------------------------------------------------------------------------------------------------------- conflicts

    [Fact]
    public async Task TargetExists_IsSkippedByDefault()
    {
        using var rig = new SortRig();
        var existing = rig.Filing.Plain("Saga/a.cbz", "existing");
        var path = rig.Tagged("new/a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path));
        var row = Row(plan, path);
        Assert.Equal(FolderSortStatus.TargetExists, row.Status);
        Assert.Equal(FolderSortConflictChoice.Skip, row.ConflictChoice);
        Assert.False(row.Selected);
        var run = await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal("conflict", Assert.Single(run.Batch.Files).Detail);
        Assert.True(File.Exists(path));
        Assert.Equal("existing", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task TargetExists_NumberAppendsAFreeNumber()
    {
        using var rig = new SortRig();
        var existing = rig.Filing.Plain("Saga/a.cbz", "existing");
        var path = rig.Tagged("new/a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(path) with { ConflictChoices = new Dictionary<string, FolderSortConflictChoice> { [path] = FolderSortConflictChoice.Number } });
        Assert.True(Row(plan, path).Selected);
        var run = await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);

        var result = Assert.Single(run.Batch.Files);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(rig.InDown("Saga/a (1).cbz"), result.NewPath);
        Assert.Equal("existing", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task TwoFilesWithTheSameTarget_TheSecondIsAConflict()
    {
        using var rig = new SortRig();
        var first = rig.Tagged("x/a.cbz", "Saga");
        var second = rig.Tagged("y/a.cbz", "Saga");

        var plan = await rig.PreviewAsync(rig.Request(first, second));

        Assert.Equal(FolderSortStatus.WillMove, Row(plan, first).Status);
        Assert.Equal(FolderSortStatus.TargetExists, Row(plan, second).Status);
        await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);
        Assert.True(File.Exists(second));
    }

    [Fact]
    public async Task NeverOverwrites_EvenWhenThePreviewIsStale()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");
        var plan = await rig.PreviewAsync(rig.Request(path));
        var intruder = rig.Filing.Plain("Saga/a.cbz", "arrived meanwhile");

        var run = await rig.Service.ExecuteAsync(plan, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal("conflict", Assert.Single(run.Batch.Files).Detail);
        Assert.True(File.Exists(path));
        Assert.Equal("arrived meanwhile", await File.ReadAllTextAsync(intruder));
    }

    // ---------------------------------------------------------------------------------------------------- empty folders

    [Fact]
    public async Task EmptyFolders_StayWhenSwitchedOff()
    {
        using var rig = new SortRig();
        rig.Settings.FolderSort.RemoveEmptyFolders = false;
        var path = rig.Tagged("new/a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path));

        Assert.Empty(run.RemovedFolders);
        Assert.True(Directory.Exists(rig.InDown("new")));
    }

    [Fact]
    public async Task EmptyFolders_NeverTheDownloadFolderTheBaseOrTheRoot()
    {
        using var rig = new SortRig();
        rig.Filing.UseCategoryFolders();
        Directory.CreateDirectory(rig.InLib("Sorted"));
        var inDownloadFolder = rig.Tagged("Comics/a.cbz", "Saga");
        var inRoot = rig.Tagged("b.cbz", "Hulk");

        var run = await rig.SortAsync(rig.Request(inDownloadFolder, inRoot) with { BaseFolder = FolderSortBase.Custom, CustomBaseFolder = rig.InLib("Sorted") });

        Assert.Equal(2, run.Moved);
        Assert.True(Directory.Exists(rig.InDown("Comics"))); // a download folder, empty now
        Assert.True(Directory.Exists(rig.Down));
        Assert.True(Directory.Exists(rig.InLib("Sorted")));
        Assert.Empty(run.RemovedFolders);
    }

    [Fact]
    public async Task EmptyFolders_TheOwnFolderAsBaseStays()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("x/a.cbz", "Saga");

        var run = await rig.SortAsync(rig.Request(path) with { BaseFolder = FolderSortBase.OwnFolder });

        Assert.Empty(run.RemovedFolders);
        Assert.True(Directory.Exists(rig.InDown("x")));
    }

    // ------------------------------------------------------------------------------------------------- read-only share

    [Fact]
    public async Task ReadOnlyShare_IsNotSorted()
    {
        using var rig = new SortRig(readOnlyLibrary: true);
        var inReadOnly = rig.TaggedInLib("Other/a.cbz", "Saga");
        var toReadOnly = rig.Tagged("b.cbz", "Saga");

        var own = await rig.PreviewAsync(rig.Request(inReadOnly));
        var custom = await rig.PreviewAsync(rig.Request(toReadOnly) with { BaseFolder = FolderSortBase.Custom, CustomBaseFolder = rig.Lib });
        var fromReadOnly = await rig.PreviewAsync(rig.Request(inReadOnly) with { BaseFolder = FolderSortBase.Custom, CustomBaseFolder = rig.Down });

        Assert.Equal(FolderSortErrorKind.BaseNotWritable, Row(own, inReadOnly).ErrorKind);
        Assert.Equal(FolderSortErrorKind.BaseNotWritable, Row(custom, toReadOnly).ErrorKind);
        Assert.Equal(FolderSortErrorKind.SourceNotWritable, Row(fromReadOnly, inReadOnly).ErrorKind);
        Assert.Equal("Basisordner nicht beschreibbar", FolderSortText.Reason(Row(own, inReadOnly)));
        Assert.Equal(0, own.MovingCount + custom.MovingCount + fromReadOnly.MovingCount);
    }

    // ------------------------------------------------------------------------------------------------------------- undo

    [Fact]
    public async Task Undo_PutsTheFilesBackAndRemovesTheCreatedFolders()
    {
        using var rig = new SortRig();
        rig.Settings.FolderSort.FolderTemplate = "{publisher}/{series}";
        var path = rig.Tagged("new/sub/a.cbz", "Saga", moreTags: "<Publisher>Image</Publisher>");
        var job = Guid.NewGuid();
        await rig.SortAsync(rig.Request(path), job);
        Assert.True(File.Exists(rig.InDown("Image/Saga/a.cbz")));
        Assert.False(Directory.Exists(rig.InDown("new")));
        Assert.True(await rig.Service.HasSortMovesAsync(job, CancellationToken.None));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.Equal(BatchKind.SortIntoFolder, undo.Kind);
        Assert.True(File.Exists(path));
        Assert.False(Directory.Exists(rig.InDown("Image")));
        Assert.True(Directory.Exists(rig.Down));
        Assert.All((await rig.EntriesAsync(job)).Where(e => e.Action == ChangeAction.SortIntoFolder || FolderSortService.IsCreatedFolderEntry(e)), e => Assert.NotNull(e.RevertedUtc));
        Assert.False(await rig.Service.HasSortMovesAsync(job, CancellationToken.None));
    }

    [Fact]
    public async Task Undo_KeepsFoldersThatExistedOrGotOtherContent()
    {
        using var rig = new SortRig();
        Directory.CreateDirectory(rig.InDown("Saga"));
        var first = rig.Tagged("x/a.cbz", "Saga");
        var second = rig.Tagged("y/b.cbz", "Hulk");
        var job = Guid.NewGuid();
        await rig.SortAsync(rig.Request(first, second), job);
        await File.WriteAllTextAsync(rig.InDown("Hulk/mine.txt"), "added later");

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.True(Directory.Exists(rig.InDown("Saga"))); // existed before
        Assert.True(File.Exists(rig.InDown("Hulk/mine.txt")));
    }

    [Fact]
    public async Task Undo_LeavesFilingJobsAlone()
    {
        using var rig = new SortRig();
        var path = rig.Tagged("a.cbz", "Saga");
        var job = Guid.NewGuid();
        await rig.SortAsync(rig.Request(path), job);

        var filingUndo = await rig.Filing.Service.UndoAsync(job, CancellationToken.None);

        Assert.Empty(filingUndo.Files);
        Assert.True(File.Exists(rig.InDown("Saga/a.cbz")));
    }

    // ------------------------------------------------------------------------------------------------------- summaries

    [Fact]
    public async Task PreviewSummaryCountsFoldersAndStates()
    {
        using var rig = new SortRig();
        var a = rig.Tagged("a.cbz", "Saga");
        var b = rig.Tagged("b.cbz", "Saga", "2");
        var c = rig.Tagged("c.cbz", "Hulk");
        var sorted = rig.Tagged("Saga/d.cbz", "Saga");
        var missing = rig.Tagged("e.cbz", "");

        var plan = await rig.PreviewAsync(rig.Request(a, b, c, sorted, missing));

        Assert.Equal("3 Dateien werden in 2 Ordner verschoben (1 neu), 1 schon einsortiert, 1 fehlende Angaben", FolderSortText.PreviewSummary(plan));
    }
}
