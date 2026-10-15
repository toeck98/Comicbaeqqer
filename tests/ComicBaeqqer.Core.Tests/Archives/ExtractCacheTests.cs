#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests
using System.Collections.Concurrent;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Scriptable <see cref="ISevenZipRunner"/>: extraction writes canned files and can be slowed down / failed.</summary>
internal sealed class FakeRunner : ISevenZipRunner
{
    public int ExtractCalls;
    public int ExtractBytes = 1000;
    public TimeSpan ExtractDelay = TimeSpan.Zero;
    public Func<string, Task>? OnExtract;
    public SevenZipListing? Listing;
    public Func<string, string, long, byte[]>? Entry;
    public int ListCalls;
    public int ReadCalls;

    public SevenZipStatus Status { get; set; } = new(true, "fake", "23.01", SevenZipVariant.Official, null, DateTimeOffset.UtcNow)
    {
        Formats = new HashSet<string> { "7z", "tar", "zip", "rar", "rar5" },
    };

    public Task<SevenZipStatus> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(Status);

    public Task<SevenZipListing> ListAsync(string archivePath, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref ListCalls);
        return Task.FromResult(Listing ?? new SevenZipListing(archivePath, "7z", false, []));
    }

    public Task<byte[]> ReadEntryAsync(string archivePath, string entryName, long maxBytes, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref ReadCalls);
        return Task.FromResult(Entry?.Invoke(archivePath, entryName, maxBytes) ?? []);
    }

    public async Task ExtractAllAsync(string archivePath, string targetDirectory, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref ExtractCalls);
        Directory.CreateDirectory(targetDirectory);
        File.WriteAllBytes(Path.Combine(targetDirectory, "page.jpg"), new byte[ExtractBytes]);
        if (Listing is not null)
        {
            foreach (var entry in Listing.Entries.Where(e => !e.IsDirectory))
            {
                var file = Path.Combine(targetDirectory, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, Enumerable.Repeat((byte)entry.Path.Length, (int)(entry.Size ?? 0)).ToArray());
            }
        }

        if (OnExtract is not null)
        {
            await OnExtract(targetDirectory).ConfigureAwait(false);
        }

        if (ExtractDelay > TimeSpan.Zero)
        {
            await Task.Delay(ExtractDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<SevenZipResult> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, string archivePathForMessages, CancellationToken cancellationToken) =>
        Task.FromResult(new SevenZipResult(0, "", ""));
}

