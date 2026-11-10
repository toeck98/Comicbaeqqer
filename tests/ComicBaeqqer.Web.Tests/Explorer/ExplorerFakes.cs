using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Metadata index fake: by default a stub (throws NotImplementedException like the real one until implemented).</summary>
internal sealed class FakeIndex : IMetadataIndex
{
    public Func<IReadOnlyCollection<(FileLocation Location, FileVersion Version)>, IReadOnlyDictionary<FileLocation, IndexEntry>>? OnGet { get; set; }

    public Exception? GetException { get; set; }

    public List<IReadOnlyCollection<(FileLocation Location, FileVersion Version)>> Asked { get; } = [];

    public Task<IReadOnlyDictionary<FileLocation, IndexEntry>> GetAsync(IReadOnlyCollection<(FileLocation Location, FileVersion Version)> files, CancellationToken cancellationToken)
    {
        Asked.Add(files);
        if (GetException is not null)
        {
            throw GetException;
        }

        if (OnGet is null)
        {
            throw new NotImplementedException("stub");
        }

        return Task.FromResult(OnGet(files));
    }

    public Task<IndexEntry> IndexFileAsync(string fullPath, CancellationToken cancellationToken) => throw new NotImplementedException();

    public Task<IReadOnlyList<IndexEntry>> FindByIssueIdAsync(string sourceIssueId, CancellationToken cancellationToken) => throw new NotImplementedException();

    public Task<IReadOnlyList<IndexEntry>> FindBySeriesAsync(string series, string issue, int? year, int yearTolerance, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken) => throw new NotImplementedException();

    public Task<(int NotIndexed, int WithoutTags)> CountCoverageAsync(IReadOnlyCollection<string> rootNames, CancellationToken cancellationToken) => throw new NotImplementedException();

    public Task InvalidateAsync(FileLocation location, CancellationToken cancellationToken) => throw new NotImplementedException();

    public Task<IndexEntry?> RefreshTagKindsAsync(string fullPath, IReadOnlyCollection<string> presentFormatIds, CancellationToken cancellationToken) => Task.FromResult<IndexEntry?>(null);

    /// <summary>Folder scans reported to <see cref="PruneMissingAsync"/> (the file set prunes in the background).</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(FileLocation? Scope, bool Recursive)> Pruned { get; } = new();

    public Task<IndexPruneResult> PruneMissingAsync(FileLocation? scope, bool recursive, CancellationToken cancellationToken)
    {
        Pruned.Enqueue((scope, recursive));
        return Task.FromResult(new IndexPruneResult(0, []));
    }
}

/// <summary>Indexing queue fake: by default a stub (records the request, then throws NotImplementedException).</summary>
internal sealed class FakeQueue : IIndexingQueue
{
    private readonly Lock _gate = new();

    public bool Stub { get; set; } = true;

    public List<(string[] Paths, IndexPriority Priority, CancellationToken Scope)> Requests { get; } = [];

    public event Action<IndexEntry>? Indexed;

    public int Subscribers => Indexed?.GetInvocationList().Length ?? 0;

    public void Request(IEnumerable<string> fullPaths, IndexPriority priority, CancellationToken scope)
    {
        lock (_gate)
        {
            Requests.Add(([.. fullPaths], priority, scope));
        }

        if (Stub)
        {
            throw new NotImplementedException("stub");
        }
    }

    public void Raise(IndexEntry entry) => Indexed?.Invoke(entry);
}
