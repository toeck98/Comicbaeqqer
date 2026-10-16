#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Duplicates;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Duplicates;

// duplicate_ignores (manageable list) and the cancellable background search with progressive results.
public sealed class DuplicateStoreAndSearchTests
{
    private static FileLocation L(string path) => new("Lib", path);

    [Fact]
    public async Task IgnoreListStoresPairsOnceListsNewestFirstAndCanBeManaged()
    {
        using var rig = new DuplicateRig();
        var store = rig.Ignores;
        var changes = 0;
        store.Changed += () => changes++;

        Assert.Equal(3, await store.AddAsync([L("a.cbz"), L("b.cbz"), L("c.cbz")], "tim", CancellationToken.None));
        Assert.Equal(0, await store.AddAsync([L("b.cbz"), L("a.cbz")], "tim", CancellationToken.None)); // known pair, order independent
        Assert.Equal(0, await store.AddAsync([L("a.cbz")], "tim", CancellationToken.None)); // a single file has no pair
        var list = await store.ListAsync(CancellationToken.None);

        Assert.Equal(3, list.Count);
        Assert.True(list[0].Id > list[1].Id);
        Assert.Equal(1, changes);
        var keys = await store.GetPairKeysAsync(CancellationToken.None);
        Assert.Contains(DuplicateIgnoreKeys.PairKey(L("c.cbz"), L("a.cbz")), keys);

        Assert.Equal(1, await store.RemoveAsync([list[0].Id, list[0].Id, 9999], CancellationToken.None));
        Assert.Equal(2, (await store.ListAsync(CancellationToken.None)).Count);
        Assert.Equal(2, await store.ClearAsync(CancellationToken.None));
        Assert.Empty(await store.ListAsync(CancellationToken.None));
        Assert.Equal(0, await store.RemoveAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task IgnoreListIsCaseInsensitiveOnWindowsAndKeepsRootsApart()
    {
        using var rig = new DuplicateRig();
        await rig.Ignores.AddAsync([new FileLocation("Lib", "Dir/A.cbz"), new FileLocation("Lib", "b.cbz")], "", CancellationToken.None);
        await rig.Ignores.AddAsync([new FileLocation("Other", "Dir/A.cbz"), new FileLocation("Lib", "b.cbz")], "", CancellationToken.None);

        var keys = await rig.Ignores.GetPairKeysAsync(CancellationToken.None);

        Assert.Equal(2, keys.Count);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(DuplicateIgnoreKeys.PairKey(new FileLocation("LIB", "dir/a.CBZ"), new FileLocation("lib", "B.cbz")), keys);
        }
    }

    [Fact]
    public async Task IgnoreListFollowsMovedFiles()
    {
        using var rig = new DuplicateRig();
        var root = rig.Cleanup.Rig.Harness.Root;
        await rig.Ignores.AddAsync([L("old.cbz"), L("other.cbz")], "tim", CancellationToken.None);

        rig.Events.Publish(new FileEvent(FileEventKind.Moved, Path.Combine(root, "old.cbz"), Path.Combine(root, "renamed.cbz")));
        rig.Events.Publish(new FileEvent(FileEventKind.Moved, Path.Combine(root, "unrelated.cbz"), Path.Combine(root, "x.cbz")));
        rig.Events.Publish(new FileEvent(FileEventKind.Moved, Path.Combine(root, "renamed.cbz"))); // no target: ignored

        var list = await rig.Ignores.ListAsync(CancellationToken.None);
        var entry = Assert.Single(list);
        Assert.Equal("tim", entry.User);
        Assert.Contains(entry.A, new[] { L("renamed.cbz"), L("other.cbz") }, FileLocation.Comparer);
        Assert.Contains(entry.B, new[] { L("renamed.cbz"), L("other.cbz") }, FileLocation.Comparer);
        Assert.DoesNotContain(entry.A, new[] { L("old.cbz") }, FileLocation.Comparer);
        Assert.DoesNotContain(entry.B, new[] { L("old.cbz") }, FileLocation.Comparer);
    }

    // ---- background search ----

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "condition not reached in time");
    }

    private static DuplicateGroup Group(string key) => new() { Key = key, Members = [] };

    [Fact]
    public async Task SearchServiceStreamsGroupsAndFinishesWithTheFinalResult()
    {
        var finder = Substitute.For<IDuplicateFinder>();
        var release = new TaskCompletionSource();
        finder.FindAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<DuplicateOptions>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                call.Arg<IProgress<DuplicateProgress>>().Report(new DuplicateProgress("IdenticalFile", 1, 1, [Group("g1")]));
                await release.Task;
                return new DuplicateSearchResult([Group("g1"), Group("g2")], [FileResult.Fail("x", OperationStatus.ReadFailed, "x")], 7, false);
            });
        var service = new DuplicateSearchService(finder);
        var changes = 0;
        service.Changed += () => Interlocked.Increment(ref changes);

        var started = service.Start(["a", "b"], new DuplicateOptions());
        await WaitAsync(() => service.Current is { Groups.Count: 1 });

        Assert.True(started.Running);
        Assert.True(service.Current!.Running);
        Assert.Equal("IdenticalFile", service.Current.Phase);
        Assert.Throws<InvalidOperationException>(() => service.Start(["a"], new DuplicateOptions()));

        release.SetResult();
        await WaitAsync(() => service.Current is { Running: false });

        var state = service.Current!;
        Assert.Equal("Done", state.Phase);
        Assert.False(state.Cancelled);
        Assert.Equal(2, state.Groups.Count);
        Assert.Equal(7, state.FilesExamined);
        Assert.Single(state.Failures);
        Assert.NotNull(state.FinishedUtc);
        Assert.True(changes >= 3);

        // a new search is possible afterwards
        service.Start(["a"], new DuplicateOptions());
        release = new TaskCompletionSource();
    }

    [Fact]
    public async Task SearchServiceCancelKeepsPartialGroups()
    {
        var finder = Substitute.For<IDuplicateFinder>();
        finder.FindAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<DuplicateOptions>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.Arg<CancellationToken>();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                }

                return new DuplicateSearchResult([Group("partial")], [], 1, true);
            });
        var service = new DuplicateSearchService(finder);

        Assert.False(service.Cancel()); // nothing running
        service.Start(["a"], new DuplicateOptions());
        Assert.True(service.Cancel());
        await WaitAsync(() => service.Current is { Running: false });

        Assert.True(service.Current!.Cancelled);
        Assert.Equal("Cancelled", service.Current.Phase);
        Assert.Single(service.Current.Groups);
        Assert.False(service.Cancel());
    }

    [Fact]
    public async Task SearchServiceReportsFinderErrorsAndDropsHandledGroups()
    {
        var finder = Substitute.For<IDuplicateFinder>();
        var calls = 0;
        finder.FindAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<DuplicateOptions>(), Arg.Any<IProgress<DuplicateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref calls) == 1
                ? Task.FromException<DuplicateSearchResult>(new IOException("disk gone"))
                : Task.FromResult(new DuplicateSearchResult([Group("g1"), Group("g2"), Group("g3")], [], 3, false)));
        var service = new DuplicateSearchService(finder);

        service.Start(["a"], new DuplicateOptions());
        await WaitAsync(() => service.Current is { Running: false });
        Assert.Equal("disk gone", service.Current!.Error);
        Assert.Equal("Failed", service.Current.Phase);

        service.Start(["a"], new DuplicateOptions());
        await WaitAsync(() => service.Current is { Running: false });
        service.RemoveGroups(["g2", "nope"]);

        Assert.Equal(["g1", "g3"], service.Current!.Groups.Select(g => g.Key));
    }

    [Fact]
    public async Task SearchServiceRunsTheRealFinderEndToEnd()
    {
        using var rig = new DuplicateRig();
        var a = rig.Zip("a.cbz", DuplicateRig.Pages(2, 10));
        File.Copy(a, Path.Combine(Path.GetDirectoryName(a)!, "b.cbz"));
        var service = new DuplicateSearchService(rig.Finder);

        service.Start(rig.Finder.EnumerateFiles([rig.Cleanup.Rig.Harness.Root]), new DuplicateOptions());
        await WaitAsync(() => service.Current is { Running: false });

        Assert.Single(service.Current!.Groups);
        Assert.Equal(2, service.Current.FilesExamined);
    }
}
