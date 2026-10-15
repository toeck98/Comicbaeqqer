namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Default <see cref="IPathLockProvider"/> (module core-filesystem): one <see cref="SemaphoreSlim"/> per path, removed when unused.</summary>
public sealed class PathLockProvider : IPathLockProvider
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(PathText.Comparer);

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable> AcquireAsync(string fullPath, CancellationToken cancellationToken)
    {
        var entry = Retain(Normalize(fullPath));
        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Release(entry, held: false);
            throw;
        }

        return new Releaser(this, entry);
    }

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable?> TryAcquireAsync(string fullPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var entry = Retain(Normalize(fullPath));
        bool acquired;
        try
        {
            acquired = await entry.Semaphore.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Release(entry, held: false);
            throw;
        }

        if (!acquired)
        {
            Release(entry, held: false);
            return null;
        }

        return new Releaser(this, entry);
    }

    /// <inheritdoc />
    public bool IsLocked(string fullPath)
    {
        var key = Normalize(fullPath);
        lock (_gate)
        {
            return _entries.TryGetValue(key, out var entry) && entry.Semaphore.CurrentCount == 0;
        }
    }

    /// <summary>Number of lock objects currently kept alive (diagnostics and tests).</summary>
    internal int EntryCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    private static string Normalize(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        return PathText.TrimTrailingSeparators(Path.GetFullPath(fullPath));
    }

    private Entry Retain(string key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                entry = new Entry(key);
                _entries[key] = entry;
            }

            entry.References++;
            return entry;
        }
    }

    private void Release(Entry entry, bool held)
    {
        if (held)
        {
            entry.Semaphore.Release();
        }

        lock (_gate)
        {
            if (--entry.References == 0)
            {
                _entries.Remove(entry.Key);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry(string key)
    {
        public string Key { get; } = key;

        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int References { get; set; }
    }

    private sealed class Releaser(PathLockProvider owner, Entry entry) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner.Release(entry, held: true);
            }

            return ValueTask.CompletedTask;
        }
    }
}
