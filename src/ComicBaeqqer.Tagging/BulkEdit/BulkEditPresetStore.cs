using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Tagging.Data;

namespace ComicBaeqqer.Tagging.BulkEdit;

/// <summary>Default <see cref="IBulkEditPresetStore"/> (module bulk-edit).</summary>
public sealed class BulkEditPresetStore(IAppDatabase database, TimeProvider timeProvider) : IBulkEditPresetStore
{
    /// <summary>Migrations of component "bulk-edit-presets" (v1 = <see cref="AppDatabaseSchema.BulkEditPresets"/>; append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations = AppDatabaseSchema.BulkEditPresets;

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; } = database;

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>Serializes a spec the way presets are stored (web defaults + string enums).</summary>
    internal static string Serialize(BulkEditSpec spec) => JsonSerializer.Serialize(spec, JsonOptions);

    /// <summary>Deserializes a stored spec.</summary>
    internal static BulkEditSpec? Deserialize(string json) => JsonSerializer.Deserialize<BulkEditSpec>(json, JsonOptions);

    /// <inheritdoc />
    public async Task<IReadOnlyList<BulkEditPreset>> GetAllAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, spec_json, updated_utc FROM bulk_edit_presets";
        var list = new List<BulkEditPreset>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            BulkEditSpec? spec;
            try
            {
                spec = Deserialize(reader.GetString(1));
            }
            catch (JsonException)
            {
                continue; // a corrupt row must not hide the other presets
            }

            if (spec is null)
            {
                continue;
            }

            var updated = DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.MinValue;
            list.Add(new BulkEditPreset(reader.GetString(0), spec, updated));
        }

        return [.. list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Name, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task SaveAsync(string name, BulkEditSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("The preset name must not be empty.", nameof(name));
        }

        var json = Serialize(spec);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO bulk_edit_presets (name, spec_json, updated_utc) VALUES ($name, $spec, $updated)
            ON CONFLICT(name) DO UPDATE SET spec_json = excluded.spec_json, updated_utc = excluded.updated_utc
            """;
        command.Parameters.AddWithValue("$name", trimmed);
        command.Parameters.AddWithValue("$spec", json);
        command.Parameters.AddWithValue("$updated", TimeProvider.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM bulk_edit_presets WHERE name = $name";
        command.Parameters.AddWithValue("$name", (name ?? "").Trim());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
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
