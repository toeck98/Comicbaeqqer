using Microsoft.AspNetCore.Builder;
using ComicBaeqqer.FakeComicVine;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Tests.Cache;
using ComicBaeqqer.Online.Tests.ComicVine;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Online.Tests.Integration;

/// <summary>Starts the development fake Comic Vine server (tools/ComicBaeqqer.FakeComicVine) and talks to it with the REAL talker over real HTTP.</summary>
public sealed class FakeComicVineSmokeTests : IAsyncLifetime
{
    private readonly TempData _data = new();
    private WebApplication _server = null!;
    private string _api = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server = FakeComicVineServer.Create(["--urls", "http://127.0.0.1:0"], logRequests: false);
        await _server.StartAsync(Ct);
        _api = _server.Urls.First().TrimEnd('/') + "/api/";
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _data.Dispose();
    }

    private sealed class Factory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private (ComicVineSource Source, ImageCache Images) NewTalker(string? apiKey = "any-key")
    {
        var snapshot = new OnlineSettingsSnapshot(
            new ComicVineSettings { ApiKey = apiKey, ApiUrl = _api, DisableRateLimiting = true },
            new OnlineCacheSettings(),
            new ImageCacheSettings { AllowedHosts = ["127.0.0.1"] });
        var provider = new DefaultOnlineSettingsProvider(snapshot);
        var source = new ComicVineSource(new Factory(), new InMemoryOnlineCache(TimeProvider.System), new RateLimiterRegistry(TimeProvider.System), provider, TimeProvider.System, NullLogger<ComicVineSource>.Instance);
        var images = new ImageCache(new Factory(), _data.Paths, provider, TimeProvider.System, NullLogger<ImageCache>.Instance);
        return (source, images);
    }

    [Fact]
    public async Task Identification_ThroughTheRealTalker_FindsTheUniqueSeriesIssueAndCover()
    {
        var (source, images) = NewTalker();

        var series = await source.SearchSeriesAsync(new SeriesSearchRequest { SeriesName = "Night Owl" }, null, MetadataRequestOptions.Default, Ct);
        Assert.Contains(series, s => s.Id == "1001" && s.Name == "Night Owl" && s.StartYear == 2015);

        var issue = await source.FetchIssueBySeriesAndNumberAsync("1001", "1", MetadataRequestOptions.Default, Ct);
        Assert.NotNull(issue);
        Assert.Equal("10011", issue.IssueId);
        Assert.Equal("Dusk", issue.Title);
        Assert.NotNull(issue.CoverImage);

        var cover = await images.GetAsync(issue.CoverImage.Url, Ct);
        Assert.True(cover.Success, cover.Message);
        Assert.Equal(PatternImage.Render(11), cover.Data);
    }

    [Fact]
    public async Task EveryCatalogCase_IsReachable()
    {
        var (source, _) = NewTalker();

        // multiple matches: two "Star Pilots" volumes; no match: unknown series; one-shot: volume with exactly one issue
        Assert.Equal(2, (await source.SearchSeriesAsync(new SeriesSearchRequest { SeriesName = "Star Pilots" }, null, MetadataRequestOptions.Default, Ct)).Count);
        Assert.Empty(await source.SearchSeriesAsync(new SeriesSearchRequest { SeriesName = "Zzyzx Unknown Chronicle" }, null, MetadataRequestOptions.Default, Ct));
        Assert.Equal(1, (await source.FetchSeriesAsync("1007", MetadataRequestOptions.Default, Ct))!.CountOfIssues);
        Assert.NotNull(await source.FetchIssueAsync("10051", MetadataRequestOptions.Default, Ct));
    }

    [Fact]
    public async Task MissingKey_IsAnApiKeyError()
    {
        var (source, _) = NewTalker(apiKey: "  ");
        await Assert.ThrowsAsync<MetadataSourceException>(() => source.SearchSeriesAsync(new SeriesSearchRequest { SeriesName = "Night Owl" }, null, MetadataRequestOptions.Default, Ct));
    }

    [Fact]
    public void SampleArchives_AreWritten_WithTheCoverOfTheirSeed()
    {
        var directory = Path.Combine(_data.Root, "samples");
        var files = SampleArchives.Generate(directory);
        Assert.Equal(FakeCatalog.Samples.Count, files.Count);
        foreach (var sample in FakeCatalog.Samples)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(directory, sample.FileName));
            Assert.Equal(sample.PageCount, zip.Entries.Count);
            using var cover = zip.Entries[0].Open();
            using var memory = new MemoryStream();
            cover.CopyTo(memory);
            Assert.Equal(PatternImage.Render(sample.CoverSeed), memory.ToArray());
        }
    }
}
