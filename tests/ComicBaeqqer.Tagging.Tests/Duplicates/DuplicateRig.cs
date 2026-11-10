using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Tests.ImageCleanup;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Duplicates;

/// <summary>In-memory metadata index for the finder tests: registered entries win, other files get a minimal entry.</summary>
internal sealed class TestIndex(IComicArchiveFactory archives, IFileAccessPolicy policy) : IMetadataIndex
{
    private readonly Dictionary<string, IndexEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public int IndexFileCalls { get; private set; }

    public IndexEntry Register(string path, string? series = null, string? issue = null, int? year = null, string? issueId = null, bool hasTags = true, int? volume = null, string? title = null, string? publisher = null)
    {
        var entry = Build(path) with { Series = series, Issue = issue, Year = year, SourceIssueId = issueId, HasTags = hasTags && (series is not null || issueId is not null), Volume = volume, Title = title, Publisher = publisher };
        _entries[path] = entry;
        return entry;
    }

    public IndexEntry Build(string path)
    {
        using var archive = archives.Open(path);
        return new IndexEntry
        {
            Location = policy.ToLocation(path)!,
            Version = FileVersion.Of(path)!,
            Format = archive.Format,
            PageCount = archive.PageCount,
            Capabilities = archive.GetCapabilities(),
            IndexedUtc = DateTimeOffset.UtcNow,
        };
    }

    public Task<IReadOnlyDictionary<FileLocation, IndexEntry>> GetAsync(IReadOnlyCollection<(FileLocation Location, FileVersion Version)> files, CancellationToken cancellationToken)
    {
        var result = new Dictionary<FileLocation, IndexEntry>(FileLocation.Comparer);
        foreach (var (location, version) in files)
        {
            var full = policy.Resolve(location, FileAccessKind.Read).FullPath;
            if (full is not null && _entries.TryGetValue(full, out var entry) && entry.Version == version)
            {
                result[location] = entry;
            }
        }

        return Task.FromResult<IReadOnlyDictionary<FileLocation, IndexEntry>>(result);
    }

    public Task<IndexEntry> IndexFileAsync(string fullPath, CancellationToken cancellationToken)
    {
        IndexFileCalls++;
        return Task.FromResult(Build(fullPath));
    }

    public Task<IReadOnlyList<IndexEntry>> FindByIssueIdAsync(string sourceIssueId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<IndexEntry>>([]);

    public Task<IReadOnlyList<IndexEntry>> FindBySeriesAsync(string series, string issue, int? year, int yearTolerance, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<IndexEntry>>([]);

    public Task<(int NotIndexed, int WithoutTags)> CountCoverageAsync(IReadOnlyCollection<string> rootNames, CancellationToken cancellationToken) => Task.FromResult((0, 0));

    public Task InvalidateAsync(FileLocation location, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IndexEntry?> RefreshTagKindsAsync(string fullPath, IReadOnlyCollection<string> presentFormatIds, CancellationToken cancellationToken) => Task.FromResult<IndexEntry?>(null);

    public Task<IndexPruneResult> PruneMissingAsync(FileLocation? scope, bool recursive, CancellationToken cancellationToken) => Task.FromResult(new IndexPruneResult(0, []));
}

/// <summary>Real ZIP stack, change log, fingerprints and the finder, with an in-memory index and a substituted project store.</summary>
internal sealed class DuplicateRig : IDisposable
{
    public DuplicateRig(bool readOnlyRoot = false)
    {
        Cleanup = new CleanupRig(readOnlyRoot);
        Index = new TestIndex(Cleanup.Factory, Policy);
        Ignores = new DuplicateIgnoreStore(Cleanup.Rig.Database, Policy, Events);
        Projects = Substitute.For<IProjectStore>();
        Finder = new DuplicateFinder(Index, Cleanup.Service, Cleanup.Factory, Policy, Ignores, Projects, Cleanup.Rig.Service, Cleanup.Rig.Settings, Events, Cleanup.Rig.Log);
    }

    public CleanupRig Cleanup { get; }

    public TestIndex Index { get; }

    public DuplicateIgnoreStore Ignores { get; }

    public IProjectStore Projects { get; }

    public DuplicateFinder Finder { get; }

    public IFileAccessPolicy Policy => Cleanup.Rig.Harness.Policy;

    public IFileEventBus Events => Cleanup.Rig.Harness.Events;

    public string Zip(string name, IReadOnlyList<byte[]> pages, string? comicInfo = null, IReadOnlyList<string>? pageNames = null) => Cleanup.Zip(name, pages, comicInfo, pageNames);

    public static List<byte[]> Pages(int count, int seedBase, int w = 200, int h = 300) => [.. Enumerable.Range(0, count).Select(i => CleanupRig.Image(seedBase + i, w, h))];

    public Task<DuplicateSearchResult> FindAsync(IEnumerable<string> paths, DuplicateOptions? options = null, IProgress<DuplicateProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Finder.FindAsync([.. paths], options ?? new DuplicateOptions(), progress, cancellationToken);

    public void Dispose()
    {
        Ignores.Dispose();
        Cleanup.Dispose();
    }
}
