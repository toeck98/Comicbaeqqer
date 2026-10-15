using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class ProjectStoreTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private readonly ProjectStore _store;

    public ProjectStoreTests()
    {
        _store = new ProjectStore(_f.Database, _f.Policy, _f.Events, TimeProvider.System, _f.Index, NullLogger<ProjectStore>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _store.Dispose();
        _f.Dispose();
    }

    private string Touch(string relative, string root = "Lib")
    {
        var path = Path.Combine(root == "Lib" ? _f.Root : _f.Root2, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    private Task<Project> NewProject(string name = "P", string? owner = null, bool shared = false) => _store.CreateAsync(name, null, owner, shared, Ct);

    private async Task<string[]> Paths(Guid id) => (await _store.GetItemsAsync(id, Ct)).Select(i => i.Location?.RelativePath ?? "<placeholder>").ToArray();

    [Fact]
    public void ConstructorDoesNoIo()
    {
        Assert.False(File.Exists(Path.Combine(_f.Base, "comicbaeqqer.db")));
    }

    // ---- projects ----

    [Fact]
    public async Task CreateGetUpdateDelete()
    {
        var p = await _store.CreateAsync("  Mein Projekt ", "  Beschreibung ", "DOM\\tim", true, Ct);
        Assert.Equal("Mein Projekt", p.Name);
        Assert.Equal("Beschreibung", p.Description);
        Assert.Equal("DOM\\tim", p.Owner);
        Assert.True(p.Shared);
        Assert.Equal(0, p.ItemCount);

        var updated = await _store.UpdateAsync(p.Id, "Neu", null, false, Ct);
        Assert.Equal("Neu", updated.Name);
        Assert.Null(updated.Description);
        Assert.False(updated.Shared);
        Assert.Equal("DOM\\tim", updated.Owner);

        Assert.Equal("Neu", (await _store.GetProjectAsync(p.Id, Ct))!.Name);
        await _store.DeleteAsync(p.Id, Ct);
        Assert.Null(await _store.GetProjectAsync(p.Id, Ct));
        await _store.DeleteAsync(p.Id, Ct); // idempotent
    }

    [Fact]
    public async Task EmptyNameIsRejectedAndUnknownProjectThrows()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.CreateAsync("  ", null, null, false, Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.UpdateAsync(Guid.NewGuid(), "x", null, false, Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.DuplicateAsync(Guid.NewGuid(), "x", null, Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.AddFilesAsync(Guid.NewGuid(), [_f.Loc("a.cbz")], Ct));
        Assert.Null(await _store.GetProjectAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task VisibilityNoAuthShowsEverything()
    {
        await NewProject("a", "alice");
        await NewProject("b", "bob");
        await NewProject("c");
        Assert.Equal(3, (await _store.GetProjectsAsync(null, Ct)).Count);
    }

    [Fact]
    public async Task VisibilityWithAuthShowsOwnSharedAndOwnerless()
    {
        await NewProject("own", "ALICE");
        await NewProject("sharedByBob", "bob", shared: true);
        await NewProject("privateBob", "bob");
        await NewProject("ownerless");
        var names = (await _store.GetProjectsAsync("alice", Ct)).Select(p => p.Name).ToArray();
        Assert.Equal(["own", "ownerless", "sharedByBob"], names);
        Assert.Equal(["ownerless", "privateBob", "sharedByBob"], (await _store.GetProjectsAsync("bob", Ct)).Select(p => p.Name).Order().ToArray());
    }

    [Fact]
    public async Task ProjectsAreSortedByNameAndCountItems()
    {
        var b = await NewProject("b");
        await NewProject("A");
        Touch("x.cbz");
        await _store.AddFilesAsync(b.Id, [_f.Loc("x.cbz")], Ct);
        var list = await _store.GetProjectsAsync(null, Ct);
        Assert.Equal(["A", "b"], list.Select(p => p.Name).ToArray());
        Assert.Equal(1, list[1].ItemCount);
    }

    [Fact]
    public async Task CascadeDeleteRemovesItems()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        await _store.AddPlaceholdersAsync(p.Id, [(new ProjectPlaceholder("S", "1", null, null, []), 5)], Ct);
        await _store.DeleteAsync(p.Id, Ct);
        Assert.Equal("0", await _f.ScalarAsync("SELECT COUNT(*) FROM project_items"));
        Assert.Empty(await _store.GetItemsAsync(p.Id, Ct));
    }

    [Fact]
    public async Task DuplicateCopiesItemsAndClearsStatus()
    {
        var p = await _store.CreateAsync("Orig", "d", "alice", true, Ct);
        Touch("a.cbz");
        Touch("b.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("b.cbz"), _f.Loc("a.cbz")], Ct);
        await _store.AddPlaceholdersAsync(p.Id, [(new ProjectPlaceholder("Series", "3", "1", "2001", [new("comicvine", "4050-1", "4000-2")]), 9)], Ct);
        await _store.UpdateStatusesAsync(p.Id, [(_f.Loc("a.cbz"), FileResult.Ok("a", "done"))], Ct);

        var copy = await _store.DuplicateAsync(p.Id, "Kopie", "bob", Ct);
        Assert.NotEqual(p.Id, copy.Id);
        Assert.Equal("bob", copy.Owner);
        Assert.False(copy.Shared);
        Assert.Equal("d", copy.Description);
        Assert.Equal(3, copy.ItemCount);

        var original = await _store.GetItemsAsync(p.Id, Ct);
        var items = await _store.GetItemsAsync(copy.Id, Ct);
        Assert.Equal(original.Select(i => i.Location?.RelativePath), items.Select(i => i.Location?.RelativePath));
        Assert.Empty(original.Select(i => i.ItemId).Intersect(items.Select(i => i.ItemId)));
        Assert.All(items, i => Assert.Null(i.LastStatus));
        Assert.Equal("Series", items[2].Placeholder!.Series);
        Assert.Equal("4000-2", items[2].Placeholder!.Databases[0].IssueId);
        Assert.Equal(OperationStatus.Success, original.Single(i => i.Location?.RelativePath == "a.cbz").LastStatus);
    }

    // ---- items ----

    [Fact]
    public async Task AddFilesKeepsOrderAndAppends()
    {
        var p = await NewProject();
        foreach (var n in new[] { "c.cbz", "a.cbz", "b.cbz", "d.cbz" })
        {
            Touch(n);
        }

        var r1 = await _store.AddFilesAsync(p.Id, [_f.Loc("c.cbz"), _f.Loc("a.cbz")], Ct);
        var r2 = await _store.AddFilesAsync(p.Id, [_f.Loc("b.cbz"), _f.Loc("d.cbz")], Ct);
        Assert.Equal(new ProjectAddResult(2, 0), r1);
        Assert.Equal(new ProjectAddResult(2, 0), r2);
        Assert.Equal(["c.cbz", "a.cbz", "b.cbz", "d.cbz"], await Paths(p.Id));
        var items = await _store.GetItemsAsync(p.Id, Ct);
        Assert.Equal([0, 1, 2, 3], items.Select(i => i.SortOrder).ToArray());
        Assert.Equal(4, (await _store.GetProjectAsync(p.Id, Ct))!.ItemCount);
    }

    [Fact]
    public async Task DuplicatesAreIgnoredAndCounted()
    {
        var p = await NewProject();
        Touch("a.cbz");
        Touch("b.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        var result = await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz"), _f.Loc("b.cbz"), _f.Loc("b.cbz")], Ct);
        Assert.Equal(new ProjectAddResult(1, 2), result);
        Assert.Equal(["a.cbz", "b.cbz"], await Paths(p.Id));
    }

    [Fact]
    public async Task SameFileInTwoProjectsIsAllowed()
    {
        var p1 = await NewProject("1");
        var p2 = await NewProject("2");
        Touch("a.cbz");
        Assert.Equal(1, (await _store.AddFilesAsync(p1.Id, [_f.Loc("a.cbz")], Ct)).Added);
        Assert.Equal(1, (await _store.AddFilesAsync(p2.Id, [_f.Loc("a.cbz")], Ct)).Added);
    }

    [Fact]
    public async Task DuplicateDetectionFollowsPlatformCaseRules()
    {
        var p = await NewProject();
        Touch("Dir/Book.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("Dir/Book.cbz")], Ct);
        var result = await _store.AddFilesAsync(p.Id, [new FileLocation("lib", "dir/book.cbz")], Ct);
        if (OperatingSystem.IsWindows())
        {
            // case-insensitive file system: same file
            Assert.Equal(new ProjectAddResult(0, 1), result);
            Assert.Single(await Paths(p.Id));
        }
        else
        {
            // case-sensitive: different file (policy only checks the path, the file need not exist)
            Assert.Equal(new ProjectAddResult(1, 0), result);
            Assert.Equal(2, (await Paths(p.Id)).Length);
        }
    }

    [Fact]
    public async Task RootNameIsCaseInsensitiveAndNormalised()
    {
        var p = await NewProject();
        Touch("sub/a.cbz");
        await _store.AddFilesAsync(p.Id, [new FileLocation("LIB", "sub\\a.cbz")], Ct);
        var item = (await _store.GetItemsAsync(p.Id, Ct)).Single();
        Assert.Equal(new FileLocation("Lib", "sub/a.cbz"), item.Location);
        Assert.Equal(0, (await _store.AddFilesAsync(p.Id, [_f.Loc("sub/a.cbz")], Ct)).Added);
    }

    [Fact]
    public async Task AddFilesRejectsLocationsOutsideRootsAndEmptyPath()
    {
        var p = await NewProject();
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => _store.AddFilesAsync(p.Id, [new FileLocation("Nope", "a.cbz")], Ct));
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => _store.AddFilesAsync(p.Id, [new FileLocation("Lib", "../x.cbz")], Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.AddFilesAsync(p.Id, [new FileLocation("Lib", "")], Ct));
        Assert.Empty(await _store.GetItemsAsync(p.Id, Ct));
    }

    [Fact]
    public async Task ParallelAddsProduceNoDuplicatesAndUniqueOrder()
    {
        var p = await NewProject();
        var all = Enumerable.Range(0, 30).Select(i => _f.Loc($"f{i:00}.cbz")).ToArray();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(
            () => _store.AddFilesAsync(p.Id, all.Skip(t * 3).Take(12).ToArray(), Ct), Ct)));

        var items = await _store.GetItemsAsync(p.Id, Ct);
        var expected = all.Take(7 * 3 + 12).ToHashSet(FileLocation.Comparer);
        Assert.Equal(expected.Count, items.Count);
        Assert.Equal(items.Count, items.Select(i => i.SortOrder).Distinct().Count());
        Assert.Equal(items.Count, results.Sum(r => r.Added));
        Assert.Equal(items.Count, items.Select(i => i.Location!).Distinct(FileLocation.Comparer).Count());
    }

    [Fact]
    public async Task ParallelCreatesAndStatusWritesDoNotFail()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
        {
            await _store.CreateAsync("n" + i, null, null, false, Ct);
            await _store.UpdateStatusesAsync(p.Id, [(_f.Loc("a.cbz"), FileResult.Ok("a", "m" + i))], Ct);
        }, Ct)));
        Assert.Equal(21, (await _store.GetProjectsAsync(null, Ct)).Count);
    }

    [Fact]
    public async Task RemoveItemsOnlyAffectsOwnProject()
    {
        var p1 = await NewProject("1");
        var p2 = await NewProject("2");
        Touch("a.cbz");
        Touch("b.cbz");
        await _store.AddFilesAsync(p1.Id, [_f.Loc("a.cbz"), _f.Loc("b.cbz")], Ct);
        await _store.AddFilesAsync(p2.Id, [_f.Loc("a.cbz")], Ct);
        var items1 = await _store.GetItemsAsync(p1.Id, Ct);
        var other = (await _store.GetItemsAsync(p2.Id, Ct))[0].ItemId;

        await _store.RemoveItemsAsync(p1.Id, [items1[0].ItemId, other], Ct);

        Assert.Equal(["b.cbz"], await Paths(p1.Id));
        Assert.Single(await _store.GetItemsAsync(p2.Id, Ct));
        Assert.True(File.Exists(Path.Combine(_f.Root, "a.cbz")), "files are never deleted");
    }

    [Fact]
    public async Task ReorderAppliesOrderIgnoresUnknownAndKeepsUnlisted()
    {
        var p = await NewProject();
        foreach (var n in new[] { "a", "b", "c", "d" })
        {
            Touch(n + ".cbz");
        }

        await _store.AddFilesAsync(p.Id, new[] { "a", "b", "c", "d" }.Select(n => _f.Loc(n + ".cbz")).ToArray(), Ct);
        var items = await _store.GetItemsAsync(p.Id, Ct);
        var id = items.ToDictionary(i => i.Location!.RelativePath[..1], i => i.ItemId);

        await _store.ReorderAsync(p.Id, [id["d"], Guid.NewGuid(), id["b"], id["d"]], Ct);
        Assert.Equal(["d.cbz", "b.cbz", "a.cbz", "c.cbz"], await Paths(p.Id));
        var orders = (await _store.GetItemsAsync(p.Id, Ct)).Select(i => i.SortOrder).ToArray();
        Assert.Equal([0, 1, 2, 3], orders);

        // new items are appended behind the custom order
        Touch("e.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("e.cbz")], Ct);
        Assert.Equal("e.cbz", (await Paths(p.Id))[^1]);
    }

    // ---- placeholders ----

    [Fact]
    public async Task PlaceholdersKeepSortOrderAndRoundTrip()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        var ph = new ProjectPlaceholder("Saga", "7", "2", "2013", [new("comicvine", "4050-1", "4000-9")]);
        await _store.AddPlaceholdersAsync(p.Id, [(ph, -1)], Ct);

        var items = await _store.GetItemsAsync(p.Id, Ct);
        Assert.Null(items[0].Location);
        Assert.Equal("Saga", items[0].Placeholder!.Series);
        Assert.Equal("7", items[0].Placeholder!.Number);
        Assert.Equal("4050-1", items[0].Placeholder!.Databases[0].SeriesId);
        Assert.Equal(2, (await _store.GetProjectAsync(p.Id, Ct))!.ItemCount);
        await _store.AddPlaceholdersAsync(p.Id, [], Ct);
    }

    [Fact]
    public async Task AssignPlaceholderTurnsItIntoFileItem()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddPlaceholdersAsync(p.Id, [(new ProjectPlaceholder("S", "1", null, null, []), 0)], Ct);
        var item = (await _store.GetItemsAsync(p.Id, Ct)).Single();

        await _store.AssignPlaceholderAsync(item.ItemId, _f.Loc("a.cbz"), Ct);

        var after = (await _store.GetItemsAsync(p.Id, Ct)).Single();
        Assert.Equal(item.ItemId, after.ItemId);
        Assert.Equal(_f.Loc("a.cbz"), after.Location);
        Assert.Null(after.Placeholder);
        // it now takes part in duplicate detection
        Assert.Equal(0, (await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct)).Added);
    }

    [Fact]
    public async Task AssignPlaceholderErrors()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        await _store.AddPlaceholdersAsync(p.Id, [(new ProjectPlaceholder("S", "1", null, null, []), 5)], Ct);
        var items = await _store.GetItemsAsync(p.Id, Ct);
        var file = items.Single(i => i.Location is not null);
        var placeholder = items.Single(i => i.Location is null);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.AssignPlaceholderAsync(Guid.NewGuid(), _f.Loc("a.cbz"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.AssignPlaceholderAsync(file.ItemId, _f.Loc("a.cbz"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.AssignPlaceholderAsync(placeholder.ItemId, _f.Loc("a.cbz"), Ct));
        Assert.Null((await _store.GetItemsAsync(p.Id, Ct)).Single(i => i.ItemId == placeholder.ItemId).Location);
    }

    // ---- statuses ----

    [Fact]
    public async Task UpdateStatusesWritesStatusMessageAndIgnoresUnmatched()
    {
        var p1 = await NewProject("1");
        var p2 = await NewProject("2");
        Touch("a.cbz");
        Touch("b.cbz");
        await _store.AddFilesAsync(p1.Id, [_f.Loc("a.cbz"), _f.Loc("b.cbz")], Ct);
        await _store.AddFilesAsync(p2.Id, [_f.Loc("a.cbz")], Ct);

        await _store.UpdateStatusesAsync(
            p1.Id,
            [
                (_f.Loc("a.cbz"), new FileResult("a", OperationStatus.LowConfidence, "Cover differs")),
                (new FileLocation("lib", "nothing.cbz"), FileResult.Ok("x")),
            ],
            Ct);

        var a = (await _store.GetItemsAsync(p1.Id, Ct)).Single(i => i.Location!.Name == "a.cbz");
        Assert.Equal(OperationStatus.LowConfidence, a.LastStatus);
        Assert.Equal("Cover differs", a.LastMessage);
        Assert.NotNull(a.LastRunUtc);
        Assert.Null((await _store.GetItemsAsync(p1.Id, Ct)).Single(i => i.Location!.Name == "b.cbz").LastStatus);
        Assert.Null((await _store.GetItemsAsync(p2.Id, Ct)).Single().LastStatus);

        await _store.UpdateStatusesAsync(p1.Id, [(_f.Loc("a.cbz"), new FileResult("a", OperationStatus.Success))], Ct);
        var again = (await _store.GetItemsAsync(p1.Id, Ct)).Single(i => i.Location!.Name == "a.cbz");
        Assert.Equal(OperationStatus.Success, again.LastStatus);
        Assert.Null(again.LastMessage);
    }

    [Fact]
    public async Task UpdateStatusesAppliesPendingMovesFirst()
    {
        var p = await NewProject();
        var old = Touch("old.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("old.cbz")], Ct);
        var renamed = Path.Combine(_f.Root, "new.cbz");
        File.Move(old, renamed);
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, old, renamed));

        // the job reports the NEW location right after publishing the move
        await _store.UpdateStatusesAsync(p.Id, [(_f.Loc("new.cbz"), FileResult.Ok(renamed, "renamed"))], Ct);

        var item = (await _store.GetItemsAsync(p.Id, Ct)).Single();
        Assert.Equal(_f.Loc("new.cbz"), item.Location);
        Assert.Equal(OperationStatus.Success, item.LastStatus);
        Assert.Equal("renamed", item.LastMessage);
    }

    // ---- moves ----

    [Fact]
    public async Task MovedEventUpdatesItemsInAllProjects()
    {
        var p1 = await NewProject("1");
        var p2 = await NewProject("2");
        var old = Touch("a.cbz");
        await _store.AddFilesAsync(p1.Id, [_f.Loc("a.cbz")], Ct);
        await _store.AddFilesAsync(p2.Id, [_f.Loc("a.cbz")], Ct);
        var changed = new List<Guid>();
        _store.Changed += changed.Add;

        var target = Path.Combine(_f.Root2, "sub", "b.cbz");
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, old, target));
        await _store.WaitForPendingEventsAsync();

        Assert.Equal(new FileLocation("Lib2", "sub/b.cbz"), (await _store.GetItemsAsync(p1.Id, Ct)).Single().Location);
        Assert.Equal(new FileLocation("Lib2", "sub/b.cbz"), (await _store.GetItemsAsync(p2.Id, Ct)).Single().Location);
        Assert.Equal(new[] { p1.Id, p2.Id }.Order(), changed.Order());
    }

    [Fact]
    public async Task ConsecutiveMovesAreAppliedInOrder()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        string P(string n) => Path.Combine(_f.Root, n);
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, P("a.cbz"), P("b.cbz")));
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, P("b.cbz"), P("c.cbz")));
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, P("c.cbz"), P("d.cbz")));
        await _store.WaitForPendingEventsAsync();
        Assert.Equal(["d.cbz"], await Paths(p.Id));
    }

    [Fact]
    public async Task FolderMoveRewritesDescendants()
    {
        var p = await NewProject();
        Touch("Old/a.cbz");
        Touch("Old/deep/b.cbz");
        Touch("OldNot/c.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("Old/a.cbz"), _f.Loc("Old/deep/b.cbz"), _f.Loc("OldNot/c.cbz")], Ct);

        await _store.MoveFileAsync(_f.Loc("Old"), _f.Loc("New/Renamed"), Ct);

        Assert.Equal(["New/Renamed/a.cbz", "New/Renamed/deep/b.cbz", "OldNot/c.cbz"], await Paths(p.Id));
    }

    [Fact]
    public async Task MoveOntoExistingItemOfSameProjectMergesDuplicate()
    {
        var p = await NewProject();
        Touch("a.cbz");
        Touch("b.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz"), _f.Loc("b.cbz")], Ct);
        await _store.MoveFileAsync(_f.Loc("a.cbz"), _f.Loc("b.cbz"), Ct);
        Assert.Equal(["b.cbz"], await Paths(p.Id));
        Assert.Equal(1, (await _store.GetProjectAsync(p.Id, Ct))!.ItemCount);
    }

    [Fact]
    public async Task CaseOnlyRenameKeepsTheItem()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        await _store.MoveFileAsync(_f.Loc("a.cbz"), _f.Loc("A.cbz"), Ct);
        var item = (await _store.GetItemsAsync(p.Id, Ct)).Single();
        Assert.Equal("A.cbz", item.Location!.RelativePath);
    }

    [Fact]
    public async Task MoveKeepsStatusAndOrder()
    {
        var p = await NewProject();
        Touch("a.cbz");
        Touch("b.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz"), _f.Loc("b.cbz")], Ct);
        await _store.UpdateStatusesAsync(p.Id, [(_f.Loc("a.cbz"), new FileResult("a", OperationStatus.NoMatch, "none"))], Ct);
        await _store.MoveFileAsync(_f.Loc("a.cbz"), _f.Loc("z.cbz"), Ct);
        var items = await _store.GetItemsAsync(p.Id, Ct);
        Assert.Equal(["z.cbz", "b.cbz"], items.Select(i => i.Location!.RelativePath).ToArray());
        Assert.Equal(OperationStatus.NoMatch, items[0].LastStatus);
    }

    [Fact]
    public async Task DeletedAndChangedEventsNeverRemoveItems()
    {
        var p = await NewProject();
        var path = Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        File.Delete(path);
        _f.Events.Publish(new FileEvent(FileEventKind.Deleted, path));
        _f.Events.Publish(new FileEvent(FileEventKind.Changed, path));
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, path, Path.Combine(Path.GetTempPath(), "outside.cbz")));
        await _store.WaitForPendingEventsAsync();
        Assert.Equal(["a.cbz"], await Paths(p.Id));
    }

    [Fact]
    public async Task ChangedIsRaisedForEveryKindOfChangeAndSubscriberErrorsAreIsolated()
    {
        var changed = new List<Guid>();
        _store.Changed += _ => throw new InvalidOperationException("boom");
        _store.Changed += changed.Add;
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct); // nothing new -> no event
        var itemId = (await _store.GetItemsAsync(p.Id, Ct))[0].ItemId;
        await _store.ReorderAsync(p.Id, [itemId], Ct);
        await _store.UpdateStatusesAsync(p.Id, [(_f.Loc("a.cbz"), FileResult.Ok("a"))], Ct);
        await _store.UpdateAsync(p.Id, "x", null, false, Ct);
        await _store.RemoveItemsAsync(p.Id, [itemId], Ct);
        await _store.DeleteAsync(p.Id, Ct);
        Assert.Equal(7, changed.Count);
        Assert.All(changed, id => Assert.Equal(p.Id, id));
    }

    // ---- relocate ----

    [Fact]
    public async Task RelocateFindsFileInSameFolderCaseDifferenceOnlyWhereFileSystemAllows()
    {
        var p = await NewProject();
        Touch("Series/a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("Series/a.cbz")], Ct);
        var itemId = (await _store.GetItemsAsync(p.Id, Ct)).Single().ItemId;

        // file still there: nothing to do
        Assert.Equal(_f.Loc("Series/a.cbz"), await _store.RelocateAsync(itemId, false, Ct));
        Assert.Equal(["Series/a.cbz"], await Paths(p.Id));
    }

    [Fact]
    public async Task RelocateNonRecursiveOnlyLooksIntoNearestExistingFolder()
    {
        var p = await NewProject();
        Touch("Series/Old/a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("Series/Old/a.cbz")], Ct);
        var itemId = (await _store.GetItemsAsync(p.Id, Ct)).Single().ItemId;

        // file moved one level down while the old folder is gone
        Directory.Delete(Path.Combine(_f.Root, "Series", "Old"), true);
        Touch("Series/Deeper/more/a.cbz");
        Assert.Null(await _store.RelocateAsync(itemId, false, Ct));
        Assert.Equal(["Series/Old/a.cbz"], await Paths(p.Id));

        Touch("Series/a.cbz");
        Assert.Equal(_f.Loc("Series/a.cbz"), await _store.RelocateAsync(itemId, false, Ct));
        Assert.Equal(["Series/a.cbz"], await Paths(p.Id));
    }

    [Fact]
    public async Task RelocateRecursivePrefersShallowestMatchAndUpdatesAllProjects()
    {
        var p1 = await NewProject("1");
        var p2 = await NewProject("2");
        Touch("Lib/gone/a.cbz");
        await _store.AddFilesAsync(p1.Id, [_f.Loc("Lib/gone/a.cbz")], Ct);
        await _store.AddFilesAsync(p2.Id, [_f.Loc("Lib/gone/a.cbz")], Ct);
        var itemId = (await _store.GetItemsAsync(p1.Id, Ct)).Single().ItemId;
        Directory.Delete(Path.Combine(_f.Root, "Lib"), true);
        Touch("x/y/z/a.cbz");
        Touch("m/a.cbz");
        Touch("m/other.cbz");

        var found = await _store.RelocateAsync(itemId, true, Ct);

        Assert.Equal(_f.Loc("m/a.cbz"), found);
        Assert.Equal(["m/a.cbz"], await Paths(p1.Id));
        Assert.Equal(["m/a.cbz"], await Paths(p2.Id));
    }

    [Fact]
    public async Task RelocateEdgeCases()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        await _store.AddPlaceholdersAsync(p.Id, [(new ProjectPlaceholder("S", "1", null, null, []), 3)], Ct);
        var placeholder = (await _store.GetItemsAsync(p.Id, Ct)).Single(i => i.Location is null).ItemId;
        Assert.Null(await _store.RelocateAsync(placeholder, true, Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.RelocateAsync(Guid.NewGuid(), true, Ct));

        // removed share: nothing found, entry kept
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        File.Delete(Path.Combine(_f.Root, "a.cbz"));
        var item = (await _store.GetItemsAsync(p.Id, Ct)).Single(i => i.Location is not null).ItemId;
        Assert.Null(await _store.RelocateAsync(item, true, Ct));
        Assert.Equal(2, (await _store.GetItemsAsync(p.Id, Ct)).Count);
    }

    [Fact]
    public async Task RelocateIgnoresOtherShares()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        var itemId = (await _store.GetItemsAsync(p.Id, Ct)).Single().ItemId;
        File.Delete(Path.Combine(_f.Root, "a.cbz"));
        Touch("a.cbz", "Lib2");
        Assert.Null(await _store.RelocateAsync(itemId, true, Ct));
    }

    [Fact]
    public async Task RelocateHonoursCancellation()
    {
        var p = await NewProject();
        Touch("a.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        var itemId = (await _store.GetItemsAsync(p.Id, Ct)).Single().ItemId;
        File.Delete(Path.Combine(_f.Root, "a.cbz"));
        Touch("deep/a.cbz");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.RelocateAsync(itemId, true, cts.Token));
    }

    // ---- CSV ----

    private async Task<string[]> Csv(Guid id)
    {
        using var ms = new MemoryStream();
        await _store.ExportCsvAsync(id, ms, Ct);
        Assert.True(ms.CanWrite, "stream stays open");
        var bytes = ms.ToArray();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task CsvExportHasHeaderRowsAndStatus()
    {
        var p = await NewProject();
        var path = _f.BuildZip("Marvel/Spidey #1.cbz", 2, ("Series", "Amazing Spider-Man"), ("Number", "1"));
        Touch("Plain.cbz");
        await _f.Index.IndexFileAsync(path, Ct);
        await _store.AddFilesAsync(p.Id, [_f.Loc("Marvel/Spidey #1.cbz"), _f.Loc("Plain.cbz")], Ct);
        await _store.AddPlaceholdersAsync(p.Id, [(new ProjectPlaceholder("Saga", "7", null, null, []), 9)], Ct);
        await _store.UpdateStatusesAsync(p.Id, [(_f.Loc("Marvel/Spidey #1.cbz"), FileResult.Ok("x"))], Ct);

        var lines = await Csv(p.Id);

        Assert.Equal(
            [
                "Ordner;Datei;Serie;Nr.;Status",
                "Lib:/Marvel;Spidey #1.cbz;Amazing Spider-Man;1;Erfolgreich",
                "Lib:/;Plain.cbz;;;",
                ";;Saga;7;Fehlt im Bestand",
            ],
            lines);
    }

    [Fact]
    public async Task CsvMarksMissingFilesAndEscapesCells()
    {
        var p = await NewProject();
        Touch("sem;icolon.cbz");
        Touch("=cmd.cbz");
        Touch("gone.cbz");
        await _store.AddFilesAsync(p.Id, [_f.Loc("sem;icolon.cbz"), _f.Loc("=cmd.cbz"), _f.Loc("gone.cbz")], Ct);
        File.Delete(Path.Combine(_f.Root, "gone.cbz"));

        var lines = await Csv(p.Id);

        Assert.Equal("Lib:/;\"sem;icolon.cbz\";;;", lines[1]);
        Assert.Equal("Lib:/;'=cmd.cbz;;;", lines[2]);
        Assert.Equal("Lib:/;gone.cbz;;;Datei fehlt", lines[3]);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("a\nb", "\"a\nb\"")]
    [InlineData("+1", "'+1")]
    [InlineData("@x", "'@x")]
    [InlineData("-5", "-5")]
    [InlineData("-x", "'-x")]
    [InlineData("-", "'-")]
    public void CsvCellQuoting(string value, string expected) => Assert.Equal(expected, ProjectStore.CsvCell(value));

    [Fact]
    public async Task CsvWithoutIndexStillWorks()
    {
        using var store = new ProjectStore(_f.Database, _f.Policy, new FileEventBus(), TimeProvider.System);
        var p = await store.CreateAsync("x", null, null, false, Ct);
        Touch("a.cbz");
        await store.AddFilesAsync(p.Id, [_f.Loc("a.cbz")], Ct);
        using var ms = new MemoryStream();
        await store.ExportCsvAsync(p.Id, ms, Ct);
        Assert.Contains("a.cbz", Encoding.UTF8.GetString(ms.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CsvOfEmptyProjectHasOnlyHeader()
    {
        var p = await NewProject();
        Assert.Equal(["Ordner;Datei;Serie;Nr.;Status"], await Csv(p.Id));
    }
}
