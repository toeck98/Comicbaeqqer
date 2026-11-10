using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Web.Services;

/// <summary>State of a file list row.</summary>
public enum FileEntryState
{
    /// <summary>Listed from the file system; index data not loaded yet (columns fill progressively).</summary>
    Listed,

    /// <summary>Index data available.</summary>
    Indexed,

    /// <summary>File vanished / moved outside ComicBaeqqer ("fehlt", #187, #19).</summary>
    Missing,

    /// <summary>Root of the item is not configured anymore ("Freigabe nicht verfügbar", projects).</summary>
    RootUnavailable,

    /// <summary>Project placeholder from a CBL import ("fehlt im Bestand").</summary>
    Placeholder,

    /// <summary>Could not be read (reason in <see cref="FileEntry.Error"/>).</summary>
    Error,
}

/// <summary>
/// One file of the active file set (docs/plans/02-dateiexplorer.md "FileEntry-DTO": RootName, RelativePath, Name, Format,
/// Größe, mtime, Indexdaten, Capabilities). Immutable snapshot; the file set replaces rows when data arrives.
/// </summary>
public sealed record FileEntry
{
    /// <summary>Root-relative location (null only for placeholders).</summary>
    public FileLocation? Location { get; init; }

    /// <summary>Absolute server path (server side only; never rendered).</summary>
    public string? FullPath { get; init; }

    /// <summary>Display name.</summary>
    public required string Name { get; init; }

    /// <summary>True for a folder of images shown as "Ordner-Comic".</summary>
    public bool IsFolderComic { get; init; }

    /// <summary>Row state.</summary>
    public FileEntryState State { get; init; } = FileEntryState.Listed;

    /// <summary>File version (size + mtime).</summary>
    public FileVersion? Version { get; init; }

    /// <summary>Index row (format by content, tags, series, number, year, publisher, pages ...) when available.</summary>
    public IndexEntry? Index { get; init; }

    /// <summary>Capabilities (read-only roots, 7-Zip missing, needs conversion ...) when known.</summary>
    public ArchiveCapabilities? Capabilities { get; init; }

    /// <summary>Project item (project views only).</summary>
    public ProjectItem? ProjectItem { get; init; }

    /// <summary>Status of the last action (job/save) on this file in this session or from the project item.</summary>
    public OperationStatus? LastStatus { get; init; }

    /// <summary>Message of the last action.</summary>
    public string? LastMessage { get; init; }

    /// <summary>Error text for <see cref="FileEntryState.Error"/>.</summary>
    public string? Error { get; init; }

    /// <summary>Stable key for selection/virtualisation (location text, or the project item id for placeholders).</summary>
    public string Key => Location?.ToString() ?? ProjectItem?.ItemId.ToString() ?? Name;
}

/// <summary>Kind of a file set.</summary>
public enum FileSetKind
{
    /// <summary>A folder of the explorer (optionally recursive).</summary>
    Folder,

    /// <summary>A project.</summary>
    Project,
}

/// <summary>
/// A source of files the list, the editor and all actions work on (docs/plans/02-dateiexplorer.md "Auswirkungen": explorer
/// and project behave identically). Implementations stream the base list fast (name/size/date), then request indexing
/// (IIndexingQueue, visible rows first) and update rows progressively; they follow IFileEventBus events (moves, changes)
/// and, for local folders, a debounced FileSystemWatcher. Raise <see cref="Changed"/> after updates (background threads;
/// components use InvokeAsync). Dispose stops watchers and cancels pending indexing ("Die Arbeit bricht ab, wenn der Ordner
/// verlassen wird"). Per circuit.
/// </summary>
public interface IFileSet : IAsyncDisposable
{
    /// <summary>Kind.</summary>
    FileSetKind Kind { get; }

    /// <summary>German title (folder breadcrumb text or project name).</summary>
    string Title { get; }

    /// <summary>Folder of a folder set (null for projects).</summary>
    FileLocation? Folder { get; }

    /// <summary>Project id of a project set (null for folders).</summary>
    Guid? ProjectId { get; }

    /// <summary>"Unterordner einbeziehen" (folder sets).</summary>
    bool Recursive { get; }

