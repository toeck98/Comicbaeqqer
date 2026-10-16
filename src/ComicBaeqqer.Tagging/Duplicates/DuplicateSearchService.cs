using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>Snapshot of the (background) duplicate search; replaced on every change, safe to hand to the UI.</summary>
public sealed record DuplicateSearchState
{
    public required Guid Id { get; init; }

    public bool Running { get; init; }

    public bool Cancelled { get; init; }

    public string Phase { get; init; } = "";

    public int Done { get; init; }

    public int Total { get; init; }

    public IReadOnlyList<DuplicateGroup> Groups { get; init; } = [];

    public IReadOnlyList<FileResult> Failures { get; init; } = [];

    public int FilesExamined { get; init; }

    public int FileCount { get; init; }

    public string? Error { get; init; }

    public DuplicateOptions Options { get; init; } = new();

    public DateTimeOffset StartedUtc { get; init; }

    public DateTimeOffset? FinishedUtc { get; init; }
}

/// <summary>Runs one cancellable duplicate search in the background (survives page navigation) with progressive results.</summary>
public interface IDuplicateSearchService
{
    /// <summary>Raised after every state change (progress, new groups, finish).</summary>
    event Action? Changed;

    /// <summary>State of the current or last search; null before the first search.</summary>
    DuplicateSearchState? Current { get; }

    /// <summary>Starts a search; throws when one is already running.</summary>
    DuplicateSearchState Start(IReadOnlyList<string> paths, DuplicateOptions options);

    /// <summary>Requests cancellation of the running search; the groups found so far are kept.</summary>
    bool Cancel();

    /// <summary>Drops handled groups from the current result (after removal or "not a duplicate").</summary>
    void RemoveGroups(IEnumerable<string> keys);
}

public sealed class DuplicateSearchService(IDuplicateFinder finder, TimeProvider? time = null) : IDuplicateSearchService
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private DuplicateSearchState? _state;
    private CancellationTokenSource? _cts;

    public event Action? Changed;

    public DuplicateSearchState? Current
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public DuplicateSearchState Start(IReadOnlyList<string> paths, DuplicateOptions options)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        DuplicateSearchState state;
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_state is { Running: true })
            {
                throw new InvalidOperationException("A duplicate search is already running.");
            }

            cts = new CancellationTokenSource();
            _cts = cts;
            state = new DuplicateSearchState { Id = Guid.NewGuid(), Running = true, Phase = "Collecting", Options = options, FileCount = paths.Count, StartedUtc = _time.GetUtcNow() };
            _state = state;
        }

        var id = state.Id;
        var copy = paths.ToList();
        _ = Task.Run(() => RunAsync(id, copy, options, cts), CancellationToken.None);
        Changed?.Invoke();
        return state;
    }

    public bool Cancel()
    {
        CancellationTokenSource? cts;
        lock (_lock)
        {
            cts = _state is { Running: true } ? _cts : null;
        }

        if (cts is null)
        {
            return false;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        return true;
    }

    public void RemoveGroups(IEnumerable<string> keys)
    {
        var set = keys.ToHashSet(StringComparer.Ordinal);
        lock (_lock)
        {
            if (_state is null)
            {
                return;
            }

            _state = _state with { Groups = [.. _state.Groups.Where(g => !set.Contains(g.Key))] };
        }

        Changed?.Invoke();
    }

    private async Task RunAsync(Guid id, List<string> paths, DuplicateOptions options, CancellationTokenSource cts)
    {
        try
        {
            var progress = new SyncProgress(p => Update(id, s => s with
            {
                Phase = p.Phase,
                Done = p.Done,
                Total = p.Total,
                Groups = p.Groups ?? s.Groups,
            }));
            var result = await finder.FindAsync(paths, options, progress, cts.Token).ConfigureAwait(false);
            Update(id, s => s with
            {
                Running = false,
                Cancelled = result.Cancelled,
                Groups = result.Groups,
                Failures = result.Failures,
                FilesExamined = result.FilesExamined,
                Phase = result.Cancelled ? "Cancelled" : "Done",
                FinishedUtc = _time.GetUtcNow(),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Update(id, s => s with { Running = false, Error = ex.Message, Phase = "Failed", FinishedUtc = _time.GetUtcNow() });
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void Update(Guid id, Func<DuplicateSearchState, DuplicateSearchState> change)
    {
        lock (_lock)
        {
            if (_state is null || _state.Id != id)
            {
                return;
            }

            _state = change(_state);
        }

        Changed?.Invoke();
    }

    private sealed class SyncProgress(Action<DuplicateProgress> handler) : IProgress<DuplicateProgress>
    {
        public void Report(DuplicateProgress value) => handler(value);
    }
}
