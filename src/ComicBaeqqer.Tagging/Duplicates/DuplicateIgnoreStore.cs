using System.Globalization;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Data;
using Microsoft.Data.Sqlite;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>Pairs of files the user marked "not a duplicate" (table <c>duplicate_ignores</c>); manageable list.</summary>
public interface IDuplicateIgnoreStore
{
    /// <summary>Raised after the list changed.</summary>
    event Action? Changed;

    /// <summary>Marks every pair of <paramref name="files"/> as deliberately different; existing pairs are kept.</summary>
    Task<int> AddAsync(IReadOnlyList<FileLocation> files, string user, CancellationToken cancellationToken);

    /// <summary>All ignored pairs, newest first.</summary>
    Task<IReadOnlyList<DuplicateIgnore>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Set of pair keys (see <see cref="DuplicateIgnoreKeys.PairKey"/>) for fast lookups during a search.</summary>
    Task<IReadOnlySet<string>> GetPairKeysAsync(CancellationToken cancellationToken);

    /// <summary>Removes the given entries (the pairs show up as duplicates again).</summary>
    Task<int> RemoveAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken);

    /// <summary>Removes all entries.</summary>
    Task<int> ClearAsync(CancellationToken cancellationToken);
}

/// <summary>Key helpers of the ignore list.</summary>
public static class DuplicateIgnoreKeys
{
    /// <summary>Comparison key of one file (case folded on Windows like <c>path_key</c>).</summary>
    public static string FileKey(FileLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var path = OperatingSystem.IsWindows() ? UnicodeText.CaseFold(location.RelativePath) : location.RelativePath;
        return location.RootName.ToUpperInvariant() + "/" + path;
    }

    /// <summary>Order independent key of a pair.</summary>
    public static string PairKey(FileLocation a, FileLocation b)
    {
        var ka = FileKey(a);
        var kb = FileKey(b);
        return string.CompareOrdinal(ka, kb) <= 0 ? ka + "\u001f" + kb : kb + "\u001f" + ka;
    }
}

/// <summary>SQLite implementation of <see cref="IDuplicateIgnoreStore"/>; follows moved files through the event bus.</summary>
public sealed class DuplicateIgnoreStore : IDuplicateIgnoreStore, IDisposable
{
    public const string Component = "duplicates";

    public static IReadOnlyList<SchemaMigration> Migrations { get; } =
    [
        new(Component, 1, """
            CREATE TABLE duplicate_ignores (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              key_a TEXT NOT NULL,
              key_b TEXT NOT NULL,
              root_a TEXT NOT NULL,
              path_a TEXT NOT NULL,
              root_b TEXT NOT NULL,
              path_b TEXT NOT NULL,
              created_utc TEXT NOT NULL,
              user_name TEXT NOT NULL DEFAULT '',
              UNIQUE (key_a, key_b)
            );
            CREATE INDEX ix_duplicate_ignores_b ON duplicate_ignores(key_b);
            """),
    ];

    private readonly IAppDatabase _database;
    private readonly IFileAccessPolicy _policy;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly IDisposable? _subscription;
    private volatile bool _schemaReady;

    public DuplicateIgnoreStore(IAppDatabase database, IFileAccessPolicy policy, IFileEventBus? events = null, TimeProvider? time = null)
    {
        _database = database;
        _policy = policy;
        _time = time ?? TimeProvider.System;
        _subscription = events?.Subscribe(OnFileEvent);
    }

    public event Action? Changed;

    public async Task<int> AddAsync(IReadOnlyList<FileLocation> files, string user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var distinct = files.Distinct(FileLocation.Comparer).ToList();
        if (distinct.Count < 2)
        {
            return 0;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var added = 0;
        await using (var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            for (var i = 0; i < distinct.Count; i++)
            {
                for (var j = i + 1; j < distinct.Count; j++)
                {
                    added += await InsertAsync(connection, transaction, distinct[i], distinct[j], user, cancellationToken).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (added > 0)
        {
            Changed?.Invoke();
        }

        return added;
    }

    public async Task<IReadOnlyList<DuplicateIgnore>> ListAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, root_a, path_a, root_b, path_b, created_utc, user_name FROM duplicate_ignores ORDER BY id DESC";
        var result = new List<DuplicateIgnore>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new DuplicateIgnore(
                reader.GetInt64(0),
                new FileLocation(reader.GetString(1), reader.GetString(2)),
                new FileLocation(reader.GetString(3), reader.GetString(4)),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(6)));
        }

        return result;
    }

    public async Task<IReadOnlySet<string>> GetPairKeysAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT key_a, key_b FROM duplicate_ignores";
        var result = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(reader.GetString(0) + "\u001f" + reader.GetString(1));
        }

