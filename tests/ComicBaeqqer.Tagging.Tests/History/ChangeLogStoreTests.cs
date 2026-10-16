#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Text.Json;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Tagging.Tests.ChangeLogging;

// Plan 07 7.1: storage, size limits (oldest first, never the entry being written), usage numbers, path history, queries.
public sealed class ChangeLogStoreTests
{
    private const int Kb = 1024;

    private static async Task<IReadOnlyList<long>> IdsAsync(HistoryRig rig) =>
        [.. (await rig.Log.QueryAsync(new ChangeLogQuery { OldestFirst = true }, CancellationToken.None)).Select(e => e.Id)];

    // ---- settings ------------------------------------------------------------------------------------------------

    [Fact]
    public void HistorySettingsHaveTheSpecifiedDefaultsAndSurviveAJsonRoundTrip()
    {
        var settings = new AppSettings();
        Assert.Equal(5120, settings.History.MaxLogSizeMb); // 5 GB
        Assert.Equal(10240, settings.History.MaxTrashSizeMb); // 10 GB
        Assert.True(settings.History.KeepTrash);
        Assert.False(settings.History.DeleteOldEntries); // age switch default off
        settings.History.MaxLogSizeMb = 7;
        settings.History.DeleteOldEntries = true;
        var clone = settings.Clone();
        Assert.Equal(7, clone.History.MaxLogSizeMb);
        Assert.True(clone.History.DeleteOldEntries);
        var json = JsonSerializer.Serialize(settings, AppSettings.SerializerOptions);
        Assert.Contains("\"history\"", json, StringComparison.Ordinal);
        Assert.Contains("\"maxLogSizeMb\": 7", json, StringComparison.Ordinal);
    }

    [Fact]
    public void LimitsAreDerivedFromTheSettingsAndChangeImmediately()
    {
        using var rig = new HistoryRig();
        var limits = rig.Log.GetLimits();
        Assert.Equal(5L * 1024 * 1024 * 1024, limits.MaxLogBytes);
        Assert.Equal(10L * 1024 * 1024 * 1024, limits.MaxTrashBytes);
        Assert.Null(limits.MaxAge);
        rig.AppSettings.History.MaxLogSizeMb = 2;
        rig.AppSettings.History.MaxTrashSizeMb = 3;
        rig.AppSettings.History.DeleteOldEntries = true;
        rig.AppSettings.History.MaxAgeDays = 10;
        limits = rig.Log.GetLimits();
        Assert.Equal(2L * 1024 * 1024, limits.MaxLogBytes);
        Assert.Equal(3L * 1024 * 1024, limits.MaxTrashBytes);
        Assert.Equal(TimeSpan.FromDays(10), limits.MaxAge);
    }

    // ---- size limit eviction ----------------------------------------------------------------------------------

