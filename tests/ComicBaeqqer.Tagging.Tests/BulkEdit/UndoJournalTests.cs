using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Tagging.Tests.BulkEdit;

public sealed class UndoJournalTests
{
    private static BulkEditTarget T(string path) => new(path);

    private static Task<bool> Yes(IReadOnlyList<string> _) => Task.FromResult(true);

    private static async Task<Guid> ApplyAsync(BulkEditFixture f, string title, params string[] paths)
    {
        var job = Guid.NewGuid();
        var result = await f.Service.ApplyAsync(job, paths.Select(T).ToList(), BulkEditFixture.Set(MetadataField.Title, title), [], f.Context(), null, CancellationToken.None);
        Assert.Equal(BatchOutcome.Succeeded, result.Outcome);
        return job;
    }

    [Fact]
    public async Task UndoRestoresTheOriginalEntryByteExactIncludingForeignElements()
    {
        using var f = new BulkEditFixture();
        var xml = BulkEditFixture.ComicInfo("Alpha", "1", "Old", "  <X-Foreign attr=\"1\">keep  me</X-Foreign>\r\n  <!-- comment -->\r\n");
        var path = f.BuildZip(f.P("a.cbz"), xml);
        var original = f.RawTags(path);
        var job = await ApplyAsync(f, "New", path);
        Assert.NotEqual(original, f.RawTags(path));
        Assert.True(f.Journal.CanUndo(job));

        var result = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Equal(original, f.RawTags(path));
        Assert.Equal(Encoding.UTF8.GetBytes(xml), f.RawTags(path));
        Assert.False(f.Journal.CanUndo(job));
    }

    [Fact]
    public async Task UndoRemovesTheEntryIfTheFileHadNone()
    {
        using var f = new BulkEditFixture();
        var path = f.BuildZip(f.P("a.cbz"));
        Assert.Null(f.RawTags(path));
        var job = await ApplyAsync(f, "New", path);
        Assert.NotNull(f.RawTags(path));

        var result = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Null(f.RawTags(path));
    }

