using System.Globalization;
using ComicBaeqqer.Tagging.Data;

namespace ComicBaeqqer.Web.Services.Layout;

/// <summary>
/// Storage of the workspace layout (plan 08 section 8.5). The layout is server-wide: every caller uses the fixed key
/// <see cref="UserLayoutKeys.Server"/> unless a user name is passed (reserved for a later per-user mode).
/// </summary>
public interface IUserLayoutStore
{
    /// <summary>Loads the stored layout; missing, unreadable or invalid data gives the (clamped) default. Never throws for bad data.</summary>
    Task<LayoutState> LoadAsync(string? user, CancellationToken cancellationToken);

    /// <summary>Stores the layout (sanitized).</summary>
    Task SaveAsync(LayoutState state, string? user, CancellationToken cancellationToken);

    /// <summary>Deletes the stored layout so the default applies again.</summary>
    Task ResetAsync(string? user, CancellationToken cancellationToken);
}

/// <summary>Keys of the <c>user_layouts</c> table.</summary>
public static class UserLayoutKeys
{
    /// <summary>The single shared key of the server-wide layout.</summary>
    public const string Server = "server";

    /// <summary>Maps an optional user name to the storage key (null or blank = server-wide).</summary>
    public static string KeyOf(string? user) => string.IsNullOrWhiteSpace(user) ? Server : "user:" + user.Trim();
}

/// <summary>SQLite implementation of <see cref="IUserLayoutStore"/> (table <c>user_layouts</c> in comicbaeqqer.db).</summary>
public sealed class UserLayoutStore : IUserLayoutStore
{
    /// <summary>Schema component name.</summary>
    public const string Component = "user-layouts";

    /// <summary>Migrations of this store (own file, appended after the frozen version-1 schema).</summary>
    public static IReadOnlyList<SchemaMigration> Migrations { get; } =
    [
        new(Component, 1, """
            CREATE TABLE user_layouts (
              user_key TEXT PRIMARY KEY,
              layout_json TEXT NOT NULL,
              updated_utc TEXT NOT NULL
            );
            """),
    ];

    private readonly IAppDatabase _database;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <summary>Creates the store (no I/O).</summary>
    public UserLayoutStore(IAppDatabase database, TimeProvider? time = null)
    {
        _database = database;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<LayoutState> LoadAsync(string? user, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT layout_json FROM user_layouts WHERE user_key = $key";
        command.Parameters.AddWithValue("$key", UserLayoutKeys.KeyOf(user));
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return LayoutJson.Parse(value as string);
    }

    /// <inheritdoc />
    public async Task SaveAsync(LayoutState state, string? user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO user_layouts (user_key, layout_json, updated_utc) VALUES ($key, $json, $now)
            ON CONFLICT(user_key) DO UPDATE SET layout_json = excluded.layout_json, updated_utc = excluded.updated_utc
            """;
        command.Parameters.AddWithValue("$key", UserLayoutKeys.KeyOf(user));
        command.Parameters.AddWithValue("$json", LayoutJson.Serialize(state));
        command.Parameters.AddWithValue("$now", _time.GetUtcNow().ToString("o", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ResetAsync(string? user, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM user_layouts WHERE user_key = $key";
        command.Parameters.AddWithValue("$key", UserLayoutKeys.KeyOf(user));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
