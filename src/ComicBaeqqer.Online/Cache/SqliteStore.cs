using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.Cache;

/// <summary>
/// Internal helper shared by <see cref="SqliteOnlineCache"/> and the image index: lazily creates and heals a set of tables in
/// the shared cache database (spec 05 §5.5, §5.9; T10-T12, T38; KI-REQ-05). One short-lived pooled connection per operation,
/// WAL, busy timeout 5 s. The schema version of each store is kept in a small meta table (the DB is shared by several
/// stores, so <c>PRAGMA user_version</c> cannot be used). A missing table or a corrupt DB file is repaired once and the
/// operation retried; the cache never crashes the application because of its own DB.
/// </summary>
internal sealed class SqliteStore
{
    private const int SqliteError = 1;
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADb = 26;

    private readonly Func<string> _pathProvider;
    private readonly string _name;
    private readonly int _version;
    private readonly string[] _schema;
    private readonly string[] _drop;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private volatile bool _ready;

    public SqliteStore(Func<string> pathProvider, string name, int version, string[] schema, string[] drop, ILogger logger)
    {
        _pathProvider = pathProvider;
        _name = name;
        _version = version;
        _schema = schema;
        _drop = drop;
        _logger = logger;
    }

    /// <summary>Runs <paramref name="work"/> on a fresh connection; repairs the schema/DB once on failure.</summary>
    public T Run<T>(Func<SqliteConnection, T> work, CancellationToken cancellationToken)
    {
        // All operations on one database file are queued in-process (first come, first served). SQLite itself only polls
        // for a busy write lock with growing sleeps, which starves a waiting writer (e.g. "clear cache") when other writers
        // run back to back ("database is locked"). Operations are short, so serialising them costs nothing noticeable.
        var gate = Gates.GetOrAdd(System.IO.Path.GetFullPath(_pathProvider()).ToUpperInvariant(), _ => new SemaphoreSlim(1, 1));
        gate.Wait(cancellationToken);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    EnsureReady();
                    using var connection = Open();
                    return work(connection);
                }
                catch (SqliteException ex) when (attempt == 0 && IsRepairable(ex, out var corrupt))
                {
                    _logger.LogWarning(ex, "Cache database problem ({Store}); repairing and retrying once", _name);
                    Repair(corrupt);
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    /// <summary>Runs <paramref name="work"/> asynchronously on the thread pool.</summary>
    public Task<T> RunAsync<T>(Func<SqliteConnection, T> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => Run(work, cancellationToken), cancellationToken);
    }

    /// <summary>Deletes the DB files (used when the file is corrupt). Pools are cleared first (Windows file locks).</summary>
    public void DeleteDatabaseFiles()
    {
        var path = _pathProvider();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not delete cache database file {File}", file);
            }
        }
    }

    private static bool IsRepairable(SqliteException ex, out bool corrupt)
    {
        corrupt = ex.SqliteErrorCode is SqliteCorrupt or SqliteNotADb;
        if (corrupt)
        {
            return true;
        }

        return ex.SqliteErrorCode == SqliteError &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase));
    }

    private void Repair(bool corrupt)
    {
        lock (_gate)
        {
            _ready = false;
            if (corrupt)
            {
                DeleteDatabaseFiles();
            }
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _pathProvider(),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            Pooling = true,
            DefaultTimeout = 5,
        }.ToString());
        try
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA busy_timeout=5000;";
            cmd.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void EnsureReady()
    {
        if (_ready)
        {
            return;
        }

        lock (_gate)
        {
            if (_ready)
            {
                return;
            }

            var dir = Path.GetDirectoryName(_pathProvider());
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var connection = Open();
            try
            {
                Exec(connection, "PRAGMA journal_mode=WAL;");
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is not (SqliteCorrupt or SqliteNotADb))
            {
                _logger.LogDebug(ex, "Could not switch the cache database to WAL");
            }

            Exec(connection, "CREATE TABLE IF NOT EXISTS StoreMeta(name TEXT NOT NULL PRIMARY KEY, version INTEGER NOT NULL);");
            long? current;
            using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT version FROM StoreMeta WHERE name=$n;";
                read.Parameters.AddWithValue("$n", _name);
                current = read.ExecuteScalar() as long?;
            }

            using var tx = connection.BeginTransaction(deferred: false);
            if (current is not null && current != _version)
            {
                _logger.LogInformation("Cache schema {Store} changed (v{Old} -> v{New}); recreating its tables", _name, current, _version);
                foreach (var sql in _drop)
                {
                    Exec(connection, sql, tx);
                }
            }

            foreach (var sql in _schema)
            {
                Exec(connection, sql, tx);
            }

            using (var upsert = connection.CreateCommand())
            {
                upsert.Transaction = tx;
                upsert.CommandText = "INSERT INTO StoreMeta(name, version) VALUES($n,$v) ON CONFLICT(name) DO UPDATE SET version=excluded.version;";
                upsert.Parameters.AddWithValue("$n", _name);
                upsert.Parameters.AddWithValue("$v", _version);
                upsert.ExecuteNonQuery();
            }

            tx.Commit();
            _ready = true;
        }
    }

    private static void Exec(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
