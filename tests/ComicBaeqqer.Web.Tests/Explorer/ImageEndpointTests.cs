using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>A small CBZ built on the fly (valid PNG signature + a per-page marker), shared by the host based tests.</summary>
internal static class TestArchives
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];

    public static byte[] Page(int index) => [.. PngHeader, .. Encoding.ASCII.GetBytes("PAGE" + index)];

    public static string CreateCbz(string path, int pages = 3, string? comicInfoXml = null)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        for (var i = 0; i < pages; i++)
        {
            using var entry = zip.CreateEntry($"{i + 1:000}.png").Open();
            entry.Write(Page(i));
        }

        if (comicInfoXml is not null)
        {
            using var entry = zip.CreateEntry("ComicInfo.xml").Open();
            entry.Write(Encoding.UTF8.GetBytes(comicInfoXml));
        }

        return path;
    }

    public static string ReadEntry(string archive, string name)
    {
        using var zip = ZipFile.OpenRead(archive);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

/// <summary>Base of the host tests: temp data directory, one file root named "Test", a comic outside the root.</summary>
public abstract class HostTestBase : IDisposable
{
    protected HostTestBase()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(DataDirectory);
        Outside = TestArchives.CreateCbz(Path.Combine(BaseDirectory, "outside.cbz"));
    }

    protected string BaseDirectory { get; } = Path.Combine(Path.GetTempPath(), "cb-host-" + Guid.NewGuid().ToString("N"));

    protected string RootDirectory => Path.Combine(BaseDirectory, "root");

    protected string DataDirectory => Path.Combine(BaseDirectory, "data");

    protected string Outside { get; }

    protected static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    protected WebApplicationFactory<Program> CreateFactory(Action<IServiceCollection>? services = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ComicBaeqqer:DataDirectory", DataDirectory);
            builder.UseSetting("ComicBaeqqer:Tools:SevenZip:Path", "");
            builder.UseSetting("ComicBaeqqer:FileAccess:Roots:0:Name", "Test");
            builder.UseSetting("ComicBaeqqer:FileAccess:Roots:0:Path", RootDirectory);
            if (services is not null)
            {
                builder.ConfigureTestServices(services);
            }
        });

    public void Dispose()
    {
        try
        {
            Directory.Delete(BaseDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // log files may still be open; best effort
        }
    }
}

/// <summary>Image endpoints: every request is policy checked, errors never leak or crash (KI-REQ-07, spec 03 §6, GM-28).</summary>
public sealed class ImageEndpointTests : HostTestBase
{
    private readonly IThumbnailService _thumbs = Substitute.For<IThumbnailService>();

    private string Comic(string name = "a.cbz", int pages = 3) => TestArchives.CreateCbz(Path.Combine(RootDirectory, name), pages);

    private WebApplicationFactory<Program> Factory(bool realFallback = false) =>
        CreateFactory(s =>
        {
            s.RemoveAll<IThumbnailService>();
            if (realFallback)
            {
                // the real service is still a stub on some bases: same behaviour -> endpoint degrades to the original page
                _thumbs.GetPageAsync(default!, default, default, Ct).ReturnsForAnyArgs(Task.FromException<PageImageResult>(new NotImplementedException()));
                _thumbs.GetCoverAsync(default!, default, Ct).ReturnsForAnyArgs(Task.FromException<PageImageResult>(new NotImplementedException()));
            }

            s.AddSingleton(_thumbs);
        });

    private static string Thumb(string path, string root = "Test", string extra = "") =>
        $"/api/thumb?root={Uri.EscapeDataString(root)}&path={Uri.EscapeDataString(path)}{extra}";

    private static string Page(string path, int index, string root = "Test", string extra = "") =>
        $"/api/page?root={Uri.EscapeDataString(root)}&path={Uri.EscapeDataString(path)}&index={index}{extra}";

