using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

public sealed class FolderFileSetTests : IDisposable
{
    private readonly TempRoot _root = new();
    private readonly FakeIndex _index = new();
    private readonly FakeQueue _queue = new();
    private readonly FileEventBus _bus = new();
    private readonly List<FolderFileSet> _sets = [];

    public void Dispose()
    {
        foreach (var s in _sets)
        {
            s.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        _root.Dispose();
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private FolderFileSet Create(FileLocation? folder = null, bool recursive = false, bool includeAll = false, bool watch = false, ISettingsStore? settings = null)
    {
        var set = new FolderFileSet(folder ?? _root.Root, recursive, includeAll, _root.Browser, _index, _queue, _bus, settings)
        {
            WatchFileSystem = watch,
            Debounce = TimeSpan.FromMilliseconds(50),
        };
        _sets.Add(set);
        return set;
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("condition not met");
            }

            await Task.Delay(20, Ct);
        }
    }

    private static IndexEntry IndexRow(FileEntry file, ArchiveFormat format = ArchiveFormat.Zip, string? series = "Batman", bool tags = true, string? readError = null, FileVersion? version = null) => new()
    {
        Location = file.Location!,
        Version = version ?? file.Version!,
        Format = format,
        Series = series,
        HasTags = tags,
        ReadError = readError,
        Capabilities = new ArchiveCapabilities(true, true, false, true, null, null),
    };

    [Fact]
    public async Task LoadListsFilesAndFoldersEvenWhenAllIndexBackendsAreStubs()
    {
        _root.Touch("Batman 10.cbz");
        _root.Touch("Batman 2.cbz");
        _root.Dir("Sub");
        var set = Create();
        var changed = 0;
        set.Changed += () => changed++;

        await set.LoadAsync(Ct);

        Assert.Equal(["Batman 2.cbz", "Batman 10.cbz"], set.Entries.Select(e => e.Name));
        Assert.Equal(["Sub"], set.Subfolders.Select(s => s.Name));
        Assert.False(set.IsLoading);
        Assert.Null(set.Error);
        Assert.True(changed >= 2); // loading flag + result
        Assert.All(set.Entries, e => Assert.Equal(FileEntryState.Listed, e.State));
        Assert.Equal(4, set.Entries[0].Version!.Length);

        // stubs: RequestVisible must not throw either (and stops asking once it knows the backend is a stub)
        set.RequestVisible(set.Entries);
        set.RequestVisible(set.Entries);
    }


    [Fact]
    public async Task LoadPrunesTheIndexRowsOfTheScannedFolderInTheBackground()
    {
        _root.Touch("a.cbz");
        _root.Dir("Sub");
        var set = Create(recursive: false);

        await set.LoadAsync(Ct);

        await WaitFor(() => !_index.Pruned.IsEmpty);
        var (scope, recursive) = Assert.Single(_index.Pruned);
        Assert.Equal(_root.Root, scope);
        Assert.False(recursive);
    }

    [Fact]
    public async Task LoadDoesNotPruneWhenTheFolderCouldNotBeListed()
    {
        var set = Create(new FileLocation(_root.Root.RootName, "does-not-exist"));

        await set.LoadAsync(Ct);
        await Task.Delay(100, Ct);

        Assert.NotNull(set.Error);
        Assert.True(_index.Pruned.IsEmpty);
    }

    [Fact]
    public async Task CachedIndexRowsFillTheColumnsAndTheRestIsRequestedWithNormalPriority()
    {
        _root.Touch("a.cbz");
        _root.Touch("b.cbz");
        _queue.Stub = false;
        _index.OnGet = files =>
        {
            var first = files.First(f => f.Location.RelativePath == "a.cbz");
            var row = new IndexEntry { Location = first.Location, Version = first.Version, Format = ArchiveFormat.Rar, ExtensionMismatch = true, HasTags = true, Series = "X-Men" };
            return new Dictionary<FileLocation, IndexEntry> { [first.Location] = row };
        };
        var set = Create();

        await set.LoadAsync(Ct);

        var a = set.Entries.Single(e => e.Name == "a.cbz");
        Assert.Equal(FileEntryState.Indexed, a.State);
        Assert.Equal("X-Men", a.Index!.Series);
        Assert.True(a.Index.ExtensionMismatch);
        Assert.Equal(2, _index.Asked.Single().Count);
        var b = set.Entries.Single(e => e.Name == "b.cbz");
        Assert.Null(b.Index);
        var request = Assert.Single(_queue.Requests);
        Assert.Equal(IndexPriority.Normal, request.Priority);
        Assert.Equal([b.FullPath], request.Paths);
    }

