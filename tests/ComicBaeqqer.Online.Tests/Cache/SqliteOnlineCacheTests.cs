using System.Text.Json;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Online.Tests.Cache;

/// <summary>SQLite metadata cache (spec 05 §5, T6-T12, SRC-25, KI-REQ-05).</summary>
public sealed class SqliteOnlineCacheTests : IDisposable
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private readonly TempData _data = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _data.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SqliteOnlineCache NewCache(OnlineCacheSettings? settings = null) =>
        new(_data.Paths, _time, NullLogger<SqliteOnlineCache>.Instance, new DefaultOnlineSettingsProvider(new OnlineSettingsSnapshot(new ComicVineSettings(), settings ?? new OnlineCacheSettings(), new ImageCacheSettings())));

    private static CacheRecord Rec(string id, string json = "{}", bool complete = true, string? seriesId = null) => new(id, seriesId, json, complete, default);

    public static TheoryData<string> VectorNames()
    {
        var data = new TheoryData<string>();
        using var doc = TestData.ReadJson("talker-cache-cases.json");
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            data.Add(c.GetProperty("name").GetString()!);
        }

        return data;
    }

    private static JsonElement Vector(string name)
    {
        using var doc = TestData.ReadJson("talker-cache-cases.json");
        return doc.RootElement.EnumerateArray().First(c => c.GetProperty("name").GetString() == name).Clone();
    }

    private static CacheRecord FromVector(JsonElement e, bool complete) =>
        new(e.GetProperty("id").GetString()!, e.TryGetProperty("series_id", out var s) ? s.GetString() : null, e.GetProperty("data_json").GetRawText(), complete, default);

    private static string Normalise(string json) => JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement);

    [Theory]
    [MemberData(nameof(VectorNames))]
    public async Task Vectors_talker_cache_cases(string name)
    {
        var c = Vector(name);
        var cache = NewCache();
        var lastVersion = "";
        object? actual = null;
        foreach (var step in c.GetProperty("steps").EnumerateArray())
        {
            var op = step.GetProperty("op").GetString();
            var source = step.TryGetProperty("source", out var so) ? so.GetString()! : "";
            var complete = step.TryGetProperty("complete", out var co) && co.GetBoolean();
            switch (op)
            {
                case "construct":
                    var version = step.GetProperty("version").GetString()!;
                    if (lastVersion.Length > 0 && version != lastVersion)
                    {
                        // Port: schema version based (spec 05 §5.9). A different "version" is simulated by an outdated schema marker.
                        _data.Execute("UPDATE StoreMeta SET version=0 WHERE name='online-metadata';");
                    }

                    lastVersion = version;
                    cache = NewCache();
                    break;
                case "add_search_results":
                    await cache.AddSearchResultsAsync(source, step.GetProperty("search_term").GetString()!, [.. step.GetProperty("series").EnumerateArray().Select(e => FromVector(e, complete))], Ct);
                    break;
                case "get_search_results":
                    actual = await cache.GetSearchResultsAsync(source, step.GetProperty("search_term").GetString()!, TimeSpan.FromDays(7), Ct);
                    break;
                case "add_series_info":
                    await cache.AddSeriesAsync(source, FromVector(step.GetProperty("series"), complete), Ct);
                    break;
                case "get_series_info":
                    actual = await cache.GetSeriesAsync(source, step.GetProperty("series_id").GetString()!, TimeSpan.FromDays(7), Ct);
                    break;
                case "add_issues_info":
                    await cache.AddIssuesAsync(source, [.. step.GetProperty("issues").EnumerateArray().Select(e => FromVector(e, complete))], Ct);
                    break;
                case "get_series_issues_info":
                    actual = await cache.GetSeriesIssuesAsync(source, step.GetProperty("series_id").GetString()!, TimeSpan.FromDays(7), Ct);
                    break;
                case "get_issue_info":
                    actual = await cache.GetIssueAsync(source, step.GetProperty("issue_id").GetString()!, TimeSpan.FromDays(7), Ct);
                    break;
                default:
                    Assert.Fail("Unknown vector op " + op);
                    break;
            }
        }

        var expected = c.GetProperty("expected");
        if (expected.ValueKind == JsonValueKind.Null)
        {
            Assert.True(actual is null, "expected a miss");
            return;
        }

        if (expected.TryGetProperty("data_json_list", out var list))
        {
            var records = Assert.IsAssignableFrom<IReadOnlyList<CacheRecord>>(actual);
            Assert.Equal(list.EnumerateArray().Select(e => Normalise(e.GetRawText())), records.Select(r => Normalise(r.Json)));
            Assert.Equal(expected.GetProperty("complete").EnumerateArray().Select(e => e.GetBoolean()), records.Select(r => r.Complete));
        }
        else if (expected.TryGetProperty("ids_unordered", out var ids))
        {
            var records = Assert.IsAssignableFrom<IReadOnlyList<CacheRecord>>(actual);
            Assert.Equal(ids.EnumerateArray().Select(e => e.GetString()!).Order(), records.Select(r => r.Id).Order());
            Assert.Equal(expected.GetProperty("complete").EnumerateArray().Select(e => e.GetBoolean()), records.Select(r => r.Complete));
        }
        else
        {
            var rec = Assert.IsType<CacheRecord>(actual);
            Assert.Equal(Normalise(expected.GetProperty("data_json").GetRawText()), Normalise(rec.Json));
            Assert.Equal(expected.GetProperty("complete").GetBoolean(), rec.Complete);
        }
    }

    [Fact]
    public async Task Constructor_DoesNotTouchTheFileSystem()
    {
        _ = NewCache();
        Assert.False(File.Exists(_data.Paths.CacheDatabase));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MissingDirectory_IsCreated_T12()
    {
        var cache = NewCache();
        Assert.False(Directory.Exists(Path.GetDirectoryName(_data.Paths.CacheDatabase)!) && File.Exists(_data.Paths.CacheDatabase));
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        Assert.True(File.Exists(_data.Paths.CacheDatabase));
    }

    [Fact]
    public async Task IncompleteUpdate_RefreshesTimestamp_T9()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1", "{\"v\":1}", false), Ct);
        _time.Advance(TimeSpan.FromHours(30));
        Assert.Null(await cache.GetSeriesAsync("cv", "1", Day, Ct));
        await cache.AddSeriesAsync("cv", Rec("1", "{\"v\":2}", false), Ct);
        var rec = await cache.GetSeriesAsync("cv", "1", Day, Ct);
        Assert.NotNull(rec);
        Assert.Equal("{\"v\":2}", rec.Json);
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), rec.TimestampUtc.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task CompleteWrite_RefreshesTimestamp()
    {
        var cache = NewCache();
        await cache.AddIssuesAsync("cv", [Rec("10", "{}", true, "1")], Ct);
        _time.Advance(TimeSpan.FromDays(3));
        await cache.AddIssuesAsync("cv", [Rec("10", "{\"x\":1}", true, "1")], Ct);
        Assert.NotNull(await cache.GetIssueAsync("cv", "10", Day, Ct));
    }

    [Fact]
    public async Task IncompleteIssue_DoesNotDowngradeCompleteIssue()
    {
        var cache = NewCache();
        await cache.AddIssuesAsync("cv", [Rec("10", "{\"full\":true}", true, "1")], Ct);
        await cache.AddIssuesAsync("cv", [Rec("10", "{\"full\":false}", false, "1")], Ct);
        var rec = await cache.GetIssueAsync("cv", "10", Day, Ct);
        Assert.Equal("{\"full\":true}", rec!.Json);
        Assert.True(rec.Complete);
    }

    [Fact]
    public async Task MaxAge_IsPerCall_AndExpiredIsAMiss()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        await cache.AddIssuesAsync("cv", [Rec("10", "{}", true, "1")], Ct);
        _time.Advance(TimeSpan.FromHours(25));
        Assert.Null(await cache.GetSeriesAsync("cv", "1", Day, Ct));
        Assert.NotNull(await cache.GetSeriesAsync("cv", "1", TimeSpan.FromDays(2), Ct));
        Assert.Empty(await cache.GetSeriesIssuesAsync("cv", "1", Day, Ct));
        Assert.Single(await cache.GetSeriesIssuesAsync("cv", "1", TimeSpan.FromDays(180), Ct));
        Assert.Null(await cache.GetIssueAsync("cv", "10", Day, Ct));
        Assert.NotNull(await cache.GetIssueAsync("cv", "10", TimeSpan.FromDays(180), Ct));
    }

    [Fact]
    public async Task SearchResults_KeepRankOrder_T8()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1"), Ct); // exists before the search (would sort first without ORDER BY rank)
        await cache.AddSearchResultsAsync("cv", "batman", [Rec("3"), Rec("2"), Rec("1")], Ct);
        var result = await cache.GetSearchResultsAsync("cv", "batman", Day, Ct);
        Assert.Equal(["3", "2", "1"], result!.Select(r => r.Id));
    }

    [Fact]
    public async Task SearchResults_DuplicateIds_KeepFirst_T6()
    {
        var cache = NewCache();
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1", "{\"n\":1}"), Rec("1", "{\"n\":2}"), Rec("2")], Ct);
        var result = await cache.GetSearchResultsAsync("cv", "x", Day, Ct);
        Assert.Equal(["1", "2"], result!.Select(r => r.Id));
        Assert.Equal("{\"n\":1}", result![0].Json);
    }

    [Fact]
    public async Task SearchResults_MissingSeriesRow_IsAMiss_T7()
    {
        var cache = NewCache();
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1"), Rec("2")], Ct);
        _data.Execute("DELETE FROM Series WHERE id='2';");
        Assert.Null(await cache.GetSearchResultsAsync("cv", "x", Day, Ct)); // no truncated list served as a hit
    }

    [Fact]
    public async Task Expire_RemovesWholeSearchSets_WhoseSeriesRowExpired_T7()
    {
        var cache = NewCache(new OnlineCacheSettings { SeriesTtlHours = 1, SearchResultsTtlHours = 48 });
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1"), Rec("2")], Ct);
        _time.Advance(TimeSpan.FromHours(2));
        await cache.AddSeriesAsync("cv", Rec("1"), Ct); // series 1 refreshed, series 2 stays old
        Assert.True(await cache.ExpireAsync(Ct) >= 2);
        Assert.Equal(0, _data.Scalar("SELECT COUNT(*) FROM SeriesSearchCache;"));
        Assert.Null(await cache.GetSearchResultsAsync("cv", "x", TimeSpan.FromHours(48), Ct));
    }

    [Fact]
    public async Task SearchResults_Empty_IsACacheHit()
    {
        var cache = NewCache();
        Assert.Null(await cache.GetSearchResultsAsync("cv", "nothing", Day, Ct));
        await cache.AddSearchResultsAsync("cv", "nothing", [], Ct);
        Assert.Empty((await cache.GetSearchResultsAsync("cv", "nothing", Day, Ct))!);
    }

    [Fact]
    public async Task SearchResults_Expire_AndRefreshOnRewrite()
    {
        var cache = NewCache();
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1")], Ct);
        _time.Advance(TimeSpan.FromHours(30));
        Assert.Null(await cache.GetSearchResultsAsync("cv", "x", Day, Ct));
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1")], Ct);
        Assert.NotNull(await cache.GetSearchResultsAsync("cv", "x", Day, Ct));
    }

    [Fact]
    public async Task SearchTerm_IsFullyCaseFolded()
    {
        var cache = NewCache();
        await cache.AddSearchResultsAsync("cv", "Straße", [Rec("1")], Ct);
        Assert.NotNull(await cache.GetSearchResultsAsync("cv", "STRASSE", Day, Ct));
    }

    [Fact]
    public async Task SeriesIssues_AreSeparatedBySeriesAndSource()
    {
        var cache = NewCache();
        await cache.AddIssuesAsync("cv", [Rec("10", "{}", false, "1"), Rec("11", "{}", false, "1"), Rec("20", "{}", false, "2")], Ct);
        await cache.AddIssuesAsync("other", [Rec("12", "{}", false, "1")], Ct);
        Assert.Equal(["10", "11"], (await cache.GetSeriesIssuesAsync("cv", "1", Day, Ct)).Select(i => i.Id).Order());
        Assert.All(await cache.GetSeriesIssuesAsync("cv", "1", Day, Ct), i => Assert.Equal("1", i.SeriesId));
    }

    [Fact]
    public async Task NegativeLookup_HonoursTtl_AndRefreshesOnRewrite()
    {
        var cache = NewCache();
        Assert.False(await cache.HasNegativeLookupAsync("cv", "1|5", Day, Ct));
        await cache.AddNegativeLookupAsync("cv", "1|5", Ct);
        Assert.True(await cache.HasNegativeLookupAsync("cv", "1|5", Day, Ct));
        Assert.False(await cache.HasNegativeLookupAsync("other", "1|5", Day, Ct));
        _time.Advance(TimeSpan.FromHours(30));
        Assert.False(await cache.HasNegativeLookupAsync("cv", "1|5", Day, Ct));
        await cache.AddNegativeLookupAsync("cv", "1|5", Ct);
        Assert.True(await cache.HasNegativeLookupAsync("cv", "1|5", Day, Ct));
    }

    [Fact]
    public async Task Expire_UsesConfiguredTtlsPerEntity()
    {
        var cache = NewCache(new OnlineCacheSettings { SearchResultsTtlHours = 2, SeriesTtlHours = 4, IssueTtlDays = 10, RecentIssueTtlDays = 3, NegativeTtlHours = 1 });
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1")], Ct);
        await cache.AddIssuesAsync("cv", [Rec("10", "{}", true, "1")], Ct);
        await cache.AddNegativeLookupAsync("cv", "k", Ct);
        _time.Advance(TimeSpan.FromMinutes(90));
        Assert.Equal(1, await cache.ExpireAsync(Ct)); // negative only
        _time.Advance(TimeSpan.FromMinutes(40));
        Assert.Equal(1, await cache.ExpireAsync(Ct)); // search rows
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal(1, await cache.ExpireAsync(Ct)); // series
        Assert.NotNull(await cache.GetIssueAsync("cv", "10", TimeSpan.FromDays(180), Ct));
        _time.Advance(TimeSpan.FromDays(11));
        Assert.Equal(1, await cache.ExpireAsync(Ct)); // issue
        Assert.Equal(0, await cache.ExpireAsync(Ct));
    }

    [Fact]
    public async Task Clear_RemovesEverything_AndCacheKeepsWorking()
    {
        var cache = NewCache();
        await cache.AddSearchResultsAsync("cv", "x", [Rec("1")], Ct);
        await cache.AddIssuesAsync("cv", [Rec("10", "{}", true, "1")], Ct);
        await cache.AddNegativeLookupAsync("cv", "k", Ct);
        await cache.ClearAsync(Ct);
        Assert.Null(await cache.GetSearchResultsAsync("cv", "x", Day, Ct));
        Assert.Null(await cache.GetSeriesAsync("cv", "1", Day, Ct));
        Assert.Null(await cache.GetIssueAsync("cv", "10", Day, Ct));
        Assert.False(await cache.HasNegativeLookupAsync("cv", "k", Day, Ct));
        await cache.AddSeriesAsync("cv", Rec("2"), Ct);
        Assert.NotNull(await cache.GetSeriesAsync("cv", "2", Day, Ct));
    }

    [Fact]
    public async Task Clear_WhileOtherOperationsRun_DoesNotThrow()
    {
        var cache = NewCache();
        var stop = false;
        var workers = Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            var i = 0;
            while (!Volatile.Read(ref stop))
            {
                await cache.AddIssuesAsync("cv", [Rec("w" + w + "-" + i, "{}", false, "s" + w)], Ct);
                await cache.GetSeriesIssuesAsync("cv", "s" + w, Day, Ct);
                await cache.AddSearchResultsAsync("cv", "t" + w, [Rec("a" + i), Rec("b" + i)], Ct);
                i++;
            }
        }, Ct)).ToArray();
        for (var k = 0; k < 5; k++)
        {
            await cache.ClearAsync(Ct);
            await Task.Delay(20, Ct);
        }

        Volatile.Write(ref stop, true);
        await Task.WhenAll(workers);
        await cache.ClearAsync(Ct);
        Assert.Empty(await cache.GetSeriesIssuesAsync("cv", "s0", Day, Ct));
    }

    [Fact]
    public async Task ParallelWritersAndReaders_AreThreadSafe()
    {
        var cache = NewCache();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
        {
            await cache.AddIssuesAsync("cv", [Rec("i" + i, "{\"i\":" + i + "}", false, "s")], Ct);
            await cache.AddSeriesAsync("cv", Rec("s" + (i % 5), "{}", i % 2 == 0), Ct);
            Assert.NotNull(await cache.GetIssueAsync("cv", "i" + i, Day, Ct));
        }, Ct)));
        Assert.Equal(40, (await cache.GetSeriesIssuesAsync("cv", "s", Day, Ct)).Count);
    }

    [Fact]
    public async Task MissingTables_AreRecreated_SelfHealing()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        _data.Execute("DROP TABLE Series; DROP TABLE Issues;");
        Assert.Null(await cache.GetSeriesAsync("cv", "1", Day, Ct));
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        Assert.NotNull(await cache.GetSeriesAsync("cv", "1", Day, Ct));
    }

    [Fact]
    public async Task OutdatedSchemaVersion_RecreatesTables_ForNewInstance()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        _data.Execute("UPDATE StoreMeta SET version=0 WHERE name='online-metadata';");
        var fresh = NewCache();
        Assert.Null(await fresh.GetSeriesAsync("cv", "1", Day, Ct));
        await fresh.AddSeriesAsync("cv", Rec("1"), Ct);
        Assert.NotNull(await NewCache().GetSeriesAsync("cv", "1", Day, Ct));
    }

    [Fact]
    public async Task CorruptDatabaseFile_IsReplaced_NeverCrashes()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(_data.Paths.CacheDatabase, new string('x', 4096), Ct);
        foreach (var side in new[] { "-wal", "-shm" })
        {
            File.Delete(_data.Paths.CacheDatabase + side);
        }

        var fresh = NewCache();
        Assert.Null(await fresh.GetSeriesAsync("cv", "1", Day, Ct));
        await fresh.AddSeriesAsync("cv", Rec("2"), Ct);
        Assert.NotNull(await fresh.GetSeriesAsync("cv", "2", Day, Ct));
    }

    [Fact]
    public async Task Database_UsesWal()
    {
        var cache = NewCache();
        await cache.AddSeriesAsync("cv", Rec("1"), Ct);
        using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + _data.Paths.CacheDatabase + ";Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Cancelled_Token_Throws()
    {
        var cache = NewCache();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.AddSeriesAsync("cv", Rec("1"), cts.Token));
    }
}
