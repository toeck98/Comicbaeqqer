using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>
/// Bad-id cache of quick-tag (Python <c>IDCache</c>, spec 06 §6.6): ids the source does not return. Stored in the shared cache
/// database with a timestamp and a TTL (QT-5: "not returned" may be transient), short-lived connections (QT-12), merged with the
/// static <see cref="KnownBadIds"/> and actually applied. A broken database never fails quick-tag (all errors are logged).
/// </summary>
internal sealed class QuickTagBadIds
{
    /// <summary>Default time to live of a stored bad id.</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromDays(14);

    /// <summary>Python <c>KNOWN_BAD_IDS</c>.</summary>
    public static readonly IReadOnlySet<HashId> KnownBadIds = new HashSet<HashId>
    {
        new("comicvine.gamespot.com", "737049"),
        new("comicvine.gamespot.com", "753078"),
        new("comicvine.gamespot.com", "390219"),
    };

    private readonly Func<string> _path;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger? _logger;

    /// <summary>Creates the store.</summary>
    public QuickTagBadIds(Func<string> databasePath, TimeSpan? ttl = null, Func<DateTimeOffset>? clock = null, ILogger? logger = null)
    {
        _path = databasePath;
        _ttl = ttl ?? DefaultTtl;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _logger = logger;
    }

    /// <summary>Static plus non-expired stored bad ids (loaded once per call; empty set on database problems).</summary>
    public HashSet<HashId> Load()
    {
        var set = new HashSet<HashId>(KnownBadIds);
        try
        {
            Execute(connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT domain, id FROM quicktag_bad_ids WHERE added_utc >= $min";
                command.Parameters.AddWithValue("$min", (_clock() - _ttl).ToUnixTimeSeconds());
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    set.Add(new HashId(reader.GetString(0), reader.GetString(1)));
                }
            });
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not read the quick-tag bad id cache");
        }

        return set;
    }

    /// <summary>Stores ids (refreshes the timestamp of existing ones).</summary>
    public void Add(IEnumerable<HashId> ids)
    {
        var list = ids.ToList();
        if (list.Count == 0)
        {
            return;
        }

        try
        {
            Execute(connection =>
            {
                using var tx = connection.BeginTransaction(deferred: false);
                foreach (var id in list)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = tx;
                    command.CommandText = "INSERT INTO quicktag_bad_ids (domain, id, added_utc) VALUES ($d, $i, $t) ON CONFLICT(domain, id) DO UPDATE SET added_utc = excluded.added_utc";
                    command.Parameters.AddWithValue("$d", id.Domain);
                    command.Parameters.AddWithValue("$i", id.Id);
                    command.Parameters.AddWithValue("$t", _clock().ToUnixTimeSeconds());
                    command.ExecuteNonQuery();
                }

                tx.Commit();
            });
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not store quick-tag bad ids");
        }
    }

    /// <summary>Removes all stored bad ids (the static list stays).</summary>
    public void Clear()
    {
        try
        {
            Execute(connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM quicktag_bad_ids";
                command.ExecuteNonQuery();
            });
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not clear the quick-tag bad id cache");
        }
    }

    private void Execute(Action<SqliteConnection> work)
    {
        var path = _path();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using (var busy = connection.CreateCommand())
        {
            busy.CommandText = "PRAGMA busy_timeout = 5000";
            busy.ExecuteNonQuery();
        }

        using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE IF NOT EXISTS quicktag_bad_ids (domain TEXT NOT NULL, id TEXT NOT NULL, added_utc INTEGER NOT NULL, PRIMARY KEY (id, domain))";
            create.ExecuteNonQuery();
        }

        work(connection);
    }
}