    [Fact]
    public async Task IndexedEventUpdatesTheRowProgressively()
    {
        _root.Touch("a.cbz");
        var set = Create();
        await set.LoadAsync(Ct);
        var file = set.Entries.Single();

        _queue.Raise(IndexRow(file, series: "Hulk"));

        await WaitFor(() => set.Entries.Single().Index is not null);
        Assert.Equal("Hulk", set.Entries.Single().Index!.Series);
        Assert.Equal(FileEntryState.Indexed, set.Entries.Single().State);
        Assert.NotNull(set.Entries.Single().Capabilities);
    }

    [Fact]
    public async Task IndexRowForAnOldFileVersionOrAnotherFileIsIgnored()
    {
        _root.Touch("a.cbz");
        var set = Create();
        await set.LoadAsync(Ct);
        var file = set.Entries.Single();

        var stale = new FileVersion(file.Version!.Length + 100, file.Version.LastWriteUtc);
        _queue.Raise(IndexRow(file, version: stale));
        _queue.Raise(IndexRow(file with { Name = "other.cbz", Location = new FileLocation("Test", "other.cbz") }));

        await Task.Delay(300, Ct);
        Assert.Null(set.Entries.Single().Index);
    }

    [Fact]
    public async Task ReadErrorOfTheIndexBecomesTheErrorState()
    {
        _root.Touch("a.cbz");
        var set = Create();
        await set.LoadAsync(Ct);

        _queue.Raise(IndexRow(set.Entries.Single(), ArchiveFormat.Unknown, readError: "corrupt"));

        await WaitFor(() => set.Entries.Single().State == FileEntryState.Error);
        Assert.Equal("corrupt", set.Entries.Single().Error);
    }

    [Fact]
    public async Task FailingIndexLookupDoesNotBreakTheList()
    {
        _root.Touch("a.cbz");
        _index.GetException = new InvalidOperationException("db locked");
        var set = Create();

        await set.LoadAsync(Ct);

        Assert.Single(set.Entries);
        Assert.Null(set.Error);
    }

