using System.Globalization;
using System.Text.Json;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Data;
using Microsoft.Data.Sqlite;

namespace ComicBaeqqer.Tagging.Volumes;

/// <summary>Default <see cref="IVolumeAssignmentStore"/> (module tagging-data, plan 05 "Gemerkte Zuordnungen").</summary>
public sealed class VolumeAssignmentStore(IAppDatabase database, TimeProvider timeProvider) : IVolumeAssignmentStore
{
    /// <summary>Migrations of component "volume-assignments" (v1 = <see cref="AppDatabaseSchema.VolumeAssignments"/>; append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations = AppDatabaseSchema.VolumeAssignments;

    private const int ChunkSize = 400;

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; } = database;

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async Task<VolumeAssignment?> GetAsync(VolumeAssignmentScope scope, string scopeKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeKey);
        var many = await GetManyAsync(scope, [scopeKey], cancellationToken).ConfigureAwait(false);
        return many.Count == 0 ? null : many[0];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<VolumeAssignment>> GetManyAsync(VolumeAssignmentScope scope, IReadOnlyCollection<string> scopeKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeKeys);
        if (scopeKeys.Count == 0)
        {
            return [];
        }

        // normalised key -> requested spellings (results carry the caller's spelling so it can match them to its own rows)
        var requested = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var key in scopeKeys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var normalised = Normalize(scope, key);
            if (!requested.TryGetValue(normalised, out var list))
            {
                requested[normalised] = list = [];
            }

            if (!list.Contains(key, StringComparer.Ordinal))
            {
                list.Add(key);
            }
        }

        var result = new List<VolumeAssignment>();
        if (requested.Count == 0)
        {
            return result;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in requested.Keys.Chunk(ChunkSize))
        {
            await using var command = connection.CreateCommand();
            var names = new List<string>();
            for (var i = 0; i < chunk.Length; i++)
            {
                names.Add("$k" + i.ToString(CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue(names[i], chunk[i]);
            }

            command.CommandText = $"SELECT scope_key, volume_ids, updated_utc FROM volume_assignments WHERE scope_type = $type AND scope_key IN ({string.Join(',', names)})";
            command.Parameters.AddWithValue("$type", scope.ToString());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var storedKey = reader.GetString(0);
                var ids = ParseIds(reader.GetString(1));
                var updated = DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var u) ? u : default;
                if (ids.Count == 0 || !requested.TryGetValue(storedKey, out var spellings))
                {
                    continue;
                }

                foreach (var spelling in spellings)
                {
                    result.Add(new VolumeAssignment(scope, spelling, ids, updated));
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task SetAsync(VolumeAssignmentScope scope, string scopeKey, IReadOnlyList<ComicVineId> volumeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeKey);
        ArgumentNullException.ThrowIfNull(volumeIds);
        if (string.IsNullOrWhiteSpace(scopeKey))
        {
            throw new ArgumentException("Scope key must not be empty.", nameof(scopeKey));
        }

        var key = Normalize(scope, scopeKey);
        var ids = volumeIds.Where(i => i is not null).DistinctBy(i => i.ToString(), StringComparer.Ordinal).Select(i => i.ToString()).ToList();
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("$type", scope.ToString());
        command.Parameters.AddWithValue("$key", key);
        if (ids.Count == 0)
        {
            command.CommandText = "DELETE FROM volume_assignments WHERE scope_type = $type AND scope_key = $key";
        }
        else
        {
            command.CommandText = "INSERT INTO volume_assignments(scope_type, scope_key, volume_ids, updated_utc) VALUES($type, $key, $ids, $updated) " +
                "ON CONFLICT(scope_type, scope_key) DO UPDATE SET volume_ids = excluded.volume_ids, updated_utc = excluded.updated_utc";
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
            command.Parameters.AddWithValue("$updated", TimeProvider.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Normalises a scope key: folders "Root:/rel" -> lower-cased root + path key (case-folded on Windows, unchanged elsewhere,
    /// '\' -> '/', no trailing '/'); projects -> GUID in "D" format when parseable.
    /// </summary>
    /// <inheritdoc />
    public async Task MoveFolderAsync(Core.FileSystem.FileLocation from, Core.FileSystem.FileLocation to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await FolderKeyMover.MoveAsync(Database, "volume_assignments", from, to, cancellationToken).ConfigureAwait(false);
    }

    internal static string Normalize(VolumeAssignmentScope scope, string key)
    {
        var text = key.Trim();
        if (scope == VolumeAssignmentScope.Project)
        {
            return Guid.TryParse(text, out var guid) ? guid.ToString("D") : text;
        }

        var separator = text.IndexOf(":/", StringComparison.Ordinal);
        if (separator < 0)
        {
            separator = text.IndexOf(":\\", StringComparison.Ordinal);
        }

        var root = separator < 0 ? text : text[..separator];
        var path = separator < 0 ? string.Empty : text[(separator + 2)..];
        path = path.Replace('\\', '/').Trim('/');
        if (OperatingSystem.IsWindows())
        {
            path = UnicodeText.CaseFold(path);
        }

        return root.ToLowerInvariant() + ":/" + path;
    }

    private static List<ComicVineId> ParseIds(string json)
    {
        var list = new List<ComicVineId>();
        try
        {
            foreach (var text in JsonSerializer.Deserialize<string[]>(json) ?? [])
            {
                if (ComicVineIdParser.TryParse(text, ComicVineIdKind.Volume, out var id) && id is not null)
                {
                    list.Add(id);
                }
            }
        }
        catch (JsonException)
        {
            // corrupt row: treated as "no assignment"
        }

        return list;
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
                await Database.EnsureSchemaAsync(Migrations, cancellationToken).ConfigureAwait(false);
                _schemaReady = true;
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
