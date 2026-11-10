using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Project file set (module web-dialogs-projects; docs/plans/03-projektansicht.md "Projektansicht", "Fehlende Dateien").
/// Builds one <see cref="FileEntry"/> per project item: existence check (missing files get <see cref="FileEntryState.Missing"/>,
/// items of a removed share <see cref="FileEntryState.RootUnavailable"/>, placeholders <see cref="FileEntryState.Placeholder"/>),
/// index data (cached first, the rest through IIndexingQueue), last status/message of the item. <see cref="Entries"/> is the
/// arranged view (custom order, grouped by folder or flat by series/number, status filter); <see cref="AllEntries"/> is the
/// unfiltered list in store order. Follows IFileEventBus events and project store changes (debounced reload).
/// </summary>
public sealed class ProjectFileSet : IFileSet
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _disposed = new();
    private readonly ILogger? _logger;
    private readonly IDisposable _eventSubscription;
    private FileEntry[] _all = [];
    private readonly HashSet<FileLocation> _hidden = new(FileLocation.Comparer);
    private IReadOnlyList<FileEntry> _entries = [];
    private Dictionary<FileLocation, List<int>> _positions = new(FileLocation.Comparer);
    private CancellationTokenSource? _loadScope;
    private Timer? _refreshTimer;
    private int _loadVersion;
    private bool _isDisposed;
    private ProjectViewMode _mode = ProjectViewMode.CustomOrder;
    private ProjectStatusFilter _filter = ProjectStatusFilter.All;

    /// <summary>Creates the set (no I/O until <see cref="LoadAsync"/>).</summary>
    public ProjectFileSet(Guid projectId, IProjectStore projects, IFileAccessPolicy policy, IMetadataIndex index, IIndexingQueue indexing, IFileEventBus events, ILogger<ProjectFileSet>? logger = null)
    {
        ProjectId = projectId;
        Projects = projects;
        Policy = policy;
        Index = index;
        Indexing = indexing;
        Events = events;
        _logger = logger;
        Indexing.Indexed += OnIndexed;
        Projects.Changed += OnProjectsChanged;
        _eventSubscription = events.Subscribe(OnFileEvent);
    }

    /// <summary>Project store.</summary>
    public IProjectStore Projects { get; }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Metadata index.</summary>
    public IMetadataIndex Index { get; }

    /// <summary>Indexing queue.</summary>
    public IIndexingQueue Indexing { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <summary>Quiet period after events before the list is re-read (default 300 ms).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The project (null before the first load or when it does not exist anymore).</summary>
    public Project? Project { get; private set; }

    /// <summary>True when the last load did not find the project.</summary>
    public bool NotFound { get; private set; }

    /// <summary>Load error (store failure), null when fine.</summary>
    public string? Error { get; private set; }

    /// <inheritdoc />
    public FileSetKind Kind => FileSetKind.Project;

    /// <inheritdoc />
    public string Title { get; private set; } = "";

    /// <inheritdoc />
    public FileLocation? Folder => null;

    /// <inheritdoc />
    public Guid? ProjectId { get; }

    /// <inheritdoc />
    public bool Recursive => false;

    /// <inheritdoc />
    public IReadOnlyList<BrowserEntry> Subfolders => [];

    /// <inheritdoc />
    public IReadOnlyList<FileEntry> Entries => Volatile.Read(ref _entries);

    /// <summary>All entries in store (custom) order, ignoring the filter.</summary>
    public IReadOnlyList<FileEntry> AllEntries => Volatile.Read(ref _all);

    /// <inheritdoc />
    public bool IsLoading { get; private set; }

    /// <inheritdoc />
    public bool IsTruncated => false;

    /// <summary>Display order.</summary>
    public ProjectViewMode ViewMode => _mode;

    /// <summary>Status filter.</summary>
    public ProjectStatusFilter StatusFilter => _filter;

    /// <summary>Number of missing files and files of unavailable shares.</summary>
    public int MissingCount => AllEntries.Count(ProjectViewLogic.IsUnavailable);

    /// <summary>Number of entries with a problem (failed last action, missing, unreadable).</summary>
    public int ProblemCount => AllEntries.Count(ProjectViewLogic.IsProblem);

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Changes display order and filter and re-arranges the list (no I/O).</summary>
    public void SetView(ProjectViewMode mode, ProjectStatusFilter filter)
    {
        lock (_gate)
        {
            _mode = mode;
            _filter = filter;
            _entries = ProjectViewLogic.Arrange(_all, mode, filter);
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_isDisposed)
        {
            return;
        }

        var scope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        CancelQuietly(Interlocked.Exchange(ref _loadScope, scope));
        var version = Interlocked.Increment(ref _loadVersion);
        var token = scope.Token;
        IsLoading = true;
        RaiseChanged();

        try
        {
            var project = await Projects.GetProjectAsync(ProjectId!.Value, token).ConfigureAwait(false);
            if (project is null)
            {
                if (version == Volatile.Read(ref _loadVersion))
                {
                    Project = null;
                    NotFound = true;
                    Error = null;
                    Title = "";
                    Publish([]);
                }

                return;
            }

            var items = await Projects.GetItemsAsync(project.Id, token).ConfigureAwait(false);
            var previous = AllEntries;
            var entries = await Task.Run(() => BuildEntries(items, previous), token).ConfigureAwait(false);
            if (version != Volatile.Read(ref _loadVersion) || token.IsCancellationRequested)
            {
                return;
            }

            Project = project;
            NotFound = false;
            Error = null;
            Title = project.Name;
            Publish(entries);
            await ApplyIndexAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer load or the page was left
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Loading project {ProjectId} failed", ProjectId);
            if (version == Volatile.Read(ref _loadVersion))
            {
                Error = "Project could not be read: " + ex.Message;
                Publish([]);
            }
        }
        finally
        {
            if (version == Volatile.Read(ref _loadVersion))
            {
                IsLoading = false;
                RaiseChanged();
            }
        }
    }

    /// <inheritdoc />
    public void RequestVisible(IReadOnlyList<FileEntry> visibleEntries)
    {
        ArgumentNullException.ThrowIfNull(visibleEntries);
        if (_isDisposed)
        {
            return;
        }

        var paths = visibleEntries
            .Where(e => e.Index is null && e.FullPath is not null && e.State == FileEntryState.Listed)
            .Select(e => e.FullPath!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            Indexing.Request(paths, IndexPriority.Visible, ScopeToken());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogDebug(ex, "Index request for visible project rows failed");
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            return ValueTask.CompletedTask;
        }

        _isDisposed = true;
        Indexing.Indexed -= OnIndexed;
        Projects.Changed -= OnProjectsChanged;
        _eventSubscription.Dispose();
        CancelQuietly(_disposed);
        CancelQuietly(Interlocked.Exchange(ref _loadScope, null));
        lock (_gate)
        {
            _refreshTimer?.Dispose();
            _refreshTimer = null;
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Folder text of an entry for the "Ordner" column.</summary>
    public static string FolderTextOf(FileEntry entry) => ProjectViewLogic.FolderText(entry.Location);

    private FileEntry[] BuildEntries(IReadOnlyList<ProjectItem> items, IReadOnlyList<FileEntry> previous)
    {
        var byItem = new Dictionary<Guid, FileEntry>();
        foreach (var e in previous)
        {
            if (e.ProjectItem is { } pi)
            {
                byItem[pi.ItemId] = e;
            }
        }

        var result = new FileEntry[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var entry = BuildEntry(items[i]);
            // keep index data of unchanged files so a reload does not blank the columns
            if (entry.State == FileEntryState.Listed && byItem.TryGetValue(items[i].ItemId, out var old) && old.Index is not null
                && old.Version is { } ov && entry.Version is { } nv && SameVersion(ov, nv) && FileLocation.Comparer.Equals(old.Location, entry.Location))
            {
                entry = entry with { Index = old.Index, Capabilities = old.Capabilities, State = old.State, Error = old.Error };
            }

            result[i] = entry;
        }

        return result;
    }

    private FileEntry BuildEntry(ProjectItem item)
    {
        if (item.Location is not { } location)
        {
            var p = item.Placeholder;
            var name = string.Join(' ', new[] { p?.Series, p?.Number is { Length: > 0 } n ? "#" + n : null }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return new FileEntry
            {
                Name = name.Length > 0 ? name : "(Platzhalter)",
                State = FileEntryState.Placeholder,
                ProjectItem = item,
                LastStatus = item.LastStatus,
                LastMessage = item.LastMessage,
            };
        }

        var fileName = location.Name;
        var baseEntry = new FileEntry
        {
            Name = fileName,
            Location = location,
            ProjectItem = item,
            LastStatus = item.LastStatus,
            LastMessage = item.LastMessage,
        };

        var root = Policy.Roots.FirstOrDefault(r => string.Equals(r.Name, location.RootName, StringComparison.OrdinalIgnoreCase));
        if (root is null || !root.Available)
        {
            return baseEntry with { State = FileEntryState.RootUnavailable, Error = "Freigabe nicht verfügbar" };
        }

        try
        {
            var check = Policy.Resolve(location, FileAccessKind.Read);
            if (!check.Allowed || check.FullPath is null)
            {
                return baseEntry with { State = FileEntryState.Error, Error = check.DenialReason ?? "Access denied" };
            }

            var version = FileVersion.Of(check.FullPath);
            if (version is null)
            {
                return baseEntry with { State = FileEntryState.Missing, FullPath = check.FullPath, Error = "Datei fehlt" };
            }

            return baseEntry with
            {
                State = FileEntryState.Listed,
                FullPath = check.FullPath,
                Version = version,
                IsFolderComic = Directory.Exists(check.FullPath),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return baseEntry with { State = FileEntryState.Error, Error = ex.Message };
        }
    }

    /// <inheritdoc />
    public void HideEntries(IReadOnlyCollection<FileLocation> locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        lock (_gate)
        {
            _hidden.UnionWith(locations);
            _all = [.. _all.Where(e => e.Location is null || !_hidden.Contains(e.Location))];
            _entries = ProjectViewLogic.Arrange(_all, _mode, _filter);
            RebuildPositions();
        }

        RaiseChanged();
    }

    private void Publish(FileEntry[] entries)
    {
        lock (_gate)
        {
            if (_hidden.Count > 0)
            {
                entries = [.. entries.Where(e => e.Location is null || !_hidden.Contains(e.Location))];
            }

            _all = entries;
            _entries = ProjectViewLogic.Arrange(entries, _mode, _filter);
            RebuildPositions();
        }

        RaiseChanged();
    }

    private void RebuildPositions()
    {
        var map = new Dictionary<FileLocation, List<int>>(FileLocation.Comparer);
        for (var i = 0; i < _all.Length; i++)
        {
            if (_all[i].Location is { } loc)
            {
                if (!map.TryGetValue(loc, out var list))
                {
                    map[loc] = list = [];
                }

                list.Add(i);
            }
        }

        _positions = map;
    }

    private async Task ApplyIndexAsync(CancellationToken token)
    {
        var indexable = AllEntries.Where(e => e.State == FileEntryState.Listed && e.Index is null && e.Version is not null && e.Location is not null).ToList();
        if (indexable.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<FileLocation, IndexEntry> cached;
        try
        {
            var distinct = indexable.DistinctBy(e => e.Location!, FileLocation.Comparer).Select(e => (e.Location!, e.Version!)).ToList();
            cached = await Index.GetAsync(distinct, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Reading cached index rows failed");
            cached = new Dictionary<FileLocation, IndexEntry>();
        }

        ApplyIndexRows(cached.Values);
        var missing = indexable.Where(e => !cached.ContainsKey(e.Location!) && e.FullPath is not null).Select(e => e.FullPath!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0 || token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            Indexing.Request(missing, IndexPriority.Normal, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogDebug(ex, "Index request failed");
        }
    }

    private void OnIndexed(IndexEntry entry)
    {
        if (_isDisposed || !_positions.ContainsKey(entry.Location))
        {
            return;
        }

        ApplyIndexRows([entry]);
    }

    private void ApplyIndexRows(IEnumerable<IndexEntry> rows)
    {
        var changed = false;
        lock (_gate)
        {
            var copy = (FileEntry[])_all.Clone();
            foreach (var ie in rows)
            {
                if (!_positions.TryGetValue(ie.Location, out var positions))
                {
                    continue;
                }

                foreach (var pos in positions)
                {
                    var current = copy[pos];
                    if (current.State is not (FileEntryState.Listed or FileEntryState.Indexed or FileEntryState.Error) || (current.Version is { } v && !SameVersion(v, ie.Version)))
                    {
                        continue; // missing now, or a stale index row (file changed meanwhile)
                    }

                    copy[pos] = current with
                    {
                        Index = ie,
                        Capabilities = ie.Capabilities,
                        State = ie.ReadError is null ? FileEntryState.Indexed : FileEntryState.Error,
                        Error = ie.ReadError,
                    };
                    changed = true;
                }
            }

            if (changed)
            {
                _all = copy;
                _entries = ProjectViewLogic.Arrange(copy, _mode, _filter);
            }
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    private static bool SameVersion(FileVersion a, FileVersion b) =>
        a.Length == b.Length && Math.Abs((a.LastWriteUtc - b.LastWriteUtc).TotalSeconds) < 2;

    private void OnProjectsChanged(Guid projectId)
    {
        if (projectId == ProjectId || projectId == Guid.Empty)
        {
            ScheduleRefresh();
        }
    }

    private void OnFileEvent(FileEvent e)
    {
        if (_isDisposed)
        {
            return;
        }

        var locations = _positions;
        foreach (var path in new[] { e.Path, e.NewPath })
        {
            if (path is not null && Policy.ToLocation(path) is { } location && locations.ContainsKey(location))
            {
                ScheduleRefresh();
                return;
            }
        }
    }

    private void ScheduleRefresh()
    {
        if (_isDisposed)
        {
            return;
        }

        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            _refreshTimer ??= new Timer(_ => _ = RefreshQuietlyAsync(), null, Timeout.Infinite, Timeout.Infinite);
            _refreshTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task RefreshQuietlyAsync()
    {
        try
        {
            if (!_isDisposed)
            {
                await LoadAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Background refresh of the project failed");
        }
    }

    private CancellationToken ScopeToken()
    {
        try
        {
            return _loadScope?.Token ?? _disposed.Token;
        }
        catch (ObjectDisposedException)
        {
            return new CancellationToken(true);
        }
    }

    private static void CancelQuietly(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // already disposed
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "A Changed handler of the project file set failed");
        }
    }
}
