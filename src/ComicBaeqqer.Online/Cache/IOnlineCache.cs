using ComicBaeqqer.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.Cache;

/// <summary>
/// One cached raw source record (spec 05 §5.1): the cache stores RAW source JSON (TEXT), mapping happens on every read so
/// mapping fixes take effect without clearing the cache.
/// </summary>
/// <param name="Id">Record id (series id or issue id).</param>
/// <param name="SeriesId">Series id (issues only).</param>
/// <param name="Json">Raw JSON of the record.</param>
/// <param name="Complete">True if from a detail endpoint (all fields incl. credits); incomplete data never downgrades complete data (§5.7).</param>
/// <param name="TimestampUtc">Last write time (refreshed on EVERY write, T9/SRC-25).</param>
public sealed record CacheRecord(string Id, string? SeriesId, string Json, bool Complete, DateTimeOffset TimestampUtc);

/// <summary>
/// SQLite metadata cache (Python <c>ComicCacher</c>, spec 05 §5, §5.9 "Port design"; KI-REQ-05): DB file
/// <see cref="IAppPaths.CacheDatabase"/>, WAL, short-lived pooled connections per operation, busy timeout 5 s, schema
/// version via <c>PRAGMA user_version</c> with self-healing (missing/old schema -> recreate, never crash), UTC timestamps,
/// index on Issues(series_id, source), search results with a rank column (T8) and LEFT JOIN semantics (missing series row =
/// miss, T7), explicit upserts (spec 05 §5.7 Port SQL). Reads are pure SELECTs with a max age; expiry runs in the
/// background service. "Clear cache" deletes rows in one transaction while the app runs. Thread-safe singleton.
/// Module online-comicvine.
/// </summary>
public interface IOnlineCache
{
    /// <summary>Stores a search result list (order = rank) for (source, searchKey); duplicate ids keep the first (T6).</summary>
    Task AddSearchResultsAsync(string source, string searchKey, IReadOnlyList<CacheRecord> series, CancellationToken cancellationToken);

    /// <summary>Cached search results in rank order, or null on a miss / expired / any referenced series row missing.</summary>
    Task<IReadOnlyList<CacheRecord>?> GetSearchResultsAsync(string source, string searchKey, TimeSpan maxAge, CancellationToken cancellationToken);

    /// <summary>Upserts one series record.</summary>
    Task AddSeriesAsync(string source, CacheRecord series, CancellationToken cancellationToken);

    /// <summary>Gets a series record younger than <paramref name="maxAge"/>; null on miss.</summary>
    Task<CacheRecord?> GetSeriesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken);

    /// <summary>Upserts issue records (each with its SeriesId).</summary>
    Task AddIssuesAsync(string source, IReadOnlyList<CacheRecord> issues, CancellationToken cancellationToken);

    /// <summary>All cached issues of a series younger than <paramref name="maxAge"/> (source order is not guaranteed; callers sort).</summary>
    Task<IReadOnlyList<CacheRecord>> GetSeriesIssuesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken);

    /// <summary>Gets one issue record younger than <paramref name="maxAge"/>; null on miss.</summary>
    Task<CacheRecord?> GetIssueAsync(string source, string issueId, TimeSpan maxAge, CancellationToken cancellationToken);

    /// <summary>Stores a negative lookup ("issue number N not found in series S") for the negative TTL.</summary>
    Task AddNegativeLookupAsync(string source, string key, CancellationToken cancellationToken);

    /// <summary>True if a negative lookup younger than <paramref name="maxAge"/> exists.</summary>
    Task<bool> HasNegativeLookupAsync(string source, string key, TimeSpan maxAge, CancellationToken cancellationToken);

    /// <summary>Deletes expired rows (called hourly by the maintenance service). Returns the number of deleted rows.</summary>
    Task<int> ExpireAsync(CancellationToken cancellationToken);

    /// <summary>Deletes all rows (admin "Cache leeren"), safe while the app runs.</summary>
    Task ClearAsync(CancellationToken cancellationToken);
}

/// <summary>Default SQLite <see cref="IOnlineCache"/> (module online-comicvine).</summary>
public sealed class SqliteOnlineCache : IOnlineCache
{
    private readonly ILogger<SqliteOnlineCache> _logger;

    /// <summary>Creates the cache; must not open the DB in the constructor (schema created lazily, self-healing).</summary>
    public SqliteOnlineCache(IAppPaths paths, TimeProvider timeProvider, ILogger<SqliteOnlineCache> logger)
    {
        Paths = paths;
        TimeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Paths (DB location).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Clock (tests use FakeTimeProvider).</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public Task AddSearchResultsAsync(string source, string searchKey, IReadOnlyList<CacheRecord> series, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.8, T6, T8");

    /// <inheritdoc />
    public Task<IReadOnlyList<CacheRecord>?> GetSearchResultsAsync(string source, string searchKey, TimeSpan maxAge, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.8, T7, T8");

    /// <inheritdoc />
    public Task AddSeriesAsync(string source, CacheRecord series, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.7");

    /// <inheritdoc />
    public Task<CacheRecord?> GetSeriesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.8");

    /// <inheritdoc />
    public Task AddIssuesAsync(string source, IReadOnlyList<CacheRecord> issues, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.7");

    /// <inheritdoc />
    public Task<IReadOnlyList<CacheRecord>> GetSeriesIssuesAsync(string source, string seriesId, TimeSpan maxAge, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.8");

    /// <inheritdoc />
    public Task<CacheRecord?> GetIssueAsync(string source, string issueId, TimeSpan maxAge, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.8");

    /// <inheritdoc />
    public Task AddNegativeLookupAsync(string source, string key, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md T1");

    /// <inheritdoc />
    public Task<bool> HasNegativeLookupAsync(string source, string key, TimeSpan maxAge, CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md T1");

    /// <inheritdoc />
    public Task<int> ExpireAsync(CancellationToken cancellationToken)
    {
        _logger.LogTrace("Cache expiry requested");
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.6, §5.9");
    }

    /// <inheritdoc />
    public Task ClearAsync(CancellationToken cancellationToken) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §5.9, KI-REQ-05");
}
