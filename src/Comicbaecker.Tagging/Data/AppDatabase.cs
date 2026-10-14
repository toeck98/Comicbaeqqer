using Comicbaecker.Core.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Comicbaecker.Tagging.Data;

/// <summary>
/// A schema migration of one component of <c>comicbaecker.db</c>. Each store declares its OWN component name and ordered
/// migrations, so modules never edit a shared migration list (parallel development). Versions start at 1 and are applied in
/// order inside one transaction each; already applied versions are skipped.
/// </summary>
/// <param name="Component">Component name, e.g. "metadata-index", "projects", "volume-assignments", "bulk-edit-presets".</param>
/// <param name="Version">Version number (1, 2, ...).</param>
/// <param name="Sql">DDL/DML executed in one transaction.</param>
public sealed record SchemaMigration(string Component, int Version, string Sql);

/// <summary>
/// The application database <c>&lt;DataDirectory&gt;/comicbaecker.db</c> (plans 02/03/05; separate from the online cache so
/// "Cache leeren" never deletes projects): short-lived pooled connections, WAL, busy timeout 5 s, foreign keys on,
/// per-component schema versioning in table <c>schema_versions(component, version)</c>. Complete implementation (FROZEN
/// shared infrastructure; stores own their migrations).
/// </summary>
public interface IAppDatabase
{
    /// <summary>Applies the given migrations of one component (idempotent, thread-safe). Call once before first use (lazy, from the store).</summary>
    Task EnsureSchemaAsync(IReadOnlyList<SchemaMigration> migrations, CancellationToken cancellationToken);

    /// <summary>Opens a new connection (dispose it promptly). Pragmas (foreign_keys, busy_timeout) are set.</summary>
    Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IAppDatabase"/> (complete).</summary>
public sealed class AppDatabase : IAppDatabase
{
    private readonly ILogger<AppDatabase> _logger;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly string _connectionString;
    private int _walEnabled;

    /// <summary>Creates the database accessor (no I/O in the constructor).</summary>
    public AppDatabase(IAppPaths paths, ILogger<AppDatabase> logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _logger = logger;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.AppDatabase,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 5,
        }.ToString();
    }

    /// <inheritdoc />
    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Interlocked.Exchange(ref _walEnabled, 1) == 0)
        {
            await using var wal = connection.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            await wal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return connection;
    }

    /// <inheritdoc />
    public async Task EnsureSchemaAsync(IReadOnlyList<SchemaMigration> migrations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        await _schemaLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (var create = connection.CreateCommand())
            {
                create.CommandText = "CREATE TABLE IF NOT EXISTS schema_versions (component TEXT PRIMARY KEY, version INTEGER NOT NULL)";
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var group in migrations.GroupBy(m => m.Component, StringComparer.Ordinal))
            {
                var current = 0;
                await using (var query = connection.CreateCommand())
                {
                    query.CommandText = "SELECT version FROM schema_versions WHERE component = $c";
                    query.Parameters.AddWithValue("$c", group.Key);
                    if (await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long v)
                    {
                        current = (int)v;
                    }
                }

                foreach (var migration in group.Where(m => m.Version > current).OrderBy(m => m.Version))
                {
                    await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    await using (var ddl = connection.CreateCommand())
                    {
                        ddl.Transaction = transaction;
                        ddl.CommandText = migration.Sql;
                        await ddl.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await using (var upsert = connection.CreateCommand())
                    {
                        upsert.Transaction = transaction;
                        upsert.CommandText = "INSERT INTO schema_versions(component, version) VALUES($c, $v) ON CONFLICT(component) DO UPDATE SET version = excluded.version";
                        upsert.Parameters.AddWithValue("$c", migration.Component);
                        upsert.Parameters.AddWithValue("$v", migration.Version);
                        await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    _logger.LogInformation("Applied schema migration {Component} v{Version}", migration.Component, migration.Version);
                }
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
