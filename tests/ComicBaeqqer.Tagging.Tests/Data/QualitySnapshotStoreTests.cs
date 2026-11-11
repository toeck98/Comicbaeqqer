using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class QualitySnapshotStoreTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private readonly QualitySnapshotStore _store;

    public QualitySnapshotStoreTests() => _store = new QualitySnapshotStore(_f.Database);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _f.Dispose();

    private static DateTimeOffset Utc(int month, int day, int hour = 12) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WeekStartIsTheMondayOfTheWeek()
    {
        Assert.Equal(new DateOnly(2026, 11, 9), QualitySnapshots.WeekStart(Utc(11, 9))); // Monday
        Assert.Equal(new DateOnly(2026, 11, 9), QualitySnapshots.WeekStart(Utc(11, 15, 23))); // Sunday
        Assert.Equal(new DateOnly(2026, 11, 16), QualitySnapshots.WeekStart(Utc(11, 16, 0)));
        Assert.Equal(new DateOnly(2025, 12, 29), QualitySnapshots.WeekStart(Utc(1, 1))); // year boundary (Thursday)
    }

    [Fact]
    public async Task EmptyHistoryIsEmpty()
    {
        Assert.Empty(await _store.GetHistoryAsync(10, Ct));
    }

    [Fact]
    public async Task LatestMeasurementOfAWeekReplacesTheEarlierOne()
    {
        await _store.RecordAsync(Utc(11, 9), new Dictionary<string, int> { ["no-year"] = 5, [QualitySnapshots.AnyProblem] = 9 }, 100, Ct);
        await _store.RecordAsync(Utc(11, 12), new Dictionary<string, int> { ["no-year"] = 3 }, 120, Ct);

        var weeks = await _store.GetHistoryAsync(10, Ct);
        var week = Assert.Single(weeks);
        Assert.Equal(new DateOnly(2026, 11, 9), week.WeekStart);
        Assert.Equal(3, week.Counts["no-year"]);
        Assert.False(week.Counts.ContainsKey(QualitySnapshots.AnyProblem));
        Assert.Equal(120, week.Total);
    }

    [Fact]
    public async Task WeeksAreReturnedOldestFirstAndLimited()
    {
        await _store.RecordAsync(Utc(11, 17), new Dictionary<string, int> { ["a"] = 3 }, 10, Ct);
        await _store.RecordAsync(Utc(11, 3), new Dictionary<string, int> { ["a"] = 1 }, 10, Ct);
        await _store.RecordAsync(Utc(11, 10), new Dictionary<string, int> { ["a"] = 2 }, 10, Ct);

        var all = await _store.GetHistoryAsync(10, Ct);
        Assert.Equal([1, 2, 3], all.Select(w => w.Counts["a"]));
        var last2 = await _store.GetHistoryAsync(2, Ct);
        Assert.Equal([2, 3], last2.Select(w => w.Counts["a"]));
    }

    [Fact]
    public void MissingOrNullKeyboardGroupGetsDefaultsOnLoad()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ComicBaeqqer.Tagging.Settings.AppSettings>("{\"keyboard\":null}", ComicBaeqqer.Tagging.Settings.AppSettings.SerializerOptions)!;
        ComicBaeqqer.Tagging.Settings.SettingsRules.Normalize(old);
        Assert.Empty(old.Keyboard.Bindings);
    }
}
