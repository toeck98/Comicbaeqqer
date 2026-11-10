using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Volumes;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Folders;

/// <summary>
/// Lets the remembered per-folder settings (Comic Vine volume ids, series name templates; plans 5 and 9.2) follow a renamed or moved
/// folder: subscribes to <see cref="IFileEventBus"/> and re-keys the rows of the old folder location (and of its sub folders) to the new
/// one. Only moves of folders are handled; file moves are ignored. Singleton; the constructor does no I/O.
/// </summary>
public sealed class FolderSettingsFollower : IDisposable
{
    private readonly IFileAccessPolicy _policy;
    private readonly IVolumeAssignmentStore? _volumes;
    private readonly ISeriesTemplateStore? _templates;
    private readonly ILogger<FolderSettingsFollower>? _logger;
    private readonly IDisposable _subscription;
    private readonly Lock _gate = new();
    private Task _tail = Task.CompletedTask;

    /// <summary>Creates the follower and subscribes.</summary>
    public FolderSettingsFollower(
        IFileEventBus events,
        IFileAccessPolicy policy,
        IVolumeAssignmentStore? volumes = null,
        ISeriesTemplateStore? templates = null,
        ILogger<FolderSettingsFollower>? logger = null)
    {
        _policy = policy;
        _volumes = volumes;
        _templates = templates;
        _logger = logger;
        _subscription = events.Subscribe(OnFileEvent);
    }

    /// <summary>Completes when every move seen so far has been applied (tests, shutdown).</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            return _tail;
        }
    }

    /// <summary>Re-keys the remembered settings of <paramref name="from"/> (and its sub folders) to <paramref name="to"/>.</summary>
    public async Task FollowAsync(FileLocation from, FileLocation to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (_volumes is not null)
        {
            await _volumes.MoveFolderAsync(from, to, cancellationToken).ConfigureAwait(false);
        }

        if (_templates is not null)
        {
            await _templates.MoveFolderAsync(from, to, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _subscription.Dispose();

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind != FileEventKind.Moved || string.IsNullOrEmpty(fileEvent.NewPath) || (_volumes is null && _templates is null))
        {
            return;
        }

        FileLocation? from;
        FileLocation? to;
        try
        {
            if (!Directory.Exists(fileEvent.NewPath))
            {
                return;
            }

            from = _policy.ToLocation(fileEvent.Path);
            to = _policy.ToLocation(fileEvent.NewPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return;
        }

        if (from is null || to is null)
        {
            return;
        }

        // handlers run synchronously on the publisher: chain the work so that moves are applied in publication order
        lock (_gate)
        {
            _tail = _tail.ContinueWith(
                _ => ApplyAsync(from, to),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }

    private async Task ApplyAsync(FileLocation from, FileLocation to)
    {
        try
        {
            await FollowAsync(from, to, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The remembered folder settings could not follow the move of {Folder}", from.Name);
        }
    }
}