    [Fact]
    public async Task VanishedFilesDisappearOnReload()
    {
        // #187/#19: a file moved or renamed outside the app must not break the list
        var path = _root.Touch("a.cbz");
        _root.Touch("b.cbz");
        var set = Create();
        await set.LoadAsync(Ct);
        Assert.Equal(2, set.Entries.Count);

        File.Delete(path);
        await set.LoadAsync(Ct);

        Assert.Equal(["b.cbz"], set.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task ReloadKeepsIndexDataOfUnchangedFilesButNotOfChangedOnes()
    {
        var a = _root.Touch("a.cbz");
        _root.Touch("b.cbz");
        var set = Create();
        await set.LoadAsync(Ct);
        foreach (var e in set.Entries)
        {
            _queue.Raise(IndexRow(e));
        }

        await WaitFor(() => set.Entries.All(e => e.Index is not null));

        File.WriteAllBytes(a, new byte[999]);
        await set.LoadAsync(Ct);

        Assert.Null(set.Entries.Single(e => e.Name == "a.cbz").Index);
        Assert.NotNull(set.Entries.Single(e => e.Name == "b.cbz").Index);
    }

    [Fact]
    public async Task WatcherRefreshesTheListAfterTheDebounce()
    {
        _root.Touch("a.cbz");
        var set = Create(watch: true);
        await set.LoadAsync(Ct);

        _root.Touch("new.cbz");

        await WaitFor(() => set.Entries.Any(e => e.Name == "new.cbz"));
    }

    [Fact]
    public async Task BusEventsBelowTheFolderRefreshButOtherPathsDoNot()
    {
        var set = Create();
        await set.LoadAsync(Ct);
        var created = _root.Touch("later.cbz");

        _bus.Publish(new FileEvent(FileEventKind.Created, Path.Combine(Path.GetTempPath(), "somewhere-else", "x.cbz")));
        await Task.Delay(300, Ct);
        Assert.Empty(set.Entries);

        _bus.Publish(new FileEvent(FileEventKind.Created, created));
        await WaitFor(() => set.Entries.Count == 1);
    }

    [Fact]
    public async Task MovedEventWithNewPathInsideTheFolderRefreshes()
    {
        var set = Create();
        await set.LoadAsync(Ct);
        var moved = _root.Touch("moved.cbz");

        _bus.Publish(new FileEvent(FileEventKind.Moved, Path.Combine(Path.GetTempPath(), "elsewhere", "moved.cbz"), moved));

        await WaitFor(() => set.Entries.Count == 1);
    }

    [Fact]
    public async Task RecursiveSetFlattensAndFlagsTruncation()
    {
        _root.Touch("a.cbz");
        _root.Touch("Sub/b.cbz");
        _root.Touch("Sub/Deeper/c.cbz");
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings { Explorer = new ExplorerSettings { RecursiveMaxResults = 2, RecursiveMaxDepth = 5 } });
        var set = Create(recursive: true, settings: settings);

        await set.LoadAsync(Ct);

        Assert.Equal(2, set.Entries.Count);
        Assert.True(set.IsTruncated);
        Assert.Empty(set.Subfolders);

        var all = Create(recursive: true);
        await all.LoadAsync(Ct);
        Assert.Equal(["a.cbz", "Sub/b.cbz", "Sub/Deeper/c.cbz"], all.Entries.Select(e => e.Location!.RelativePath));
        Assert.False(all.IsTruncated);
    }

    [Fact]
    public async Task IncludeAllFilesListsOthersButNeverIndexesThem()
    {
        _root.Touch("a.cbz");
        _root.Touch("notes.txt");
        _queue.Stub = false;
        _index.OnGet = _ => new Dictionary<FileLocation, IndexEntry>();
        var set = Create(includeAll: true);

        await set.LoadAsync(Ct);

        Assert.Equal(["a.cbz", "notes.txt"], set.Entries.Select(e => e.Name));
        Assert.Equal(["a.cbz"], _index.Asked.Single().Select(f => f.Location.RelativePath));
        set.RequestVisible(set.Entries);
        Assert.All(_queue.Requests, r => Assert.DoesNotContain(r.Paths, p => p.EndsWith("notes.txt")));
    }

    [Fact]
    public async Task FolderComicsAppearAsEntries()
    {
        _root.Touch("Scan/1.jpg");
        var set = Create();

        await set.LoadAsync(Ct);

        var entry = Assert.Single(set.Entries);
        Assert.True(entry.IsFolderComic);
        Assert.Equal(["Scan"], set.Subfolders.Select(s => s.Name));
    }

    [Fact]
    public async Task ListingErrorsAreReportedNotThrown()
    {
        var set = Create(new FileLocation("Test", "missing"));
        await set.LoadAsync(Ct);
        Assert.Equal("Folder not found", set.Error);
        Assert.Empty(set.Entries);

        var denied = Create(new FileLocation("Test", "../x"));
        await denied.LoadAsync(Ct);
        Assert.StartsWith("Access denied", denied.Error);

        var unknown = Create(new FileLocation("Nope", ""));
        await unknown.LoadAsync(Ct);
        Assert.Contains("unknown root", unknown.Error);
    }

    [Fact]
    public async Task ErrorClearsWhenTheFolderComesBack()
    {
        var set = Create(new FileLocation("Test", "later"));
        await set.LoadAsync(Ct);
        Assert.NotNull(set.Error);

        _root.Touch("later/a.cbz");
        await set.LoadAsync(Ct);

        Assert.Null(set.Error);
        Assert.Single(set.Entries);
    }

    [Fact]
    public async Task RequestVisibleAsksForUnindexedRowsWithVisiblePriority()
    {
        _root.Touch("a.cbz");
        _root.Touch("b.cbz");
        _queue.Stub = false;
        _index.OnGet = _ => new Dictionary<FileLocation, IndexEntry>();
        var set = Create();
        await set.LoadAsync(Ct);
        _queue.Requests.Clear();

        var indexed = set.Entries[0] with { Index = IndexRow(set.Entries[0]) };
        set.RequestVisible([indexed, set.Entries[1]]);

        var request = Assert.Single(_queue.Requests);
        Assert.Equal(IndexPriority.Visible, request.Priority);
        Assert.Equal([set.Entries[1].FullPath], request.Paths);
    }

    [Fact]
    public async Task LeavingTheFolderCancelsTheIndexingScope()
    {
        _root.Touch("a.cbz");
        _queue.Stub = false;
        _index.OnGet = _ => new Dictionary<FileLocation, IndexEntry>();
        var set = Create();
        await set.LoadAsync(Ct);
        var scope = _queue.Requests.Single().Scope;
        Assert.False(scope.IsCancellationRequested);

        await set.DisposeAsync();

        Assert.True(scope.IsCancellationRequested);
    }

    [Fact]
    public async Task DisposedSetIgnoresFileSystemAndBusEventsAndUnsubscribes()
    {
        _root.Touch("a.cbz");
        var set = Create(watch: true);
        await set.LoadAsync(Ct);
        var changes = 0;
        set.Changed += () => Interlocked.Increment(ref changes);
        Assert.Equal(1, _queue.Subscribers);
        await set.DisposeAsync();
        Assert.Equal(0, _queue.Subscribers);

        _root.Touch("b.cbz");
        _bus.Publish(new FileEvent(FileEventKind.Created, Path.Combine(_root.Path, "b.cbz")));
        _queue.Raise(IndexRow(set.Entries.Single()));
        await Task.Delay(300, Ct);

        Assert.Equal(0, changes);
        Assert.Single(set.Entries);
        await set.DisposeAsync(); // idempotent
    }

    [Fact]
    public async Task NewerLoadSupersedesAnOlderOne()
    {
        _root.Touch("a.cbz");
        var set = Create();
        var first = set.LoadAsync(Ct);
        var second = set.LoadAsync(Ct);

        await Task.WhenAll(first, second);

        Assert.Single(set.Entries);
        Assert.False(set.IsLoading);
    }

    [Fact]
    public void TitleIsTheBreadcrumbText()
    {
        var set = Create(new FileLocation("Test", "Marvel/X-Men"));
        Assert.Equal("Test › Marvel › X-Men", set.Title);
        Assert.Equal(FileSetKind.Folder, set.Kind);
        Assert.Null(set.ProjectId);
    }

    [Fact]
    public async Task FactoryCreatesFolderSetsThroughDependencyInjection()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IFileBrowserService>(_root.Browser);
        services.AddSingleton<IMetadataIndex>(_index);
        services.AddSingleton<IIndexingQueue>(_queue);
        services.AddSingleton<IFileEventBus>(_bus);
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();

        var set = new FileSetFactory(provider).CreateFolderSet(_root.Root, true, true);

        var folder = Assert.IsType<FolderFileSet>(set);
        Assert.True(folder.Recursive);
        Assert.True(folder.IncludeAllFiles);
        await set.DisposeAsync();
    }

    [Fact]
    public async Task HiddenEntriesDisappearFromTheListAndStayGoneAfterAReload()
    {
        _root.Touch("a.cbz");
        _root.Touch("b.cbz");
        var set = Create();
        await set.LoadAsync(Ct);
        var changed = 0;
        set.Changed += () => changed++;

        set.HideEntries([set.Entries.Single(e => e.Name == "a.cbz").Location!]);

        Assert.Equal(["b.cbz"], set.Entries.Select(e => e.Name));
        Assert.True(changed > 0);
        await set.LoadAsync(Ct);
        Assert.Equal(["b.cbz"], set.Entries.Select(e => e.Name));
        Assert.True(File.Exists(Path.Combine(_root.Path, "a.cbz"))); // nothing is deleted
    }
}
