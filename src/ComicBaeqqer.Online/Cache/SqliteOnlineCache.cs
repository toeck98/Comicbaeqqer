using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.Cache;

/// <summary>
/// Default SQLite <see cref="IOnlineCache"/> (module online-comicvine, spec 05 §5, §5.9, KI-REQ-05). Timestamps are UTC unix
/// milliseconds taken from the injected <see cref="System.TimeProvider"/> and refreshed on every write that changes a row
/// (T9, SRC-25). Search results keep their rank (T8), duplicates keep the first id (T6), a missing series row makes the
/// whole result a miss (T7), complete rows are never downgraded by incomplete data (spec 5.7). Search terms are case folded.
/// Thread-safe: every operation uses its own short-lived pooled connection.
/// </summary>
public sealed class SqliteOnlineCache : IOnlineCache
{
    private const int SchemaVersion = 1;

    private static readonly string[] Schema =
    [
        "CREATE TABLE IF NOT EXISTS SeriesSearchCache(source TEXT NOT NULL, search_term TEXT NOT NULL, id TEXT NOT NULL, rank INTEGER NOT NULL, timestamp INTEGER NOT NULL, PRIMARY KEY(source, search_term, id));",
        "CREATE TABLE IF NOT EXISTS Series(id TEXT NOT NULL, source TEXT NOT NULL, data TEXT, complete INTEGER, timestamp INTEGER NOT NULL, PRIMARY KEY(id, source));",
        "CREATE TABLE IF NOT EXISTS Issues(id TEXT NOT NULL, source TEXT NOT NULL, series_id TEXT, data TEXT, complete INTEGER, timestamp INTEGER NOT NULL, PRIMARY KEY(id, source));",
        "CREATE INDEX IF NOT EXISTS IX_Issues_Series ON Issues(series_id, source);",
        "CREATE TABLE IF NOT EXISTS NegativeLookups(source TEXT NOT NULL, key TEXT NOT NULL, timestamp INTEGER NOT NULL, PRIMARY KEY(source, key));",
    ];

    private static readonly string[] Drop =
    [
        "DROP TABLE IF EXISTS SeriesSearchCache;",
        "DROP TABLE IF EXISTS Series;",
        "DROP TABLE IF EXISTS Issues;",
        "DROP TABLE IF EXISTS NegativeLookups;",
    ];

    private const string UpsertSeriesComplete =
        "INSERT INTO Series(id, source, data, complete, timestamp) VALUES($id,$src,$data,1,$ts) " +
        "ON CONFLICT(id, source) DO UPDATE SET data=excluded.data, complete=1, timestamp=excluded.timestamp;";

    private const string UpsertSeriesIncomplete =
        "INSERT INTO Series(id, source, data, complete, timestamp) VALUES($id,$src,$data,0,$ts) " +
        "ON CONFLICT(id, source) DO UPDATE SET data=excluded.data, timestamp=excluded.timestamp WHERE COALESCE(Series.complete,0)=0;";

    private const string UpsertIssueComplete =
        "INSERT INTO Issues(id, source, series_id, data, complete, timestamp) VALUES($id,$src,$sid,$data,1,$ts) " +
        "ON CONFLICT(id, source) DO UPDATE SET series_id=excluded.series_id, data=excluded.data, complete=1, timestamp=excluded.timestamp;";

    private const string UpsertIssueIncomplete =
        "INSERT INTO Issues(id, source, series_id, data, complete, timestamp) VALUES($id,$src,$sid,$data,0,$ts) " +
        "ON CONFLICT(id, source) DO UPDATE SET series_id=excluded.series_id, data=excluded.data, timestamp=excluded.timestamp WHERE COALESCE(Issues.complete,0)=0;";

    private readonly ILogger<SqliteOnlineCache> _logger;
    private readonly IOnlineSettingsProvider? _settings;
    private readonly SqliteStore _store;