    [Fact]
    public async Task UndoRestoresAllFilesOfTheJobAndReportsProgress()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "S", "1", "A"), f.Zip("b.cbz", "S", "2", "B"), f.Zip("c.cbz", "S", "3") };
        var originals = paths.Select(f.RawTags).ToList();
        var job = await ApplyAsync(f, "X", paths);
        var reports = new List<BatchProgress>();

        var result = await f.Journal.UndoAsync(job, Yes, new Progress(reports.Add), CancellationToken.None);

        Assert.Equal(3, result.Results.Count);
        Assert.All(result.Results, r => Assert.Equal(OperationStatus.Success, r.Status));
        for (var i = 0; i < paths.Length; i++)
        {
            Assert.Equal(originals[i], f.RawTags(paths[i]));
        }

        Assert.Equal(3, reports.Count(r => r.Completed is not null));
    }

    [Fact]
    public async Task UndoAsksWhenAFileChangedSinceAndSkipsIfDeclined()
    {
        using var f = new BulkEditFixture();
        var changed = f.Zip("a.cbz", "S", "1", "Orig");
        var untouched = f.Zip("b.cbz", "S", "2", "Orig");
        var originalUntouched = f.RawTags(untouched);
        var job = await ApplyAsync(f, "Bulk", changed, untouched);
        // a later edit of one file
        await f.Service.ApplyAsync(Guid.NewGuid(), [T(changed)], BulkEditFixture.Set(MetadataField.Title, "Later"), [], f.Context(), null, CancellationToken.None);
        IReadOnlyList<string>? asked = null;

        var result = await f.Journal.UndoAsync(job, list => { asked = list; return Task.FromResult(false); }, null, CancellationToken.None);

        Assert.Equal([changed], asked);
        var changedResult = result.Results.Single(r => r.Path == changed);
        Assert.Equal(OperationStatus.Skipped, changedResult.Status);
        Assert.Equal("changed-since", changedResult.Detail);
        Assert.Equal("Later", (await f.ReadAsync(changed)).Title);
        Assert.Equal(OperationStatus.Success, result.Results.Single(r => r.Path == untouched).Status);
        Assert.Equal(originalUntouched, f.RawTags(untouched));
        Assert.True(f.Journal.CanUndo(job), "the journal is kept because a file was skipped");

        // confirm on the second try
        var second = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);
        Assert.Contains(second.Results, r => r.Path == changed && r.Status == OperationStatus.Success);
        Assert.Equal("Orig", (await f.ReadAsync(changed)).Title);
    }

    [Fact]
    public async Task UndoDoesNotAskIfNothingChangedSince()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var job = await ApplyAsync(f, "Bulk", path);
        var asked = false;
        await f.Journal.UndoAsync(job, _ => { asked = true; return Task.FromResult(true); }, null, CancellationToken.None);
        Assert.False(asked);
    }

    [Fact]
    public async Task UndoFollowsMovedFiles()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var original = f.RawTags(path);
        var job = await ApplyAsync(f, "Bulk", path);
        var moved = f.P("renamed.cbz");
        File.Move(path, moved);
        f.Events.Publish(new FileEvent(FileEventKind.Moved, path, moved));

        var result = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);

        Assert.Equal(moved, result.Results.Single().Path);
        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Equal(original, f.RawTags(moved));
    }

    [Fact]
    public async Task UndoFollowsMovedFolders()
    {
        using var f = new BulkEditFixture();
        Directory.CreateDirectory(f.P("sub"));
        var path = f.Zip(Path.Combine("sub", "a.cbz"), "S", "1", "Orig");
        var original = f.RawTags(path);
        var job = await ApplyAsync(f, "Bulk", path);
        Directory.Move(f.P("sub"), f.P("sub2"));
        f.Events.Publish(new FileEvent(FileEventKind.Moved, f.P("sub"), f.P("sub2")));

        var result = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Equal(original, f.RawTags(f.P(Path.Combine("sub2", "a.cbz"))));
    }

    [Fact]
    public async Task MovesFromBeforeTheEditAreIgnoredAndMissingFilesFailCleanly()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var job = await ApplyAsync(f, "Bulk", path);
        File.Delete(path);
        var result = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Results.Single().Status);
        Assert.Contains(path, result.Results.Single().Message);
        Assert.True(f.Journal.CanUndo(job));
    }

    [Fact]
    public async Task UndoWithoutJournalIsSkipped()
    {
        using var f = new BulkEditFixture();
        var job = Guid.NewGuid();
        Assert.False(f.Journal.CanUndo(job));
        var result = await f.Journal.UndoAsync(job, Yes, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Results.Single().Status);
        Assert.Equal("no-journal", result.Results.Single().Detail);
    }

    [Fact]
    public async Task EntriesOfFailedEditsAreNotRestoredAndDoNotAsk()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var job = Guid.NewGuid();
        // recorded but the write never happened (no SetVersionAfterEdit)
        await f.Journal.RecordAsync(job, new UndoEntry(path, null, f.FormatId, f.RawTags(path)), CancellationToken.None);
        var asked = false;
        var before = FileVersion.Of(path);

        var result = await f.Journal.UndoAsync(job, _ => { asked = true; return Task.FromResult(true); }, null, CancellationToken.None);

        Assert.False(asked);
        Assert.Equal("not-edited", result.Results.Single().Detail);
        Assert.Equal(before, FileVersion.Of(path));
        Assert.False(f.Journal.CanUndo(job));
    }

    [Fact]
    public async Task UnfinishedEditThatReallyChangedTheFileAsksFirst()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var job = Guid.NewGuid();
        await f.Journal.RecordAsync(job, new UndoEntry(path, null, f.FormatId, f.RawTags(path)), CancellationToken.None);
        await f.Service.ApplyAsync(Guid.NewGuid(), [T(path)], BulkEditFixture.Set(MetadataField.Title, "Crash"), [], f.Context(), null, CancellationToken.None); // "crash" before version bookkeeping
        IReadOnlyList<string>? asked = null;
        var result = await f.Journal.UndoAsync(job, l => { asked = l; return Task.FromResult(true); }, null, CancellationToken.None);
        Assert.Equal([path], asked);
        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Equal("Orig", (await f.ReadAsync(path)).Title);
    }

    [Fact]
    public async Task UndoCancellationMarksTheRemainingFilesAndKeepsTheJournal()
    {
        using var f = new BulkEditFixture();
        var paths = new[] { f.Zip("a.cbz", "S", "1", "A"), f.Zip("b.cbz", "S", "2", "B") };
        var job = await ApplyAsync(f, "X", paths);
        using var cts = new CancellationTokenSource();
        var progress = new Progress(p =>
        {
            if (p.Completed is not null)
            {
                cts.Cancel();
            }
        });
        var result = await f.Journal.UndoAsync(job, Yes, progress, cts.Token);
        Assert.Equal(OperationStatus.Success, result.Results[0].Status);
        Assert.Equal(OperationStatus.Cancelled, result.Results[1].Status);
        Assert.True(f.Journal.CanUndo(job));
    }

    [Fact]
    public async Task RecordedEntriesSurviveANewJournalInstance()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var original = f.RawTags(path);
        var job = await ApplyAsync(f, "X", path);
        var fresh = new UndoJournal(f.Paths, f.Factory, f.Settings, f.Events, f.Time);
        Assert.True(fresh.CanUndo(job));
        var result = await fresh.UndoAsync(job, Yes, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Equal(original, f.RawTags(path));
    }

    [Fact]
    public async Task ATornLastJournalLineIsIgnored()
    {
        using var f = new BulkEditFixture();
        var path = f.Zip("a.cbz", "S", "1", "Orig");
        var original = f.RawTags(path);
        var job = await ApplyAsync(f, "X", path);
        File.AppendAllText(Path.Combine(f.Paths.UndoDirectory, job.ToString("D"), "journal.jsonl"), "{\"k\":\"e\",\"id\":9,\"pa");
        var result = await new UndoJournal(f.Paths, f.Factory, f.Settings, f.Events, f.Time).UndoAsync(job, Yes, null, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Results.Single().Status);
        Assert.Equal(original, f.RawTags(path));
    }

    // ------------------------------------------------------------------ cleanup

    [Fact]
    public async Task CleanupRemovesJournalsOlderThanTheRetention()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var f = new BulkEditFixture(time);
        f.AppSettings.BulkEdit.UndoRetentionDays = 30;
        var oldPath = f.Zip("a.cbz", "S", "1", "A");
        var newPath = f.Zip("b.cbz", "S", "2", "B");
        var oldJob = await ApplyAsync(f, "X", oldPath);
        var newJob = await ApplyAsync(f, "X", newPath);
        File.SetLastWriteTimeUtc(Path.Combine(f.Paths.UndoDirectory, oldJob.ToString("D"), "journal.jsonl"), time.GetUtcNow().UtcDateTime.AddDays(-31));

        var removed = await f.Journal.CleanupAsync(CancellationToken.None);

        Assert.Equal(1, removed);
        Assert.False(f.Journal.CanUndo(oldJob));
        Assert.True(f.Journal.CanUndo(newJob));
    }

    [Fact]
    public async Task CleanupKeepsEverythingWhenRetentionAndSizeAreDisabled()
    {
        using var f = new BulkEditFixture();
        f.AppSettings.BulkEdit.UndoRetentionDays = 0;
        f.AppSettings.BulkEdit.UndoMaxSizeMb = 0;
        var job = await ApplyAsync(f, "X", f.Zip("a.cbz", "S", "1", "A"));
        File.SetLastWriteTimeUtc(Path.Combine(f.Paths.UndoDirectory, job.ToString("D"), "journal.jsonl"), DateTime.UtcNow.AddDays(-4000));
        Assert.Equal(0, await f.Journal.CleanupAsync(CancellationToken.None));
        Assert.True(f.Journal.CanUndo(job));
    }

    [Fact]
    public async Task CleanupRemovesTheOldestJournalsAboveTheSizeLimit()
    {
        using var f = new BulkEditFixture();
        f.AppSettings.BulkEdit.UndoRetentionDays = 0;
        f.AppSettings.BulkEdit.UndoMaxSizeMb = 3;
        var big = new byte[2 * 1024 * 1024];
        var jobs = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var job = Guid.NewGuid();
            jobs.Add(job);
            await f.Journal.RecordAsync(job, new UndoEntry(f.P($"x{i}.cbz"), null, f.FormatId, big), CancellationToken.None);
            File.SetLastWriteTimeUtc(Path.Combine(f.Paths.UndoDirectory, job.ToString("D"), "journal.jsonl"), DateTime.UtcNow.AddHours(-10 + i));
        }

        var removed = await f.Journal.CleanupAsync(CancellationToken.None);

        Assert.Equal(2, removed); // 6 MB -> 4 MB -> 2 MB (limit 3 MB), oldest first
        Assert.False(f.Journal.CanUndo(jobs[0]));
        Assert.False(f.Journal.CanUndo(jobs[1]));
        Assert.True(f.Journal.CanUndo(jobs[2]));
    }

    [Fact]
    public async Task CleanupWithoutUndoDirectoryEntriesIsANoOp()
    {
        using var f = new BulkEditFixture();
        Assert.Equal(0, await f.Journal.CleanupAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CleanupDropsTheMovesLogWhenNoJournalIsLeft()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var f = new BulkEditFixture(time);
        f.AppSettings.BulkEdit.UndoRetentionDays = 1;
        var path = f.Zip("a.cbz", "S", "1", "A");
        var job = await ApplyAsync(f, "X", path);
        f.Events.Publish(new FileEvent(FileEventKind.Moved, f.P("p"), f.P("q")));
        var moves = Path.Combine(f.Paths.UndoDirectory, "moves.jsonl");
        Assert.True(File.Exists(moves));
        File.SetLastWriteTimeUtc(Path.Combine(f.Paths.UndoDirectory, job.ToString("D"), "journal.jsonl"), time.GetUtcNow().UtcDateTime.AddDays(-2));

        await f.Journal.CleanupAsync(CancellationToken.None);

        Assert.False(File.Exists(moves));
    }

    [Fact]
    public void MovedEventsWithoutAnyJournalAreNotRecorded()
    {
        using var f = new BulkEditFixture();
        f.Events.Publish(new FileEvent(FileEventKind.Moved, f.P("p"), f.P("q")));
        Assert.False(File.Exists(Path.Combine(f.Paths.UndoDirectory, "moves.jsonl")));
    }

    private sealed class Progress(Action<BatchProgress> action) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => action(value);
    }
}
