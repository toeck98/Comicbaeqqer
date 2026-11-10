using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class MetadataIndexingServiceTests : IDisposable
{
    private readonly List<MetadataIndexingService> _services = [];
    private readonly CancellationTokenSource _lifetime = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _lifetime.Cancel();
        foreach (var s in _services)
        {
            s.Dispose();
        }
    }

    private static IndexEntry EntryFor(string path) => new()
    {
        Location = new FileLocation("Lib", Path.GetFileName(path)),
        Version = new FileVersion(1, DateTime.UtcNow),
    };

    private (MetadataIndexingService Service, IMetadataIndex Index) Create(IMetadataIndex? index = null, int parallelism = 4, bool start = true)
    {
        index ??= Substitute.For<IMetadataIndex>();
        var settings = Substitute.For<ComicBaeqqer.Tagging.Settings.ISettingsStore>();
        var app = new ComicBaeqqer.Tagging.Settings.AppSettings();
        app.Explorer.IndexParallelism = parallelism;
        settings.Current.Returns(app);
        var service = new MetadataIndexingService(index, NullLogger<MetadataIndexingService>.Instance, settings);
        _services.Add(service);
        if (start)
        {
            _ = service.StartAsync(_lifetime.Token);
        }

        return (service, index);
    }

    private static Task<T> Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task IndexesRequestedFilesAndRaisesIndexed()
    {
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => Task.FromResult(EntryFor(ci.Arg<string>())));
        var (service, _) = Create(index);
        var seen = new List<string>();
        service.Indexed += e => { lock (seen) { seen.Add(e.Location.RelativePath); } };

        service.Request(["/x/a.cbz", "/x/b.cbz"], IndexPriority.Visible, Ct);
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(["a.cbz", "b.cbz"], seen.Order().ToArray());
        Assert.Equal(0, service.PendingCount);
    }

    [Fact]
    public void RefreshedRowsOfTheIndexAreRaisedAsIndexedForOpenLists()
    {
        var index = Substitute.For<IMetadataIndex, IIndexRowRefreshNotifier>();
        var (service, _) = Create(index, start: false);
        var seen = new List<IndexEntry>();
        service.Indexed += seen.Add;
        var entry = EntryFor("/x/a.cbz");

        ((IIndexRowRefreshNotifier)index).RowRefreshed += Raise.Event<Action<IndexEntry>>(entry);

        Assert.Same(entry, Assert.Single(seen));
    }

    [Fact]
    public async Task VisibleBeforeNormalBeforeBackground()
    {
        var order = new List<string>();
        var gate = new TaskCompletionSource();
        var first = new TaskCompletionSource();
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async ci =>
        {
            var path = ci.Arg<string>();
            lock (order) { order.Add(path); }
            if (path == "/hold")
            {
                first.TrySetResult();
                await gate.Task;
            }

            return EntryFor(path);
        });
        var (service, _) = Create(index, parallelism: 1);

        service.Request(["/hold"], IndexPriority.Normal, Ct);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        service.Request(["/bg1", "/bg2"], IndexPriority.Background, Ct);
        service.Request(["/n1"], IndexPriority.Normal, Ct);
        service.Request(["/v1", "/v2"], IndexPriority.Visible, Ct);
        gate.SetResult();
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(["/hold", "/v1", "/v2", "/n1", "/bg1", "/bg2"], order);
    }

    [Fact]
    public async Task RequestingAgainWithHigherPriorityPromotes()
    {
        var order = new List<string>();
        var gate = new TaskCompletionSource();
        var first = new TaskCompletionSource();
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async ci =>
        {
            var path = ci.Arg<string>();
            lock (order) { order.Add(path); }
            if (path == "/hold")
            {
                first.TrySetResult();
                await gate.Task;
            }

            return EntryFor(path);
        });
        var (service, _) = Create(index, parallelism: 1);

        service.Request(["/hold"], IndexPriority.Normal, Ct);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        service.Request(["/a", "/b"], IndexPriority.Background, Ct);
        service.Request(["/b"], IndexPriority.Visible, Ct);
        gate.SetResult();
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(["/hold", "/b", "/a"], order);
    }

    [Fact]
    public async Task AtMostConfiguredParallelism()
    {
        var current = 0;
        var max = 0;
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async ci =>
        {
            var now = Interlocked.Increment(ref current);
            int seen;
            do
            {
                seen = Volatile.Read(ref max);
            }
            while (now > seen && Interlocked.CompareExchange(ref max, now, seen) != seen);
            await Task.Delay(30);
            Interlocked.Decrement(ref current);
            return EntryFor(ci.Arg<string>());
        });
        var (service, _) = Create(index, parallelism: 3);

        service.Request(Enumerable.Range(0, 15).Select(i => $"/f{i}"), IndexPriority.Normal, Ct);
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Equal(3, max);
        await index.Received(15).IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellingScopeDropsOnlyThatCallersQueuedFiles()
    {
        var done = new List<string>();
        var gate = new TaskCompletionSource();
        var first = new TaskCompletionSource();
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async ci =>
        {
            var path = ci.Arg<string>();
            if (path == "/hold")
            {
                first.TrySetResult();
                await gate.Task;
            }

            lock (done) { done.Add(path); }
            return EntryFor(path);
        });
        var (service, _) = Create(index, parallelism: 1);

        service.Request(["/hold"], IndexPriority.Normal, Ct);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        using var left = new CancellationTokenSource();
        service.Request(["/gone1", "/gone2", "/shared"], IndexPriority.Normal, left.Token);
        service.Request(["/stay", "/shared"], IndexPriority.Normal, Ct);
        await left.CancelAsync();
        gate.SetResult();
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(["/hold", "/shared", "/stay"], done);
    }

    [Fact]
    public async Task AlreadyCancelledScopeEnqueuesNothing()
    {
        var (service, index) = Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        service.Request(["/a"], IndexPriority.Visible, cts.Token);
        Assert.Equal(0, service.PendingCount);
        await index.DidNotReceive().IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailingFileDoesNotStopTheQueue()
    {
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync("/bad", Arg.Any<CancellationToken>()).Returns<Task<IndexEntry>>(_ => throw new IOException("boom"));
        index.IndexFileAsync("/good", Arg.Any<CancellationToken>()).Returns(ci => Task.FromResult(EntryFor("/good")));
        var (service, _) = Create(index, parallelism: 1);
        var raised = new TaskCompletionSource<IndexEntry>();
        service.Indexed += e => raised.TrySetResult(e);

        service.Request(["/bad", "/good"], IndexPriority.Normal, Ct);

        Assert.Equal("good", (await Wait(raised.Task)).Location.RelativePath);
    }

    [Fact]
    public async Task ThrowingIndexedHandlerDoesNotBreakOthers()
    {
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => Task.FromResult(EntryFor(ci.Arg<string>())));
        var (service, _) = Create(index);
        var raised = new TaskCompletionSource();
        service.Indexed += _ => throw new InvalidOperationException("handler");
        service.Indexed += _ => raised.TrySetResult();

        service.Request(["/a"], IndexPriority.Normal, Ct);

        await raised.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task RequestBeforeStartIsServedAfterStart()
    {
        var index = Substitute.For<IMetadataIndex>();
        index.IndexFileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => Task.FromResult(EntryFor(ci.Arg<string>())));
        var (service, _) = Create(index, start: false);
        var raised = new TaskCompletionSource();
        service.Indexed += _ => raised.TrySetResult();
        service.Request(["/a"], IndexPriority.Normal, Ct);
        await Task.Delay(50, Ct);
        Assert.False(raised.Task.IsCompleted);

        _ = service.StartAsync(_lifetime.Token);
        await raised.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task FilesWithValidRowAreNotReadAgain()
    {
        using var f = new IndexFixture();
        f.BuildZip("a.cbz", 2, ("Series", "S"));
        f.BuildZip("b.cbz", 2, ("Series", "T"));
        await File.WriteAllBytesAsync(f.P("broken.cbz"), [1, 2, 3, 4], Ct);
        var service = new MetadataIndexingService(f.Index, NullLogger<MetadataIndexingService>.Instance, f.Settings, f.Policy);
        _services.Add(service);
        _ = service.StartAsync(_lifetime.Token);
        var raised = new List<string>();
        service.Indexed += e => { lock (raised) { raised.Add(e.Location.RelativePath); } };
        string[] all = [f.P("a.cbz"), f.P("b.cbz"), f.P("broken.cbz")];

        service.Request(all, IndexPriority.Visible, Ct);
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);
        Assert.Equal(["a.cbz", "b.cbz", "broken.cbz"], raised.Order().ToArray());

        // Second pass: valid rows (including the stored read error) are skipped, a changed file is read again.
        raised.Clear();
        File.AppendAllText(f.P("b.cbz"), "x");
        service.Request(all, IndexPriority.Visible, Ct);
        await service.WaitForIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);
        Assert.Equal(["b.cbz"], raised);
    }
}