    /// <summary>Creates the cache; does not open the DB in the constructor (schema created lazily, self-healing).</summary>
    public SqliteOnlineCache(IAppPaths paths, TimeProvider timeProvider, ILogger<SqliteOnlineCache> logger, IOnlineSettingsProvider? settings = null)
    {
        Paths = paths;
        TimeProvider = timeProvider;
        _logger = logger;
        _settings = settings;
        _store = new SqliteStore(() => paths.CacheDatabase, "online-metadata", SchemaVersion, Schema, Drop, logger);
    }

    /// <summary>Paths (DB location).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Clock (tests use FakeTimeProvider).</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public Task AddSearchResultsAsync(string source, string searchKey, IReadOnlyList<CacheRecord> series, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(series);
        var term = UnicodeText.CaseFold(searchKey ?? "");
        var ts = Now();
        return _store.RunAsync(
            connection =>
            {
                using var tx = connection.BeginTransaction(deferred: false);
                Execute(connection, tx, "DELETE FROM SeriesSearchCache WHERE source=$src AND search_term=$term;", ("$src", source), ("$term", term));
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var rank = 0;
                foreach (var record in series)
                {
                    if (string.IsNullOrEmpty(record.Id) || !seen.Add(record.Id))
                    {
                        continue; // T6: duplicate ids keep the first occurrence
                    }

                    Execute(connection, tx, "INSERT INTO SeriesSearchCache(source, search_term, id, rank, timestamp) VALUES($src,$term,$id,$rank,$ts);",
                        ("$src", source), ("$term", term), ("$id", record.Id), ("$rank", rank++), ("$ts", ts));
                    UpsertSeries(connection, tx, source, record, ts);
                }

                if (seen.Count == 0)
                {
                    // Marker row: an empty result list is a valid cache hit.
                    Execute(connection, tx, "INSERT INTO SeriesSearchCache(source, search_term, id, rank, timestamp) VALUES($src,$term,'',-1,$ts);",
                        ("$src", source), ("$term", term), ("$ts", ts));
                }

                tx.Commit();
                return 0;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CacheRecord>?> GetSearchResultsAsync(string source, string searchKey, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var term = UnicodeText.CaseFold(searchKey ?? "");
        var cutoff = Cutoff(maxAge);
        return Track(_store.RunAsync<IReadOnlyList<CacheRecord>?>(
            connection =>
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText =
                    "SELECT c.id, c.rank, c.timestamp, s.id, s.data, s.complete, s.timestamp FROM SeriesSearchCache c " +
                    "LEFT JOIN Series s ON s.id=c.id AND s.source=c.source WHERE c.source=$src AND c.search_term=$term ORDER BY c.rank;";
                cmd.Parameters.AddWithValue("$src", source);
                cmd.Parameters.AddWithValue("$term", term);
                var list = new List<CacheRecord>();
                var any = false;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    any = true;
                    if (reader.GetInt64(2) < cutoff)
                    {
                        return null; // expired
                    }

                    if (reader.GetInt64(1) < 0)
                    {
                        continue; // empty-result marker
                    }

                    if (reader.IsDBNull(3))
                    {
                        return null; // T7: missing series row = miss
                    }

                    list.Add(new CacheRecord(reader.GetString(0), null, reader.IsDBNull(4) ? "" : reader.GetString(4), !reader.IsDBNull(5) && reader.GetInt64(5) != 0, FromMs(reader.GetInt64(6))));
                }

                return any ? list : null;
            },
            cancellationToken), "search", r => r is not null);
    }