    [Fact]
    public async Task TheLogEvictsTheOldestEntriesFirstAndNeverTheEntryBeingWritten()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 1;
        var ids = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await rig.AddEntryAsync(rig.P($"f{i}.cbz"), 400 * Kb));
        }

        var left = await IdsAsync(rig);
        Assert.Equal(ids.TakeLast(2), left); // 2 x 400 KB fit into 1 MB, the older ones were evicted oldest first
        var usage = await rig.Log.GetUsageAsync(CancellationToken.None);
        Assert.True(usage.LogBytes <= 1024 * 1024, $"log bytes {usage.LogBytes}");
        Assert.Equal(2, usage.EntryCount);
        Assert.Equal(2, rig.HistoryFileCount()); // the blobs of evicted entries are gone from disk
        Assert.Equal(800 * Kb, rig.HistoryFileBytes());
    }

    [Fact]
    public async Task AnEntryThatAloneExceedsTheLimitIsKeptBecauseItIsTheOneBeingWritten()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 1;
        var first = await rig.AddEntryAsync(rig.P("a.cbz"), 10 * Kb);
        var big = await rig.AddEntryAsync(rig.P("b.cbz"), 1500 * Kb);

        Assert.Equal([big], await IdsAsync(rig)); // the older one had to go, the big one stays
        Assert.NotEqual(first, big);
        Assert.Equal(1500 * Kb, rig.HistoryFileBytes());
    }

    [Fact]
    public async Task ALoweredLimitIsAppliedByTheNextCleanupAndThePreviewSaysWhatWouldGo()
    {
        using var rig = new HistoryRig();
        var ids = new List<long>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await rig.AddEntryAsync(rig.P($"f{i}.cbz"), 300 * Kb));
        }

        Assert.Equal(4, (await IdsAsync(rig)).Count); // default 5 GB: nothing evicted
        rig.AppSettings.History.MaxLogSizeMb = 1;

        var preview = await rig.Log.PreviewCleanupAsync(null, CancellationToken.None);
        Assert.True(preview.Preview);
        Assert.Equal(1, preview.EntriesRemoved); // 4 x ~300 KB = 1.2 MB -> one entry less
        Assert.True(preview.LogBytesFreed >= 300 * Kb);
        Assert.Equal(4, (await IdsAsync(rig)).Count); // a preview removes nothing

        var result = await rig.Log.CleanupAsync(CancellationToken.None);
        Assert.False(result.Preview);
        Assert.Equal(preview.EntriesRemoved, result.EntriesRemoved);
        Assert.Equal(preview.LogBytesFreed, result.LogBytesFreed);
        Assert.Equal(ids.Skip(1), await IdsAsync(rig));
        Assert.Equal(0, (await rig.Log.CleanupAsync(CancellationToken.None)).EntriesRemoved); // idempotent
    }

    [Fact]
    public async Task TheTrashHasItsOwnLimitAndOnlyLosesItsContent()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxTrashSizeMb = 1;
        var ids = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add(await rig.AddTrashEntryAsync(rig.P($"f{i}.cbz"), 600 * Kb));
        }

        Assert.Equal(ids, await IdsAsync(rig)); // all entries stay in the log
        Assert.Empty(await rig.Log.GetBlobsAsync(ids[0], CancellationToken.None)); // the oldest lost its trash
        Assert.Empty(await rig.Log.GetBlobsAsync(ids[1], CancellationToken.None));
        Assert.Single(await rig.Log.GetBlobsAsync(ids[2], CancellationToken.None));
        var usage = await rig.Log.GetUsageAsync(CancellationToken.None);
        Assert.Equal(600 * Kb, usage.TrashBytes);
        Assert.Equal(1, rig.HistoryFileCount());
    }

    [Fact]
    public async Task LogAndTrashAreEvictedIndependently()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxTrashSizeMb = 1;
        rig.AppSettings.History.MaxLogSizeMb = 0; // unlimited
        var logEntry = await rig.AddEntryAsync(rig.P("tag.cbz"), 500 * Kb);
        for (var i = 0; i < 3; i++)
        {
            await rig.AddTrashEntryAsync(rig.P($"t{i}.cbz"), 600 * Kb);
        }

        Assert.Single(await rig.Log.GetBlobsAsync(logEntry, CancellationToken.None)); // the log area was not touched by the trash limit
        Assert.Equal(4, (await IdsAsync(rig)).Count);
    }

    [Fact]
    public async Task ALimitOfZeroMeansUnlimited()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 0;
        rig.AppSettings.History.MaxTrashSizeMb = 0;
        for (var i = 0; i < 3; i++)
        {
            await rig.AddEntryAsync(rig.P($"f{i}.cbz"), 600 * Kb);
            await rig.AddTrashEntryAsync(rig.P($"t{i}.cbz"), 600 * Kb);
        }

        Assert.Equal(6, (await IdsAsync(rig)).Count);
        Assert.False((await rig.Log.CleanupAsync(CancellationToken.None)).Any);
    }

    [Fact]
    public async Task EntriesBeingWrittenArePendingAndProtectedButStalePendingEntriesAreNot()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var rig = new HistoryRig(time: time);
        rig.AppSettings.History.MaxLogSizeMb = 1;
        var inFlight = await rig.Log.BeginAsync(new ChangeLogRequest
        {
            Action = ChangeAction.SaveTags,
            PathBefore = rig.P("busy.cbz"),
            Blobs = [new ChangeBlobInput(ChangeBlobKind.OriginalTags, "cr", "ComicInfo.xml", new byte[900 * Kb])],
        }, CancellationToken.None);
        await rig.AddEntryAsync(rig.P("a.cbz"), 400 * Kb);
        await rig.AddEntryAsync(rig.P("b.cbz"), 400 * Kb);

        var left = await IdsAsync(rig);
        Assert.Contains(inFlight.Id, left); // the pending entry is the oldest but never evicted
        Assert.Single(left.Where(id => id != inFlight.Id));

        time.Advance(TimeSpan.FromDays(2)); // the process died long ago: the pending entry may go now
        var result = await rig.Log.CleanupAsync(CancellationToken.None);
        Assert.Equal(1, result.EntriesRemoved);
        Assert.DoesNotContain(inFlight.Id, await IdsAsync(rig));
    }

    [Fact]
    public async Task TheAgeLimitIsOffByDefaultAndWorksWhenSwitchedOn()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var rig = new HistoryRig(time: time);
        var old = await rig.AddEntryAsync(rig.P("old.cbz"), 1 * Kb);
        time.Advance(TimeSpan.FromDays(400));
        var recent = await rig.AddEntryAsync(rig.P("new.cbz"), 1 * Kb);

        Assert.False((await rig.Log.CleanupAsync(CancellationToken.None)).Any); // off: nothing is deleted by age
        Assert.Equal([old, recent], await IdsAsync(rig));

        rig.AppSettings.History.DeleteOldEntries = true;
        rig.AppSettings.History.MaxAgeDays = 365;
        var result = await rig.Log.CleanupAsync(CancellationToken.None);

        Assert.Equal(1, result.EntriesRemoved);
        Assert.Equal([recent], await IdsAsync(rig));
        Assert.Equal(1, rig.HistoryFileCount());
    }

    [Fact]
    public async Task CleanupAfterAJobScopeEndsRunsInTheBackground()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 1;
        var job = Guid.NewGuid();
        using (rig.Log.BeginScope(new ChangeLogScope { JobId = job }))
        {
            // limits are enforced per write, so loosen them temporarily: three entries of 400 KB fit nowhere near 1 MB otherwise
            rig.AppSettings.History.MaxLogSizeMb = 0;
            for (var i = 0; i < 3; i++)
            {
                await rig.AddEntryAsync(rig.P($"f{i}.cbz"), 400 * Kb);
            }

            rig.AppSettings.History.MaxLogSizeMb = 1;
        }

        for (var i = 0; i < 100 && (await IdsAsync(rig)).Count > 2; i++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(2, (await IdsAsync(rig)).Count);
    }

    [Fact]
    public async Task CheckJobFitWarnsWhenASingleJobExceedsTheLimits()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 1;
        rig.AppSettings.History.MaxTrashSizeMb = 2;

        var fits = await rig.Log.CheckJobFitAsync(500 * Kb, 1 * 1024 * 1024, CancellationToken.None);
        Assert.True(fits.Fits);

        var tooBig = await rig.Log.CheckJobFitAsync(2 * 1024 * 1024, 3L * 1024 * 1024, CancellationToken.None);
        Assert.False(tooBig.Fits);
        Assert.False(tooBig.LogFits);
        Assert.False(tooBig.TrashFits);
        Assert.Equal(1024 * 1024, tooBig.LogLimitBytes);
        Assert.Equal(2 * 1024 * 1024, tooBig.TrashLimitBytes);

        rig.AppSettings.History.MaxLogSizeMb = 0;
        Assert.True((await rig.Log.CheckJobFitAsync(long.MaxValue / 2, 0, CancellationToken.None)).LogFits);
    }

    // ---- usage --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task UsageReportsBytesPerAreaAndActionEntryCountAndTheOldestEntry()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.Zero));
        using var rig = new HistoryRig(time: time);
        var empty = await rig.Log.GetUsageAsync(CancellationToken.None);
        Assert.Equal(0, empty.EntryCount);
        Assert.Null(empty.OldestEntryUtc);
        Assert.Equal(0, empty.LogBytes);

        await rig.AddEntryAsync(rig.P("a.cbz"), 100 * Kb, ChangeAction.SaveTags);
        time.Advance(TimeSpan.FromHours(1));
        await rig.AddEntryAsync(rig.P("b.cbz"), 200 * Kb, ChangeAction.RemoveTags);
        await rig.AddTrashEntryAsync(rig.P("c.cbz"), 50 * Kb, ChangeAction.RemoveImages);

        var usage = await rig.Log.GetUsageAsync(CancellationToken.None);

        Assert.Equal(3, usage.EntryCount);
        Assert.Equal(new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.Zero), usage.OldestEntryUtc);
        Assert.Equal(50 * Kb, usage.TrashBytes);
        Assert.InRange(usage.LogBytes, 300 * Kb, 300 * Kb + 4096);
        Assert.Equal(usage.LogBytes, usage.BytesOf(HistoryArea.Log));
        var save = usage.ByAction.Single(r => r.Area == HistoryArea.Log && r.Action == ChangeAction.SaveTags);
        var remove = usage.ByAction.Single(r => r.Area == HistoryArea.Log && r.Action == ChangeAction.RemoveTags);
        Assert.InRange(save.Bytes, 100 * Kb, 100 * Kb + 2048);
        Assert.InRange(remove.Bytes, 200 * Kb, 200 * Kb + 2048);
        Assert.Equal(1, save.Entries);
        var trash = usage.ByAction.Single(r => r.Area == HistoryArea.Trash);
        Assert.Equal(ChangeAction.RemoveImages, trash.Action);
        Assert.Equal(50 * Kb, trash.Bytes);
        Assert.Equal(rig.Log.GetLimits().MaxLogBytes, usage.LogLimitBytes);
    }

    [Fact]
    public async Task UsageFlagsTheWarningFrom90PercentOfTheLimit()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 1;
        await rig.AddEntryAsync(rig.P("a.cbz"), 800 * Kb);
        Assert.False((await rig.Log.GetUsageAsync(CancellationToken.None)).LogNearLimit); // ~78 percent
        await rig.AddEntryAsync(rig.P("b.cbz"), 160 * Kb);
        var usage = await rig.Log.GetUsageAsync(CancellationToken.None);
        Assert.True(usage.LogNearLimit, $"{usage.LogBytes} of {usage.LogLimitBytes}");
        Assert.False(usage.TrashNearLimit);
    }

    [Fact]
    public async Task UsageSurvivesANewInstanceAndCountsAreConsistentAfterEviction()
    {
        using var rig = new HistoryRig();
        rig.AppSettings.History.MaxLogSizeMb = 1;
        for (var i = 0; i < 4; i++)
        {
            await rig.AddEntryAsync(rig.P($"f{i}.cbz"), 400 * Kb);
        }

        var fresh = new ChangeLog(rig.Database, rig.Paths, rig.Harness.Policy, rig.Settings, rig.Harness.Events, rig.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ChangeLog>.Instance);
        var before = await rig.Log.GetUsageAsync(CancellationToken.None);
        var after = await fresh.GetUsageAsync(CancellationToken.None);
        Assert.Equal(before.LogBytes, after.LogBytes);
        Assert.Equal(before.EntryCount, after.EntryCount);
        fresh.Dispose();
    }

    // ---- entries, blobs, discard ---------------------------------------------------------------------------------

    [Fact]
    public async Task DiscardRemovesTheEntryItsFieldsAndItsBlobFiles()
    {
        using var rig = new HistoryRig();
        var handle = await rig.Log.BeginAsync(new ChangeLogRequest
        {
            Action = ChangeAction.SaveTags,
            PathBefore = rig.P("a.cbz"),
            Blobs = [new ChangeBlobInput(ChangeBlobKind.OriginalTags, "cr", "ComicInfo.xml", new byte[10 * Kb])],
        }, CancellationToken.None);
        Assert.Equal(1, rig.HistoryFileCount());

        await rig.Log.DiscardAsync(handle, CancellationToken.None);

        Assert.Empty(await IdsAsync(rig));
        Assert.Equal(0, rig.HistoryFileCount());
        Assert.Equal(0, (await rig.Log.GetUsageAsync(CancellationToken.None)).LogBytes);
        Assert.False(Directory.Exists(Path.Combine(rig.Log.HistoryDirectory, "originals", handle.Id.ToString())));
    }

    [Fact]
    public async Task OnlyChangedFieldsAreStoredAndEmptyEqualsNull()
    {
        using var rig = new HistoryRig();
        var handle = await rig.Log.BeginAsync(new ChangeLogRequest
        {
            Action = ChangeAction.BulkEdit,
            PathBefore = rig.P("a.cbz"),
            FieldsBefore = new Dictionary<string, string?> { ["Series"] = "A", ["Title"] = "", ["Year"] = "2000", ["Notes"] = "x" },
        }, CancellationToken.None);

        await rig.Log.CompleteAsync(handle, new ChangeLogCompletion
        {
            FieldsAfter = new Dictionary<string, string?> { ["Series"] = "A", ["Title"] = null, ["Year"] = "2001", ["Genres"] = "g" },
        }, CancellationToken.None);

        var fields = await rig.Log.GetFieldsAsync(handle.Id, CancellationToken.None);
        Assert.Equal(
            [new ChangeFieldValue("Genres", null, "g"), new ChangeFieldValue("Notes", "x", null), new ChangeFieldValue("Year", "2000", "2001")],
            fields);
    }

    [Fact]
    public async Task FailAndCompleteAreVisibleThroughGet()
    {
        using var rig = new HistoryRig();
        var h1 = await rig.Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Rename, PathBefore = rig.P("a.cbz"), Message = "start" }, CancellationToken.None);
        Assert.Equal(ChangeState.Pending, (await rig.Log.GetAsync(h1.Id, CancellationToken.None))!.State);
        await rig.Log.FailAsync(h1, "nope", CancellationToken.None);
        var failed = (await rig.Log.GetAsync(h1.Id, CancellationToken.None))!;
        Assert.Equal(ChangeState.NotExecuted, failed.State);
        Assert.Equal("nope", failed.Message);
        Assert.Null(failed.After);
        Assert.Null(await rig.Log.GetAsync(99999, CancellationToken.None));
    }

    [Fact]
    public async Task TheChangedEventFiresOnEveryModification()
    {
        using var rig = new HistoryRig();
        var count = 0;
        rig.Log.Changed += () => Interlocked.Increment(ref count);
        await rig.AddEntryAsync(rig.P("a.cbz"), 1 * Kb);
        Assert.True(count >= 2); // begin + complete
    }

    [Fact]
    public async Task BlobsOutsideTheShareRootsAreStoredWithAnEmptyRoot()
    {
        using var rig = new HistoryRig();
        var outside = Path.Combine(Path.GetTempPath(), "cbq-outside-" + Guid.NewGuid().ToString("N") + ".cbz");
        var id = await rig.AddEntryAsync(outside, 1 * Kb);
        var entry = (await rig.Log.GetAsync(id, CancellationToken.None))!;
        Assert.Equal("", entry.Before.Root);
        Assert.Equal(outside, entry.Before.Path);
        Assert.Equal(outside, rig.Log.ToFullPath(entry.Before));
        Assert.Equal(rig.P("x.cbz"), rig.Log.ToFullPath(new ChangePath("Lib", "x.cbz")));
        Assert.Null(rig.Log.ToFullPath(new ChangePath("Gone", "x.cbz")));
    }

    // ---- queries --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task QueriesFilterByActionUserJobTimeStateAndFolderAndPageNewestFirst()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var rig = new HistoryRig(time: time);
        Directory.CreateDirectory(rig.P("sub"));
        var job = Guid.NewGuid();
        var a = await rig.AddEntryAsync(rig.P("a.cbz"), 1 * Kb, ChangeAction.SaveTags);
        time.Advance(TimeSpan.FromDays(1));
        long b;
        using (rig.Log.BeginScope(new ChangeLogScope { JobId = job, User = "anna" }))
        {
            b = await rig.AddEntryAsync(rig.P(Path.Combine("sub", "b.cbz")), 1 * Kb, ChangeAction.BulkEdit);
        }

        time.Advance(TimeSpan.FromDays(1));
        var handle = await rig.Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Rename, PathBefore = rig.P("c.cbz") }, CancellationToken.None);
        await rig.Log.FailAsync(handle, "x", CancellationToken.None);
        var c = handle.Id;

        async Task<List<long>> Ids(ChangeLogQuery q) => [.. (await rig.Log.QueryAsync(q, CancellationToken.None)).Select(e => e.Id)];

        Assert.Equal([c, b, a], await Ids(new ChangeLogQuery()));
        Assert.Equal([a, b, c], await Ids(new ChangeLogQuery { OldestFirst = true }));
        Assert.Equal([b], await Ids(new ChangeLogQuery { Actions = [ChangeAction.BulkEdit] }));
        Assert.Equal([c, a], await Ids(new ChangeLogQuery { Actions = [ChangeAction.Rename, ChangeAction.SaveTags] }));
        Assert.Equal([b], await Ids(new ChangeLogQuery { User = "anna" }));
        Assert.Equal([b], await Ids(new ChangeLogQuery { JobId = job }));
        Assert.Equal([c], await Ids(new ChangeLogQuery { States = [ChangeState.NotExecuted] }));
        Assert.Equal([b, a], await Ids(new ChangeLogQuery { To = new DateTimeOffset(2025, 1, 3, 0, 0, 0, TimeSpan.Zero) }));
        Assert.Equal([c, b], await Ids(new ChangeLogQuery { From = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero) }));
        Assert.Equal([b], await Ids(new ChangeLogQuery { FolderPath = rig.P("sub") }));
        Assert.Equal([c, b, a], await Ids(new ChangeLogQuery { FolderPath = rig.Harness.Root }));
        Assert.Equal([c], await Ids(new ChangeLogQuery { Limit = 1 }));
        Assert.Equal([b, a], await Ids(new ChangeLogQuery { BeforeId = c }));
        Assert.Equal([job], await rig.Log.GetJobIdsAsync(10, CancellationToken.None));
        Assert.Equal([b, a], await Ids(new ChangeLogQuery { Reverted = false, BeforeId = c }));
        await rig.Log.MarkRevertedAsync([a], CancellationToken.None);
        Assert.Equal([a], await Ids(new ChangeLogQuery { Reverted = true }));
        Assert.NotNull((await rig.Log.GetAsync(a, CancellationToken.None))!.RevertedUtc);
    }

    [Fact]
    public async Task SetVersionAfterUpdatesTheEntriesOfTheJobAndFile()
    {
        using var rig = new HistoryRig();
        var path = rig.Tagged("a.cbz");
        var job = Guid.NewGuid();
        long id;
        using (rig.Log.BeginScope(new ChangeLogScope { JobId = job }))
        {
            id = await rig.AddEntryAsync(path, 1 * Kb);
        }

        var version = new FileVersion(123, new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        await rig.Log.SetVersionAfterAsync(job, path, version, CancellationToken.None);
        Assert.Equal(version, (await rig.Log.GetAsync(id, CancellationToken.None))!.VersionAfter);

        await rig.Log.SetVersionAfterAsync(Guid.NewGuid(), path, new FileVersion(1, DateTime.UtcNow), CancellationToken.None); // other job: untouched
        Assert.Equal(version, (await rig.Log.GetAsync(id, CancellationToken.None))!.VersionAfter);
    }

    // ---- path history ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task PathHistoryFollowsChainsOfRenamesAndMovedFolders()
    {
        using var rig = new HistoryRig();
        // a.cbz -> b.cbz -> c.cbz, then the folder sub -> sub2
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("a.cbz"), rig.P("b.cbz")));
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("b.cbz"), rig.P("c.cbz")));
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("sub"), rig.P("sub2")));
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P(Path.Combine("sub2", "deep", "x.cbz")), rig.P(Path.Combine("sub2", "deep", "y.cbz"))));

        Assert.Equal(rig.P("c.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "a.cbz"), null, CancellationToken.None));
        Assert.Equal(rig.P("c.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "b.cbz"), null, CancellationToken.None));
        Assert.Equal(rig.P("c.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "c.cbz"), null, CancellationToken.None));
        Assert.Equal(rig.P(Path.Combine("sub2", "deep", "y.cbz")), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "sub/deep/x.cbz"), null, CancellationToken.None));
        Assert.Equal(rig.P(Path.Combine("sub2", "other.cbz")), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "sub/other.cbz"), null, CancellationToken.None));
        Assert.Equal(rig.P("never.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "never.cbz"), null, CancellationToken.None));
    }

    [Fact]
    public async Task OnlyMovesAfterTheGivenTimeAreApplied()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var rig = new HistoryRig(time: time);
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("a.cbz"), rig.P("b.cbz"))); // before the edit
        time.Advance(TimeSpan.FromHours(1));
        var edit = time.GetUtcNow();
        time.Advance(TimeSpan.FromHours(1));
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("b.cbz"), rig.P("c.cbz")));

        Assert.Equal(rig.P("c.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "b.cbz"), edit, CancellationToken.None));
        Assert.Equal(rig.P("a.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "a.cbz"), edit, CancellationToken.None)); // the a->b move is older than the edit: ignored
    }

    [Fact]
    public async Task FileHistoryIncludesEntriesUnderEarlierNamesAndOtherEventsAreIgnored()
    {
        using var rig = new HistoryRig();
        var oldEntry = await rig.AddEntryAsync(rig.P("old.cbz"), 1 * Kb);
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("old.cbz"), rig.P("new.cbz")));
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Changed, rig.P("new.cbz")));
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Deleted, rig.P("zzz.cbz")));
        var newEntry = await rig.AddEntryAsync(rig.P("new.cbz"), 1 * Kb);
        await rig.AddEntryAsync(rig.P("other.cbz"), 1 * Kb);

        var byNew = await rig.Log.QueryAsync(new ChangeLogQuery { FilePath = rig.P("new.cbz"), OldestFirst = true }, CancellationToken.None);
        var byOld = await rig.Log.QueryAsync(new ChangeLogQuery { FilePath = rig.P("old.cbz"), OldestFirst = true }, CancellationToken.None);

        Assert.Equal([oldEntry, newEntry], byNew.Select(e => e.Id));
        Assert.Equal([oldEntry, newEntry], byOld.Select(e => e.Id));
    }

    [Fact]
    public async Task CleanupDropsPathHistoryThatIsOlderThanEveryRemainingEntry()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var rig = new HistoryRig(time: time);
        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("a.cbz"), rig.P("b.cbz")));
        time.Advance(TimeSpan.FromHours(1));
        await rig.AddEntryAsync(rig.P("b.cbz"), 1 * Kb);

        await rig.Log.CleanupAsync(new ChangeLogLimits(0, 0, null), CancellationToken.None);
        Assert.Equal(rig.P("a.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "a.cbz"), null, CancellationToken.None)); // pruned

        rig.Harness.Events.Publish(new FileEvent(FileEventKind.Moved, rig.P("b.cbz"), rig.P("c.cbz")));
        await rig.Log.CleanupAsync(new ChangeLogLimits(0, 0, null), CancellationToken.None);
        Assert.Equal(rig.P("c.cbz"), await rig.Log.ResolveCurrentPathAsync(new ChangePath("Lib", "b.cbz"), null, CancellationToken.None)); // newer than the entry: kept
    }

    [Fact]
    public async Task TrashFilesCanBeTakenOverByCopyAndKeepTheSource()
    {
        using var rig = new HistoryRig();
        var source = rig.P("keep.bin");
        await File.WriteAllBytesAsync(source, new byte[2 * Kb]);
        var handle = await rig.Log.BeginAsync(new ChangeLogRequest { Action = ChangeAction.RemoveImages, PathBefore = rig.P("a.cbz") }, CancellationToken.None);

        var blob = await rig.Log.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashFile, null, "keep.bin", SourcePath: source, MoveSource: false), CancellationToken.None);

        Assert.NotNull(blob);
        Assert.Equal(2 * Kb, blob!.SizeBytes);
        Assert.True(File.Exists(source));
        Assert.Equal(new byte[2 * Kb], await rig.Log.ReadBlobAsync(blob.Id, CancellationToken.None));
        rig.AppSettings.History.KeepTrash = false;
        Assert.Null(await rig.Log.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashImage, null, "x.png", new byte[10]), CancellationToken.None));
    }
}
