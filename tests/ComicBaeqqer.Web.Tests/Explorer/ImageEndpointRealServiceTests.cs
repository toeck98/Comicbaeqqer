using System.IO.Compression;
using System.Net;
using System.Text;
using ComicBaeqqer.Online.Images;
using Microsoft.Extensions.DependencyInjection;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Image endpoints against the real thumbnail service and the real image cache (no substitutes).</summary>
public sealed class ImageEndpointRealServiceTests : HostTestBase
{
    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(RootDirectory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Thumb(string path, string extra = "") => $"/api/thumb?root=Test&path={Uri.EscapeDataString(path)}{extra}";

    private static string Page(string path, int index, string extra = "") => $"/api/page?root=Test&path={Uri.EscapeDataString(path)}&index={index}{extra}";

    private static byte[] ZipWith(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    private async Task AssertUnreadableAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("image/svg+xml", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Seite nicht lesbar", await response.Content.ReadAsStringAsync(Ct));
        Assert.True(response.Headers.Contains("X-Page-Error"));
        Assert.DoesNotContain(RootDirectory, string.Join(' ', response.Headers.GetValues("X-Page-Error")));
    }

    [Fact]
    public async Task ARealCoverIsServedAsAnImage()
    {
        Write("ok.cbz", ZipWith(("001.png", TestArchives.Page(0)), ("002.png", TestArchives.Page(1))));
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var cover = await client.GetAsync(Thumb("ok.cbz"), Ct);
        using var second = await client.GetAsync(Page("ok.cbz", 1), Ct);

        Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(TestArchives.Page(1), await second.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task ACorruptArchiveGets422NotA404()
    {
        Write("broken.cbz", Encoding.ASCII.GetBytes("this is not a zip file at all"));
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await AssertUnreadableAsync(client, Thumb("broken.cbz"));
        await AssertUnreadableAsync(client, Page("broken.cbz", 0));
    }

    [Fact]
    public async Task ATruncatedArchiveGets422()
    {
        var zip = ZipWith(("001.png", TestArchives.Page(0)), ("002.png", TestArchives.Page(1)));
        Write("cut.cbz", zip[..(zip.Length / 2)]);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await AssertUnreadableAsync(client, Thumb("cut.cbz"));
    }

    [Fact]
    public async Task AnArchiveWithoutAnyImageGets422ForTheCover()
    {
        Write("text.cbz", ZipWith(("readme.txt", Encoding.ASCII.GetBytes("no images here"))));
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await AssertUnreadableAsync(client, Thumb("text.cbz"));
    }

    [Fact]
    public async Task AnEmptyFileGets422()
    {
        Write("empty.cbz", []);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await AssertUnreadableAsync(client, Thumb("empty.cbz"));
    }

    [Fact]
    public async Task APageBeyondTheLastOfAValidArchiveIsStill404()
    {
        Write("ok.cbz", ZipWith(("001.png", TestArchives.Page(0))));
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Page("ok.cbz", 5), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AnImageEntryThatIsNotAnImageGets422()
    {
        Write("fake.cbz", ZipWith(("001.png", Encoding.ASCII.GetBytes("<html>not an image</html>"))));
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await AssertUnreadableAsync(client, Thumb("fake.cbz"));
        await AssertUnreadableAsync(client, Page("fake.cbz", 0));
    }

    [Fact]
    public async Task AMissingFileIs404()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Thumb("nope.cbz"), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- remote images through the real cache ---------------------------------------------------------------------------

    private sealed class CannedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task RealImageCacheServesAnAllowedRemoteCoverAndCachesIt()
    {
        var handler = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TestArchives.Page(9)) { Headers = { ContentType = new("image/png") } } });
        await using var factory = CreateFactory(s => s.AddHttpClient("images").ConfigurePrimaryHttpMessageHandler(() => handler));
        var cache = factory.Services.GetRequiredService<IImageCache>();
        var url = "https://comicvine.gamespot.com/a/uploads/scale_large/1/1/cover.png";
        Assert.True(cache.IsAllowed(url));
        using var client = factory.CreateClient();

        using var first = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString(url), Ct);
        using var second = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString(url), Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("image/png", first.Content.Headers.ContentType!.MediaType);
        Assert.Equal(TestArchives.Page(9), await first.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, handler.Calls); // the second request came from the cache
        Assert.Contains("private", first.Headers.CacheControl!.ToString());
        Assert.Contains("nosniff", first.Headers.GetValues("X-Content-Type-Options"));
    }

    [Theory]
    [InlineData("http://127.0.0.1/secret.png")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ftp://comicvine.gamespot.com/x.png")]
    [InlineData("https://evil.example/x.png")]
    [InlineData("not a url")]
    [InlineData("")]
    public async Task RealImageCacheRefusesEverythingOutsideTheAllowList(string url)
    {
        var handler = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TestArchives.Page(1)) });
        await using var factory = CreateFactory(s => s.AddHttpClient("images").ConfigurePrimaryHttpMessageHandler(() => handler));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString(url), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, handler.Calls); // nothing was fetched
    }

    [Fact]
    public async Task RemoteServerErrorsAndNonImagesAre404()
    {
        var failing = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var html = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>error</html>", Encoding.UTF8, "text/html") });
        var url = "https://comicvine.gamespot.com/a/uploads/x.png";

        await using (var factory = CreateFactory(s => s.AddHttpClient("images").ConfigurePrimaryHttpMessageHandler(() => failing)))
        {
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString(url), Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await using (var factory = CreateFactory(s => s.AddHttpClient("images").ConfigurePrimaryHttpMessageHandler(() => html)))
        {
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString(url), Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }
}