    /// <inheritdoc />
    public Task AddSeriesAsync(string source, CacheRecord series, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(series);
        var ts = Now();
        return _store.RunAsync(
            connection =>
            {
                UpsertSeries(connection, null, source, series, ts);
                return 0;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<CacheRecord?> GetSeriesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var cutoff = Cutoff(maxAge);
        return Track(_store.RunAsync(
            connection =>
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT id, data, complete, timestamp FROM Series WHERE id=$id AND source=$src AND timestamp>=$cutoff;";
                cmd.Parameters.AddWithValue("$id", seriesId);
                cmd.Parameters.AddWithValue("$src", source);
                cmd.Parameters.AddWithValue("$cutoff", cutoff);
                using var reader = cmd.ExecuteReader();
                return reader.Read() ? new CacheRecord(reader.GetString(0), null, reader.IsDBNull(1) ? "" : reader.GetString(1), !reader.IsDBNull(2) && reader.GetInt64(2) != 0, FromMs(reader.GetInt64(3))) : null;
            },
            cancellationToken), "series", r => r is not null);
    }

    /// <summary>Records the cache access (hit or miss) for telemetry (plan 10) and returns the result unchanged.</summary>
    private static async Task<T> Track<T>(Task<T> task, string kind, Func<T, bool> isHit)
    {
        var result = await task.ConfigureAwait(false);
        ComicTelemetry.RecordCache("online." + kind, isHit(result));
        return result;
    }

    /// <inheritdoc />
    public Task AddIssuesAsync(string source, IReadOnlyList<CacheRecord> issues, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var ts = Now();
        return _store.RunAsync(
            connection =>
            {
                using var tx = connection.BeginTransaction(deferred: false);
                foreach (var issue in issues)
                {
                    if (string.IsNullOrEmpty(issue.Id))
                    {
                        continue;
                    }

                    Execute(connection, tx, issue.Complete ? UpsertIssueComplete : UpsertIssueIncomplete,
                        ("$id", issue.Id), ("$src", source), ("$sid", (object?)issue.SeriesId), ("$data", issue.Json), ("$ts", ts));
                }

                tx.Commit();
                return 0;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CacheRecord>> GetSeriesIssuesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var cutoff = Cutoff(maxAge);
        return Track(_store.RunAsync<IReadOnlyList<CacheRecord>>(
            connection =>
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT id, series_id, data, complete, timestamp FROM Issues WHERE series_id=$sid AND source=$src AND timestamp>=$cutoff;";
                cmd.Parameters.AddWithValue("$sid", seriesId);
                cmd.Parameters.AddWithValue("$src", source);
                cmd.Parameters.AddWithValue("$cutoff", cutoff);
                var list = new List<CacheRecord>();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(ReadIssue(reader));
                }

                return list;
            },
            cancellationToken), "issues", r => r.Count > 0);
    }

    /// <inheritdoc />
    public Task<CacheRecord?> GetIssueAsync(string source, string issueId, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var cutoff = Cutoff(maxAge);
        return Track(_store.RunAsync(
            connection =>
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT id, series_id, data, complete, timestamp FROM Issues WHERE id=$id AND source=$src AND timestamp>=$cutoff;";
                cmd.Parameters.AddWithValue("$id", issueId);
                cmd.Parameters.AddWithValue("$src", source);
                cmd.Parameters.AddWithValue("$cutoff", cutoff);
                using var reader = cmd.ExecuteReader();
                return reader.Read() ? ReadIssue(reader) : null;
            },
            cancellationToken), "issue", r => r is not null);
    }