    [Fact]
    public async Task ThumbnailServiceResultIsServedWithMagicByteTypeEtagAndPrivateCaching()
    {
        Comic();
        _thumbs.GetCoverAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(TestArchives.Page(7), "application/octet-stream", "abc123", null)));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Thumb("a.cbz", extra: "&w=300"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType); // from the bytes, not from the service
        Assert.Equal(TestArchives.Page(7), await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("\"abc123\"", response.Headers.ETag!.Tag);
        Assert.Contains("private", response.Headers.CacheControl!.ToString());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        await _thumbs.Received(1).GetCoverAsync(Path.Combine(RootDirectory, "a.cbz"), 300, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IfNoneMatchGets304()
    {
        Comic();
        _thumbs.GetPageAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(TestArchives.Page(1), null, "v1", null)));
        await using var factory = Factory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Page("a.cbz", 1));
        request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"v1\""));

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
    }

    [Theory]
    [InlineData(99999, 4096)]
    [InlineData(500, 500)]
    public async Task WidthIsClampedAndNonPositiveMeansOriginalSize(int asked, int passed)
    {
        Comic();
        _thumbs.GetPageAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(TestArchives.Page(0), null, "e", null)));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var big = await client.GetAsync(Page("a.cbz", 0, extra: "&w=" + asked), Ct);
        using var zero = await client.GetAsync(Page("a.cbz", 0, extra: "&w=-5"), Ct);

        Assert.Equal(HttpStatusCode.OK, big.StatusCode);
        await _thumbs.Received(1).GetPageAsync(Arg.Any<string>(), 0, passed, Arg.Any<CancellationToken>());
        await _thumbs.Received(1).GetPageAsync(Arg.Any<string>(), 0, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithoutAThumbnailServiceTheOriginalPageImageIsServed()
    {
        Comic();
        await using var factory = Factory(realFallback: true);
        using var client = factory.CreateClient();

        using var page1 = await client.GetAsync(Page("a.cbz", 1), Ct);
        using var cover = await client.GetAsync(Thumb("a.cbz"), Ct);

        Assert.Equal(HttpStatusCode.OK, page1.StatusCode);
        Assert.Equal(TestArchives.Page(1), await page1.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("image/png", page1.Content.Headers.ContentType!.MediaType);
        Assert.NotNull(page1.Headers.ETag);
        Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
        Assert.Equal(TestArchives.Page(0), await cover.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task FallbackPageBeyondTheLastIsNotFound()
    {
        Comic(pages: 2);
        await using var factory = Factory(realFallback: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Page("a.cbz", 2), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- policy (KI-REQ-07) -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Test", "../outside.cbz")]
    [InlineData("Test", "..%2F..%2Foutside.cbz")]
    [InlineData("Test", "a/../../outside.cbz")]
    [InlineData("Test", "missing.cbz")]
    [InlineData("Nope", "a.cbz")]
    [InlineData("", "a.cbz")]
    [InlineData("test2", "a.cbz")]
    public async Task EverythingOutsideTheRootsOrUnknownIs404AndNeverReachesTheThumbnailService(string root, string path)
    {
        Comic();
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var thumb = await client.GetAsync($"/api/thumb?root={root}&path={path}", Ct);
        using var page = await client.GetAsync($"/api/page?root={root}&path={path}&index=0", Ct);

        Assert.Equal(HttpStatusCode.NotFound, thumb.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        await _thumbs.DidNotReceiveWithAnyArgs().GetCoverAsync(default!, default, Ct);
        await _thumbs.DidNotReceiveWithAnyArgs().GetPageAsync(default!, default, default, Ct);
    }

    [Fact]
    public async Task AbsoluteServerPathsAndBackslashTraversalAreRejected()
    {
        Comic();
        await using var factory = Factory();
        using var client = factory.CreateClient();

        foreach (var path in new[] { Outside, "..\\outside.cbz", "/etc/passwd", "C:\\Windows\\win.ini", "a.cbz\0.png" })
        {
            using var response = await client.GetAsync(Thumb(path), Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await _thumbs.DidNotReceiveWithAnyArgs().GetCoverAsync(default!, default, Ct);
    }

    [Fact]
    public async Task MissingParametersAreHandledWithoutAnException()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/page?root=Test&path=a.cbz", Ct); // no index

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task NegativePageIndexIs404()
    {
        Comic();
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Page("a.cbz", -1), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- unreadable pages ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task UnreadablePageGets422WithPlaceholderAndErrorHeader_GM28()
    {
        var comic = Comic();
        _thumbs.GetPageAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(null, null, null, $"cannot decode '{comic}'\r\nsecond line")));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Page("a.cbz", 1), Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("image/svg+xml", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Seite nicht lesbar", await response.Content.ReadAsStringAsync(Ct));
        var header = Assert.Single(response.Headers.GetValues("X-Page-Error"));
        Assert.Contains("cannot decode", header);
        Assert.DoesNotContain(RootDirectory, header); // no server path leaks
        Assert.DoesNotContain('\n', header);
    }

    [Fact]
    public async Task NonImageBytesAreUnreadableNotServedAsAnImage()
    {
        Comic();
        _thumbs.GetCoverAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(Encoding.ASCII.GetBytes("<script>alert(1)</script>"), "text/html", "x", null)));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Thumb("a.cbz"), Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.DoesNotContain("script", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task AFailingThumbnailServiceIs422NotA500()
    {
        Comic();
        _thumbs.GetCoverAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidDataException("corrupt zip"));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Thumb("a.cbz"), Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
    }

    [Fact]
    public async Task NotFoundFromTheServiceIs404()
    {
        Comic();
        _thumbs.GetPageAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PageImageResult(null, null, null, null, NotFound: true)));
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Page("a.cbz", 50), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ACorruptArchiveInTheFallbackIs422()
    {
        File.WriteAllText(Path.Combine(RootDirectory, "broken.cbz"), "not a zip");
        await using var factory = Factory(realFallback: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Thumb("broken.cbz"), Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
    }

    // ---- remote images ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RemoteImagesOnlyThroughTheAllowListedCache()
    {
        var cache = Substitute.For<IImageCache>();
        cache.IsAllowed("https://good.example/c.png").Returns(true);
        cache.IsAllowed("http://169.254.169.254/latest").Returns(false);
        cache.GetAsync("https://good.example/c.png", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ImageFetchResult("https://good.example/c.png", TestArchives.Page(3), "image/png", null, null, true)));
        await using var factory = CreateFactory(s =>
        {
            s.RemoveAll<IImageCache>();
            s.AddSingleton(cache);
        });
        using var client = factory.CreateClient();

        using var good = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString("https://good.example/c.png"), Ct);
        using var blocked = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString("http://169.254.169.254/latest"), Ct);

        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.Equal(TestArchives.Page(3), await good.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
        await cache.DidNotReceive().GetAsync("http://169.254.169.254/latest", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARemoteFailureIs404()
    {
        var cache = Substitute.For<IImageCache>();
        cache.IsAllowed(Arg.Any<string>()).Returns(true);
        cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new ImageFetchResult("u", null, null, ImageFetchFailure.Timeout, "timeout", false)));
        await using var factory = CreateFactory(s =>
        {
            s.RemoveAll<IImageCache>();
            s.AddSingleton(cache);
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/images/remote?url=" + Uri.EscapeDataString("https://x.example/c.png"), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

/// <summary>The whole editor chain against a real CBZ: load, edit, save, conflict, re-read (spec 08 §1.8, §1.14, plan 02).</summary>
public sealed class EditorEndToEndTests : HostTestBase
{
    private const string ComicInfo = "<?xml version=\"1.0\" encoding=\"utf-8\"?><ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Series>Batman</Series><Number>1</Number><Year>2020</Year><Notes>keep me</Notes></ComicInfo>";

    private FileEntry Entry(string path) => new()
    {
        Name = Path.GetFileName(path),
        Location = new FileLocation("Test", Path.GetFileName(path)),
        FullPath = path,
        Version = FileVersion.Of(path),
    };

    private static IWorkspace Workspace(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWorkspace>();

    [Fact]
    public async Task LoadEditSaveRereadPersistsTheValueInsideTheArchive()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "Batman 001.cbz"), comicInfoXml: ComicInfo);
        await using var factory = CreateFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var ws = Workspace(scope);
        await ws.SetSelectionAsync([Entry(path)], Ct);
        Assert.Equal("Batman", ws.LoadedMetadata!.Series);
        Assert.False(ws.IsDirty);

        var edited = ws.EditedMetadata!.Clone();
        edited.Title = "Year One";
        edited.Series = "Batman & Robin";
        ws.UpdateEditedMetadata(edited);
        Assert.True(ws.IsDirty);
        var result = await ws.SaveCurrentAsync(false, null, Ct);

        Assert.Equal(Core.Results.OperationStatus.Success, result.Status);
        Assert.False(ws.IsDirty);
        var xml = TestArchives.ReadEntry(path, "ComicInfo.xml");
        Assert.Contains("<Title>Year One</Title>", xml);
        Assert.Contains("<Series>Batman &amp; Robin</Series>", xml);
        Assert.Contains("keep me", xml); // untouched field survives (GM-04)
        Assert.Equal("Year One", ws.LoadedMetadata.Title);
        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(4, zip.Entries.Count); // 3 pages + ComicInfo.xml, nothing duplicated
        Assert.Equal(TestArchives.Page(2), ReadBytes(zip, "003.png"));
    }

    [Fact]
    public async Task ASecondSessionSeesTheSavedValueAndIsNotDirty()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "Hulk 001.cbz"), comicInfoXml: ComicInfo);
        await using var factory = CreateFactory();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var ws = Workspace(scope);
            await ws.SetSelectionAsync([Entry(path)], Ct);
            var edited = ws.EditedMetadata!.Clone();
            edited.Publisher = "Marvel";
            ws.UpdateEditedMetadata(edited);
            Assert.Equal(Core.Results.OperationStatus.Success, (await ws.SaveCurrentAsync(false, null, Ct)).Status);
        }

        await using var second = factory.Services.CreateAsyncScope();
        var other = Workspace(second);
        await other.SetSelectionAsync([Entry(path)], Ct);

        Assert.Equal("Marvel", other.LoadedMetadata!.Publisher);
        Assert.False(other.IsDirty);
    }

    [Fact]
    public async Task ExternalChangeBetweenLoadAndSaveIsDetectedAndForceOverwrites()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "Conflict 001.cbz"), comicInfoXml: ComicInfo);
        await using var factory = CreateFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var ws = Workspace(scope);
        await ws.SetSelectionAsync([Entry(path)], Ct);
        var edited = ws.EditedMetadata!.Clone();
        edited.Title = "Mine";
        ws.UpdateEditedMetadata(edited);
        // somebody else rewrites the file
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        var conflict = await ws.SaveCurrentAsync(false, null, Ct);

        Assert.Equal("modified-externally", conflict.Detail);
        Assert.True(ws.IsDirty);
        Assert.DoesNotContain("Mine", TestArchives.ReadEntry(path, "ComicInfo.xml"));

        var forced = await ws.SaveCurrentAsync(true, null, Ct);

        Assert.Equal(Core.Results.OperationStatus.Success, forced.Status);
        Assert.Contains("<Title>Mine</Title>", TestArchives.ReadEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task AFileWithoutTagsIsLoadedFromItsFilenameWithoutBeingDirty()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "Batman 007 (2019).cbz"));
        await using var factory = CreateFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var ws = Workspace(scope);
        var parser = scope.ServiceProvider.GetRequiredService<ComicBaeqqer.Core.FilenameParsing.IFilenameParser>();
        var stubbed = false;
        try
        {
            parser.ExtractMetadata("Batman 007 (2019).cbz", new ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions());
        }
        catch (NotImplementedException)
        {
            stubbed = true;
        }

        Assert.SkipWhen(stubbed, "wartet auf core-filename-parser");
        await ws.SetSelectionAsync([Entry(path)], Ct);

        Assert.Equal("Batman", ws.LoadedMetadata!.Series);
        Assert.Equal("7", ws.LoadedMetadata.Issue);
        Assert.False(ws.IsDirty);
    }

    [Fact]
    public async Task DeletingTagsRemovesComicInfoFromTheArchive()
    {
        var path = TestArchives.CreateCbz(Path.Combine(RootDirectory, "Del 001.cbz"), comicInfoXml: ComicInfo);
        await using var factory = CreateFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var ws = Workspace(scope);
        await ws.SetSelectionAsync([Entry(path)], Ct);

        var tagging = scope.ServiceProvider.GetRequiredService<ComicBaeqqer.Tagging.Services.ITaggingService>();
        var result = await tagging.RemoveTagsAsync(path, ws.WriteFormats, ws.CreateContext(), Ct);

        Assert.Equal(Core.Results.OperationStatus.Success, result.Status);
        using var zip = ZipFile.OpenRead(path);
        Assert.Null(zip.GetEntry("ComicInfo.xml"));
    }

    [Fact]
    public async Task ImagesOfARealArchiveAreServedThroughTheEndpointsEvenWhileTheThumbnailServiceIsMissing()
    {
        TestArchives.CreateCbz(Path.Combine(RootDirectory, "Img 001.cbz"), pages: 2);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var page = await client.GetAsync("/api/page?root=Test&path=Img%20001.cbz&index=1", Ct);
        using var cover = await client.GetAsync("/api/thumb?root=Test&path=Img%20001.cbz", Ct);

        // the real thumbnail service may or may not be implemented on this base: either way an image or a clean 422, never a 500
        Assert.True(page.StatusCode is HttpStatusCode.OK or (HttpStatusCode)422);
        Assert.True(cover.StatusCode is HttpStatusCode.OK or (HttpStatusCode)422);
    }

    private static byte[] ReadBytes(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
