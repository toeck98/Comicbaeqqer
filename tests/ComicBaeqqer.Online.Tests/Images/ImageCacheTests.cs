using System.Net;
using System.Net.Http.Headers;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Tests.Cache;
using ComicBaeqqer.Online.Tests.ComicVine;
using Microsoft.Extensions.Time.Testing;
using RichardSzalay.MockHttp;

namespace ComicBaeqqer.Online.Tests.Images;

/// <summary>Image cache (spec 05 §8.4, KI-REQ-14, T35-T40, #843, #832, #41, SRC-26).</summary>
public sealed class ImageCacheTests : IDisposable
{
    private const string Url = "https://comicvine.gamespot.com/a/uploads/scale_large/1/cover.jpg";
    private readonly TempData _data = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly MockHttpMessageHandler _http = new();
    private readonly List<Uri> _requests = [];

    public void Dispose() => _data.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Jpeg(int size = 64, byte fill = 1)
    {
        var data = new byte[size];
        Array.Fill(data, fill);
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        return data;
    }

    private static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private ImageCache NewCache(ImageCacheSettings? settings = null, Func<HttpMessageHandler>? handler = null) =>
        new(new MockHttpClientFactory(handler?.Invoke() ?? _http), _data.Paths, new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(new ComicVineSettings(), new OnlineCacheSettings(), settings ?? new ImageCacheSettings())), _time);

    private void Serve(byte[] body, string contentType = "image/jpeg", HttpStatusCode status = HttpStatusCode.OK)
    {
        _http.Clear();
        _http.When("*").Respond(req =>
        {
            lock (_requests)
            {
                _requests.Add(req.RequestUri!);
            }

            var content = new ByteArrayContent(body);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            return new HttpResponseMessage(status) { Content = content };
        });
    }

    [Fact]
    public async Task Download_ReturnsImage_ThenServedFromCache()
    {
        var bytes = Jpeg();
        Serve(bytes);
        var cache = NewCache();
        var first = await cache.GetAsync(Url, Ct);
        Assert.True(first.Success);
        Assert.Equal(bytes, first.Data);
        Assert.Equal("image/jpeg", first.ContentType);
        Assert.False(first.FromCache);
        var second = await NewCache().GetAsync(Url, Ct); // new instance: the cache is on disk
        Assert.True(second.FromCache);
        Assert.Equal(bytes, second.Data);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Storage_IsHashedFile_WithRelativeIndexPath()
    {
        Serve(Png(), "image/png");
        await NewCache().GetAsync(Url, Ct);
        var file = Assert.Single(Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*", SearchOption.AllDirectories));
        Assert.EndsWith(".png", file, StringComparison.Ordinal);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Url))).ToLowerInvariant();
        Assert.Equal(hash + ".png", Path.GetFileName(file));
        Assert.Equal(hash[..2], Path.GetFileName(Path.GetDirectoryName(file)!));
        Assert.Empty(Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*.tmp", SearchOption.AllDirectories));
        using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + _data.Paths.CacheDatabase + ";Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT file FROM Images;";
        Assert.Equal(hash[..2] + "/" + hash + ".png", cmd.ExecuteScalar());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ImageFetchFailure.NotFound)]
    [InlineData(HttpStatusCode.Gone, ImageFetchFailure.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError, ImageFetchFailure.Network)]
    [InlineData(HttpStatusCode.Forbidden, ImageFetchFailure.Network)]
    [InlineData(HttpStatusCode.TooManyRequests, ImageFetchFailure.Network)]
    public async Task NonSuccessStatus_IsAFailure_AndNotCached_T35(HttpStatusCode status, ImageFetchFailure expected)
    {
        Serve(Jpeg(), "image/jpeg", status);
        var cache = NewCache();
        var result = await cache.GetAsync(Url, Ct);
        Assert.False(result.Success);
        Assert.Equal(expected, result.Failure);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Message, StringComparison.Ordinal);
        Assert.Contains(Url, result.Message, StringComparison.Ordinal);
        await cache.GetAsync(Url, Ct);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task HtmlBody_WithHtmlContentType_IsNotAnImage()
    {
        Serve("<html>Error</html>"u8.ToArray(), "text/html");
        var result = await NewCache().GetAsync(Url, Ct);
        Assert.Equal(ImageFetchFailure.NotAnImage, result.Failure);
        Assert.Contains("text/html", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HtmlBody_WithImageContentType_IsStillNotAnImage()
    {
        Serve("<html>Error</html>"u8.ToArray(), "image/jpeg");
        var result = await NewCache().GetAsync(Url, Ct);
        Assert.Equal(ImageFetchFailure.NotAnImage, result.Failure);
        Assert.Empty(Directory.Exists(_data.Paths.ImageCacheDirectory) ? Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task OctetStream_WithImageMagic_IsAccepted()
    {
        Serve(Png(), "application/octet-stream");
        var result = await NewCache().GetAsync(Url, Ct);
        Assert.True(result.Success);
        Assert.Equal("image/png", result.ContentType);
    }

    [Fact]
    public async Task EmptyBody_IsNotAnImage()
    {
        Serve([]);
        Assert.Equal(ImageFetchFailure.NotAnImage, (await NewCache().GetAsync(Url, Ct)).Failure);
    }

    [Fact]
    public async Task Oversize_ByContentLength_IsTooLarge()
    {
        Serve(Jpeg(2 * 1024 * 1024));
        var result = await NewCache(new ImageCacheSettings { MaxImageSizeMb = 1 }).GetAsync(Url, Ct);
        Assert.Equal(ImageFetchFailure.TooLarge, result.Failure);
    }

    private sealed class UnknownLengthContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Oversize_WithoutContentLength_IsStoppedWhileStreaming()
    {
        _http.Clear();
        _http.When("*").Respond(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(Jpeg(2 * 1024 * 1024)) }));
        var result = await NewCache(new ImageCacheSettings { MaxImageSizeMb = 1 }).GetAsync(Url, Ct);
        Assert.Equal(ImageFetchFailure.TooLarge, result.Failure);
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public async Task Stalled_Download_TimesOut_T35()
    {
        var handler = new HangingHandler();
        var cache = NewCache(new ImageCacheSettings { TimeoutSeconds = 30 }, () => handler);
        var task = cache.GetAsync(Url, Ct);
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        _time.Advance(TimeSpan.FromSeconds(31));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(ImageFetchFailure.Timeout, result.Failure);
        Assert.Contains("30", result.Message, StringComparison.Ordinal);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No such host is known");
    }

    [Fact]
    public async Task NetworkError_IsAResult_NotAnException()
    {
        var result = await NewCache(handler: () => new ThrowingHandler()).GetAsync(Url, Ct);
        Assert.Equal(ImageFetchFailure.Network, result.Failure);
        Assert.Contains(Url, result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://comicvine.gamespot.com/a.jpg", true)]
    [InlineData("http://comicvine.gamespot.com/a.jpg", true)]
    [InlineData("https://COMICVINE.gamespot.com/a.jpg", true)]
    [InlineData("https://static.comicvine.gamespot.com/a.jpg", true)]
    [InlineData("https://1.cbsistatic.com/img/a.jpg", true)]
    [InlineData("https://cbsistatic.com/a.jpg", false)]
    [InlineData("https://evil.example.com/a.jpg", false)]
    [InlineData("https://comicvine.gamespot.com.evil.com/a.jpg", false)]
    [InlineData("https://evilcomicvine.gamespot.com/a.jpg", false)]
    [InlineData("https://user:pw@comicvine.gamespot.com/a.jpg", false)]
    [InlineData("ftp://comicvine.gamespot.com/a.jpg", false)]
    [InlineData("file:///C:/secret.jpg", false)]
    [InlineData("http://127.0.0.1/a.jpg", false)]
    [InlineData("http://localhost/a.jpg", false)]
    [InlineData("/relative/a.jpg", false)]
    [InlineData("", false)]
    public void IsAllowed_SchemeAndHostAllowList(string url, bool expected) => Assert.Equal(expected, NewCache().IsAllowed(url));

    [Fact]
    public async Task BlockedUrl_NeverReachesTheNetwork()
    {
        Serve(Jpeg());
        var result = await NewCache().GetAsync("https://evil.example.com/a.jpg", Ct);
        Assert.Equal(ImageFetchFailure.Blocked, result.Failure);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task CustomAllowList_IsHonoured()
    {
        Serve(Jpeg());
        var cache = NewCache(new ImageCacheSettings { AllowedHosts = ["images.example.org", "*.cdn.example.org"] });
        Assert.True((await cache.GetAsync("https://images.example.org/a.jpg", Ct)).Success);
        Assert.True((await cache.GetAsync("https://x.cdn.example.org/a.jpg", Ct)).Success);
        Assert.Equal(ImageFetchFailure.Blocked, (await cache.GetAsync(Url, Ct)).Failure);
    }

    private sealed class RedirectedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Jpeg()),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://169.254.169.254/latest/meta-data"),
            });
    }

    [Fact]
    public async Task RedirectToDisallowedHost_IsBlocked()
    {
        var result = await NewCache(handler: () => new RedirectedHandler()).GetAsync(Url, Ct);
        Assert.Equal(ImageFetchFailure.Blocked, result.Failure);
    }

    private string CachedFile() => Assert.Single(Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*", SearchOption.AllDirectories));

    [Fact]
    public async Task CorruptCachedFile_IsPurged_AndRefetched_KiReq14()
    {
        Serve(Jpeg());
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        await File.WriteAllTextAsync(CachedFile(), "<html>not an image</html>", Ct);
        var result = await cache.GetAsync(Url, Ct);
        Assert.True(result.Success);
        Assert.False(result.FromCache);
        Assert.Equal(2, _requests.Count);
        Assert.Equal(Jpeg(), await File.ReadAllBytesAsync(CachedFile(), Ct)); // healed, not just ignored
        Assert.True((await cache.GetAsync(Url, Ct)).FromCache);
    }

    [Fact]
    public async Task TruncatedCachedFile_IsDetectedBySize()
    {
        Serve(Jpeg(1000));
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        await using (var fs = new FileStream(CachedFile(), FileMode.Open, FileAccess.Write))
        {
            fs.SetLength(500);
        }

        Assert.False((await cache.GetAsync(Url, Ct)).FromCache);
    }

    [Fact]
    public async Task MissingCachedFile_IsRefetched()
    {
        Serve(Jpeg());
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        File.Delete(CachedFile());
        var result = await cache.GetAsync(Url, Ct);
        Assert.True(result.Success);
        Assert.False(result.FromCache);
        Assert.Single(Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task MissingTable_IsRecreated_T38()
    {
        Serve(Jpeg());
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        _data.Execute("DROP TABLE Images;");
        var result = await cache.GetAsync(Url, Ct);
        Assert.True(result.Success);
        Assert.True((await cache.GetAsync(Url, Ct)).FromCache);
    }

    [Fact]
    public async Task DeletedDatabaseFile_DoesNotBreakFetching()
    {
        Serve(Jpeg());
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(_data.Paths.CacheDatabase, new string('z', 2048), Ct);
        File.Delete(_data.Paths.CacheDatabase + "-wal");
        File.Delete(_data.Paths.CacheDatabase + "-shm");
        Assert.True((await NewCache().GetAsync(Url, Ct)).Success);
    }

    [Fact]
    public async Task CachingFailure_StillDeliversTheDownloadedImage_T39()
    {
        Serve(Jpeg());
        Directory.CreateDirectory(Path.GetDirectoryName(_data.Paths.ImageCacheDirectory)!);
        await File.WriteAllTextAsync(_data.Paths.ImageCacheDirectory, "a file where the cache directory should be", Ct);
        var result = await NewCache().GetAsync(Url, Ct);
        Assert.True(result.Success);
        Assert.Equal(Jpeg(), result.Data);
    }

    [Fact]
    public async Task ConcurrentRequestsForTheSameUrl_DownloadOnce()
    {
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var count = 0;
        _http.When("*").Respond(async () =>
        {
            Interlocked.Increment(ref count);
            started.TrySetResult();
            await gate.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg()) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } } };
        });
        var cache = NewCache();
        var tasks = Enumerable.Range(0, 10).Select(_ => cache.GetAsync(Url, Ct)).ToArray();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await Task.Delay(50, Ct);
        gate.SetResult();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.True(r.Success));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task DifferentUrls_NeverMixUpData_T36()
    {
        _http.When("*").Respond(req =>
        {
            var fill = req.RequestUri!.AbsolutePath.EndsWith("a.jpg", StringComparison.Ordinal) ? (byte)1 : (byte)2;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg(32, fill)) };
        });
        var cache = NewCache();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => cache.GetAsync("https://comicvine.gamespot.com/" + (i % 2 == 0 ? "a.jpg" : "b.jpg"), Ct)));
        for (var i = 0; i < results.Length; i++)
        {
            Assert.Equal(i % 2 == 0 ? (byte)1 : (byte)2, results[i].Data![10]);
        }
    }

    [Fact]
    public async Task OneCallerCancelling_DoesNotFailTheOthers()
    {
        var gate = new TaskCompletionSource();
        _http.When("*").Respond(async () =>
        {
            await gate.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg()) };
        });
        var cache = NewCache();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = cache.GetAsync(Url, cts.Token);
        var other = cache.GetAsync(Url, Ct);
        await Task.Delay(50, Ct);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        gate.SetResult();
        Assert.True((await other).Success);
    }

    [Fact]
    public async Task Evict_RemovesEntriesNotAccessedForTheMaxAge()
    {
        Serve(Jpeg());
        var cache = NewCache(new ImageCacheSettings { MaxAgeDays = 30 });
        await cache.GetAsync(Url, Ct);
        _time.Advance(TimeSpan.FromDays(10));
        Assert.Equal(0, await cache.EvictAsync(Ct));
        _time.Advance(TimeSpan.FromDays(21));
        Assert.Equal(1, await cache.EvictAsync(Ct));
        Assert.Empty(Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*", SearchOption.AllDirectories));
        Assert.False((await cache.GetAsync(Url, Ct)).FromCache);
    }

    [Fact]
    public async Task Evict_ReadsRefreshLastAccess()
    {
        Serve(Jpeg());
        var cache = NewCache(new ImageCacheSettings { MaxAgeDays = 30 });
        await cache.GetAsync(Url, Ct);
        _time.Advance(TimeSpan.FromDays(20));
        Assert.True((await cache.GetAsync(Url, Ct)).FromCache); // touches the entry
        _time.Advance(TimeSpan.FromDays(20));
        Assert.Equal(0, await cache.EvictAsync(Ct));
    }

    [Fact]
    public async Task Evict_BoundsTheTotalSize_LeastRecentlyUsedFirst()
    {
        _http.When("*").Respond(req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg(400 * 1024, (byte)(req.RequestUri!.AbsolutePath.Length % 200))) });
        var cache = NewCache(new ImageCacheSettings { MaxSizeMb = 1 });
        string[] urls = ["https://comicvine.gamespot.com/1.jpg", "https://comicvine.gamespot.com/22.jpg", "https://comicvine.gamespot.com/333.jpg"];
        foreach (var u in urls)
        {
            await cache.GetAsync(u, Ct);
            _time.Advance(TimeSpan.FromMinutes(5));
        }

        _time.Advance(TimeSpan.FromHours(2));
        Assert.True((await cache.GetAsync(urls[0], Ct)).FromCache); // touched: now the most recently used
        Assert.Equal(1, await cache.EvictAsync(Ct)); // 3 x 400 KB = 1.2 MB > 1 MB cap
        Assert.True((await cache.GetAsync(urls[0], Ct)).FromCache);
        Assert.True((await cache.GetAsync(urls[2], Ct)).FromCache);
        Assert.False((await cache.GetAsync(urls[1], Ct)).FromCache); // least recently used was evicted
    }

    [Fact]
    public async Task Evict_Removes_OrphanFiles_AndRowsWithoutFile()
    {
        Serve(Jpeg());
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        var orphanDir = Path.Combine(_data.Paths.ImageCacheDirectory, "zz");
        Directory.CreateDirectory(orphanDir);
        var oldOrphan = Path.Combine(orphanDir, "old.jpg");
        var freshOrphan = Path.Combine(orphanDir, "fresh.jpg");
        var oldTemp = Path.Combine(orphanDir, "x.tmp");
        await File.WriteAllBytesAsync(oldOrphan, Jpeg(), Ct);
        await File.WriteAllBytesAsync(freshOrphan, Jpeg(), Ct);
        await File.WriteAllBytesAsync(oldTemp, Jpeg(), Ct);
        File.SetLastWriteTimeUtc(oldOrphan, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddHours(-2));
        Assert.Equal(2, await cache.EvictAsync(Ct));
        Assert.False(File.Exists(oldOrphan));
        Assert.False(File.Exists(oldTemp));
        Assert.True(File.Exists(freshOrphan)); // may belong to a download in progress
        File.Delete(CachedFileIn(_data.Paths.ImageCacheDirectory, Path.Combine(orphanDir)));
        Assert.Equal(1, await cache.EvictAsync(Ct)); // row whose file vanished
        Assert.False((await cache.GetAsync(Url, Ct)).FromCache);
    }

    private static string CachedFileIn(string root, string exceptDir) =>
        Directory.EnumerateFiles(root, "*.jpg", SearchOption.AllDirectories).Single(f => !f.StartsWith(exceptDir, StringComparison.Ordinal));

    [Fact]
    public async Task Clear_RemovesRowsAndFiles_AndTheCacheKeepsWorking()
    {
        Serve(Jpeg());
        var cache = NewCache();
        await cache.GetAsync(Url, Ct);
        await cache.GetAsync("https://comicvine.gamespot.com/other.jpg", Ct);
        await cache.ClearAsync(Ct);
        Assert.Empty(Directory.EnumerateFiles(_data.Paths.ImageCacheDirectory, "*", SearchOption.AllDirectories));
        Assert.False((await cache.GetAsync(Url, Ct)).FromCache);
        Assert.True((await cache.GetAsync(Url, Ct)).FromCache);
    }

    [Fact]
    public async Task Clear_BeforeAnythingWasCached_DoesNotThrow()
    {
        await NewCache().ClearAsync(Ct);
        Assert.True(Directory.Exists(_data.Paths.ImageCacheDirectory));
    }

    [Fact]
    public async Task EmptyOrBlankUrl_IsBlocked()
    {
        Assert.Equal(ImageFetchFailure.Blocked, (await NewCache().GetAsync("  ", Ct)).Failure);
    }

    [Fact]
    public async Task ApiKeyInImageUrl_IsRedactedInMessages()
    {
        Serve(Jpeg(), "image/jpeg", HttpStatusCode.NotFound);
        var result = await NewCache().GetAsync(Url + "?api_key=SECRET123", Ct);
        Assert.DoesNotContain("SECRET123", result.Message, StringComparison.Ordinal);
    }
}
