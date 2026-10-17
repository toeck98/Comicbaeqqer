using System.Diagnostics;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Online.Tests.Cache;

/// <summary>Cache accesses show up on the current span and in the hit counters (plan 10 "Cache-Zugriffe").</summary>
public sealed class CacheTelemetryTests : IDisposable
{
    private readonly TempData _data = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _data.Dispose();

    private SqliteOnlineCache NewCache() =>
        new(_data.Paths, _time, NullLogger<SqliteOnlineCache>.Instance, new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(new ComicVineSettings(), new OnlineCacheSettings(), new ImageCacheSettings())));

    [Fact]
    public async Task MissThenHitAreRecordedAsEventsOfTheCurrentSpan()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == ComicTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var cache = NewCache();
        using var probe = ComicTelemetry.Start("cache probe");
        Assert.NotNull(probe);

        Assert.Null(await cache.GetSeriesAsync("comicvine", "42", TimeSpan.FromDays(1), ct));
        await cache.AddSeriesAsync("comicvine", new CacheRecord("42", null, "{}", true, default), ct);
        Assert.NotNull(await cache.GetSeriesAsync("comicvine", "42", TimeSpan.FromDays(1), ct));
        Assert.Empty(await cache.GetSeriesIssuesAsync("comicvine", "42", TimeSpan.FromDays(1), ct));
        Assert.False(await cache.HasNegativeLookupAsync("comicvine", "k", TimeSpan.FromDays(1), ct));

        var events = probe!.Events.Select(e => (e.Name, Name: e.Tags.Single(t => t.Key == "cache.name").Value?.ToString())).ToList();
        Assert.Equal(
            [("cache.miss", "online.series"), ("cache.hit", "online.series"), ("cache.miss", "online.issues"), ("cache.miss", "online.negative")],
            events);
        Assert.NotNull(ComicTelemetry.CacheHitRatio);
    }
}
