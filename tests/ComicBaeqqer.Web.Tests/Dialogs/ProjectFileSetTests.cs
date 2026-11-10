#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Services;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class ProjectFileSetTests : IDisposable
{
    private readonly ProjectTestEnv _env = new();
    private readonly List<ProjectFileSet> _sets = [];

    public void Dispose()
    {
        foreach (var set in _sets)
        {
            set.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        _env.Dispose();
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private ProjectFileSet Create()
    {
        var set = _env.CreateSet();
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

            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task LoadBuildsOneEntryPerItemWithExistenceCheck()
    {
        var existing = _env.Touch("Comics", "Marvel/X-Men 001.cbz", 10);
        var missing = new FileLocation("Comics", "Marvel/gone.cbz");
        var otherRoot = _env.Touch("Archiv", "Scans/b.cbz");
        var removedShare = new FileLocation("Weg", "x/c.cbz");
        var placeholder = new ProjectPlaceholder("Secret Wars", "3", null, "2015", []);
        _env.Setup([
            _env.Item(existing, 0, OperationStatus.Success, "ok"),
            _env.Item(missing, 1),
            _env.Item(otherRoot, 2),
            _env.Item(removedShare, 3),
            _env.Item(null, 4, placeholder: placeholder),
        ]);
        var set = Create();

        await set.LoadAsync(Ct);

        Assert.Equal("X-Men Crossover", set.Title);
        Assert.Equal(_env.ProjectId, set.ProjectId);
        Assert.Equal(FileSetKind.Project, set.Kind);
        Assert.Equal(5, set.Entries.Count);
        var e = set.Entries;
        Assert.Equal(FileEntryState.Listed, e[0].State);
        Assert.Equal(10, e[0].Version!.Length);
        Assert.Equal(OperationStatus.Success, e[0].LastStatus);
        Assert.Equal("ok", e[0].LastMessage);
        Assert.Equal("X-Men 001.cbz", e[0].Name);
        Assert.NotNull(e[0].FullPath);
        Assert.Equal(FileEntryState.Missing, e[1].State);
        Assert.Equal(FileEntryState.Listed, e[2].State);
        Assert.Equal(FileEntryState.RootUnavailable, e[3].State);
        Assert.Equal(FileEntryState.Placeholder, e[4].State);
        Assert.Equal("Secret Wars #3", e[4].Name);
        Assert.All(e, x => Assert.NotNull(x.ProjectItem));
        Assert.Equal(2, set.MissingCount);
        Assert.Equal(2, set.ProblemCount);
        Assert.False(set.IsLoading);
    }

    [Fact]
    public async Task UnknownProjectIsReportedNotThrown()
    {
        _env.Store.GetProjectAsync(_env.ProjectId, Arg.Any<CancellationToken>()).Returns((Project?)null);
        var set = Create();

        await set.LoadAsync(Ct);

        Assert.True(set.NotFound);
        Assert.Empty(set.Entries);
        Assert.Null(set.Error);
    }

    [Fact]
    public async Task StoreFailureBecomesAnErrorText()
    {
        _env.Store.GetProjectAsync(_env.ProjectId, Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("db locked"));
        var set = Create();

        await set.LoadAsync(Ct);

        Assert.Contains("db locked", set.Error);
        Assert.False(set.IsLoading);
    }

    [Fact]
    public async Task CachedIndexRowsFillTheColumns()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        _env.Index.GetAsync(Arg.Any<IReadOnlyCollection<(FileLocation, FileVersion)>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<FileLocation, IndexEntry>(FileLocation.Comparer) { [file] = _env.IndexRow(file, "X-Men", "1") });
        var set = Create();

        await set.LoadAsync(Ct);

        Assert.Equal(FileEntryState.Indexed, set.Entries[0].State);
        Assert.Equal("X-Men", set.Entries[0].Index!.Series);
        _env.Queue.DidNotReceiveWithAnyArgs().Request(default!, default, default);
    }

    [Fact]
    public async Task RowsWithoutCachedIndexAreQueuedAndFilledWhenIndexed()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        var raised = 0;
        set.Changed += () => raised++;

        await set.LoadAsync(Ct);
        _env.Queue.Received(1).Request(Arg.Is<IEnumerable<string>>(p => p.Count() == 1), IndexPriority.Normal, Arg.Any<CancellationToken>());
        var before = raised;
        _env.Queue.Indexed += Raise.Event<Action<IndexEntry>>(_env.IndexRow(file, "Batman", "7"));

        Assert.Equal("Batman", set.Entries[0].Index!.Series);
        Assert.True(raised > before);
    }

    [Fact]
    public async Task StaleIndexRowOfAChangedFileIsIgnored()
    {
        var file = _env.Touch("Comics", "a.cbz", 4);
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        await set.LoadAsync(Ct);

        var stale = _env.IndexRow(file, "Old", "1") with { Version = new FileVersion(999, DateTime.UtcNow.AddDays(-5)) };
        _env.Queue.Indexed += Raise.Event<Action<IndexEntry>>(stale);

        Assert.Null(set.Entries[0].Index);
    }

    [Fact]
    public async Task IndexStubDoesNotEscape()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        _env.Index.GetAsync(Arg.Any<IReadOnlyCollection<(FileLocation, FileVersion)>>(), Arg.Any<CancellationToken>()).ThrowsAsync(new NotImplementedException());
        var set = Create();

        await set.LoadAsync(Ct);
        set.RequestVisible(set.Entries);

        Assert.Null(set.Error);
        Assert.Single(set.Entries);
        Assert.Equal(FileEntryState.Listed, set.Entries[0].State);
    }

    [Fact]
    public async Task RequestVisibleAsksForIndexRowsOfListedFilesOnly()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0), _env.Item(new FileLocation("Comics", "gone.cbz"), 1)]);
        var set = Create();
        await set.LoadAsync(Ct);
        _env.Queue.ClearReceivedCalls();

        set.RequestVisible(set.Entries);

        _env.Queue.Received(1).Request(Arg.Is<IEnumerable<string>>(p => p.Count() == 1), IndexPriority.Visible, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReloadKeepsIndexDataOfUnchangedFiles()
    {
        var file = _env.Touch("Comics", "a.cbz");
        var item = _env.Item(file, 0);
        _env.Setup([item]);
        var set = Create();
        await set.LoadAsync(Ct);
        _env.Queue.Indexed += Raise.Event<Action<IndexEntry>>(_env.IndexRow(file, "Keep", "1"));

        await set.LoadAsync(Ct);

        Assert.Equal("Keep", set.Entries[0].Index!.Series);
        Assert.Equal(FileEntryState.Indexed, set.Entries[0].State);
    }

    [Fact]
    public async Task ViewModeAndFilterArrangeEntriesWithoutIo()
    {
        var a = _env.Touch("Comics", "z/a.cbz");
        var b = _env.Touch("Archiv", "b.cbz");
        var gone = new FileLocation("Comics", "gone.cbz");
        _env.Setup([_env.Item(a, 0, OperationStatus.Success), _env.Item(b, 1, OperationStatus.NoMatch), _env.Item(gone, 2)]);
        var set = Create();
        await set.LoadAsync(Ct);
        var raised = 0;
        set.Changed += () => raised++;

        set.SetView(ProjectViewMode.ByFolder, ProjectStatusFilter.All);
        Assert.Equal(["b.cbz", "gone.cbz", "a.cbz"], set.Entries.Select(e => e.Name));
        Assert.Equal(ProjectViewMode.ByFolder, set.ViewMode);

        set.SetView(ProjectViewMode.CustomOrder, ProjectStatusFilter.Problems);
        Assert.Equal(["b.cbz", "gone.cbz"], set.Entries.Select(e => e.Name));
        Assert.Equal(3, set.AllEntries.Count);
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task ProjectChangeReloadsAfterTheDebounce()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        await set.LoadAsync(Ct);
        var other = _env.Touch("Comics", "b.cbz");
        _env.Setup([_env.Item(file, 0), _env.Item(other, 1)]);

        _env.Store.Changed += Raise.Event<Action<Guid>>(_env.ProjectId);

        await WaitFor(() => set.Entries.Count == 2);
    }

    [Fact]
    public async Task ChangesOfOtherProjectsAreIgnored()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        await set.LoadAsync(Ct);
        _env.Store.ClearReceivedCalls();

        _env.Store.Changed += Raise.Event<Action<Guid>>(Guid.NewGuid());
        await Task.Delay(150, Ct);

        await _env.Store.DidNotReceive().GetProjectAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MovedFileEventOfAProjectFileReloads()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        await set.LoadAsync(Ct);
        _env.Store.ClearReceivedCalls();

        _env.Bus.Publish(new FileEvent(FileEventKind.Moved, _env.FullPath(file), _env.FullPath(file) + ".moved"));

        await WaitFor(() => _env.Store.ReceivedCalls().Any());
    }

    [Fact]
    public async Task EventsOfUnrelatedFilesDoNotReload()
    {
        var file = _env.Touch("Comics", "a.cbz");
        var other = _env.Touch("Comics", "other.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        await set.LoadAsync(Ct);
        _env.Store.ClearReceivedCalls();

        _env.Bus.Publish(new FileEvent(FileEventKind.Changed, _env.FullPath(other)));
        await Task.Delay(150, Ct);

        Assert.Empty(_env.Store.ReceivedCalls());
    }

    [Fact]
    public async Task DisposeStopsReactingToEventsAndIsIdempotent()
    {
        var file = _env.Touch("Comics", "a.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();
        await set.LoadAsync(Ct);

        await set.DisposeAsync();
        await set.DisposeAsync();
        _env.Store.ClearReceivedCalls(); // unsubscribing is a call on the substitute
        _env.Store.Changed += Raise.Event<Action<Guid>>(_env.ProjectId);
        _env.Bus.Publish(new FileEvent(FileEventKind.Changed, _env.FullPath(file)));
        await Task.Delay(150, Ct);

        Assert.Empty(_env.Store.ReceivedCalls());
        await set.LoadAsync(Ct); // no-op after dispose
        Assert.Empty(_env.Store.ReceivedCalls());
    }

    [Fact]
    public async Task ItemOfAReadOnlyAvailableShareIsStillListed()
    {
        // projects only reference files; read-only shares are fine (writes are blocked by capabilities, not by the set)
        var file = _env.Touch("Archiv", "ro.cbz");
        _env.Setup([_env.Item(file, 0)]);
        var set = Create();

        await set.LoadAsync(Ct);

        Assert.Equal(FileEntryState.Listed, set.Entries[0].State);
    }

    [Fact]
    public async Task SubfoldersAreEmptyAndSetIsNotRecursive()
    {
        _env.Setup([]);
        var set = Create();
        await set.LoadAsync(Ct);

        Assert.Empty(set.Subfolders);
        Assert.False(set.Recursive);
        Assert.Null(set.Folder);
        Assert.False(set.IsTruncated);
    }

    [Fact]
    public async Task ProjectSetOnlyNeedsTheFileAccessPolicyForUnavailableShares()
    {
        // RootUnavailable is decided from the configured roots: a share that is configured but not available
        var env = new ProjectTestEnv(secondRoot: false);
        try
        {
            var item = env.Item(new FileLocation("Archiv", "x.cbz"), 0);
            env.Setup([item]);
            var set = env.CreateSet();
            await set.LoadAsync(Ct);
            Assert.Equal(FileEntryState.RootUnavailable, set.Entries[0].State);
            Assert.Equal("Freigabe nicht verfügbar", set.Entries[0].Error);
            await set.DisposeAsync();
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task HiddenEntriesDisappearFromTheProjectListButStayInTheProject()
    {
        var one = _env.Touch("Comics", "Marvel/a.cbz");
        var two = _env.Touch("Comics", "Marvel/b.cbz");
        _env.Setup([_env.Item(one, 0), _env.Item(two, 1)]);
        var set = Create();
        await set.LoadAsync(Ct);

        set.HideEntries([one]);

        Assert.Equal(["b.cbz"], set.Entries.Select(e => e.Name));
        await set.LoadAsync(Ct);
        Assert.Equal(["b.cbz"], set.Entries.Select(e => e.Name));
        await _env.Store.DidNotReceiveWithAnyArgs().RemoveItemsAsync(default, default!, default);
    }
}
