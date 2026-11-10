using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Index;

/// <summary>
/// Hosted indexing worker + <see cref="IIndexingQueue"/> (module tagging-data). Requests are served by priority (visible
/// first), at most <c>Explorer.IndexParallelism</c> files at a time. Cancelling the scope token of a request drops its not yet
/// started files. Files that already have a valid row (including stored read errors) are not read again.
/// </summary>
public sealed class MetadataIndexingService : BackgroundService, IIndexingQueue
{
    private const int DefaultParallelism = 4;

    private readonly ILogger<MetadataIndexingService> _logger;
    private readonly ISettingsStore? _settings;
    private readonly IFileAccessPolicy? _policy;
    private readonly Lock _lock = new();
    private readonly LinkedList<Pending>[] _queues = [new(), new(), new()];
    private readonly Dictionary<string, Pending> _queued = new(PathComparer);
    private readonly HashSet<string> _running = new(PathComparer);
    private readonly SemaphoreSlim _wake = new(0);
    private TaskCompletionSource _idle = NewIdle(completed: true);

    /// <summary>Creates the service.</summary>
    public MetadataIndexingService(IMetadataIndex index, ILogger<MetadataIndexingService> logger, ISettingsStore? settings = null, IFileAccessPolicy? policy = null)
    {
        Index = index;
        _logger = logger ?? NullLogger<MetadataIndexingService>.Instance;
        _settings = settings;
        _policy = policy;
        if (index is IIndexRowRefreshNotifier notifier)
        {
            // rows whose tag kinds were brought up to date by a read reach the open lists like freshly indexed rows
            notifier.RowRefreshed += RaiseIndexed;
        }
    }

    /// <summary>Index.</summary>
    public IMetadataIndex Index { get; }

    /// <inheritdoc />
    public event Action<IndexEntry>? Indexed;

    /// <summary>Number of files waiting or being indexed.</summary>
    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _queued.Count + _running.Count;
            }
        }
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <inheritdoc />
    public void Request(IEnumerable<string> fullPaths, IndexPriority priority, CancellationToken scope)
    {
        ArgumentNullException.ThrowIfNull(fullPaths);
        if (scope.IsCancellationRequested)
        {
            return;
        }

        var added = false;
        lock (_lock)
        {
            foreach (var path in fullPaths)
            {
                if (string.IsNullOrEmpty(path) || _running.Contains(path))
                {
                    continue;
                }

                if (_queued.TryGetValue(path, out var existing))
                {
                    existing.Scopes.Add(scope);
                    if (priority < existing.Priority)
                    {
                        // Promote: visible rows overtake rows queued earlier with a lower priority.
                        _queues[(int)existing.Priority].Remove(existing.Node);
                        existing.Priority = priority;
                        _queues[(int)priority].AddLast(existing.Node);
                    }

                    continue;
                }

                var item = new Pending(path, priority);
                item.Scopes.Add(scope);
                _queued[path] = item;
                item.Node = _queues[(int)priority].AddLast(item);
                added = true;
            }

            if (added && _idle.Task.IsCompleted)
            {
                _idle = NewIdle(completed: false);
            }
        }

        _logger.LogTrace("Indexing requested ({Priority})", priority);
        _wake.Release();
    }

    /// <summary>Completes when nothing is queued or running (tests, shutdown).</summary>
    public Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return _idle.Task.WaitAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var inFlight = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                while (TryStartNext(stoppingToken, out var task))
                {
                    inFlight.Add(task);
                }

                inFlight.RemoveAll(t => t.IsCompleted);
                await _wake.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutdown
        }
        finally
        {
            try
            {
                await Task.WhenAll(inFlight).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException)
            {
                // shutdown
            }
        }
    }

    private static TaskCompletionSource NewIdle(bool completed)
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed)
        {
            source.SetResult();
        }

        return source;
    }

    private int Parallelism()
    {
        var configured = _settings?.Current.Explorer.IndexParallelism ?? DefaultParallelism;
        return Math.Clamp(configured, 1, 64);
    }

    private bool TryStartNext(CancellationToken stoppingToken, out Task task)
    {
        Pending? item = null;
        lock (_lock)
        {
            if (_running.Count < Parallelism())
            {
                foreach (var queue in _queues)
                {
                    while (queue.First is { } node)
                    {
                        queue.RemoveFirst();
                        _queued.Remove(node.Value.Path);
                        if (node.Value.IsLive)
                        {
                            item = node.Value;
                            break;
                        }

                        // every caller cancelled: dropped without being read
                    }

                    if (item is not null)
                    {
                        break;
                    }
                }
            }

            if (item is not null)
            {
                _running.Add(item.Path);
            }
            else
            {
                CompleteIdleIfEmpty();
            }
        }

        if (item is null)
        {
            task = Task.CompletedTask;
            return false;
        }

        task = Task.Run(() => ProcessAsync(item, stoppingToken), CancellationToken.None);
        return true;
    }

    private void CompleteIdleIfEmpty()
    {
        if (_queued.Count == 0 && _running.Count == 0)
        {
            _idle.TrySetResult();
        }
    }

    private async Task ProcessAsync(Pending item, CancellationToken stoppingToken)
    {
        try
        {
            if (await HasValidRowAsync(item.Path, stoppingToken).ConfigureAwait(false))
            {
                return;
            }

            var entry = await Index.IndexFileAsync(item.Path, stoppingToken).ConfigureAwait(false);
            RaiseIndexed(entry);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indexing of {Name} failed", Path.GetFileName(item.Path));
        }
        finally
        {
            lock (_lock)
            {
                _running.Remove(item.Path);
                CompleteIdleIfEmpty();
            }

            _wake.Release();
        }
    }

    private async Task<bool> HasValidRowAsync(string path, CancellationToken cancellationToken)
    {
        if (_policy is null)
        {
            return false;
        }

        var location = _policy.ToLocation(path);
        var version = FileVersion.Of(path);
        if (location is null || version is null)
        {
            return false;
        }

        var rows = await Index.GetAsync([(location, version)], cancellationToken).ConfigureAwait(false);
        return rows.ContainsKey(location);
    }

    private void RaiseIndexed(IndexEntry entry)
    {
        var handlers = Indexed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action<IndexEntry>>())
        {
            try
            {
                handler(entry);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Indexed handler failed");
            }
        }
    }

    private sealed class Pending(string path, IndexPriority priority)
    {
        public string Path { get; } = path;

        public IndexPriority Priority { get; set; } = priority;

        public List<CancellationToken> Scopes { get; } = [];

        public LinkedListNode<Pending> Node { get; set; } = null!;

        public bool IsLive => Scopes.Exists(s => !s.IsCancellationRequested);
    }
}
