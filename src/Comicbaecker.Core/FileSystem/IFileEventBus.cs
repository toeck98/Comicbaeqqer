namespace Comicbaecker.Core.FileSystem;

/// <summary>Kind of a file event.</summary>
public enum FileEventKind
{
    /// <summary>File/folder moved or renamed (incl. conversion CBR -> CBZ when the original was replaced/deleted).</summary>
    Moved,

    /// <summary>File content changed (tags written/removed) – caches keyed by path+size+mtime are invalid.</summary>
    Changed,

    /// <summary>File deleted.</summary>
    Deleted,

    /// <summary>New file created (export/convert target).</summary>
    Created,
}

/// <summary>
/// A file event published by Comicbaecker's own operations (plan 03 "Pfadänderungen"). Paths are absolute server paths;
/// subscribers translate to <see cref="FileLocation"/> with IFileAccessPolicy.
/// </summary>
/// <param name="Kind">Event kind.</param>
/// <param name="Path">Affected path (the OLD path for <see cref="FileEventKind.Moved"/>).</param>
/// <param name="NewPath">New path for <see cref="FileEventKind.Moved"/>, else null.</param>
public sealed record FileEvent(FileEventKind Kind, string Path, string? NewPath = null);

/// <summary>
/// In-process publish/subscribe of file events so projects (IProjectStore), the metadata index, thumbnails/extract caches and
/// open views of all users stay consistent (plan 02/03). Every writer (TaggingService, batch operations, converter, renamer
/// execution) publishes AFTER a successful, verified operation. Handlers run synchronously on the publishing thread and must
/// be fast and never throw (exceptions are caught and logged); UI subscribers marshal with InvokeAsync. Singleton.
/// </summary>
public interface IFileEventBus
{
    /// <summary>Publishes an event to all current subscribers.</summary>
    void Publish(FileEvent fileEvent);

    /// <summary>Subscribes; dispose the result to unsubscribe.</summary>
    IDisposable Subscribe(Action<FileEvent> handler);
}

/// <summary>Default <see cref="IFileEventBus"/> (complete implementation; owned by core-filesystem).</summary>
public sealed class FileEventBus : IFileEventBus
{
    private readonly Lock _lock = new();
    private ImmutableHandlers _handlers = new([]);

    /// <inheritdoc />
    public void Publish(FileEvent fileEvent)
    {
        ArgumentNullException.ThrowIfNull(fileEvent);
        foreach (var handler in _handlers.Items)
        {
            try
            {
                handler(fileEvent);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"File event handler failed for {fileEvent}: {ex}");
            }
        }
    }

    /// <inheritdoc />
    public IDisposable Subscribe(Action<FileEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_lock)
        {
            _handlers = new ImmutableHandlers([.. _handlers.Items, handler]);
        }

        return new Subscription(this, handler);
    }

    private void Unsubscribe(Action<FileEvent> handler)
    {
        lock (_lock)
        {
            _handlers = new ImmutableHandlers([.. _handlers.Items.Where(h => h != handler)]);
        }
    }

    private sealed record ImmutableHandlers(Action<FileEvent>[] Items);

    private sealed class Subscription(FileEventBus bus, Action<FileEvent> handler) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                bus.Unsubscribe(handler);
            }
        }
    }
}