public sealed class ExtractCacheTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeRunner _runner = new();
    private readonly FileEventBus _events = new();
    private readonly SevenZipOptions _options = new() { ExtractCacheMaxMB = 1 };
    private readonly ExtractCache _cache;
    private readonly string _extractRoot;

    public ExtractCacheTests()
    {
        _extractRoot = _temp.P("extract");
        _cache = new ExtractCache(_runner, new AppPaths(_temp.P("data"), _temp.P("content"), _extractRoot), Options.Create(_options), _events);
    }

    public void Dispose()
    {
        _cache.Dispose();
        _temp.Dispose();
    }

    private string Archive(string name = "a.cbr", int size = 10)
    {
        var path = _temp.P(name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private static FileVersion VersionOf(string path) => FileVersion.Of(path)!;

    [Fact]
    public async Task ConstructorDoesNoIo()
    {
        Assert.False(Directory.Exists(_extractRoot));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExtractsOnceAndServesFromTheCacheAfterwards()
    {
        var archive = Archive();
        var first = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        var second = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        Assert.Equal(first, second);
        Assert.Equal(1, _runner.ExtractCalls);
        Assert.True(File.Exists(Path.Combine(first, "page.jpg")));
        Assert.StartsWith(_extractRoot, first);
        Assert.Empty(Directory.GetDirectories(_extractRoot, "*.tmp-*"));
    }

    [Fact]
    public async Task ConcurrentRequestsForTheSameArchiveExtractOnce()
    {
        var archive = Archive();
        _runner.ExtractDelay = TimeSpan.FromMilliseconds(300);
        var version = VersionOf(archive);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _cache.GetExtractedDirectoryAsync(archive, version, CancellationToken.None)));
        Assert.Single(results.Distinct());
        Assert.Equal(1, _runner.ExtractCalls);
    }

    [Fact]
    public async Task DifferentArchivesExtractIndependently()
    {
        var a = Archive("a.cbr");
        var b = Archive("b.cbr");
        var dirA = await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        var dirB = await _cache.GetExtractedDirectoryAsync(b, VersionOf(b), CancellationToken.None);
        Assert.NotEqual(dirA, dirB);
        Assert.Equal(2, _runner.ExtractCalls);
    }

    [Fact]
    public async Task ChangedSizeOrMtimeMakesTheEntryInvalid()
    {
        var archive = Archive();
        var first = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        File.SetLastWriteTimeUtc(archive, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        var second = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        Assert.NotEqual(first, second);
        File.WriteAllBytes(archive, new byte[99]);
        var third = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        Assert.NotEqual(second, third);
        Assert.Equal(3, _runner.ExtractCalls);
    }

    [Fact]
    public async Task InvalidateRemovesTheEntriesOfThatArchiveOnly()
    {
        var a = Archive("a.cbr");
        var b = Archive("b.cbr");
        var dirA = await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        var dirB = await _cache.GetExtractedDirectoryAsync(b, VersionOf(b), CancellationToken.None);
        _cache.Invalidate(a);
        Assert.False(Directory.Exists(dirA));
        Assert.False(File.Exists(dirA + ".json"));
        Assert.True(Directory.Exists(dirB));
        await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        Assert.Equal(3, _runner.ExtractCalls);
    }

    [Fact]
    public void InvalidateToleratesUnknownPathsAndNeverThrows()
    {
        _cache.Invalidate("");
        _cache.Invalidate(_temp.P("never-seen.cbr"));
        _cache.Invalidate("bad\0path");
    }

    [Theory]
    [InlineData(FileEventKind.Changed)]
    [InlineData(FileEventKind.Deleted)]
    [InlineData(FileEventKind.Moved)]
    public async Task FileEventsInvalidateTheCache(FileEventKind kind)
    {
        var archive = Archive();
        var dir = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        _events.Publish(new FileEvent(kind, archive, kind == FileEventKind.Moved ? _temp.P("moved.cbr") : null));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task CreatedEventsLeaveTheCacheAlone()
    {
        var archive = Archive();
        var dir = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        _events.Publish(new FileEvent(FileEventKind.Created, archive));
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public async Task CancellationLeavesNoTemporaryDirectory()
    {
        var archive = Archive();
        _runner.ExtractDelay = TimeSpan.FromSeconds(30);
        using var cts = new CancellationTokenSource();
        var task = _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), cts.Token);
        await Task.Delay(300);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(Directory.GetFileSystemEntries(_extractRoot));
        // a later request is not blocked by the cancelled one
        _runner.ExtractDelay = TimeSpan.Zero;
        var dir = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public async Task FailedExtractionLeavesNothingBehindAndIsRetried()
    {
        var archive = Archive();
        var fail = true;
        _runner.OnExtract = _ => fail ? throw new SevenZipException(archive, SevenZipErrorKind.DataError, "boom") : Task.CompletedTask;
        await Assert.ThrowsAsync<SevenZipException>(() => _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None));
        Assert.Empty(Directory.GetFileSystemEntries(_extractRoot));
        fail = false;
        var dir = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(dir, "page.jpg")));
    }

    [Fact]
    public async Task ArchiveChangedDuringExtractionIsNotCached()
    {
        var archive = Archive();
        var version = VersionOf(archive);
        _runner.OnExtract = _ =>
        {
            File.WriteAllBytes(archive, new byte[777]);
            return Task.CompletedTask;
        };
        var ex = await Assert.ThrowsAsync<ArchiveReadException>(() => _cache.GetExtractedDirectoryAsync(archive, version, CancellationToken.None));
        Assert.Contains("changed", ex.Reason);
        Assert.Empty(Directory.GetFileSystemEntries(_extractRoot));
    }

    [Fact]
    public async Task TrimOnMissingDirectoryIsANoOp() => Assert.Equal(0, await _cache.TrimAsync(CancellationToken.None));

    [Fact]
    public async Task TrimRemovesOrphansAndLeftoversFromEarlierRuns()
    {
        var archive = Archive("keep.cbr");
        var keep = await _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        // crash leftovers: partial extraction, directory without meta, meta without directory
        Directory.CreateDirectory(Path.Combine(_extractRoot, "abc.tmp-123"));
        File.WriteAllText(Path.Combine(_extractRoot, "abc.tmp-123", "x"), "x");
        Directory.CreateDirectory(Path.Combine(_extractRoot, "nometa"));
        File.WriteAllText(Path.Combine(_extractRoot, "ghost.json"), "{}");
        // entry whose archive was deleted / replaced
        var gone = Archive("gone.cbr");
        var goneDir = await _cache.GetExtractedDirectoryAsync(gone, VersionOf(gone), CancellationToken.None);
        File.Delete(gone);
        var changed = Archive("changed.cbr");
        var changedDir = await _cache.GetExtractedDirectoryAsync(changed, VersionOf(changed), CancellationToken.None);
        File.WriteAllBytes(changed, new byte[55]);

        var removed = await _cache.TrimAsync(CancellationToken.None);

        Assert.Equal(4, removed);
        Assert.True(Directory.Exists(keep));
        Assert.False(Directory.Exists(goneDir));
        Assert.False(Directory.Exists(changedDir));
        Assert.False(Directory.Exists(Path.Combine(_extractRoot, "abc.tmp-123")));
        Assert.False(Directory.Exists(Path.Combine(_extractRoot, "nometa")));
        Assert.False(File.Exists(Path.Combine(_extractRoot, "ghost.json")));
    }

    [Fact]
    public async Task TrimEnforcesTheSizeLimitLeastRecentlyUsedFirst()
    {
        _runner.ExtractBytes = 600 * 1024; // limit is 1 MB: two entries do not fit
        var a = Archive("a.cbr");
        var b = Archive("b.cbr");
        var c = Archive("c.cbr");
        var dirA = await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        var dirB = await _cache.GetExtractedDirectoryAsync(b, VersionOf(b), CancellationToken.None);
        var dirC = await _cache.GetExtractedDirectoryAsync(c, VersionOf(c), CancellationToken.None);
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(dirA + ".json", now.AddHours(-3));
        File.SetLastWriteTimeUtc(dirB + ".json", now.AddHours(-1));
        File.SetLastWriteTimeUtc(dirC + ".json", now.AddHours(-2));

        var removed = await _cache.TrimAsync(CancellationToken.None);

        Assert.Equal(2, removed);
        Assert.False(Directory.Exists(dirA)); // oldest
        Assert.False(Directory.Exists(dirC));
        Assert.True(Directory.Exists(dirB)); // most recently used survives
        // an evicted entry is extracted again on demand
        await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        Assert.Equal(4, _runner.ExtractCalls);
    }

    [Fact]
    public async Task ReadingAnEntryRefreshesItsPlaceInTheLru()
    {
        _runner.ExtractBytes = 600 * 1024;
        var a = Archive("a.cbr");
        var b = Archive("b.cbr");
        var dirA = await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        var dirB = await _cache.GetExtractedDirectoryAsync(b, VersionOf(b), CancellationToken.None);
        File.SetLastWriteTimeUtc(dirA + ".json", DateTime.UtcNow.AddHours(-5));
        File.SetLastWriteTimeUtc(dirB + ".json", DateTime.UtcNow.AddHours(-4));
        await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None); // touch a
        File.SetLastWriteTimeUtc(dirA + ".json", DateTime.UtcNow.AddHours(-1)); // touch moved it to "now"; age it a little so it is evictable but newer than b
        await _cache.TrimAsync(CancellationToken.None);
        Assert.True(Directory.Exists(dirA));
        Assert.False(Directory.Exists(dirB));
    }

    [Fact]
    public async Task RecentlyUsedEntriesAreProtectedFromEviction()
    {
        _runner.ExtractBytes = 600 * 1024;
        var a = Archive("a.cbr");
        var b = Archive("b.cbr");
        var dirA = await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
        var dirB = await _cache.GetExtractedDirectoryAsync(b, VersionOf(b), CancellationToken.None);
        var removed = await _cache.TrimAsync(CancellationToken.None);
        Assert.Equal(0, removed); // both were used a moment ago, a reader may still hold them
        Assert.True(Directory.Exists(dirA));
        Assert.True(Directory.Exists(dirB));
    }

    [Fact]
    public async Task EntryInUseByAnExtractionIsNotTrimmed()
    {
        var archive = Archive();
        _runner.ExtractDelay = TimeSpan.FromMilliseconds(600);
        var pending = _cache.GetExtractedDirectoryAsync(archive, VersionOf(archive), CancellationToken.None);
        await Task.Delay(200);
        var removed = await _cache.TrimAsync(CancellationToken.None); // the temp directory belongs to a running extraction
        Assert.Equal(0, removed);
        var dir = await pending;
        Assert.True(File.Exists(Path.Combine(dir, "page.jpg")));
    }

    [Fact]
    public async Task ConcurrentTrimAndAccessDoNotCorruptEntries()
    {
        var archives = Enumerable.Range(0, 6).Select(i => Archive($"p{i}.cbr")).ToArray();
        var errors = new ConcurrentQueue<Exception>();
        var tasks = archives.SelectMany(a => new[]
        {
            Task.Run(async () =>
            {
                try
                {
                    for (var i = 0; i < 5; i++)
                    {
                        var dir = await _cache.GetExtractedDirectoryAsync(a, VersionOf(a), CancellationToken.None);
                        Assert.True(File.Exists(Path.Combine(dir, "page.jpg")));
                        await _cache.TrimAsync(CancellationToken.None);
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            }),
        });
        await Task.WhenAll(tasks);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task ServiceCanBeBuiltFromDiWithoutTouchingTheDisk()
    {
        // KI singleton rule: no I/O in the constructor, subscription to the event bus is fine
        var fresh = new ExtractCache(_runner, new AppPaths(_temp.P("d2"), _temp.P("c2"), _temp.P("e2")), Options.Create(_options), _events);
        Assert.False(Directory.Exists(_temp.P("e2")));
        fresh.Dispose();
        await Task.CompletedTask;
    }
}
