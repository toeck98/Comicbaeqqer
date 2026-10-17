namespace ComicBaeqqer.Web.Services.Layout;

/// <summary>
/// Per-circuit holder of the workspace layout: loads it once from <see cref="IUserLayoutStore"/>, applies changes at once to the
/// in-memory state (UI reacts through <see cref="Changed"/>) and writes them to the store after a quiet period
/// (<see cref="SaveDelay"/>, default 500 ms; plan 08 "automatisch speichern"). Store failures are logged, never thrown.
/// </summary>
public sealed class LayoutController : IDisposable
{
    /// <summary>Quiet period before a change is written.</summary>
    public static readonly TimeSpan DefaultSaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly IUserLayoutStore? _store;
    private readonly TimeProvider _time;
    private readonly ILogger<LayoutController>? _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _pending;
    private bool _loaded;
    private bool _dirty;
    private LayoutState _state = LayoutState.Default;

    /// <summary>Creates the controller (no I/O). Without a store the layout lives in memory only.</summary>
    public LayoutController(IUserLayoutStore? store = null, TimeProvider? time = null, ILogger<LayoutController>? logger = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>Raised on the calling thread after the state changed (callers re-render through InvokeAsync).</summary>
    public event Action? Changed;

    /// <summary>Delay between the last change and the write.</summary>
    public TimeSpan SaveDelay { get; init; } = DefaultSaveDelay;

    /// <summary>Current (sanitized) layout.</summary>
    public LayoutState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Viewport width reported by the browser; null until known.</summary>
    public int? ViewportWidth { get; private set; }

    /// <summary>The layout applied for the current viewport.</summary>
    public EffectiveLayout Effective => EffectiveLayout.Compute(State, ViewportWidth);

    /// <summary>Loads the stored layout once per controller (later calls return at once).</summary>
    public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_loaded)
            {
                return;
            }
        }

        var loaded = LayoutState.Default;
        if (_store is not null)
        {
            try
            {
                loaded = await _store.LoadAsync(null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex, "The layout could not be loaded; using the default");
            }
        }

        lock (_gate)
        {
            if (!_loaded)
            {
                _loaded = true;
                if (!_dirty)
                {
                    _state = loaded.Sanitize();
                }
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Stores the browser's viewport width (not persisted).</summary>
    public void SetViewportWidth(int width)
    {
        var normalized = width > 0 ? width : (int?)null;
        if (ViewportWidth == normalized)
        {
            return;
        }

        ViewportWidth = normalized;
        Changed?.Invoke();
    }

    /// <summary>Changes the left column width (clamped).</summary>
    public void SetLeftWidth(int width) => Update(s => s with { LeftWidth = width });

    /// <summary>Changes the right column width (clamped).</summary>
    public void SetRightWidth(int width) => Update(s => s with { RightWidth = width });

    /// <summary>Collapses or expands the left column.</summary>
    public void SetLeftCollapsed(bool collapsed) => Update(s => s with { LeftCollapsed = collapsed });

    /// <summary>Collapses or expands the right column.</summary>
    public void SetRightCollapsed(bool collapsed) => Update(s => s with { RightCollapsed = collapsed });

    /// <summary>Collapses or expands the "Freigaben" section.</summary>
    public void SetRootsCollapsed(bool collapsed) => Update(s => s with { RootsCollapsed = collapsed });

    /// <summary>Collapses or expands the "Projekte" section.</summary>
    public void SetProjectsCollapsed(bool collapsed) => Update(s => s with { ProjectsCollapsed = collapsed });

    /// <summary>Changes the height of the "Freigaben" section (clamped).</summary>
    public void SetRootsHeight(int height) => Update(s => s with { RootsHeight = height });

    /// <summary>True once the stored layout was loaded (or the controller was reset).</summary>
    public bool IsLoaded
    {
        get
        {
            lock (_gate)
            {
                return _loaded;
            }
        }
    }

    /// <summary>Sets the fixed preview height (clamped, plan 08 8.3).</summary>
    public void SetPreviewHeight(int height) => Update(s => s with { PreviewHeight = height });

    /// <summary>Switches between the fixed preview height and "An Spalte anpassen".</summary>
    public void SetPreviewFit(bool fit) => Update(s => s with { PreviewFit = fit });

    /// <summary>Sets the tile size of the tile view (clamped).</summary>
    public void SetTileSize(int size) => Update(s => s with { TileSize = size });

    /// <summary>Sets the file list view (<see cref="LayoutLimits.ViewList"/> / <see cref="LayoutLimits.ViewTiles"/>).</summary>
    public void SetListView(string view) => Update(s => s with { ListView = view });

    /// <summary>Stores the file list sort.</summary>
    public void SetSort(string? column, bool descending) => Update(s => s with { SortColumn = column, SortDescending = descending });

    /// <summary>Stores the width of one file list column (clamped).</summary>
    public void SetColumnWidth(string column, int width) => Update(s => s with
    {
        ColumnWidths = new Dictionary<string, int>(s.ColumnWidths, StringComparer.Ordinal) { [column] = width },
    });

    /// <summary>Removes the stored width of one column (back to the default).</summary>
    public void ResetColumnWidth(string column) => Update(s => s with
    {
        ColumnWidths = s.ColumnWidths.Where(p => p.Key != column).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
    });

    /// <summary>Stores the order and visibility of the file list columns.</summary>
    public void SetColumns(IReadOnlyList<string>? order, IReadOnlyList<string>? visible) => Update(s => s with { ColumnOrder = order, VisibleColumns = visible });

    /// <summary>Stores the size of a resizable dialog (clamped).</summary>
    public void SetDialogSize(string dialog, int width, int height) => Update(s => s with
    {
        DialogSizes = new Dictionary<string, DialogSize>(s.DialogSizes, StringComparer.Ordinal) { [dialog] = new DialogSize(width, height) },
    });

    /// <summary>Applies <paramref name="change"/> to the state, notifies listeners and schedules the save.</summary>
    public void Update(Func<LayoutState, LayoutState> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var next = change(_state).Sanitize();
            if (next == _state)
            {
                return;
            }

            _state = next;
            _dirty = true;
        }

        Changed?.Invoke();
        ScheduleSave();
    }

    /// <summary>Resets to the default layout and removes the stored one at once.</summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        CancelPending();
        lock (_gate)
        {
            _state = LayoutState.Default;
            _loaded = true;
            _dirty = false;
        }

        Changed?.Invoke();
        if (_store is null)
        {
            return;
        }

        try
        {
            await _store.ResetAsync(null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The stored layout could not be reset");
        }
    }

    /// <summary>Writes a pending change immediately (used on dispose and by tests).</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        CancelPending();
        LayoutState snapshot;
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            snapshot = _state;
            _dirty = false;
        }

        if (_store is null)
        {
            return;
        }

        try
        {
            await _store.SaveAsync(snapshot, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The layout could not be saved");
        }
    }

    private void ScheduleSave()
    {
        if (_store is null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (_gate)
        {
            previous = _pending;
            _pending = cts;
        }

        previous?.Cancel();
        previous?.Dispose();
        _ = SaveAfterDelayAsync(cts);
    }

    private async Task SaveAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(SaveDelay, _time, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // superseded by a newer change
        }

        try
        {
            LayoutState snapshot;
            lock (_gate)
            {
                if (!ReferenceEquals(_pending, cts) || !_dirty)
                {
                    return;
                }

                snapshot = _state;
                _dirty = false;
                _pending = null;
            }

            await _store!.SaveAsync(snapshot, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The layout could not be saved");
        }
    }

    private void CancelPending()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            previous = _pending;
            _pending = null;
        }

        previous?.Cancel();
        previous?.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // best effort: do not lose a change made right before leaving
        bool pending;
        lock (_gate)
        {
            pending = _dirty && _store is not null;
        }

        CancelPending();
        if (pending)
        {
            _ = FlushAsync();
        }
    }
}