    /// <summary>Sub folders (folder sets, non-recursive view); empty for projects.</summary>
    IReadOnlyList<BrowserEntry> Subfolders { get; }

    /// <summary>Files in display order (folder: natural name order; project: custom order).</summary>
    IReadOnlyList<FileEntry> Entries { get; }

    /// <summary>True while the base list is loading.</summary>
    bool IsLoading { get; }

    /// <summary>Recursive listing hit the depth/result limit (shown as hint).</summary>
    bool IsTruncated { get; }

    /// <summary>Raised after any change of <see cref="Entries"/>/<see cref="Subfolders"/>.</summary>
    event Action? Changed;

    /// <summary>Loads (or reloads) the list ("Aktualisieren").</summary>
    Task LoadAsync(CancellationToken cancellationToken);

    /// <summary>Requests index data for rows that became visible (virtualisation callback).</summary>
    void RequestVisible(IReadOnlyList<FileEntry> visibleEntries);

    /// <summary>
    /// Removes the given files from the displayed list until the set is disposed ("Archive nach Erfolg aus Liste entfernen", plan 15 13);
    /// nothing is deleted. Default: no-op.
    /// </summary>
    void HideEntries(IReadOnlyCollection<FileLocation> locations)
    {
    }
}

/// <summary>Creates file sets (module web-explorer-editor for folders; ProjectFileSet is implemented by web-dialogs-projects).</summary>
public interface IFileSetFactory
{
    /// <summary>Folder set for the explorer route <c>/explorer/{root}/{**path}</c>.</summary>
    /// <param name="folder">Folder.</param>
    /// <param name="recursive">"Unterordner einbeziehen".</param>
    /// <param name="includeAllFiles">Switch "andere Dateien einblenden" (plan 02): non-comic files are listed too (State Listed, no indexing).</param>
    IFileSet CreateFolderSet(FileLocation folder, bool recursive, bool includeAllFiles = false);

    /// <summary>Project set for <c>/projekt/{id}</c>.</summary>
    IFileSet CreateProjectSet(Guid projectId);
}

