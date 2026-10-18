#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Library;

// Plan 09 section 9.1 (package D2): preview with readiness check, conflicts, warnings; job with move / verified copy; undo; extras.
public sealed class LibraryFilingTests
{
    // ---- preview ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_BuildsTheTargetFromTheRenameTemplateByDefault()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("new/saga1.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var row = Assert.Single(preview.Rows);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), row.Target);
        Assert.Equal("{series}/{series} #{issue}", preview.Template);
        Assert.True(row.Ready);
        Assert.True(row.Selected);
        Assert.Equal(FilingConflict.None, row.Conflict);
        Assert.Equal("Saga", row.Series);
        Assert.Equal("comic", row.Category);
        Assert.Null(preview.TemplateError);
    }

    [Fact]
    public async Task Preview_UsesTheFilingTemplateOfTheSettingsAndTheOverrideOfTheRun()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("saga1.cbz", "Saga", "7");
        rig.Settings.Library.FilingTemplate = "Serien/{series} - {issue}";

        var fromSettings = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);
        var overridden = await rig.Service.PreviewAsync([path], rig.Request("{series}/Heft {issue}"), CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Serien/Saga - 007.cbz"), fromSettings.Rows[0].Target);
        Assert.Equal(rig.InLib("Comics/Saga/Heft 007.cbz"), overridden.Rows[0].Target);
    }

    [Fact]
    public async Task Preview_TemplateErrorIsReportedAndBlocksTheRows()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz");

        var preview = await rig.Service.PreviewAsync([path], rig.Request("{series"), CancellationToken.None);

        Assert.NotNull(preview.TemplateError);
        Assert.False(preview.Rows[0].CanRun);
        Assert.False(preview.Rows[0].Selected);
        Assert.Contains("template", preview.Rows[0].Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Preview_FilesWithoutTheRequiredFieldsAreNotReadyAndDeselected()
    {
        using var rig = new FilingRig();
        var untagged = rig.Untagged("raw.cbz");
        var noNumber = rig.Tagged("n.cbz", "Saga", number: null);

        var preview = await rig.Service.PreviewAsync([untagged, noNumber], rig.Request(), CancellationToken.None);

        Assert.All(preview.Rows, r => Assert.False(r.Ready));
        Assert.All(preview.Rows, r => Assert.False(r.Selected));
        Assert.Equal(["series", "issue"], preview.Rows[0].MissingFields);
        Assert.Equal(["issue"], preview.Rows[1].MissingFields);
    }

    [Fact]
    public async Task Preview_RequiredFieldsAreConfigurable()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz");

        var ready = await rig.Service.PreviewAsync([path], rig.Request(required: ["series"]), CancellationToken.None);
        var none = await rig.Service.PreviewAsync([path], rig.Request(required: []), CancellationToken.None);
        var needsYear = await rig.Service.PreviewAsync([path], rig.Request(required: ["series", "issue", "year", "publisher", "comicvine"]), CancellationToken.None);

        Assert.True(ready.Rows[0].Ready);
        Assert.True(none.Rows[0].Ready);
        Assert.False(needsYear.Rows[0].Ready);
        Assert.Equal(["comicvine", "year", "publisher"], needsYear.Rows[0].MissingFields);
    }

    [Fact]
    public async Task Preview_TheSettingsDecideTheRequiredFieldsWhenTheRunDoesNotOverride()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.RequiredFields = ["series", "year"];
        var path = rig.Tagged("a.cbz");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.Equal(["year"], preview.Rows[0].MissingFields);
    }

    [Fact]
    public async Task Preview_CategoryCanBeSwitchedPerFile()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Berserk", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(categories: new Dictionary<string, string> { [path] = "Manga" }), CancellationToken.None);

        Assert.Equal("manga", preview.Rows[0].Category);
        Assert.Equal(rig.InLib("Manga/Berserk/Berserk #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task Preview_NoTargetFolderForTheCategoryIsAnErrorWithAWarning()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.Targets.RemoveAll(t => t.Category == "manga");
        var path = rig.Tagged("a.cbz");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(categories: new Dictionary<string, string> { [path] = "manga" }), CancellationToken.None);

        var row = preview.Rows[0];
        Assert.False(row.CanRun);
        Assert.False(row.Selected);
        Assert.Contains(row.Warnings, w => w.Code == FilingWarnings.NoTargetFolder);
    }

    [Fact]
    public async Task Preview_TargetInAReadOnlyShareIsWarnedAboutAndNotExecutable()
    {
        using var rig = new FilingRig(readOnlyLibrary: true);
        var path = rig.Tagged("a.cbz");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.Contains(preview.Rows[0].Warnings, w => w.Code == FilingWarnings.ReadOnlyTarget);
        Assert.False(preview.Rows[0].CanRun);
        Assert.False(preview.Rows[0].Selected);
    }

    [Fact]
    public async Task Preview_TooLongNamesAreWarnedAbout()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", new string('x', 400), "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request("{series}/{series}"), CancellationToken.None);

        Assert.Contains(preview.Rows[0].Warnings, w => w.Code == FilingWarnings.NameTooLong);
    }

    [Fact]
    public async Task Preview_InvalidCharactersAreReplacedAndWarnedAbout()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Who? Me: Yes", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var row = preview.Rows[0];
        Assert.Contains(row.Warnings, w => w.Code == FilingWarnings.InvalidCharacters);
        Assert.True(row.CanRun);
        Assert.DoesNotContain('?', Path.GetFileName(row.Target!));
        Assert.DoesNotContain(':', Path.GetFileName(row.Target!));
    }

    [Fact]
    public async Task Preview_AFileThatAlreadyIsAtItsTargetIsNotExecuted()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("x.cbz", "Saga", "1");
        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(path, target);

        var preview = await rig.Service.PreviewAsync([target], rig.Request(), CancellationToken.None);

        Assert.True(preview.Rows[0].AlreadyInPlace);
        Assert.False(preview.Rows[0].CanRun);
        Assert.False(preview.Rows[0].Selected);
    }

    [Fact]
    public async Task Preview_MissingSourceAndTwoSourcesWithTheSameTarget()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var b = rig.Tagged("b.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([a, b, Path.Combine(rig.Down, "gone.cbz")], rig.Request(), CancellationToken.None);

        Assert.Equal(FilingConflict.None, preview.Rows[0].Conflict);
        Assert.Equal(FilingConflict.Different, preview.Rows[1].Conflict);
        Assert.NotNull(preview.Rows[2].Error);
        Assert.False(preview.Rows[2].Selected);
    }

    [Fact]
    public async Task Preview_ExistingTargetIsADuplicateWhenTheContentIsTheSameElseDifferent()
    {
        using var rig = new FilingRig();
        var same = rig.Tagged("same.cbz", "Saga", "1");
        var other = rig.Tagged("other.cbz", "Saga", "2");
        var targetSame = rig.InLib("Comics/Saga/Saga #001.cbz");
        var targetOther = rig.InLib("Comics/Saga/Saga #002.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(targetSame)!);
        File.Copy(same, targetSame);
        File.WriteAllText(targetOther, "something else entirely");

        var preview = await rig.Service.PreviewAsync([same, other], rig.Request(), CancellationToken.None);

        Assert.Equal(FilingConflict.Duplicate, preview.Rows[0].Conflict);
        Assert.Equal(FilingConflict.Different, preview.Rows[1].Conflict);
        Assert.Equal(FilingResolution.Skip, preview.Rows[0].Resolution);
        Assert.Equal(FilingResolution.Skip, preview.Rows[1].Resolution);
    }

    // ---- run: move ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Run_MovesSelectedFilesPublishesEventsAndRecordsTheJob()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("new/a.cbz", "Saga", "1");
        var b = rig.Tagged("new/b.cbz", "Saga", "2");
        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, run.Batch.Outcome);
        Assert.Equal(BatchKind.MoveToLibrary, run.Batch.Kind);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #002.cbz")));
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), run.Batch.Files[0].NewPath);
        Assert.Equal(a, run.Batch.Files[0].Path);
        Assert.Contains(rig.Seen, e => e.Kind == ComicBaeqqer.Core.FileSystem.FileEventKind.Moved && e.Path == a && e.NewPath == rig.InLib("Comics/Saga/Saga #001.cbz"));
        var entries = await rig.EntriesAsync(run.JobId);
        Assert.Equal(2, entries.Count(e => e.Action == ChangeAction.MoveToLibrary && e.State == ChangeState.Done));
    }

    [Fact]
    public async Task Run_NotSelectedAndNotReadyRowsAreSkipped()
    {
        using var rig = new FilingRig();
        var ready = rig.Tagged("a.cbz", "Saga", "1");
        var deselected = rig.Tagged("b.cbz", "Saga", "2");
        var notReady = rig.Tagged("c.cbz", "Saga", "3");
        var preview = await rig.Service.PreviewAsync([ready, deselected, notReady], rig.Request(required: ["series"]), CancellationToken.None);
        var needsYear = await rig.Service.PreviewAsync([notReady], rig.Request(required: ["year"]), CancellationToken.None);
        preview = preview with { Rows = [preview.Rows[0], preview.Rows[1] with { Selected = false }, needsYear.Rows[0]] };

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.Equal("not-selected", run.Batch.Files[1].Detail);
        Assert.True(File.Exists(deselected));
        Assert.False(needsYear.Rows[0].Selected); // not ready rows start deselected ...
        Assert.Equal(OperationStatus.Skipped, run.Batch.Files[2].Status); // ... and stay untouched while they are
        Assert.True(File.Exists(notReady));

        var chosen = await rig.Service.RunAsync(needsYear with { Rows = [needsYear.Rows[0] with { Selected = true }] }, rig.Run(), null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, chosen.Batch.Files[0].Status); // ... unless the user selects them on purpose
        Assert.False(File.Exists(notReady));
    }

    [Fact]
    public async Task Run_DryRunChangesNothing()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, new FilingRunOptions { Context = rig.Context() with { DryRun = true } }, null, CancellationToken.None);

        Assert.Equal("dry-run", run.Batch.Files[0].Detail);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), run.Batch.Files[0].NewPath);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
    }

    [Fact]
    public async Task Run_MissingSourceIsSkippedNotFailed()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);
        File.Delete(a);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, run.Batch.Files[0].Status);
        Assert.Equal("missing", run.Batch.Files[0].Detail);
    }

    [Fact]
    public async Task Run_ReportsProgressForEveryFile()
    {
        using var rig = new FilingRig();
        var paths = new[] { rig.Tagged("a.cbz", "Saga", "1"), rig.Tagged("b.cbz", "Saga", "2") };
        var preview = await rig.Service.PreviewAsync(paths, rig.Request(), CancellationToken.None);
        var reports = new List<BatchProgress>();

        await rig.Service.RunAsync(preview, rig.Run(), new Progress(reports), CancellationToken.None);

        Assert.Equal(2, reports.Count(r => r.Completed is not null));
        Assert.All(reports, r => Assert.Equal(2, r.Total));
    }

    // ---- run: conflicts -------------------------------------------------------------------------------------------------

    private static async Task<(FilingRig Rig, string Source, string Target, FilingPreview Preview)> ConflictSetup(bool duplicate)
    {
        var rig = new FilingRig();
        var source = rig.Tagged("src.cbz", "Saga", "1");
        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (duplicate)
        {
            File.Copy(source, target);
        }
        else
        {
            File.WriteAllText(target, "existing different file");
        }

        var preview = await rig.Service.PreviewAsync([source], rig.Request(), CancellationToken.None);
        return (rig, source, target, preview);
    }

    private static FilingPreview With(FilingPreview preview, FilingResolution resolution) =>
        preview with { Rows = [.. preview.Rows.Select(r => r with { Resolution = resolution })] };

    [Fact]
    public async Task Conflict_DifferentFileIsSkippedByDefault()
    {
        var (rig, source, target, preview) = await ConflictSetup(duplicate: false);
        using var _ = rig;

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, run.Batch.Files[0].Status);
        Assert.Equal("conflict", run.Batch.Files[0].Detail);
        Assert.True(File.Exists(source));
        Assert.Equal("existing different file", File.ReadAllText(target));
    }

    [Fact]
    public async Task Conflict_KeepBothFilesWithTheSuffix()
    {
        var (rig, source, target, preview) = await ConflictSetup(duplicate: false);
        using var _ = rig;

        var run = await rig.Service.RunAsync(With(preview, FilingResolution.KeepBoth), rig.Run(), null, CancellationToken.None);

        var expected = rig.InLib("Comics/Saga/Saga #001 (1).cbz");
        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.Equal(expected, run.Batch.Files[0].NewPath);
        Assert.Equal("conflict-renamed", run.Batch.Files[0].Detail);
        Assert.True(File.Exists(expected));
        Assert.False(File.Exists(source));
        Assert.Equal("existing different file", File.ReadAllText(target));
    }

    [Fact]
    public async Task Conflict_ReplaceMovesTheExistingFileToTheTrashFirst()
    {
        var (rig, source, target, preview) = await ConflictSetup(duplicate: false);
        using var _ = rig;
        var sourceBytes = File.ReadAllBytes(source);

        var run = await rig.Service.RunAsync(With(preview, FilingResolution.Replace), rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.Equal("replaced", run.Batch.Files[0].Detail);
        Assert.Equal(sourceBytes, File.ReadAllBytes(target));
        Assert.False(File.Exists(source));
        var entries = await rig.EntriesAsync(run.JobId);
        var trash = entries.Single(e => e.Action == ChangeAction.Other);
        var blobs = await rig.Log!.GetBlobsAsync(trash.Id, CancellationToken.None);
        var blob = Assert.Single(blobs);
        Assert.Equal(ChangeBlobKind.TrashFile, blob.Kind);
        Assert.Equal("existing different file", System.Text.Encoding.UTF8.GetString((await rig.Log.ReadBlobAsync(blob.Id, CancellationToken.None))!));
    }

    [Fact]
    public async Task Conflict_ReplaceWithoutATrashKeepsBothUntouched()
    {
        var (rig, source, target, preview) = await ConflictSetup(duplicate: false);
        using var _ = rig;
        rig.Settings.History.KeepTrash = false;

        var run = await rig.Service.RunAsync(With(preview, FilingResolution.Replace), rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, run.Batch.Files[0].Status);
        Assert.Equal("trash-failed", run.Batch.Files[0].Detail);
        Assert.True(File.Exists(source));
        Assert.Equal("existing different file", File.ReadAllText(target));
    }

    [Fact]
    public async Task Conflict_DuplicateIsSkippedByDefaultAndItsSourceCanGoToTheTrash()
    {
        var (rig, source, target, preview) = await ConflictSetup(duplicate: true);
        using var _ = rig;

        var skipped = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);
        Assert.Equal("duplicate", skipped.Batch.Files[0].Detail);
        Assert.True(File.Exists(source));

        var trashed = await rig.Service.RunAsync(With(preview, FilingResolution.TrashSource), rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, trashed.Batch.Files[0].Status);
        Assert.Equal("duplicate-trashed", trashed.Batch.Files[0].Detail);
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(target));
        Assert.Contains(rig.Seen, e => e.Kind == ComicBaeqqer.Core.FileSystem.FileEventKind.Deleted && e.Path == source);
        var entry = (await rig.EntriesAsync(trashed.JobId)).Single();
        Assert.Single(await rig.Log!.GetBlobsAsync(entry.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Conflict_AStalePreviewIsRecheckedAtExecutionTime()
    {
        using var rig = new FilingRig();
        var source = rig.Tagged("src.cbz", "Saga", "1");
        var preview = await rig.Service.PreviewAsync([source], rig.Request(), CancellationToken.None);
        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "appeared meanwhile");

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal("conflict", run.Batch.Files[0].Detail);
        Assert.Equal("appeared meanwhile", File.ReadAllText(target));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task Conflict_TwoSourcesWithTheSameTargetKeepBothWhenAsked()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz", "Saga", "1", pages: 2);
        var b = rig.Tagged("b.cbz", "Saga", "1", pages: 3);
        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(), CancellationToken.None);
        preview = preview with { Rows = [preview.Rows[0], preview.Rows[1] with { Resolution = FilingResolution.KeepBoth }] };

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001 (1).cbz")));
        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
    }

    // ---- run: different volume ---------------------------------------------------------------------------------------

    [Fact]
    public async Task CrossVolume_CopiesVerifiesAndRemovesTheSource()
    {
        var io = new FakeFilingIo { SameVolume = false };
        using var rig = new FilingRig(io);
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var bytes = File.ReadAllBytes(a);
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.Equal("copied", run.Batch.Files[0].Detail);
        Assert.Equal(1, io.Copies);
        Assert.Equal(bytes, File.ReadAllBytes(target));
        Assert.False(File.Exists(a));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, ".*.tmp"));
        Assert.Equal(1, (await rig.EntriesAsync(run.JobId)).Count(e => e.State == ChangeState.Done && !LibraryFilingService.IsCreatedFolderEntry(e)));
    }

    [Theory]
    [InlineData("truncate")]
    [InlineData("flip")]
    [InlineData("throw")]
    public async Task CrossVolume_AFailingCopyKeepsTheSourceAndLeavesNothingBehind(string fault)
    {
        var io = new FakeFilingIo { SameVolume = false, Fault = fault };
        using var rig = new FilingRig(io);
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var bytes = File.ReadAllBytes(a);
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        var result = run.Batch.Files[0];
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains(a, result.Message);
        Assert.Equal(bytes, File.ReadAllBytes(a));
        var folder = Path.GetDirectoryName(rig.InLib("Comics/Saga/Saga #001.cbz"))!;
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.Empty(Directory.Exists(folder) ? Directory.EnumerateFiles(folder) : []);
        Assert.Equal(BatchOutcome.CompletedWithErrors, run.Batch.Outcome);
        Assert.DoesNotContain(rig.Seen, e => e.Kind == ComicBaeqqer.Core.FileSystem.FileEventKind.Moved);
        // the folder entry (plan 12 12.3) only says that the series folder was created
        Assert.All((await rig.EntriesAsync(run.JobId)).Where(e => !LibraryFilingService.IsCreatedFolderEntry(e)), e => Assert.NotEqual(ChangeState.Done, e.State));
    }

    [Fact]
    public async Task CrossVolume_AFailingCopyOfOneFileDoesNotStopTheOthers()
    {
        var io = new FakeFilingIo { SameVolume = false, Fault = "flip" };
        using var rig = new FilingRig(io);
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var b = rig.Tagged("b.cbz", "Saga", "2");
        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(), CancellationToken.None);
        var calls = 0;
        var flaky = new FlakyIo(io, () => ++calls == 1);

        var service = new LibraryFilingService(rig.Tagging, new ComicBaeqqer.Core.Renaming.FileRenamer(new ComicBaeqqer.Core.Renaming.MetadataTemplateFormatter(), rig.Policy), rig.Policy, rig.Ops, rig.Locks, rig.Events, new ComicBaeqqer.Core.FileSystem.ComicFileScanner(rig.Policy), flaky, rig.Log);
        var run = await service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.WriteFailed, run.Batch.Files[0].Status);
        Assert.Equal(OperationStatus.Success, run.Batch.Files[1].Status);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(b));
    }

    [Fact]
    public async Task CrossVolume_AnUnremovableSourceTakesTheCopyBackSoOnlyOneFileExists()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // relies on the Windows sharing rules (a reader without FileShare.Delete blocks the deletion)
        }

        var io = new FakeFilingIo { SameVolume = false };
        using var rig = new FilingRig(io);
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        FilingRunResult run;
        using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);
        }

        Assert.Equal(OperationStatus.WriteFailed, run.Batch.Files[0].Status);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
    }

    [Fact]
    public async Task CrossVolume_KeepBothClaimsTheSuffixedName()
    {
        var io = new FakeFilingIo { SameVolume = false };
        using var rig = new FilingRig(io);
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "other");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(With(preview, FilingResolution.KeepBoth), rig.Run(), null, CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga/Saga #001 (1).cbz"), run.Batch.Files[0].NewPath);
        Assert.Equal("other", File.ReadAllText(target));
        Assert.False(File.Exists(a));
    }

    // ---- undo ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Undo_MovesTheFilesBackAndMarksTheEntriesReverted()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("new/a.cbz", "Saga", "1");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);
        rig.Seen.Clear();

        var undo = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, undo.Outcome);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.Contains(rig.Seen, e => e.Kind == ComicBaeqqer.Core.FileSystem.FileEventKind.Moved && e.NewPath == a);
        var entry = (await rig.EntriesAsync(run.JobId)).Single(e => e.Action == ChangeAction.MoveToLibrary);
        Assert.NotNull((await rig.Log!.GetAsync(entry.Id, CancellationToken.None))!.RevertedUtc);

        var again = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);
        Assert.Empty(again.Files); // nothing left to undo
    }

    [Fact]
    public async Task Undo_NeverOverwritesAndReportsMissingFiles()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var b = rig.Tagged("b.cbz", "Saga", "2");
        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);
        File.WriteAllText(a, "a new file took the old place");
        File.Delete(rig.InLib("Comics/Saga/Saga #002.cbz"));

        var undo = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        Assert.Equal(2, undo.Files.Count);
        Assert.Contains(undo.Files, f => f.Detail == "conflict");
        Assert.Contains(undo.Files, f => f.Detail == "missing");
        Assert.Equal("a new file took the old place", File.ReadAllText(a));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
    }

    [Fact]
    public async Task Undo_OfACrossVolumeFilingWorks()
    {
        var io = new FakeFilingIo { SameVolume = false };
        using var rig = new FilingRig(io);
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var bytes = File.ReadAllBytes(a);
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        Assert.Equal(bytes, File.ReadAllBytes(a));
    }

    [Fact]
    public async Task Undo_WithoutAChangeLogFails()
    {
        using var rig = new FilingRig(withChangeLog: false);

        var undo = await rig.Service.UndoAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(BatchOutcome.Failed, undo.Outcome);
    }

    [Fact]
    public async Task WithoutAChangeLogFilingStillWorksButNothingCanBeTrashed()
    {
        using var rig = new FilingRig(withChangeLog: false);
        var source = rig.Tagged("src.cbz", "Saga", "1");
        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "other");
        var preview = await rig.Service.PreviewAsync([source], rig.Request(), CancellationToken.None);

        var replace = await rig.Service.RunAsync(With(preview, FilingResolution.Replace), rig.Run(), null, CancellationToken.None);
        File.Delete(target);
        var plain = await rig.Service.RunAsync(await rig.Service.PreviewAsync([source], rig.Request(), CancellationToken.None), rig.Run(), null, CancellationToken.None);

        Assert.Equal("trash-failed", replace.Batch.Files[0].Detail);
        Assert.Equal(OperationStatus.Success, plain.Batch.Files[0].Status);
    }

    // ---- empty folders and companions ---------------------------------------------------------------------------------

    [Fact]
    public async Task EmptyDownloadFoldersAreRemovedButNeverTheDownloadFolderItself()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/Band 1/a.cbz", "Saga", "1");
        var keeper = rig.Tagged("Serie/other/keep.cbz", "Other", "1");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.False(Directory.Exists(Path.Combine(rig.Down, "Serie", "Band 1")));
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "Serie"))); // still holds "other"
        Assert.True(File.Exists(keeper));
        Assert.Equal([Path.Combine(rig.Down, "Serie", "Band 1")], run.RemovedFolders);

        File.Delete(keeper);
        Directory.Delete(Path.Combine(rig.Down, "Serie", "other"));
        var b = rig.Tagged("Serie/b.cbz", "Saga", "2");
        var second = await rig.Service.RunAsync(await rig.Service.PreviewAsync([b], rig.Request(), CancellationToken.None), rig.Run(), null, CancellationToken.None);
        Assert.False(Directory.Exists(Path.Combine(rig.Down, "Serie")));
        Assert.True(Directory.Exists(rig.Down));
        Assert.Single(second.RemovedFolders);
    }

    [Fact]
    public async Task EmptyFoldersStayWhenTheSwitchIsOffOrTheFolderIsNotEmpty()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "notes.txt"), "keep me");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Empty(run.RemovedFolders);
        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "notes.txt")));

        var b = rig.Tagged("Other/b.cbz", "Saga", "2");
        var off = await rig.Service.RunAsync(await rig.Service.PreviewAsync([b], rig.Request(), CancellationToken.None), rig.Run() with { RemoveEmptyFolders = false }, null, CancellationToken.None);
        Assert.Empty(off.RemovedFolders);
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "Other")));
    }

    [Fact]
    public async Task EmptyFoldersOutsideTheDownloadAreaAreLeftAlone()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "inbox" }];
        var a = rig.Tagged("inbox/Serie/a.cbz", "Saga", "1");
        var b = rig.Tagged("elsewhere/Serie/b.cbz", "Saga", "2");
        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.False(Directory.Exists(Path.Combine(rig.Down, "inbox", "Serie")));
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "inbox"))); // the configured folder stays
        Assert.True(Directory.Exists(Path.Combine(rig.Down, "elsewhere", "Serie")));
        Assert.Single(run.RemovedFolders);
    }

    [Fact]
    public async Task CompanionFilesAreOnlyTakenWhenTheSwitchIsOn()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "jpg");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "series.json"), "{}");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "random.txt"), "no companion");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var off = await rig.Service.RunAsync(preview with { Rows = [preview.Rows[0]] }, rig.Run(), null, CancellationToken.None);

        Assert.Empty(off.CompanionFiles);
        Assert.False(File.Exists(rig.InLib("Comics/Saga/cover.jpg")));

        // the first run moved the comic; build a second one in the same folder with the switch on
        var b = rig.Tagged("Serie/b.cbz", "Saga", "2");
        var on = await rig.Service.RunAsync(await rig.Service.PreviewAsync([b], rig.Request(), CancellationToken.None), rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Equal(2, on.CompanionFiles.Count);
        Assert.True(File.Exists(rig.InLib("Comics/Saga/cover.jpg")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/series.json")));
        Assert.False(File.Exists(Path.Combine(rig.Down, "Serie", "cover.jpg"))); // moved: no comic is left in the folder
        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "random.txt")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/random.txt")));
    }

    [Fact]
    public async Task CompanionFilesAreCopiedWhileOtherComicsStillNeedThem()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        rig.Tagged("Serie/b.cbz", "Saga", "2");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "jpg");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Single(run.CompanionFiles);
        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "cover.jpg")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/cover.jpg")));
    }

    [Fact]
    public async Task CompanionFilesNeverOverwriteAndCanBeUndone()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "new cover");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "series.json"), "{}");
        Directory.CreateDirectory(rig.InLib("Comics/Saga"));
        File.WriteAllText(rig.InLib("Comics/Saga/cover.jpg"), "old cover");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Equal("old cover", File.ReadAllText(rig.InLib("Comics/Saga/cover.jpg")));
        Assert.Equal([rig.InLib("Comics/Saga/series.json")], run.CompanionFiles);

        await rig.Service.UndoAsync(run.JobId, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "series.json")));
        Assert.True(File.Exists(a));
    }

    // ---- after auto-tag ------------------------------------------------------------------------------------------------

    private static BatchResult Tagged(params FileResult[] files) => new()
    {
        Kind = BatchKind.AutoTag,
        Files = files,
        Outcome = BatchOutcome.Succeeded,
        StartedUtc = DateTimeOffset.UtcNow,
        FinishedUtc = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task AfterAutoTag_OnlySuccessfulReadyFilesAreFiledAndTheResultShowsSourceAndTarget()
    {
        using var rig = new FilingRig();
        var ok = rig.Tagged("ok.cbz", "Saga", "1");
        var notReady = rig.Untagged("raw.cbz");
        var failed = rig.Tagged("failed.cbz", "Saga", "2");
        var tagged = Tagged(FileResult.Ok(ok, "tagged"), FileResult.Ok(notReady, "tagged"), FileResult.Fail(failed, OperationStatus.WriteFailed, "boom"));

        var result = await rig.Service.FileAfterTaggingAsync(tagged, rig.Context(), null, CancellationToken.None);

        Assert.Equal(1, result.Filed);
        Assert.Equal(1, result.NotFiled);
        Assert.NotNull(result.JobId);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), result.Result.Files[0].NewPath);
        Assert.Equal(ok, result.Result.Files[0].Path);
        Assert.Contains("Filed to", result.Result.Files[0].Message);
        Assert.Contains(result.Result.Files[1].Warnings, w => w.Contains("required fields", StringComparison.Ordinal));
        Assert.True(File.Exists(notReady));
        Assert.True(File.Exists(failed));
        Assert.Equal(OperationStatus.WriteFailed, result.Result.Files[2].Status);
    }

    [Fact]
    public async Task AfterAutoTag_ConflictsAreNeverResolvedAutomatically()
    {
        using var rig = new FilingRig();
        var source = rig.Tagged("a.cbz", "Saga", "1");
        var target = rig.InLib("Comics/Saga/Saga #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "other");

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(source)), rig.Context(), null, CancellationToken.None);

        Assert.Equal(0, result.Filed);
        Assert.Equal(1, result.NotFiled);
        Assert.Null(result.JobId);
        Assert.True(File.Exists(source));
        Assert.Equal("other", File.ReadAllText(target));
    }

    [Fact]
    public async Task AfterAutoTag_UsesTheNewPathOfAFileRenamedByTheTagStep()
    {
        using var rig = new FilingRig();
        var original = rig.Tagged("old name.cbz", "Saga", "1");
        var renamed = Path.Combine(rig.Down, "renamed.cbz");
        File.Move(original, renamed);

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(original) with { NewPath = renamed }), rig.Context(), null, CancellationToken.None);

        Assert.Equal(1, result.Filed);
        Assert.Equal(original, result.Result.Files[0].Path);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), result.Result.Files[0].NewPath);
    }

    [Fact]
    public async Task AfterAutoTag_NothingToDoForAnEmptyOrFailedBatch()
    {
        using var rig = new FilingRig();

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Fail("x", OperationStatus.ReadFailed, "no")), rig.Context(), null, CancellationToken.None);

        Assert.Equal(0, result.Filed);
        Assert.Equal(0, result.NotFiled);
    }

    [Fact]
    public async Task AfterAutoTag_FilesCanBeUndoneAsOneJob()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var b = rig.Tagged("b.cbz", "Saga", "2");
        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(a), FileResult.Ok(b)), rig.Context(), null, CancellationToken.None);

        var undo = await rig.Service.UndoAsync(result.JobId!.Value, CancellationToken.None);

        Assert.Equal(2, undo.Count(OperationStatus.Success));
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    // ---- folders ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CollectComicFiles_ReturnsAllComicsBelowAFolderInNaturalOrder()
    {
        using var rig = new FilingRig();
        rig.Tagged("Serie/Saga #10.cbz");
        rig.Tagged("Serie/Saga #2.cbz");
        rig.Tagged("Serie/sub/Saga #1.cbz");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "x");

        var files = await rig.Service.CollectComicFilesAsync(Path.Combine(rig.Down, "Serie"), CancellationToken.None);

        Assert.Equal(3, files.Count);
        Assert.Equal(["Saga #2.cbz", "Saga #10.cbz", "Saga #1.cbz"], files.Select(Path.GetFileName));
        Assert.DoesNotContain(files, f => f.EndsWith("cover.jpg", StringComparison.Ordinal));
    }

    // ---- settings --------------------------------------------------------------------------------------------------------

    [Fact]
    public void Settings_DefaultsMatchThePlan()
    {
        var library = new LibrarySettings();

        Assert.Equal(["series", "issue"], library.RequiredFields);
        Assert.True(library.RemoveEmptyFolders);
        Assert.False(library.TakeCompanionFiles);
        Assert.False(library.MoveAfterAutoTag);
        Assert.Equal("", library.FilingTemplate);
    }

    [Fact]
    public void Settings_RequiredFieldsAreCleaned()
    {
        Assert.Equal(["series", "year"], FilingFields.Clean(["YEAR", " series ", "bogus", "series", null]));
        Assert.Empty(FilingFields.Clean(null));
        var settings = new AppSettings { Library = { RequiredFields = ["issue", "nonsense", "issue"], FilingTemplate = "  {series}  " } };

        SettingsRules.NormalizeLibrary(settings);

        Assert.Equal(["issue"], settings.Library.RequiredFields);
        Assert.Equal("{series}", settings.Library.FilingTemplate);
    }

    [Fact]
    public async Task Settings_RoundTripThroughTheStore()
    {
        using var dir = new ComicBaeqqer.Tagging.Tests.Services.SettingsDir();
        var store = dir.Store();
        var settings = store.Current.Clone();
        settings.Library.FilingTemplate = "{publisher}/{series}";
        settings.Library.RequiredFields = ["series", "publisher"];
        settings.Library.RemoveEmptyFolders = false;
        settings.Library.TakeCompanionFiles = true;
        settings.Library.MoveAfterAutoTag = true;

        await store.SaveAsync(settings, CancellationToken.None);
        var reloaded = dir.Store();
        await reloaded.LoadAsync(CancellationToken.None);

        Assert.Equal("{publisher}/{series}", reloaded.Current.Library.FilingTemplate);
        Assert.Equal(["series", "publisher"], reloaded.Current.Library.RequiredFields);
        Assert.False(reloaded.Current.Library.RemoveEmptyFolders);
        Assert.True(reloaded.Current.Library.TakeCompanionFiles);
        Assert.True(reloaded.Current.Library.MoveAfterAutoTag);
    }

    private sealed class Progress(List<BatchProgress> reports) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => reports.Add(value);
    }

    private sealed class FlakyIo(FakeFilingIo inner, Func<bool> failThisCall) : ComicBaeqqer.Tagging.Library.IFilingIo
    {
        public bool IsSameVolume(string source, string destination) => inner.IsSameVolume(source, destination);

        public Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
        {
            inner.Fault = failThisCall() ? "flip" : "none";
            return inner.CopyFileAsync(source, destination, cancellationToken);
        }
    }
}
