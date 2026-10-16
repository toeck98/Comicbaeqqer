#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Tests.ChangeLogging;
using ComicBaeqqer.Tagging.Tests.ImageCleanup;
using ComicBaeqqer.Tagging.Tests.Services;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Duplicates;

// Plan 07 7.11 actions: keep one and move the others to the trash, tag take-over, "not a duplicate", project and CSV.
public sealed class DuplicateActionTests
{
    private static string Copy(string source, string name)
    {
        var target = Path.Combine(Path.GetDirectoryName(source)!, name);
        File.Copy(source, target);
        return target;
    }

    private static async Task<IReadOnlyList<ChangeLogEntry>> JobEntriesAsync(DuplicateRig rig, Guid jobId) =>
        await rig.Cleanup.Rig.Log.QueryAsync(new ChangeLogQuery { JobId = jobId }, CancellationToken.None);

    // ---- removal ----

    [Fact]
    public async Task RemoveMovesTheOthersToTheTrashAndNeverDeletesForGood()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup1 = Copy(keep, "dup1.cbz");
        var dup2 = Copy(keep, "dup2.cbz");
        var deleted = new List<string>();
        using var subscription = rig.Events.Subscribe(e => { if (e.Kind == FileEventKind.Deleted) { deleted.Add(e.Path); } });

        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [dup1, dup2])], null, CancellationToken.None);

        Assert.True(File.Exists(keep));
        Assert.False(File.Exists(dup1));
        Assert.False(File.Exists(dup2));
        Assert.Equal(2, result.Removed);
        Assert.All(result.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.Equal(new[] { dup1, dup2 }.Order(), deleted.Order());

        // logged as one job; each file is retrievable from the trash
        var entries = await JobEntriesAsync(rig, result.JobId);
        Assert.Equal(2, entries.Count);
        foreach (var entry in entries)
        {
            Assert.Equal(ChangeState.Done, entry.State);
            var blobs = await rig.Cleanup.Rig.Log.GetBlobsAsync(entry.Id, CancellationToken.None);
            var blob = Assert.Single(blobs);
            Assert.Equal(ChangeBlobKind.TrashFile, blob.Kind);
            Assert.Equal(HistoryArea.Trash, blob.Area);
            Assert.NotEmpty(await rig.Cleanup.Rig.Log.ReadBlobAsync(blob.Id, CancellationToken.None) ?? []);
        }

        Assert.True((await rig.Cleanup.Rig.Log.GetUsageAsync(CancellationToken.None)).TrashBytes > 0);
    }

    [Fact]
    public async Task AFileKeptInOneGroupIsNeverRemovedByAnotherGroup()
    {
        // Regression R6: overlapping groups (A~B by hash, B~C by issue) must not remove B although it is kept in the second group.
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 10));
        var b = Copy(a, "b.cbz");
        var c = Copy(a, "c.cbz");

        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(a, [b]), new DuplicateRemovalRequest(b, [c])], null, CancellationToken.None);

        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.False(File.Exists(c));
        Assert.Contains(result.Files, f => f.Status == OperationStatus.Skipped && f.Path == b);
    }

    [Fact]
    public async Task TheFileToKeepIsNeverRemovedEvenIfListedAsRemoval()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));

        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [keep])], null, CancellationToken.None);

        Assert.True(File.Exists(keep));
        var file = Assert.Single(result.Files);
        Assert.Equal(OperationStatus.Skipped, file.Status);
        Assert.Contains(keep, file.Message, StringComparison.Ordinal);
        Assert.Equal(0, result.Removed);
    }

    [Fact]
    public async Task NothingIsRemovedWhenTheKeptFileIsGone()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup = Copy(keep, "dup.cbz");
        File.Delete(keep);

        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [dup])], null, CancellationToken.None);

        Assert.True(File.Exists(dup));
        Assert.Equal(OperationStatus.Skipped, Assert.Single(result.Files).Status);
    }

    [Fact]
    public async Task ReadOnlyRootsAreNeverTouched()
    {
        using var rig = new DuplicateRig(readOnlyRoot: true);
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup = Copy(keep, "dup.cbz");

        var plan = await rig.Finder.PlanRemovalAsync(keep, [dup], CancellationToken.None);
        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [dup])], null, CancellationToken.None);

        Assert.False(plan.CanExecute);
        Assert.False(Assert.Single(plan.Items).Allowed);
        Assert.True(File.Exists(dup));
        Assert.Equal(OperationStatus.Skipped, Assert.Single(result.Files).Status);
    }

    [Fact]
    public async Task DisabledTrashKeepsTheFileInsteadOfDeletingIt()
    {
        using var rig = new DuplicateRig();
        rig.Cleanup.Rig.AppSettings.History.KeepTrash = false;
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup = Copy(keep, "dup.cbz");

        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [dup])], null, CancellationToken.None);

        Assert.True(File.Exists(dup));
        var file = Assert.Single(result.Files);
        Assert.Equal(OperationStatus.Skipped, file.Status);
        Assert.Contains("trash", file.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await JobEntriesAsync(rig, result.JobId));
    }

    [Fact]
    public async Task WithoutChangeLogNothingIsRemoved()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup = Copy(keep, "dup.cbz");
        var finder = new DuplicateFinder(rig.Index, rig.Cleanup.Service, rig.Cleanup.Factory, rig.Policy, rig.Ignores, rig.Projects, rig.Cleanup.Rig.Service, rig.Cleanup.Rig.Settings, rig.Events);

        var plan = await finder.PlanRemovalAsync(keep, [dup], CancellationToken.None);
        var result = await finder.RemoveAsync([new DuplicateRemovalRequest(keep, [dup])], null, CancellationToken.None);

        Assert.False(plan.CanExecute);
        Assert.True(File.Exists(dup));
        Assert.Equal(OperationStatus.WriteFailed, Assert.Single(result.Files).Status);
    }

    [Fact]
    public async Task CancellationLeavesTheRemainingFilesInPlace()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup = Copy(keep, "dup.cbz");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await rig.Finder.RemoveAsync([new DuplicateRemovalRequest(keep, [dup])], null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.True(File.Exists(dup));
        Assert.Equal(OperationStatus.Cancelled, Assert.Single(result.Files).Status);
    }

    [Fact]
    public async Task RemovalOfSeveralGroupsIsOneJobWithProgress()
    {
        using var rig = new DuplicateRig();
        var k1 = rig.Zip("k1.cbz", DuplicateRig.Pages(2, 10));
        var d1 = Copy(k1, "d1.cbz");
        var k2 = rig.Zip("k2.cbz", DuplicateRig.Pages(2, 100));
        var d2 = Copy(k2, "d2.cbz");
        var reports = new List<DuplicateProgress>();

        var result = await rig.Finder.RemoveAsync(
            [new DuplicateRemovalRequest(k1, [d1]), new DuplicateRemovalRequest(k2, [d2])],
            new Progress<DuplicateProgress>(reports.Add),
            CancellationToken.None);
        await Task.Delay(50);

        Assert.Equal(2, result.Removed);
        Assert.Equal(2, (await JobEntriesAsync(rig, result.JobId)).Count);
        Assert.All(reports, r => Assert.Equal(2, r.Total));
    }

    [Fact]
    public async Task PlanListsEachFileWithItsStateAndChecksTheTrashLimit()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var dup = Copy(keep, "dup.cbz");
        var missing = Path.Combine(Path.GetDirectoryName(keep)!, "gone.cbz");

        var plan = await rig.Finder.PlanRemovalAsync(keep, [dup, keep, missing], CancellationToken.None);

        Assert.True(plan.TrashFits);
        Assert.Null(plan.Problem);
        Assert.Equal(3, plan.Items.Count);
        Assert.True(plan.Items.Single(i => i.Path == dup).Allowed);
        Assert.False(plan.Items.Single(i => i.Path == keep).Allowed);
        Assert.False(plan.Items.Single(i => i.Path == missing).Allowed);
        Assert.Equal(new FileInfo(dup).Length, plan.TrashBytes);
        Assert.True(plan.CanExecute);

        // a plan without anything to remove cannot be executed
        var empty = await rig.Finder.PlanRemovalAsync(keep, [], CancellationToken.None);
        Assert.False(empty.CanExecute);
        Assert.NotNull(empty.Problem);
    }

    [Fact]
    public async Task PlanReportsWhenTheTrashLimitIsExceeded()
    {
        using var rig = new DuplicateRig();
        rig.Cleanup.Rig.AppSettings.History.MaxTrashSizeMb = 1;
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10));
        var big = Path.Combine(Path.GetDirectoryName(keep)!, "big.cbz");
        var bytes = new byte[3 * 1024 * 1024];
        new Random(1).NextBytes(bytes);
        File.WriteAllBytes(big, bytes);

        var plan = await rig.Finder.PlanRemovalAsync(keep, [big], CancellationToken.None);

        Assert.False(plan.TrashFits);
        Assert.False(plan.CanExecute);
    }

    // ---- tag take-over ----

    private static string Tagged(DuplicateRig rig, string name, string series, string? title, string? number, int seed) =>
        rig.Zip(name, DuplicateRig.Pages(2, seed), TaggingHarness.Xml(series, title, number));

    [Fact]
    public async Task TakeOverPreviewListsOnlyFieldsMissingInTheKeptFile()
    {
        using var rig = new DuplicateRig();
        var keep = Tagged(rig, "keep.cbz", "Saga", null, "1", 10);
        var other = Tagged(rig, "other.cbz", "Saga", "Chapter One", "1", 20);
        var third = Tagged(rig, "third.cbz", "Saga", "Another Title", "1", 30);

        var preview = await rig.Finder.PreviewTagTakeOverAsync(keep, [other, third], CancellationToken.None);

        var field = Assert.Single(preview.Fields);
        Assert.Equal(MetadataField.Title, field.Field);
        Assert.Equal(2, field.Candidates.Count);
        Assert.Equal(other, field.Default.SourcePath);
        Assert.Equal("Chapter One", field.Default.Value);
        Assert.Empty(preview.Failures);
    }

    [Fact]
    public async Task TakeOverPreviewWithNothingMissingIsEmptyAndUnreadableSourcesAreReported()
    {
        using var rig = new DuplicateRig();
        var keep = Tagged(rig, "keep.cbz", "Saga", "T", "1", 10);
        var same = Tagged(rig, "same.cbz", "Saga", "T", "1", 20);
        var broken = rig.Zip("broken.cbz", DuplicateRig.Pages(1, 30), "<ComicInfo>BROKEN");

        var preview = await rig.Finder.PreviewTagTakeOverAsync(keep, [same, broken], CancellationToken.None);

        Assert.Empty(preview.Fields);
        Assert.All(preview.Failures, f => Assert.Contains("broken.cbz", f.Path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RemoveWithTakeOverWritesTheSelectedValuesBeforeTheTrashMove()
    {
        using var rig = new DuplicateRig();
        var keep = Tagged(rig, "keep.cbz", "Saga", null, "1", 10);
        var other = Tagged(rig, "other.cbz", "Saga", "Chapter One", "1", 20);

        var result = await rig.Finder.RemoveAsync(
            [new DuplicateRemovalRequest(keep, [other], [new TagTakeOverSelection(MetadataField.Title, other)])],
            null,
            CancellationToken.None);

        Assert.Equal(1, result.Removed);
        Assert.False(File.Exists(other));
        Assert.Contains("<Title>Chapter One</Title>", rig.Cleanup.Rig.Harness.ReadEntry(keep, "ComicInfo.xml"), StringComparison.Ordinal);
        Assert.Contains("<Series>Saga</Series>", rig.Cleanup.Rig.Harness.ReadEntry(keep, "ComicInfo.xml"), StringComparison.Ordinal);

        // the tag write and the trash move belong to the same job
        var entries = await JobEntriesAsync(rig, result.JobId);
        Assert.Contains(entries, e => e.Action == ChangeAction.SaveTags);
        Assert.Contains(entries, e => e.Action == ChangeAction.Other);
    }

    [Fact]
    public async Task FilesAreKeptWhenTheTakeOverFails()
    {
        using var rig = new DuplicateRig();
        var keep = rig.Zip("keep.cbz", DuplicateRig.Pages(2, 10), "<ComicInfo>BROKEN");
        var other = Tagged(rig, "other.cbz", "Saga", "Chapter One", "1", 20);

        var result = await rig.Finder.RemoveAsync(
            [new DuplicateRemovalRequest(keep, [other], [new TagTakeOverSelection(MetadataField.Title, other)])],
            null,
            CancellationToken.None);

        Assert.True(File.Exists(other));
        Assert.Equal(0, result.Removed);
        Assert.Equal(OperationStatus.Skipped, Assert.Single(result.Files).Status);
    }

    [Fact]
    public async Task TakeOverIgnoresFieldsThatAreNotMetadata()
    {
        using var rig = new DuplicateRig();
        var keep = Tagged(rig, "keep.cbz", "Saga", null, "1", 10);
        var other = Tagged(rig, "other.cbz", "Saga", "T", "1", 20);
        var before = File.ReadAllBytes(keep);

        var result = await rig.Finder.RemoveAsync(
            [new DuplicateRemovalRequest(keep, [other], [new TagTakeOverSelection(MetadataField.Pages, other)])],
            null,
            CancellationToken.None);

        Assert.Equal(1, result.Removed);
        Assert.Equal(before, File.ReadAllBytes(keep)); // nothing written
    }

    // ---- not a duplicate ----

    [Fact]
    public async Task MarkNotDuplicateStoresAllPairsAndIsLoggedPerFile()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 10));
        var b = Copy(a, "b.cbz");
        var c = Copy(a, "c.cbz");

        var result = await rig.Finder.MarkNotDuplicateAsync([a, b, c], "tim", CancellationToken.None);
        var list = await rig.Ignores.ListAsync(CancellationToken.None);

        Assert.Equal(3, list.Count);
        Assert.All(list, i => Assert.Equal("tim", i.User));
        Assert.Equal(3, result.Files.Count);
        Assert.Equal(3, (await JobEntriesAsync(rig, result.JobId)).Count);
        Assert.All(await JobEntriesAsync(rig, result.JobId), e => Assert.Equal(ChangeAction.Other, e.Action));
    }

    // ---- project and CSV ----

    [Fact]
    public async Task CreateProjectAddsTheMembersOfAllGroups()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 10));
        var b = Copy(a, "b.cbz");
        var c = rig.Zip("c.cbz", DuplicateRig.Pages(2, 100));
        var d = Copy(c, "d.cbz");
        var found = await rig.FindAsync([a, b, c, d]);
        var project = new Project { Id = Guid.NewGuid(), Name = "Dubletten", CreatedUtc = DateTimeOffset.UtcNow, ModifiedUtc = DateTimeOffset.UtcNow };
        rig.Projects.CreateAsync("Dubletten", Arg.Any<string?>(), "tim", false, Arg.Any<CancellationToken>()).Returns(project);
        rig.Projects.GetProjectAsync(project.Id, Arg.Any<CancellationToken>()).Returns(project);
        IReadOnlyList<FileLocation>? added = null;
        await rig.Projects.AddFilesAsync(project.Id, Arg.Do<IReadOnlyList<FileLocation>>(f => added = f), Arg.Any<CancellationToken>());

        var created = await rig.Finder.CreateProjectAsync(found.Groups, "Dubletten", "tim", CancellationToken.None);

        Assert.Equal(project.Id, created.Id);
        Assert.NotNull(added);
        Assert.Equal(4, added.Count);
    }

    [Fact]
    public async Task CsvListsEveryMemberWithBomInvariantNumbersAndNeutralisedFormulas()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("=cmd.cbz", DuplicateRig.Pages(2, 10));
        var b = Copy(a, "plain;name.cbz");
        var found = await rig.FindAsync([a, b]);

        using var stream = new MemoryStream();
        await rig.Finder.ExportCsvAsync(found.Groups, stream, CancellationToken.None);
        var bytes = stream.ToArray();
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.StartsWith("Group;Levels;Confidence;Recommended;Share;Path;", lines[0], StringComparison.Ordinal);
        Assert.Equal(3, lines.Length);
        Assert.Contains("'=cmd.cbz", text, StringComparison.Ordinal);
        Assert.Contains("\"plain;name.cbz\"", text, StringComparison.Ordinal);
        Assert.Contains(";1.00;", text, StringComparison.Ordinal);
        Assert.Single(lines.Skip(1), l => l.Contains(";keep;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CsvOfNoGroupsIsJustTheHeader()
    {
        using var rig = new DuplicateRig();
        using var stream = new MemoryStream();

        await rig.Finder.ExportCsvAsync([], stream, CancellationToken.None);

        Assert.Single(Encoding.UTF8.GetString(stream.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }
}
