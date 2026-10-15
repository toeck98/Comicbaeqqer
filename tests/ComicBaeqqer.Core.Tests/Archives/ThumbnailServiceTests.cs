using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SkiaSharp;

namespace ComicBaeqqer.Core.Tests.Archives;

public sealed class ThumbnailServiceTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "cbq-thumbs-" + Guid.NewGuid().ToString("N"));
    private readonly IAppPaths _paths = Substitute.For<IAppPaths>();

    public ThumbnailServiceTests() => _paths.ThumbnailDirectory.Returns(_cache);

    public void Dispose()
    {
        _h.Dispose();
        try
        {
            Directory.Delete(_cache, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    private static byte[] Image(int w, int h, SKEncodedImageFormat format = SKEncodedImageFormat.Png, bool alpha = false)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, alpha ? SKAlphaType.Premul : SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(alpha ? new SKColor(255, 0, 0, 100) : SKColors.CornflowerBlue);
            using var paint = new SKPaint { Color = SKColors.Orange };
            canvas.DrawCircle(w / 2f, h / 2f, Math.Min(w, h) / 3f, paint);
        }

        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(format, 90).ToArray();
    }

    private string Zip(string name, params (string Name, byte[] Data)[] entries) => ZipFixtures.Build(Path.Combine(_h.Root.Root, name), entries);

    private ThumbnailService Service(IComicArchiveFactory? factory = null, IFileEventBus? bus = null) =>
        new(factory ?? _h.Factory, _paths, bus ?? _h.Events, NullLogger<ThumbnailService>.Instance);

    private int CacheFiles() => Directory.Exists(_cache) ? Directory.GetFiles(_cache).Length : 0;

    [Fact]
    public async Task ScalesDownKeepingAspectRatioAndCaches()
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 600)));
        using var svc = Service();
        var r = await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        Assert.Null(r.Error);
        Assert.Equal("image/jpeg", r.ContentType);
        Assert.False(string.IsNullOrEmpty(r.ETag));
        using var bmp = SKBitmap.Decode(r.Data);
        Assert.Equal(100, bmp.Width);
        Assert.Equal(150, bmp.Height);
        Assert.Equal(1, CacheFiles());

        var r2 = await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        Assert.Equal(r.Data, r2.Data);
        Assert.Equal(r.ETag, r2.ETag);
        Assert.Equal(1, svc.ProducedCount); // second call served from disk
    }

    [Fact]
    public async Task NeverUpscalesSmallImages()
    {
        var png = Image(50, 80);
        var zip = Zip("a.cbz", ("1.png", png));
        using var svc = Service();
        var r = await svc.GetPageAsync(zip, 0, 300, TestContext.Current.CancellationToken);
        Assert.Equal("image/png", r.ContentType);
        Assert.Equal(png, r.Data);
    }

    [Fact]
    public async Task UnscaledReturnsOriginalBytesWithMagicContentType()
    {
        var jpeg = Image(30, 30, SKEncodedImageFormat.Jpeg);
        var zip = Zip("a.cbz", ("1.jpg", jpeg));
        using var svc = Service();
        var r = await svc.GetPageAsync(zip, 0, null, TestContext.Current.CancellationToken);
        Assert.Equal(jpeg, r.Data);
        Assert.Equal("image/jpeg", r.ContentType);
        Assert.Equal(0, CacheFiles());
    }

    [Fact]
    public async Task TransparentImagesAreEncodedAsWebp()
    {
        var zip = Zip("a.cbz", ("1.png", Image(300, 200, alpha: true)));
        using var svc = Service();
        var r = await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        Assert.Equal("image/webp", r.ContentType);
        using var bmp = SKBitmap.Decode(r.Data);
        Assert.Equal(100, bmp.Width);
    }

    [Fact]
    public async Task CorruptImageYieldsPlaceholderWithoutThrowing()
    {
        // KI-REQ-14, #817, #732
        var corrupt = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8 };
        var zip = Zip("a.cbz", ("1.png", corrupt), ("2.png", Image(100, 100)));
        using var svc = Service();
        var r = await svc.GetPageAsync(zip, 0, 64, TestContext.Current.CancellationToken);
        Assert.NotNull(r.Error);
        Assert.False(r.NotFound);
        Assert.NotNull(r.Data);
        Assert.Equal("image/png", r.ContentType);
        using (var ph = SKBitmap.Decode(r.Data))
        {
            Assert.NotNull(ph);
        }

        Assert.Equal(0, CacheFiles()); // failures are never cached
        var ok = await svc.GetPageAsync(zip, 1, 64, TestContext.Current.CancellationToken);
        Assert.Null(ok.Error);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 1, 2, 3 })]
    public async Task GarbageAndEmptyDataYieldPlaceholder(byte[] data)
    {
        var zip = Zip("a.cbz", ("1.jpg", data));
        using var svc = Service();
        var r = await svc.GetPageAsync(zip, 0, 64, TestContext.Current.CancellationToken);
        Assert.NotNull(r.Error);
        Assert.NotNull(r.Data);
    }

    [Fact]
    public async Task OutOfRangeAndMissingFileAreNotFound()
    {
        var zip = Zip("a.cbz", ("1.png", Image(10, 10)));
        using var svc = Service();
        Assert.True((await svc.GetPageAsync(zip, 5, 64, TestContext.Current.CancellationToken)).NotFound);
        Assert.True((await svc.GetPageAsync(zip, -1, 64, TestContext.Current.CancellationToken)).NotFound);
        var missing = await svc.GetPageAsync(Path.Combine(_h.Root.Root, "nope.cbz"), 0, 64, TestContext.Current.CancellationToken);
        Assert.True(missing.NotFound);
        Assert.Null(missing.Data);
    }

    [Fact]
    public async Task ParallelRequestsForTheSameThumbnailProduceOnce()
    {
        var zip = Zip("a.cbz", ("1.png", Image(800, 800)));
        using var svc = Service();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => svc.GetPageAsync(zip, 0, 120, TestContext.Current.CancellationToken)));
        Assert.All(results, r => Assert.Null(r.Error));
        Assert.All(results, r => Assert.Equal(results[0].Data, r.Data));
        Assert.Equal(1, svc.ProducedCount);
        Assert.Equal(1, CacheFiles());
    }

    [Fact]
    public async Task CancelledTokenThrowsAndPendingWaiterCancels()
    {
        var zip = Zip("a.cbz", ("1.png", Image(100, 100)));
        using var svc = Service();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.GetPageAsync(zip, 0, 50, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.GetCoverAsync(zip, 50, cts.Token));
    }

    [Fact]
    public async Task ChangedEventInvalidatesCacheAndNewContentIsServed()
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 400)));
        using var svc = Service();
        var first = await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        Assert.Equal(1, CacheFiles());

        _h.Events.Publish(new FileEvent(FileEventKind.Changed, zip));
        Assert.Equal(0, CacheFiles());

        File.Delete(zip);
        Zip("a.cbz", ("1.png", Image(500, 250)));
        File.SetLastWriteTimeUtc(zip, DateTime.UtcNow.AddMinutes(5));
        var second = await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        using var bmp = SKBitmap.Decode(second.Data);
        Assert.Equal(50, bmp.Height);
        Assert.NotEqual(first.ETag, second.ETag);
    }

    [Theory]
    [InlineData(FileEventKind.Deleted)]
    [InlineData(FileEventKind.Moved)]
    public async Task DeletedAndMovedEventsInvalidate(FileEventKind kind)
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 400)));
        using var svc = Service();
        await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        _h.Events.Publish(new FileEvent(kind, zip, kind == FileEventKind.Moved ? zip + ".new" : null));
        Assert.Equal(0, CacheFiles());
    }

    [Fact]
    public async Task InvalidateOnlyRemovesThatArchive()
    {
        var a = Zip("a.cbz", ("1.png", Image(400, 400)));
        var b = Zip("b.cbz", ("1.png", Image(400, 400)));
        using var svc = Service();
        await svc.GetPageAsync(a, 0, 100, TestContext.Current.CancellationToken);
        await svc.GetPageAsync(a, 0, 200, TestContext.Current.CancellationToken);
        await svc.GetPageAsync(b, 0, 100, TestContext.Current.CancellationToken);
        Assert.Equal(3, CacheFiles());
        svc.Invalidate(a);
        Assert.Equal(1, CacheFiles());
    }

    [Fact]
    public async Task DisposedServiceNoLongerReactsToEvents()
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 400)));
        var svc = Service();
        await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        svc.Dispose();
        _h.Events.Publish(new FileEvent(FileEventKind.Changed, zip));
        Assert.Equal(1, CacheFiles());
    }

    [Fact]
    public async Task CorruptCacheEntryIsPurgedAndRegenerated()
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 400)));
        using var svc = Service();
        await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        var file = Directory.GetFiles(_cache).Single();
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        var r = await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        Assert.Null(r.Error);
        Assert.Equal("image/jpeg", r.ContentType);
        Assert.Equal(2, svc.ProducedCount);
    }

    [Fact]
    public async Task TrimRemovesLeastRecentlyUsedAndOrphans()
    {
        var zip = Zip("a.cbz", ("1.png", Image(600, 600)), ("2.png", Image(600, 600)), ("3.png", Image(600, 600)));
        using var svc = Service();
        for (var i = 0; i < 3; i++)
        {
            await svc.GetPageAsync(zip, i, 200, TestContext.Current.CancellationToken);
        }

        var files = Directory.GetFiles(_cache).Select(f => new FileInfo(f)).ToList();
        Assert.Equal(3, files.Count);
        // age two entries; touch the third by reading it again
        var now = DateTime.UtcNow;
        var cold = await svc.GetPageAsync(zip, 0, 200, TestContext.Current.CancellationToken); // keeps page 0 hot
        Assert.NotNull(cold.Data);
        foreach (var f in files)
        {
            File.SetLastWriteTimeUtc(f.FullName, now.AddHours(-3));
        }

        await svc.GetPageAsync(zip, 0, 200, TestContext.Current.CancellationToken); // refresh LRU stamp of page 0
        File.WriteAllText(Path.Combine(_cache, "junk.txt"), "x");
        File.WriteAllText(Path.Combine(_cache, "x_y.123.tmp"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(_cache, "x_y.123.tmp"), now.AddHours(-5));

        var hot = Directory.GetFiles(_cache, "*.jpg").Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc).First();
        var removed = await svc.TrimAsync(hot.Length + 10, TestContext.Current.CancellationToken);
        Assert.Equal(4, removed); // two cold entries + junk + stale tmp
        Assert.Equal([hot.Name], Directory.GetFiles(_cache).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public async Task TrimWithZeroLimitEmptiesCacheAndMissingDirectoryIsFine()
    {
        using var svc = Service();
        Assert.Equal(0, await svc.TrimAsync(0, TestContext.Current.CancellationToken));
        var zip = Zip("a.cbz", ("1.png", Image(400, 400)));
        await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        Assert.Equal(1, await svc.TrimAsync(0, TestContext.Current.CancellationToken));
        Assert.Equal(0, CacheFiles());
    }

    [Fact]
    public async Task TrimHonoursCancellation()
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 400)));
        using var svc = Service();
        await svc.GetPageAsync(zip, 0, 100, TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.TrimAsync(0, cts.Token));
    }

    [Fact]
    public async Task CoverWithoutTagsUsesFirstPage()
    {
        var zip = Zip("a.cbz", ("1.png", Image(400, 600)), ("2.png", Image(300, 300)));
        using var svc = Service();
        var r = await svc.GetCoverAsync(zip, 100, TestContext.Current.CancellationToken);
        using var bmp = SKBitmap.Decode(r.Data);
        Assert.Equal(150, bmp.Height);
    }

    [Fact]
    public async Task CoverUsesFrontCoverPageOfComicInfo()
    {
        var path = Zip("a.cbz", ("1.png", Image(100, 100)));
        var meta = new GenericMetadata();
        meta.Pages.Add(new PageInfo { ArchiveIndex = 0, Type = PageType.Story });
        meta.Pages.Add(new PageInfo { ArchiveIndex = 1, Type = PageType.FrontCover });
        var archive = Substitute.For<IComicArchive>();
        archive.PageCount.Returns(2);
        archive.HasTags(ComicInfoFormat.FormatId).Returns(true);
        archive.ReadTagsAsync(ComicInfoFormat.FormatId, Arg.Any<CancellationToken>()).Returns(new TagReadResult(meta, []));
        archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(c => new PageReadResult(c.Arg<int>(), "p", Image(10 + c.Arg<int>(), 10), "image/png", null));
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(path).Returns(archive);
        using var svc = Service(factory);
        var r = await svc.GetCoverAsync(path, null, TestContext.Current.CancellationToken);
        using var bmp = SKBitmap.Decode(r.Data);
        Assert.Equal(11, bmp.Width);
    }

    [Fact]
    public async Task CoverFallsBackToPageZeroWhenTagsAreBroken()
    {
        var path = Zip("a.cbz", ("1.png", Image(100, 100)));
        var archive = Substitute.For<IComicArchive>();
        archive.PageCount.Returns(2);
        archive.HasTags(Arg.Any<string>()).Returns(true);
        archive.ReadTagsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(TagReadResult.Failed("bad"));
        archive.ReadPageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(c => new PageReadResult(c.Arg<int>(), "p", Image(10 + c.Arg<int>(), 10), "image/png", null));
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(path).Returns(archive);
        using var svc = Service(factory);
        var r = await svc.GetCoverAsync(path, null, TestContext.Current.CancellationToken);
        using var bmp = SKBitmap.Decode(r.Data);
        Assert.Equal(10, bmp.Width);
    }

    [Fact]
    public async Task ArchiveOpenFailureDoesNotThrow()
    {
        var path = Zip("a.cbz", ("1.png", Image(100, 100)));
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(path).Returns(_ => throw new InvalidOperationException("boom"));
        using var svc = Service(factory);
        var r = await svc.GetPageAsync(path, 0, 50, TestContext.Current.CancellationToken);
        Assert.NotNull(r.Error);
        Assert.NotNull(r.Data);
    }

    [Fact]
    public void ConstructorDoesNoIo()
    {
        using var svc = Service();
        Assert.False(Directory.Exists(_cache));
    }

    [Fact]
    public void ImageHeaderReaderReadsSizesOfGeneratedImages()
    {
        foreach (var format in new[] { SKEncodedImageFormat.Png, SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Webp })
        {
            Assert.True(ImageHeaderReader.TryGetSize(Image(37, 53, format), out var w, out var h), format.ToString());
            Assert.Equal((37, 53), (w, h));
        }

        Assert.False(ImageHeaderReader.TryGetSize([1, 2, 3], out _, out _));
    }
}
