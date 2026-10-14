namespace ComicBaeqqer.Core.FileSystem;

/// <summary>
/// Per-path async exclusive locks so one archive is never written by two operations at the same time
/// (KI-REQ-12, docs/spec/03-archives.md §7.2 step 1). Keys are canonical full paths (case-insensitive on Windows).
/// Every writer (save tags, remove tags, rename, export with delete, bulk edit) MUST hold the lock of each path it
/// modifies. Locks are not re-entrant. Thread-safe singleton; unused lock objects are released (no unbounded growth).
/// Implemented by module core-filesystem.
/// </summary>
public interface IPathLockProvider
{
    /// <summary>Waits for the exclusive lock of <paramref name="fullPath"/>. Dispose the result to release it.</summary>
    ValueTask<IAsyncDisposable> AcquireAsync(string fullPath, CancellationToken cancellationToken);

    /// <summary>Tries to take the lock within <paramref name="timeout"/>; null if it is held by someone else (UI: "Datei wird gerade bearbeitet").</summary>
    ValueTask<IAsyncDisposable?> TryAcquireAsync(string fullPath, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>True if the lock of the path is currently held (diagnostics / UI hints only).</summary>
    bool IsLocked(string fullPath);
}

/// <summary>Default <see cref="IPathLockProvider"/> (module core-filesystem).</summary>
public sealed class PathLockProvider : IPathLockProvider
{
    /// <inheritdoc />
    public ValueTask<IAsyncDisposable> AcquireAsync(string fullPath, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §7.2, KI-REQ-12");

    /// <inheritdoc />
    public ValueTask<IAsyncDisposable?> TryAcquireAsync(string fullPath, TimeSpan timeout, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §7.2, KI-REQ-12");

    /// <inheritdoc />
    public bool IsLocked(string fullPath) =>
        throw new NotImplementedException("core-filesystem: see KI-REQ-12");
}