        return result;
    }

    public async Task<int> RemoveAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return 0;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var removed = 0;
        await using (var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var id in ids.Distinct())
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM duplicate_ignores WHERE id = $id";
                command.Parameters.AddWithValue("$id", id);
                removed += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (removed > 0)
        {
            Changed?.Invoke();
        }

        return removed;
    }

    public async Task<int> ClearAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        int removed;
        await using (var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM duplicate_ignores";
            removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (removed > 0)
        {
            Changed?.Invoke();
        }

        return removed;
    }

    public void Dispose() => _subscription?.Dispose();

    private async Task<int> InsertAsync(SqliteConnection connection, SqliteTransaction transaction, FileLocation x, FileLocation y, string user, CancellationToken cancellationToken)
    {
        var kx = DuplicateIgnoreKeys.FileKey(x);
        var ky = DuplicateIgnoreKeys.FileKey(y);
        var (a, ka, b, kb) = string.CompareOrdinal(kx, ky) <= 0 ? (x, kx, y, ky) : (y, ky, x, kx);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO duplicate_ignores (key_a, key_b, root_a, path_a, root_b, path_b, created_utc, user_name)
            VALUES ($ka, $kb, $ra, $pa, $rb, $pb, $created, $user)
            """;
        command.Parameters.AddWithValue("$ka", ka);
        command.Parameters.AddWithValue("$kb", kb);
        command.Parameters.AddWithValue("$ra", a.RootName);
        command.Parameters.AddWithValue("$pa", a.RelativePath);
        command.Parameters.AddWithValue("$rb", b.RootName);
        command.Parameters.AddWithValue("$pb", b.RelativePath);
        command.Parameters.AddWithValue("$created", _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$user", user ?? "");
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind != FileEventKind.Moved || string.IsNullOrEmpty(fileEvent.NewPath))
        {
            return;
        }

        if (_policy.ToLocation(fileEvent.Path) is not { } oldLocation || _policy.ToLocation(fileEvent.NewPath) is not { } newLocation)
        {
            return;
        }

        try
        {
            FollowMoveAsync(oldLocation, newLocation).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            System.Diagnostics.Trace.TraceWarning($"Duplicate ignore list could not follow a move: {ex.Message}");
        }
    }

    private async Task FollowMoveAsync(FileLocation oldLocation, FileLocation newLocation)
    {
        await EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
        var oldKey = DuplicateIgnoreKeys.FileKey(oldLocation);
        var rows = new List<(long Id, FileLocation A, FileLocation B, string Created, string User)>();
        await using var connection = await _database.OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false);
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT id, root_a, path_a, root_b, path_b, created_utc, user_name FROM duplicate_ignores WHERE key_a = $k OR key_b = $k";
            select.Parameters.AddWithValue("$k", oldKey);
            await using var reader = await select.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false);
            while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false))
            {
                rows.Add((reader.GetInt64(0), new FileLocation(reader.GetString(1), reader.GetString(2)), new FileLocation(reader.GetString(3), reader.GetString(4)), reader.GetString(5), reader.GetString(6)));
            }
        }

        if (rows.Count == 0)
        {
            return;
        }

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false);
        foreach (var row in rows)
        {
            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM duplicate_ignores WHERE id = $id";
                delete.Parameters.AddWithValue("$id", row.Id);
                await delete.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }

            var aMoved = string.Equals(DuplicateIgnoreKeys.FileKey(row.A), oldKey, StringComparison.Ordinal);
            var other = aMoved ? row.B : row.A;
            await InsertAsync(connection, transaction, newLocation, other, row.User, CancellationToken.None).ConfigureAwait(false);
        }

        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_schemaReady)
            {
                await _database.EnsureSchemaAsync(Migrations, cancellationToken).ConfigureAwait(false);
                _schemaReady = true;
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
