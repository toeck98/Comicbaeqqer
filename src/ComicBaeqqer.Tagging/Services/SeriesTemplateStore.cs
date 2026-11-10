using System.Globalization;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Volumes;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>
/// Remembered series name templates per folder/project (plan 09 section 9.2), stored next to the volume assignments with the same
/// scope keys. The remembered template is also what lets a later run recognise and strip the addition reliably. Thread-safe singleton.
/// </summary>
public interface ISeriesTemplateStore
{
    /// <summary>Gets the template of a scope (null = none).</summary>
    Task<string?> GetAsync(VolumeAssignmentScope scope, string scopeKey, CancellationToken cancellationToken);

    /// <summary>Gets the templates of many scopes; the result is keyed by the requested spelling, scopes without a template are missing.</summary>
    Task<IReadOnlyDictionary<string, string>> GetManyAsync(VolumeAssignmentScope scope, IReadOnlyCollection<string> scopeKeys, CancellationToken cancellationToken);

    /// <summary>Stores/overwrites a template (blank = delete).</summary>
    Task SetAsync(VolumeAssignmentScope scope, string scopeKey, string? template, CancellationToken cancellationToken);

    /// <summary>Re-keys the folder templates of a renamed/moved folder and of its sub folders (plan 15 15.6).</summary>
    Task MoveFolderAsync(Core.FileSystem.FileLocation from, Core.FileSystem.FileLocation to, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="ISeriesTemplateStore"/> (table <c>series_name_templates</c>, component "series-name-templates").</summary>
public sealed class SeriesTemplateStore(IAppDatabase database, TimeProvider timeProvider) : ISeriesTemplateStore
{
    /// <summary>Component name of the migrations.</summary>
    public const string Component = "series-name-templates";

    /// <summary>Migrations of this component (append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations =
    [
        new(Component, 1, """
            CREATE TABLE series_name_templates (
              scope_type TEXT NOT NULL,
              scope_key TEXT NOT NULL,
              template TEXT NOT NULL,
              updated_utc TEXT NOT NULL,
              PRIMARY KEY (scope_type, scope_key)
            );
            """),
    ];

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; } = database;

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async Task<string?> GetAsync(VolumeAssignmentScope scope, string scopeKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeKey);
        var many = await GetManyAsync(scope, [scopeKey], cancellationToken).ConfigureAwait(false);
        return many.TryGetValue(scopeKey, out var template) ? template : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, string>> GetManyAsync(VolumeAssignmentScope scope, IReadOnlyCollection<string> scopeKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeKeys);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (scopeKeys.Count == 0)
        {
            return result;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var requested in scopeKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT template FROM series_name_templates WHERE scope_type = $type AND scope_key = $key";
            command.Parameters.AddWithValue("$type", scope.ToString());
            command.Parameters.AddWithValue("$key", VolumeAssignmentStore.Normalize(scope, requested));
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string template && template.Length > 0)
            {
                result[requested] = template;
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task SetAsync(VolumeAssignmentScope scope, string scopeKey, string? template, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeKey);
        if (string.IsNullOrWhiteSpace(scopeKey))
        {
            throw new ArgumentException("Scope key must not be empty.", nameof(scopeKey));
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("$type", scope.ToString());
        command.Parameters.AddWithValue("$key", VolumeAssignmentStore.Normalize(scope, scopeKey));
        if (string.IsNullOrWhiteSpace(template))
        {
            command.CommandText = "DELETE FROM series_name_templates WHERE scope_type = $type AND scope_key = $key";
        }
        else
        {
            command.CommandText = "INSERT INTO series_name_templates(scope_type, scope_key, template, updated_utc) VALUES($type, $key, $template, $updated) " +
                "ON CONFLICT(scope_type, scope_key) DO UPDATE SET template = excluded.template, updated_utc = excluded.updated_utc";
            command.Parameters.AddWithValue("$template", template);
            command.Parameters.AddWithValue("$updated", TimeProvider.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task MoveFolderAsync(Core.FileSystem.FileLocation from, Core.FileSystem.FileLocation to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await FolderKeyMover.MoveAsync(Database, "series_name_templates", from, to, cancellationToken).ConfigureAwait(false);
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