    /// <inheritdoc />
    public Task AddNegativeLookupAsync(string source, string key, CancellationToken cancellationToken)
    {
        var ts = Now();
        return _store.RunAsync(
            connection =>
            {
                Execute(connection, null,
                    "INSERT INTO NegativeLookups(source, key, timestamp) VALUES($src,$key,$ts) ON CONFLICT(source, key) DO UPDATE SET timestamp=excluded.timestamp;",
                    ("$src", source), ("$key", key), ("$ts", ts));
                return 0;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> HasNegativeLookupAsync(string source, string key, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var cutoff = Cutoff(maxAge);
        return Track(_store.RunAsync(
            connection =>
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM NegativeLookups WHERE source=$src AND key=$key AND timestamp>=$cutoff;";
                cmd.Parameters.AddWithValue("$src", source);
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$cutoff", cutoff);
                return cmd.ExecuteScalar() is not null;
            },
            cancellationToken), "negative", r => r);
    }

    /// <inheritdoc />
    public async Task<int> ExpireAsync(CancellationToken cancellationToken)
    {
        _logger.LogTrace("Cache expiry requested");
        var s = (_settings?.Current ?? OnlineSettingsSnapshot.Default).Cache;
        var now = Now();
        var searchCut = now - (long)TimeSpan.FromHours(Math.Max(1, s.SearchResultsTtlHours)).TotalMilliseconds;
        var seriesCut = now - (long)TimeSpan.FromHours(Math.Max(1, s.SeriesTtlHours)).TotalMilliseconds;
        var issueCut = now - (long)TimeSpan.FromDays(Math.Max(1, Math.Max(s.IssueTtlDays, s.RecentIssueTtlDays))).TotalMilliseconds;
        var negativeCut = now - (long)TimeSpan.FromHours(Math.Max(1, s.NegativeTtlHours)).TotalMilliseconds;
        var deleted = await _store.RunAsync(
            connection =>
            {
                using var tx = connection.BeginTransaction(deferred: false);
                var n = Execute(connection, tx, "DELETE FROM SeriesSearchCache WHERE timestamp<$c;", ("$c", searchCut));
                n += Execute(connection, tx, "DELETE FROM Series WHERE timestamp<$c;", ("$c", seriesCut));
                n += Execute(connection, tx, "DELETE FROM Issues WHERE timestamp<$c;", ("$c", issueCut));
                n += Execute(connection, tx, "DELETE FROM NegativeLookups WHERE timestamp<$c;", ("$c", negativeCut));
                n += Execute(connection, tx,
                    "DELETE FROM SeriesSearchCache WHERE EXISTS (SELECT 1 FROM SeriesSearchCache o WHERE o.source=SeriesSearchCache.source AND o.search_term=SeriesSearchCache.search_term AND o.id<>'' " +
                    "AND NOT EXISTS (SELECT 1 FROM Series s WHERE s.id=o.id AND s.source=o.source));"); // whole result sets with a missing series row (T7)
                tx.Commit();
                return n;
            },
            cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
        {
            _logger.LogDebug("Online cache expiry removed {Count} rows", deleted);
        }

        return deleted;
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken)
    {
        await _store.RunAsync(
            connection =>
            {
                using var tx = connection.BeginTransaction(deferred: false);
                foreach (var table in new[] { "SeriesSearchCache", "Series", "Issues", "NegativeLookups" })
                {
                    Execute(connection, tx, "DELETE FROM " + table + ";");
                }

                tx.Commit();
                try
                {
                    Execute(connection, null, "PRAGMA wal_checkpoint(TRUNCATE);");
                }
                catch (SqliteException ex)
                {
                    _logger.LogDebug(ex, "WAL checkpoint after clearing the cache failed");
                }

                return 0;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static CacheRecord ReadIssue(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? "" : reader.GetString(2), !reader.IsDBNull(3) && reader.GetInt64(3) != 0, FromMs(reader.GetInt64(4)));

    private static DateTimeOffset FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private static void UpsertSeries(SqliteConnection connection, SqliteTransaction? tx, string source, CacheRecord series, long ts) =>
        Execute(connection, tx, series.Complete ? UpsertSeriesComplete : UpsertSeriesIncomplete, ("$id", series.Id), ("$src", source), ("$data", series.Json), ("$ts", ts));

    private static int Execute(SqliteConnection connection, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd.ExecuteNonQuery();
    }

    private long Now() => TimeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    private long Cutoff(TimeSpan maxAge) => maxAge == Timeout.InfiniteTimeSpan ? long.MinValue : Now() - (long)maxAge.TotalMilliseconds;
}