/// <summary>
/// Explorer folder file set (module web-explorer-editor). Streams the base list (name/size/date) fast, then fills index data
/// progressively (cached rows first, the rest through IIndexingQueue; visible rows get priority). The list is re-read on every
/// <see cref="LoadAsync"/> (also when a folder is opened: network drives), by a debounced FileSystemWatcher and on IFileEventBus
/// events below the folder. Vanished files simply disappear from the list on the next load (#187, #19); no stub of the index,
/// indexing queue or listing ever escapes.
/// </summary>
public sealed class FolderFileSet : IFileSet
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _disposed = new();
    private readonly ConcurrentQueue<IndexEntry> _indexed = new();
    private readonly ISettingsStore? _settings;
    private readonly ILogger? _logger;
    private readonly IDisposable _eventSubscription;
    private FileEntry[] _entries = [];
    private readonly HashSet<FileLocation> _hidden = new(FileLocation.Comparer);
    private Dictionary<FileLocation, int> _positions = new(FileLocation.Comparer);
    private CancellationTokenSource? _loadScope;
    private int _loadVersion;
    private bool _isDisposed;
    private string? _folderFullPath;
    private FileSystemWatcher? _watcher;
    private Timer? _refreshTimer;
    private Timer? _flushTimer;

    /// <summary>Creates the set (no I/O until <see cref="LoadAsync"/>).</summary>
    public FolderFileSet(
        FileLocation folder,
        bool recursive,
        bool includeAllFiles,
        IFileBrowserService browser,
        IMetadataIndex index,
        IIndexingQueue indexing,
        IFileEventBus events,
        ISettingsStore? settings = null,
        ILogger<FolderFileSet>? logger = null)
    {
        Folder = folder;
        Recursive = recursive;
        IncludeAllFiles = includeAllFiles;
        Browser = browser;
        Index = index;
        Indexing = indexing;
        Events = events;
        _settings = settings;
        _logger = logger;
        Indexing.Indexed += OnIndexed;
        _eventSubscription = events.Subscribe(OnFileEvent);
    }

    /// <summary>Browser service.</summary>
    public IFileBrowserService Browser { get; }

    /// <summary>Metadata index.</summary>
    public IMetadataIndex Index { get; }

    /// <summary>Indexing queue.</summary>
    public IIndexingQueue Indexing { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <summary>Quiet period after file system / bus events before the list is re-read (default 500 ms).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Use a FileSystemWatcher (default true; set before the first load).</summary>
    public bool WatchFileSystem { get; set; } = true;

    /// <summary>Listing error of the last load (access denied, folder vanished, share unavailable), null when fine.</summary>
    public string? Error { get; private set; }

    /// <inheritdoc />
    public FileSetKind Kind => FileSetKind.Folder;

    /// <inheritdoc />
    public string Title => Folder is null ? "" : string.Join(" › ", ExplorerUrlsSegments(Folder));

    /// <inheritdoc />
    public FileLocation? Folder { get; }

    /// <inheritdoc />
    public Guid? ProjectId => null;

    /// <inheritdoc />
    public bool Recursive { get; }

    /// <summary>"Andere Dateien einblenden": non-comic files are listed too.</summary>
    public bool IncludeAllFiles { get; }

    /// <inheritdoc />
    public IReadOnlyList<BrowserEntry> Subfolders { get; private set; } = [];

    /// <inheritdoc />
    public IReadOnlyList<FileEntry> Entries => Volatile.Read(ref _entries);

    /// <inheritdoc />
    public bool IsLoading { get; private set; }

    /// <inheritdoc />
    public bool IsTruncated { get; private set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_isDisposed || Folder is null)
        {
            return;
        }

        var scope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        var previous = Interlocked.Exchange(ref _loadScope, scope);
        CancelQuietly(previous);
        var version = Interlocked.Increment(ref _loadVersion);
        var token = scope.Token;
        _folderFullPath ??= ResolveFullPath(Folder);
        IsLoading = true;
        RaiseChanged();

        try
        {
            await LoadListAsync(version, token).ConfigureAwait(false);
            if (version != Volatile.Read(ref _loadVersion) || token.IsCancellationRequested)
            {
                return;
            }

            StartWatcher();
            await ApplyIndexAsync(token).ConfigureAwait(false);
            StartPrune(version, token);
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer load or the folder was left: nothing to do
        }
        catch (Exception ex)
        {
            // never let a failing listing crash the circuit: show the problem instead
            _logger?.LogWarning(ex, "Loading folder {Folder} failed", Folder);
            if (version == Volatile.Read(ref _loadVersion))
            {
                Error = "Folder could not be read: " + ex.Message;
                Publish([], []);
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
            .Where(e => e.Index is null && e.FullPath is not null && IsIndexable(e))
            .Select(e => e.FullPath!)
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
            _logger?.LogDebug(ex, "Index request for visible rows failed");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Indexing.Indexed -= OnIndexed;
        _eventSubscription.Dispose();
        CancelQuietly(_disposed);
        CancelQuietly(Interlocked.Exchange(ref _loadScope, null));
        _watcher?.Dispose();
        _watcher = null;
        _refreshTimer?.Dispose();
        _flushTimer?.Dispose();
        _disposed.Dispose();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static IEnumerable<string> ExplorerUrlsSegments(FileLocation folder) =>
        ExplorerUrls.Breadcrumb(folder).Select(s => s.Text);

    private static bool IsIndexable(FileEntry entry) =>
        entry.IsFolderComic || (entry.Location is not null && FileBrowserService.ComicExtensions.Contains(Path.GetExtension(entry.Name)));

    private async Task LoadListAsync(int version, CancellationToken token)
    {
        var folder = Folder!;
        var folders = new List<BrowserEntry>();
        var files = new List<FileEntry>();
        string? error = null;
        var truncated = false;

        if (Recursive)
        {
            var explorer = _settings?.Current.Explorer ?? new ExplorerSettings();
            var flag = new StrongBox<bool>();
            var probe = await Browser.ListAsync(folder, false, token).ConfigureAwait(false);
            error = probe.Error;
            if (error is null)
            {
                await foreach (var entry in Browser.EnumerateComicsRecursiveAsync(folder, explorer.RecursiveMaxDepth, explorer.RecursiveMaxResults, flag, token).ConfigureAwait(false))
                {
                    files.Add(ToFileEntry(entry));
                    if (files.Count % 500 == 0 && version == Volatile.Read(ref _loadVersion))
                    {
                        Publish([], SortRecursive(files)); // progressive: show the first results while scanning
                    }
                }

                truncated = flag.Value;
            }
        }
        else
        {
            var listing = await Browser.ListAsync(folder, IncludeAllFiles, token).ConfigureAwait(false);
            error = listing.Error;
            folders.AddRange(listing.Directories);
            files.AddRange(listing.Files.Select(ToFileEntry));
            files.AddRange(listing.Directories.Where(d => d.IsComicCandidate && !d.AccessDenied).Select(ToFileEntry));
        }

        if (version != Volatile.Read(ref _loadVersion) || token.IsCancellationRequested)
        {
            return;
        }

        Error = error;
        IsTruncated = truncated;
        Publish(folders, Recursive ? SortRecursive(files) : [.. files.OrderBy(f => f.Name, NaturalComparer.Instance)]);
    }

    /// <summary>
    /// After a successful scan the index rows of files that vanished are removed (plan 15 item 7). Runs in the background, only
    /// when the listing had no error and was not truncated; the index itself refuses to prune a share that looks disconnected.
    /// </summary>
    private void StartPrune(int version, CancellationToken token)
    {
        if (Error is not null || IsTruncated || Folder is null || version != Volatile.Read(ref _loadVersion) || token.IsCancellationRequested)
        {
            return;
        }

        var folder = Folder;
        var recursive = Recursive;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Index.PruneMissingAsync(folder, recursive, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // the folder was left
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Pruning the index rows of {Folder} failed", folder);
                }
            },
            CancellationToken.None);
    }

    private static FileEntry[] SortRecursive(List<FileEntry> files) =>
        [.. files.OrderBy(f => f.Location!.RelativePath, NaturalComparer.Instance)];

    private static FileEntry ToFileEntry(BrowserEntry entry) => new()
    {
        Name = entry.Name,
        Location = entry.Location,
        FullPath = entry.FullPath,
        IsFolderComic = entry.IsDirectory,
        State = FileEntryState.Listed,
        Version = entry.LastWriteUtc is { } written ? new FileVersion(entry.Size ?? 0, written.UtcDateTime) : null,
    };

    /// <inheritdoc />
    public void HideEntries(IReadOnlyCollection<FileLocation> locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        lock (_gate)
        {
            _hidden.UnionWith(locations);
            _entries = [.. _entries.Where(e => e.Location is null || !_hidden.Contains(e.Location))];
            RebuildPositions();
        }

        RaiseChanged();
    }

    private void Publish(IReadOnlyList<BrowserEntry> folders, FileEntry[] entries)
    {
        lock (_gate)
        {
            if (_hidden.Count > 0)
            {
                entries = [.. entries.Where(e => e.Location is null || !_hidden.Contains(e.Location))];
            }

            // keep index data of rows that are unchanged (same size + mtime) so a reload does not blank the columns
            var old = _entries;
            if (old.Length > 0)
            {
                var byLocation = new Dictionary<FileLocation, FileEntry>(FileLocation.Comparer);
                foreach (var e in old)
                {
                    if (e.Location is not null)
                    {
                        byLocation[e.Location] = e;
                    }
                }

                for (var i = 0; i < entries.Length; i++)
                {
                    if (entries[i].Location is { } loc && byLocation.TryGetValue(loc, out var prev) && prev.Index is not null && prev.Version == entries[i].Version)
                    {
                        entries[i] = entries[i] with { Index = prev.Index, Capabilities = prev.Capabilities, State = prev.State, Error = prev.Error };
                    }
                }
            }

            Subfolders = folders;
            _entries = entries;
            RebuildPositions();
        }

        RaiseChanged();
    }

    private void RebuildPositions()
    {
        var map = new Dictionary<FileLocation, int>(FileLocation.Comparer);
        for (var i = 0; i < _entries.Length; i++)
        {
            if (_entries[i].Location is { } loc)
            {
                map[loc] = i;
            }
        }

        _positions = map;
    }

    private async Task ApplyIndexAsync(CancellationToken token)
    {
        var indexable = Entries.Where(e => IsIndexable(e) && e.Index is null && e.Version is not null).ToList();
        if (indexable.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<FileLocation, IndexEntry> cached;
        try
        {
            cached = await Index.GetAsync([.. indexable.Select(e => (e.Location!, e.Version!))], token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Reading cached index rows failed");
            cached = new Dictionary<FileLocation, IndexEntry>();
        }

        foreach (var entry in cached.Values)
        {
            _indexed.Enqueue(entry);
        }

        FlushIndexed();
        var missing = indexable.Where(e => !cached.ContainsKey(e.Location!) && e.FullPath is not null).Select(e => e.FullPath!).ToList();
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

        _indexed.Enqueue(entry);
        lock (_gate)
        {
            _flushTimer ??= new Timer(_ => FlushIndexed(), null, Timeout.Infinite, Timeout.Infinite);
            _flushTimer.Change(100, Timeout.Infinite); // coalesce bursts into one update
        }
    }

    private void FlushIndexed()
    {
        var changed = false;
        lock (_gate)
        {
            var copy = (FileEntry[])_entries.Clone();
            while (_indexed.TryDequeue(out var ie))
            {
                if (!_positions.TryGetValue(ie.Location, out var pos) || pos >= copy.Length)
                {
                    continue;
                }

                var current = copy[pos];
                if (current.Version is { } v && !SameVersion(v, ie.Version))
                {
                    continue; // stale index row (file changed meanwhile)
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

            if (changed)
            {
                _entries = copy;
            }
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    private static bool SameVersion(FileVersion a, FileVersion b) =>
        a.Length == b.Length && Math.Abs((a.LastWriteUtc - b.LastWriteUtc).TotalSeconds) < 2;

    private void OnFileEvent(FileEvent e)
    {
        if (_folderFullPath is null)
        {
            return;
        }

        if (IsBelow(e.Path) || (e.NewPath is not null && IsBelow(e.NewPath)))
        {
            ScheduleRefresh();
        }
    }

    private bool IsBelow(string path)
    {
        char[] seps = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
        var parent = _folderFullPath!.TrimEnd(seps);
        var child = path.TrimEnd(seps);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(child, parent, cmp))
        {
            return true;
        }

        if (!child.StartsWith(parent + Path.DirectorySeparatorChar, cmp))
        {
            return false;
        }

        return Recursive || string.Equals(Path.GetDirectoryName(child)?.TrimEnd(seps), parent, cmp);
    }

    private string? ResolveFullPath(FileLocation folder)
    {
        var root = Browser.GetRoots().FirstOrDefault(r => string.Equals(r.Name, folder.RootName, StringComparison.OrdinalIgnoreCase));
        if (root is null)
        {
            return null;
        }

        return folder.RelativePath.Length == 0
            ? root.FullPath
            : Path.Combine(root.FullPath, folder.RelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private void StartWatcher()
    {
        if (_watcher is not null || !WatchFileSystem || _folderFullPath is null || Error is not null || _isDisposed)
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(_folderFullPath)
            {
                IncludeSubdirectories = Recursive,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += (_, _) => ScheduleRefresh();
            watcher.Deleted += (_, _) => ScheduleRefresh();
            watcher.Renamed += (_, _) => ScheduleRefresh();
            watcher.Changed += (_, _) => ScheduleRefresh();
            watcher.Error += (_, _) => ScheduleRefresh();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // unreliable on network drives / missing rights: the list is still re-read on open and via "Aktualisieren"
            _logger?.LogDebug(ex, "FileSystemWatcher for {Folder} not available", Folder);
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
            _logger?.LogDebug(ex, "Background refresh failed");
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
            _logger?.LogWarning(ex, "A Changed handler of the file set failed");
        }
    }
}

/// <summary>Default <see cref="IFileSetFactory"/> (complete; scoped).</summary>
public sealed class FileSetFactory(IServiceProvider services) : IFileSetFactory
{
    /// <inheritdoc />
    public IFileSet CreateFolderSet(FileLocation folder, bool recursive, bool includeAllFiles = false) =>
        ActivatorUtilities.CreateInstance<FolderFileSet>(services, folder, recursive, includeAllFiles);

    /// <inheritdoc />
    public IFileSet CreateProjectSet(Guid projectId) =>
        ActivatorUtilities.CreateInstance<ProjectFileSet>(services, projectId);
}
