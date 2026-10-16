using System.Globalization;
using System.Text;
using System.Text.Json;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Index;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>
/// Default <see cref="IProjectStore"/> (module tagging-data, docs/plans/03-projektansicht.md). All writes run in
/// <c>BEGIN IMMEDIATE</c> transactions so parallel callers serialise on the database instead of failing with a busy snapshot.
/// </summary>
public sealed class ProjectStore : IProjectStore, ISmartProjectService, IDisposable
{
    /// <summary>Migrations of component "projects" (v1 = <see cref="AppDatabaseSchema.Projects"/>; append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations =
    [
        .. AppDatabaseSchema.Projects,
        new(AppDatabaseSchema.ProjectsComponent, 2, """
            ALTER TABLE projects ADD COLUMN kind TEXT NOT NULL DEFAULT 'manual';
            ALTER TABLE projects ADD COLUMN filter_json TEXT;
            """),
    ];

    private const string ItemColumns = "item_id, project_id, root_name, relative_path, placeholder_json, sort_order, added_utc, last_status, last_message, last_run_utc";

    private const string ProjectColumns = "p.id, p.name, p.description, p.owner, p.shared, p.created_utc, p.modified_utc, " +
        "(SELECT COUNT(*) FROM project_items i WHERE i.project_id = p.id), p.kind, p.filter_json";

    private readonly IMetadataIndex? _index;
    private readonly ISmartProjectEvaluator? _smart;
    private readonly ILogger<ProjectStore> _logger;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly Lock _eventLock = new();
    private readonly IDisposable _subscription;
    private Task _eventTail = Task.CompletedTask;
    private volatile bool _schemaReady;

    /// <summary>Creates the store (no I/O in the constructor; subscribes to file events).</summary>
    public ProjectStore(
        IAppDatabase database,
        IFileAccessPolicy policy,
        IFileEventBus events,
        TimeProvider timeProvider,
        IMetadataIndex? index = null,
        ILogger<ProjectStore>? logger = null,
        ISmartProjectEvaluator? smart = null)
    {
        Database = database;
        Policy = policy;
        Events = events;
        TimeProvider = timeProvider;
        _index = index;
        _logger = logger ?? NullLogger<ProjectStore>.Instance;
        _subscription = events.Subscribe(OnFileEvent);
        _smart = smart;
        if (smart is not null)
        {
            smart.HitsChanged += RaiseChanged;
        }
    }

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public event Action<Guid>? Changed;

    // ---- projects ----

    /// <inheritdoc />
    public async Task<IReadOnlyList<Project>> GetProjectsAsync(string? userName, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var user = string.IsNullOrWhiteSpace(userName) ? null : userName.Trim();
        command.CommandText = $"SELECT {ProjectColumns} FROM projects p " +
            "WHERE $user IS NULL OR p.owner IS NULL OR p.shared <> 0 OR p.owner = $user COLLATE NOCASE " +
            "ORDER BY p.name COLLATE NOCASE, p.created_utc, p.id";
        command.Parameters.AddWithValue("$user", DbValue(user));
        var list = new List<Project>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(MapProject(reader));
        }

        await reader.DisposeAsync().ConfigureAwait(false);
        for (var i = 0; i < list.Count; i++)
        {
            list[i] = await WithHitCountAsync(list[i], cancellationToken).ConfigureAwait(false);
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<Project?> GetProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        Project? project;
        await using (var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            project = await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
        }

        return project is null ? null : await WithHitCountAsync(project, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Project> CreateAsync(string name, string? description, string? owner, bool shared, CancellationToken cancellationToken)
    {
        var cleanName = CleanName(name);
        var id = Guid.NewGuid();
        var now = Stamp();
        var project = await WriteAsync(
            async connection =>
            {
                await ExecAsync(
                    connection,
                    "INSERT INTO projects(id, name, description, owner, shared, created_utc, modified_utc) VALUES($id, $name, $desc, $owner, $shared, $now, $now)",
                    cancellationToken,
                    ("$id", id.ToString("D")),
                    ("$name", cleanName),
                    ("$desc", DbValue(NullIfBlank(description))),
                    ("$owner", DbValue(NullIfBlank(owner))),
                    ("$shared", shared ? 1 : 0),
                    ("$now", now)).ConfigureAwait(false);
                return (await ReadProjectAsync(connection, id, cancellationToken).ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(id);
        return project;
    }

    /// <inheritdoc />
    public async Task<Project> UpdateAsync(Guid projectId, string name, string? description, bool shared, CancellationToken cancellationToken)
    {
        var cleanName = CleanName(name);
        var project = await WriteAsync(
            async connection =>
            {
                var rows = await ExecAsync(
                    connection,
                    "UPDATE projects SET name = $name, description = $desc, shared = $shared, modified_utc = $now WHERE id = $id",
                    cancellationToken,
                    ("$id", projectId.ToString("D")),
                    ("$name", cleanName),
                    ("$desc", DbValue(NullIfBlank(description))),
                    ("$shared", shared ? 1 : 0),
                    ("$now", Stamp())).ConfigureAwait(false);
                if (rows == 0)
                {
                    throw new KeyNotFoundException($"Project {projectId} does not exist.");
                }

                return (await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(projectId);
        return project;
    }

    /// <inheritdoc />
    public async Task<Project> DuplicateAsync(Guid projectId, string newName, string? owner, CancellationToken cancellationToken)
    {
        var cleanName = CleanName(newName);
        var id = Guid.NewGuid();
        var now = Stamp();
        var project = await WriteAsync(
            async connection =>
            {
                var source = await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false)
                    ?? throw new KeyNotFoundException($"Project {projectId} does not exist.");
                await ExecAsync(
                    connection,
                    "INSERT INTO projects(id, name, description, owner, shared, created_utc, modified_utc, kind, filter_json) VALUES($id, $name, $desc, $owner, 0, $now, $now, $kind, $filter)",
                    cancellationToken,
                    ("$id", id.ToString("D")),
                    ("$name", cleanName),
                    ("$desc", DbValue(source.Description)),
                    ("$owner", DbValue(NullIfBlank(owner))),
                    ("$now", now),
                    ("$kind", source.Kind == ProjectKind.Smart ? KindSmart : KindManual),
                    ("$filter", DbValue(source.FilterJson))).ConfigureAwait(false);

                // The items of a smart project are only last-action statuses of files: a copy starts without them.
                IReadOnlyList<ProjectItem> items = source.Kind == ProjectKind.Smart
                    ? []
                    : await ReadItemsAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
                foreach (var item in items)
                {
                    await InsertItemAsync(connection, id, Guid.NewGuid(), item.Location, item.Placeholder, item.SortOrder, now, cancellationToken).ConfigureAwait(false);
                }

                return (await ReadProjectAsync(connection, id, cancellationToken).ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(id);
        return await WithHitCountAsync(project, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var deleted = await WriteAsync(
            async connection =>
            {
                // explicit child delete: does not rely on PRAGMA foreign_keys of the connection
                await ExecAsync(connection, "DELETE FROM project_items WHERE project_id = $id", cancellationToken, ("$id", projectId.ToString("D"))).ConfigureAwait(false);
                return await ExecAsync(connection, "DELETE FROM projects WHERE id = $id", cancellationToken, ("$id", projectId.ToString("D"))).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        _smart?.Forget(projectId);
        if (deleted > 0)
        {
            RaiseChanged(projectId);
        }
    }

    // ---- items ----

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProjectItem>> GetItemsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        Project? project;
        IReadOnlyList<ProjectItem> stored;
        await using (var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            project = await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
            stored = await ReadItemsAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
        }

        return project is { Kind: ProjectKind.Smart } ? await SmartItemsAsync(project, stored, cancellationToken).ConfigureAwait(false) : stored;
    }

    /// <inheritdoc />
    public async Task<ProjectAddResult> AddFilesAsync(Guid projectId, IReadOnlyList<FileLocation> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        await EnsureManualAsync(projectId, cancellationToken).ConfigureAwait(false);
        var locations = new List<FileLocation>();
        var seen = new HashSet<FileLocation>(FileLocation.Comparer);
        var duplicatesInBatch = 0;
        foreach (var file in files)
        {
            var location = Canonicalize(file);
            if (seen.Add(location))
            {
                locations.Add(location);
            }
            else
            {
                duplicatesInBatch++;
            }
        }

        var result = await WriteAsync(
            async connection =>
            {
                if (!await ProjectExistsAsync(connection, projectId, cancellationToken).ConfigureAwait(false))
                {
                    throw new KeyNotFoundException($"Project {projectId} does not exist.");
                }

                var next = await NextSortOrderAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
                var now = Stamp();
                var added = 0;
                foreach (var location in locations)
                {
                    if (await InsertItemAsync(connection, projectId, Guid.NewGuid(), location, null, next, now, cancellationToken, ignoreDuplicate: true).ConfigureAwait(false))
                    {
                        added++;
                        next++;
                    }
                }

                if (added > 0)
                {
                    await TouchAsync(connection, projectId, now, cancellationToken).ConfigureAwait(false);
                }

                return new ProjectAddResult(added, locations.Count - added + duplicatesInBatch);
            },
            cancellationToken).ConfigureAwait(false);
        if (result.Added > 0)
        {
            RaiseChanged(projectId);
        }

        return result;
    }

    /// <inheritdoc />
    public async Task AddPlaceholdersAsync(Guid projectId, IReadOnlyList<(ProjectPlaceholder Placeholder, int SortOrder)> placeholders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(placeholders);
        if (placeholders.Count == 0)
        {
            return;
        }

        await EnsureManualAsync(projectId, cancellationToken).ConfigureAwait(false);

        await WriteAsync(
            async connection =>
            {
                if (!await ProjectExistsAsync(connection, projectId, cancellationToken).ConfigureAwait(false))
                {
                    throw new KeyNotFoundException($"Project {projectId} does not exist.");
                }

                var now = Stamp();
                foreach (var (placeholder, sortOrder) in placeholders)
                {
                    await InsertItemAsync(connection, projectId, Guid.NewGuid(), null, placeholder ?? throw new ArgumentException("Placeholder must not be null.", nameof(placeholders)), sortOrder, now, cancellationToken).ConfigureAwait(false);
                }

                await TouchAsync(connection, projectId, now, cancellationToken).ConfigureAwait(false);
                return 0;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(projectId);
    }

    /// <inheritdoc />
    public async Task AssignPlaceholderAsync(Guid itemId, FileLocation file, CancellationToken cancellationToken)
    {
        var location = Canonicalize(file);
        var projectId = await WriteAsync(
            async connection =>
            {
                Guid project;
                await using (var select = connection.CreateCommand())
                {
                    select.CommandText = "SELECT project_id, placeholder_json, root_name FROM project_items WHERE item_id = $id";
                    select.Parameters.AddWithValue("$id", itemId.ToString("D"));
                    await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        throw new KeyNotFoundException($"Project item {itemId} does not exist.");
                    }

                    if (reader.IsDBNull(1) || !reader.IsDBNull(2))
                    {
                        throw new InvalidOperationException($"Project item {itemId} is not a placeholder.");
                    }

                    project = Guid.Parse(reader.GetString(0));
                }

                var key = PathKey(location.RelativePath);
                if (await FileItemExistsAsync(connection, project, location.RootName, key, null, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException($"The file '{location}' is already part of the project.");
                }

                var now = Stamp();
                await ExecAsync(
                    connection,
                    "UPDATE project_items SET root_name = $root, relative_path = $rel, path_key = $key, placeholder_json = NULL WHERE item_id = $id",
                    cancellationToken,
                    ("$root", location.RootName),
                    ("$rel", location.RelativePath),
                    ("$key", key),
                    ("$id", itemId.ToString("D"))).ConfigureAwait(false);
                await TouchAsync(connection, project, now, cancellationToken).ConfigureAwait(false);
                return project;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(projectId);
    }

    /// <inheritdoc />
    public async Task RemoveItemsAsync(Guid projectId, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return;
        }

        await EnsureManualAsync(projectId, cancellationToken).ConfigureAwait(false);

        var removed = await WriteAsync(
            async connection =>
            {
                var count = 0;
                foreach (var id in itemIds.Distinct())
                {
                    count += await ExecAsync(
                        connection,
                        "DELETE FROM project_items WHERE item_id = $id AND project_id = $project",
                        cancellationToken,
                        ("$id", id.ToString("D")),
                        ("$project", projectId.ToString("D"))).ConfigureAwait(false);
                }

                if (count > 0)
                {
                    await TouchAsync(connection, projectId, Stamp(), cancellationToken).ConfigureAwait(false);
                }

                return count;
            },
            cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            RaiseChanged(projectId);
        }
    }

    /// <inheritdoc />
    public async Task ReorderAsync(Guid projectId, IReadOnlyList<Guid> orderedItemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orderedItemIds);
        await EnsureManualAsync(projectId, cancellationToken).ConfigureAwait(false);
        await WriteAsync(
            async connection =>
            {
                var current = await ReadItemsAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
                var known = current.Select(i => i.ItemId).ToHashSet();
                var order = new List<Guid>(current.Count);
                var placed = new HashSet<Guid>();
                foreach (var id in orderedItemIds)
                {
                    if (known.Contains(id) && placed.Add(id))
                    {
                        order.Add(id);
                    }
                }

                // items missing from the request keep their relative order behind the listed ones
                order.AddRange(current.Select(i => i.ItemId).Where(id => !placed.Contains(id)));

                await using var update = connection.CreateCommand();
                update.CommandText = "UPDATE project_items SET sort_order = $order WHERE item_id = $id AND project_id = $project";
                var pOrder = update.Parameters.Add("$order", SqliteType.Integer);
                var pId = update.Parameters.Add("$id", SqliteType.Text);
                update.Parameters.AddWithValue("$project", projectId.ToString("D"));
                for (var i = 0; i < order.Count; i++)
                {
                    pOrder.Value = i;
                    pId.Value = order[i].ToString("D");
                    await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                if (order.Count > 0)
                {
                    await TouchAsync(connection, projectId, Stamp(), cancellationToken).ConfigureAwait(false);
                }

                return 0;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(projectId);
    }

    /// <inheritdoc />
    public async Task UpdateStatusesAsync(Guid projectId, IReadOnlyList<(FileLocation File, FileResult Result)> results, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (results.Count == 0)
        {
            return;
        }

        // the job may report the location a renamed/converted file moved to: make sure the item already follows
        await WaitForPendingEventsAsync().ConfigureAwait(false);
        var isSmart = await IsSmartAsync(projectId, cancellationToken).ConfigureAwait(false);
        var updated = await WriteAsync(
            async connection =>
            {
                var count = 0;
                var now = Stamp();
                await using var update = connection.CreateCommand();
                update.CommandText = "UPDATE project_items SET last_status = $status, last_message = $message, last_run_utc = $now " +
                    "WHERE project_id = $project AND root_name = $root AND path_key = $key";
                var pStatus = update.Parameters.Add("$status", SqliteType.Text);
                var pMessage = update.Parameters.Add("$message", SqliteType.Text);
                var pRoot = update.Parameters.Add("$root", SqliteType.Text);
                var pKey = update.Parameters.Add("$key", SqliteType.Text);
                update.Parameters.AddWithValue("$project", projectId.ToString("D"));
                update.Parameters.AddWithValue("$now", now);
                foreach (var (file, result) in results)
                {
                    if (file is null || result is null)
                    {
                        continue;
                    }

                    pStatus.Value = result.Status.ToString();
                    pMessage.Value = DbValue(result.Message);
                    pRoot.Value = file.RootName;
                    pKey.Value = PathKey(NormalizeRelative(file.RelativePath));
                    var changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    if (changed == 0 && isSmart)
                    {
                        // Smart projects have no item rows of their own: a row only remembers the status of the last action on a hit.
                        var location = Canonicalize(file);
                        await InsertItemAsync(connection, projectId, Guid.NewGuid(), location, null, 0, now, cancellationToken, ignoreDuplicate: true).ConfigureAwait(false);
                        pRoot.Value = location.RootName;
                        pKey.Value = PathKey(location.RelativePath);
                        changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    count += changed;
                }

                return count;
            },
            cancellationToken).ConfigureAwait(false);
        if (isSmart)
        {
            _smart?.Forget(projectId); // the hit set may depend on the statuses ("Status der letzten Aktion")
        }

        if (updated > 0)
        {
            RaiseChanged(projectId);
        }
    }

    /// <inheritdoc />
    public async Task MoveFileAsync(FileLocation oldLocation, FileLocation newLocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(oldLocation);
        ArgumentNullException.ThrowIfNull(newLocation);
        var from = new FileLocation(oldLocation.RootName, NormalizeRelative(oldLocation.RelativePath));
        var to = new FileLocation(newLocation.RootName, NormalizeRelative(newLocation.RelativePath));
        if (from.RelativePath.Length == 0 || to.RelativePath.Length == 0)
        {
            return;
        }

        var affected = await WriteAsync(connection => MoveTreeAsync(connection, from, to, cancellationToken), cancellationToken).ConfigureAwait(false);
        foreach (var id in affected)
        {
            RaiseChanged(id);
        }
    }

    /// <inheritdoc />
    public async Task<FileLocation?> RelocateAsync(Guid itemId, bool recursive, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        ProjectItem item;
        await using (var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {ItemColumns} FROM project_items WHERE item_id = $id";
            command.Parameters.AddWithValue("$id", itemId.ToString("D"));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new KeyNotFoundException($"Project item {itemId} does not exist.");
            }

            item = MapItem(reader);
        }

        if (item.Location is null)
        {
            return null;
        }

        var current = item.Location;
        var found = await Task.Run(() => FindReplacement(current, recursive, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return null;
        }

        if (!FileLocation.Comparer.Equals(found, current))
        {
            await MoveFileAsync(current, found, cancellationToken).ConfigureAwait(false);
        }

        return found;
    }

    /// <inheritdoc />
    public async Task ExportCsvAsync(Guid projectId, Stream target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var items = await GetItemsAsync(projectId, cancellationToken).ConfigureAwait(false);
        var versions = new List<(FileLocation, FileVersion)>();
        var missing = new HashSet<FileLocation>(FileLocation.Comparer);
        var unavailable = new HashSet<FileLocation>(FileLocation.Comparer);
        foreach (var item in items.Where(i => i.Location is not null))
        {
            var location = item.Location!;
            var check = Policy.Resolve(location, FileAccessKind.Read);
            if (!check.Allowed || check.FullPath is null)
            {
                unavailable.Add(location);
                continue;
            }

            var version = FileVersion.Of(check.FullPath);
            if (version is null)
            {
                missing.Add(location);
            }
            else
            {
                versions.Add((location, version));
            }
        }

        IReadOnlyDictionary<FileLocation, IndexEntry> indexed = new Dictionary<FileLocation, IndexEntry>(FileLocation.Comparer);
        if (_index is not null && versions.Count > 0)
        {
            indexed = await _index.GetAsync(versions, cancellationToken).ConfigureAwait(false);
        }

        await using var writer = new StreamWriter(target, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 4096, leaveOpen: true) { NewLine = "\r\n" };
        await writer.WriteLineAsync(string.Join(CsvSeparator, "Ordner", "Datei", "Serie", "Nr.", "Status")).ConfigureAwait(false);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string folder, name, series, number, status;
            if (item.Location is { } location)
            {
                folder = location.Parent?.ToString() ?? string.Empty;
                name = location.Name;
                indexed.TryGetValue(location, out var entry);
                series = entry?.Series ?? string.Empty;
                number = entry?.Issue ?? string.Empty;
                status = unavailable.Contains(location) ? "Freigabe nicht verfügbar"
                    : missing.Contains(location) ? "Datei fehlt"
                    : StatusLabel(item.LastStatus);
            }
            else
            {
                folder = string.Empty;
                name = string.Empty;
                series = item.Placeholder?.Series ?? string.Empty;
                number = item.Placeholder?.Number ?? string.Empty;
                status = "Fehlt im Bestand";
            }

            await writer.WriteLineAsync(string.Join(CsvSeparator, CsvCell(folder), CsvCell(name), CsvCell(series), CsvCell(number), CsvCell(status))).ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until all file event handlers started so far finished (tests, status writes).</summary>
    public async Task WaitForPendingEventsAsync()
    {
        while (true)
        {
            Task tail;
            lock (_eventLock)
            {
                tail = _eventTail;
            }

            await tail.ConfigureAwait(false);
            lock (_eventLock)
            {
                if (ReferenceEquals(tail, _eventTail))
                {
                    return;
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _subscription.Dispose();
        if (_smart is not null)
        {
            _smart.HitsChanged -= RaiseChanged;
        }

        _schemaLock.Dispose();
    }

    private const char CsvSeparator = ';';
    private const string KindManual = "manual";
    private const string KindSmart = "smart";

    // ---- smart projects (docs/plans/07 section 7.5) ----

    /// <inheritdoc />
    public IReadOnlyList<FilterPreset> Presets => FilterPresets.All;

    /// <inheritdoc />
    public async Task<Project> CreateSmartAsync(string name, string? description, string? owner, bool shared, SmartProjectDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition);
        var cleanName = CleanName(name);
        var id = Guid.NewGuid();
        var now = Stamp();
        var project = await WriteAsync(
            async connection =>
            {
                await ExecAsync(
                    connection,
                    "INSERT INTO projects(id, name, description, owner, shared, created_utc, modified_utc, kind, filter_json) VALUES($id, $name, $desc, $owner, $shared, $now, $now, $kind, $filter)",
                    cancellationToken,
                    ("$id", id.ToString("D")),
                    ("$name", cleanName),
                    ("$desc", DbValue(NullIfBlank(description))),
                    ("$owner", DbValue(NullIfBlank(owner))),
                    ("$shared", shared ? 1 : 0),
                    ("$now", now),
                    ("$kind", KindSmart),
                    ("$filter", definition.ToJson())).ConfigureAwait(false);
                return (await ReadProjectAsync(connection, id, cancellationToken).ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged(id);
        return await WithHitCountAsync(project, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SmartProjectDefinition?> GetDefinitionAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var project = await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
        return project is null ? null : DefinitionOf(project);
    }

    /// <inheritdoc />
    public async Task<Project> UpdateDefinitionAsync(Guid projectId, SmartProjectDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition);
        var project = await WriteAsync(
            async connection =>
            {
                var current = await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false)
                    ?? throw new KeyNotFoundException($"Project {projectId} does not exist.");
                if (current.Kind != ProjectKind.Smart)
                {
                    throw new InvalidOperationException("Only a smart project has a filter definition.");
                }

                await ExecAsync(
                    connection,
                    "UPDATE projects SET filter_json = $filter, modified_utc = $now WHERE id = $id",
                    cancellationToken,
                    ("$filter", definition.ToJson()),
                    ("$now", Stamp()),
                    ("$id", projectId.ToString("D"))).ConfigureAwait(false);
                return (await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);
        _smart?.Forget(projectId);
        RaiseChanged(projectId);
        return await WithHitCountAsync(project, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Project> ConvertToManualAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        Project? current;
        IReadOnlyList<ProjectItem> stored;
        await using (var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            current = await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
            stored = await ReadItemsAsync(connection, projectId, cancellationToken).ConfigureAwait(false);
        }

        if (current is null)
        {
            throw new KeyNotFoundException($"Project {projectId} does not exist.");
        }

        if (current.Kind != ProjectKind.Smart)
        {
            throw new InvalidOperationException("The project is already a normal project.");
        }

        var hits = await SmartItemsAsync(current, stored, cancellationToken).ConfigureAwait(false);
        var project = await WriteAsync(
            async connection =>
            {
                var now = Stamp();
                await ExecAsync(connection, "DELETE FROM project_items WHERE project_id = $id", cancellationToken, ("$id", projectId.ToString("D"))).ConfigureAwait(false);
                foreach (var hit in hits)
                {
                    var itemId = Guid.NewGuid();
                    await InsertItemAsync(connection, projectId, itemId, hit.Location, null, hit.SortOrder, now, cancellationToken, ignoreDuplicate: true).ConfigureAwait(false);
                    if (hit.LastStatus is { } status)
                    {
                        await ExecAsync(
                            connection,
                            "UPDATE project_items SET last_status = $status, last_message = $message, last_run_utc = $run WHERE item_id = $item",
                            cancellationToken,
                            ("$status", status.ToString()),
                            ("$message", DbValue(hit.LastMessage)),
                            ("$run", DbValue(hit.LastRunUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))),
                            ("$item", itemId.ToString("D"))).ConfigureAwait(false);
                    }
                }

                await ExecAsync(
                    connection,
                    "UPDATE projects SET kind = $kind, filter_json = NULL, modified_utc = $now WHERE id = $id",
                    cancellationToken,
                    ("$kind", KindManual),
                    ("$now", now),
                    ("$id", projectId.ToString("D"))).ConfigureAwait(false);
                return (await ReadProjectAsync(connection, projectId, cancellationToken).ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);
        _smart?.Forget(projectId);
        RaiseChanged(projectId);
        return project;
    }

    /// <inheritdoc />
    public Task<SmartProjectResult> PreviewAsync(SmartProjectDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition);
        return (_smart ?? throw new InvalidOperationException("Smart projects are not available (no evaluator registered).")).EvaluateAsync(definition, null, cancellationToken);
    }

    private static void ThrowIfInvalid(SmartProjectDefinition definition)
    {
        var errors = definition.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException("Invalid smart project definition: " + string.Join("; ", errors), nameof(definition));
        }
    }

    private async Task<bool> IsSmartAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind FROM projects WHERE id = $id";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string kind && string.Equals(kind, KindSmart, StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnsureManualAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await IsSmartAsync(projectId, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A smart project has no manually managed files; convert it to a normal project first.");
        }
    }

    private SmartProjectDefinition? DefinitionOf(Project project)
    {
        if (project.Kind != ProjectKind.Smart || string.IsNullOrWhiteSpace(project.FilterJson))
        {
            return null;
        }

        try
        {
            return SmartProjectDefinition.FromJson(project.FilterJson);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _logger.LogWarning(ex, "The filter of smart project {ProjectId} is invalid", project.Id);
            return null;
        }
    }

    private static IReadOnlyDictionary<FileLocation, string> StatusMap(IReadOnlyList<ProjectItem> stored)
    {
        var map = new Dictionary<FileLocation, string>(FileLocation.Comparer);
        foreach (var item in stored)
        {
            if (item.Location is not null && item.LastStatus is { } status)
            {
                map[item.Location] = status.ToString();
            }
        }

        return map;
    }

    private async Task<Project> WithHitCountAsync(Project project, CancellationToken cancellationToken)
    {
        if (_smart is null || DefinitionOf(project) is not { } definition)
        {
            return project;
        }

        try
        {
            var count = await _smart.GetHitCountAsync(project.Id, definition, ct => LoadStatusesAsync(project.Id, ct), cancellationToken).ConfigureAwait(false);
            return project with { ItemCount = count };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Counting the hits of smart project {ProjectId} failed", project.Id);
            return project with { ItemCount = 0 };
        }
    }

    private async Task<IReadOnlyDictionary<FileLocation, string>?> LoadStatusesAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return StatusMap(await ReadItemsAsync(connection, projectId, cancellationToken).ConfigureAwait(false));
    }

    private async Task<IReadOnlyList<ProjectItem>> SmartItemsAsync(Project project, IReadOnlyList<ProjectItem> stored, CancellationToken cancellationToken)
    {
        if (_smart is null || DefinitionOf(project) is not { } definition)
        {
            return [];
        }

        var statuses = StatusMap(stored);
        var byLocation = new Dictionary<FileLocation, ProjectItem>(FileLocation.Comparer);
        foreach (var item in stored)
        {
            if (item.Location is not null)
            {
                byLocation[item.Location] = item;
            }
        }

        var result = await _smart.EvaluateAsync(definition, statuses, cancellationToken).ConfigureAwait(false);
        var items = new List<ProjectItem>(result.Hits.Count);
        for (var i = 0; i < result.Hits.Count; i++)
        {
            var entry = result.Hits[i];
            byLocation.TryGetValue(entry.Location, out var status);
            items.Add(new ProjectItem
            {
                ItemId = SmartItemId(project.Id, entry.Location),
                ProjectId = project.Id,
                Location = entry.Location,
                SortOrder = i,
                AddedUtc = entry.IndexedUtc,
                LastStatus = status?.LastStatus,
                LastMessage = status?.LastMessage,
                LastRunUtc = status?.LastRunUtc,
            });
        }

        return items;
    }

    /// <summary>Stable id of a virtual item of a smart project (same file -> same id).</summary>
    internal static Guid SmartItemId(Guid projectId, FileLocation location)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(projectId.ToString("N") + "|" + location.RootName.ToLowerInvariant() + "|" + PathKey(location.RelativePath)));
        return new Guid(bytes);
    }

    private static string StatusLabel(OperationStatus? status) => status switch
    {
        null => string.Empty,
        OperationStatus.Success => "Erfolgreich",
        OperationStatus.NoMatch => "Kein Treffer",
        OperationStatus.LowConfidence => "Unsicher",
        OperationStatus.MultipleMatches => "Mehrere Treffer",
        OperationStatus.FetchFailed => "Abruf fehlgeschlagen",
        OperationStatus.RateLimited => "Rate-Limit",
        OperationStatus.ReadFailed => "Lesefehler",
        OperationStatus.WriteFailed => "Schreibfehler",
        OperationStatus.Skipped => "Übersprungen",
        OperationStatus.Unsupported => "Nicht unterstützt",
        OperationStatus.Cancelled => "Abgebrochen",
        _ => status.Value.ToString(),
    };

    /// <summary>Quotes a CSV cell and neutralises spreadsheet formula injection.</summary>
    internal static string CsvCell(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        var first = value[0];
        var formula = first is '=' or '+' or '@' or '\t' or '\r' || (first == '-' && (value.Length < 2 || !char.IsAsciiDigit(value[1])));
        if (formula)
        {
            value = "'" + value;
        }

        return value.IndexOfAny([CsvSeparator, '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }

    private static string PathKey(string relativePath) => OperatingSystem.IsWindows() ? UnicodeText.CaseFold(relativePath) : relativePath;

    private static string NormalizeRelative(string relativePath) => relativePath.Replace('\\', '/').Trim('/');

    private static object DbValue(object? value) => value ?? DBNull.Value;

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string CleanName(string name)
    {
        var clean = name?.Trim();
        if (string.IsNullOrEmpty(clean))
        {
            throw new ArgumentException("Project name must not be empty.", nameof(name));
        }

        return clean;
    }

    private string Stamp() => TimeProvider.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : default;

    private FileLocation Canonicalize(FileLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var relative = NormalizeRelative(location.RelativePath);
        if (relative.Length == 0)
        {
            throw new ArgumentException("A project file needs a relative path.", nameof(location));
        }

        var check = Policy.Resolve(new FileLocation(location.RootName, relative), FileAccessKind.Read);
        if (!check.Allowed || check.FullPath is null)
        {
            throw new FileAccessDeniedException(location.ToString(), check.DenialReason ?? "not allowed");
        }

        return Policy.ToLocation(check.FullPath) ?? throw new FileAccessDeniedException(location.ToString(), "outside configured roots");
    }

    // ---- database helpers ----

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

    private async Task<T> WriteAsync<T>(Func<SqliteConnection, Task<T>> action, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await ExecAsync(connection, "BEGIN IMMEDIATE", cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await action(connection).ConfigureAwait(false);
            await ExecAsync(connection, "COMMIT", cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                // transaction already gone
            }

            throw;
        }
    }

    private static async Task<int> ExecAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Project?> ReadProjectAsync(SqliteConnection connection, Guid projectId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {ProjectColumns} FROM projects p WHERE p.id = $id";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapProject(reader) : null;
    }

    private static Project MapProject(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        Name = r.GetString(1),
        Description = r.IsDBNull(2) ? null : r.GetString(2),
        Owner = r.IsDBNull(3) ? null : r.GetString(3),
        Shared = r.GetInt64(4) != 0,
        CreatedUtc = ParseTime(r.GetString(5)),
        ModifiedUtc = ParseTime(r.GetString(6)),
        ItemCount = (int)r.GetInt64(7),
        Kind = string.Equals(r.GetString(8), KindSmart, StringComparison.OrdinalIgnoreCase) ? ProjectKind.Smart : ProjectKind.Manual,
        FilterJson = r.IsDBNull(9) ? null : r.GetString(9),
    };

    private static async Task<IReadOnlyList<ProjectItem>> ReadItemsAsync(SqliteConnection connection, Guid projectId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {ItemColumns} FROM project_items WHERE project_id = $id ORDER BY sort_order, added_utc, rowid";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        var list = new List<ProjectItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(MapItem(reader));
        }

        return list;
    }

    private static ProjectItem MapItem(SqliteDataReader r)
    {
        ProjectPlaceholder? placeholder = null;
        if (!r.IsDBNull(4))
        {
            try
            {
                placeholder = JsonSerializer.Deserialize<ProjectPlaceholder>(r.GetString(4));
            }
            catch (JsonException)
            {
                placeholder = new ProjectPlaceholder(null, null, null, null, []);
            }
        }

        return new ProjectItem
        {
            ItemId = Guid.Parse(r.GetString(0)),
            ProjectId = Guid.Parse(r.GetString(1)),
            Location = r.IsDBNull(2) || r.IsDBNull(3) ? null : new FileLocation(r.GetString(2), r.GetString(3)),
            Placeholder = placeholder,
            SortOrder = (int)r.GetInt64(5),
            AddedUtc = ParseTime(r.GetString(6)),
            LastStatus = !r.IsDBNull(7) && Enum.TryParse<OperationStatus>(r.GetString(7), out var status) ? status : null,
            LastMessage = r.IsDBNull(8) ? null : r.GetString(8),
            LastRunUtc = r.IsDBNull(9) ? null : ParseTime(r.GetString(9)),
        };
    }

    private static async Task<bool> ProjectExistsAsync(SqliteConnection connection, Guid projectId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM projects WHERE id = $id";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<int> NextSortOrderAsync(SqliteConnection connection, Guid projectId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM project_items WHERE project_id = $id";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static Task<int> TouchAsync(SqliteConnection connection, Guid projectId, string now, CancellationToken cancellationToken) =>
        ExecAsync(connection, "UPDATE projects SET modified_utc = $now WHERE id = $id", cancellationToken, ("$now", now), ("$id", projectId.ToString("D")));

    private static async Task<bool> FileItemExistsAsync(SqliteConnection connection, Guid projectId, string root, string key, Guid? exceptItem, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM project_items WHERE project_id = $project AND root_name = $root AND path_key = $key AND ($except IS NULL OR item_id <> $except)";
        command.Parameters.AddWithValue("$project", projectId.ToString("D"));
        command.Parameters.AddWithValue("$root", root);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$except", DbValue(exceptItem?.ToString("D")));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <returns>True if a row was inserted (false only when <paramref name="ignoreDuplicate"/> and the file is already present).</returns>
    private static async Task<bool> InsertItemAsync(
        SqliteConnection connection,
        Guid projectId,
        Guid itemId,
        FileLocation? location,
        ProjectPlaceholder? placeholder,
        int sortOrder,
        string now,
        CancellationToken cancellationToken,
        bool ignoreDuplicate = false)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT " + (ignoreDuplicate ? "OR IGNORE " : string.Empty) +
            "INTO project_items(item_id, project_id, root_name, relative_path, path_key, placeholder_json, sort_order, added_utc) " +
            "VALUES($id, $project, $root, $rel, $key, $placeholder, $order, $now)";
        command.Parameters.AddWithValue("$id", itemId.ToString("D"));
        command.Parameters.AddWithValue("$project", projectId.ToString("D"));
        command.Parameters.AddWithValue("$root", DbValue(location?.RootName));
        command.Parameters.AddWithValue("$rel", DbValue(location?.RelativePath));
        command.Parameters.AddWithValue("$key", DbValue(location is null ? null : PathKey(location.RelativePath)));
        command.Parameters.AddWithValue("$placeholder", DbValue(placeholder is null ? null : JsonSerializer.Serialize(placeholder)));
        command.Parameters.AddWithValue("$order", sortOrder);
        command.Parameters.AddWithValue("$now", now);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    // ---- moves ----

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind != FileEventKind.Moved || fileEvent.NewPath is null)
        {
            // Deleted/Changed: items are references and are never removed; missing files are shown as missing by the view.
            return;
        }

        var from = Policy.ToLocation(fileEvent.Path);
        var to = Policy.ToLocation(fileEvent.NewPath);
        if (from is null || to is null)
        {
            return;
        }

        // handlers run synchronously on the publisher: chain the work so moves are applied in publication order
        lock (_eventLock)
        {
            _eventTail = _eventTail.ContinueWith(
                _ => ApplyMoveEventAsync(from, to),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }

    private async Task ApplyMoveEventAsync(FileLocation from, FileLocation to)
    {
        try
        {
            await MoveFileAsync(from, to, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Project store failed to follow the move of {Name}", from.Name);
        }
    }

    private async Task<IReadOnlyCollection<Guid>> MoveTreeAsync(SqliteConnection connection, FileLocation from, FileLocation to, CancellationToken cancellationToken)
    {
        var fromKey = PathKey(from.RelativePath);
        var rows = new List<(Guid Item, Guid Project, string Relative)>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT item_id, project_id, relative_path FROM project_items WHERE root_name = $root AND (path_key = $key OR substr(path_key, 1, $len) = $prefix)";
            select.Parameters.AddWithValue("$root", from.RootName);
            select.Parameters.AddWithValue("$key", fromKey);
            select.Parameters.AddWithValue("$len", fromKey.Length + 1);
            select.Parameters.AddWithValue("$prefix", fromKey + "/");
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), reader.GetString(2)));
            }
        }

        var touched = new HashSet<Guid>();
        var now = Stamp();
        foreach (var (item, project, relative) in rows)
        {
            var suffix = SuffixAfterPrefix(relative, fromKey);
            if (suffix is null)
            {
                continue;
            }

            var newRelative = to.RelativePath + suffix;
            var newKey = PathKey(newRelative);
            if (await FileItemExistsAsync(connection, project, to.RootName, newKey, item, cancellationToken).ConfigureAwait(false))
            {
                // the target is already part of the same project: keep that item, drop the now redundant one
                await ExecAsync(connection, "DELETE FROM project_items WHERE item_id = $id", cancellationToken, ("$id", item.ToString("D"))).ConfigureAwait(false);
            }
            else
            {
                await ExecAsync(
                    connection,
                    "UPDATE project_items SET root_name = $root, relative_path = $rel, path_key = $key WHERE item_id = $id",
                    cancellationToken,
                    ("$root", to.RootName),
                    ("$rel", newRelative),
                    ("$key", newKey),
                    ("$id", item.ToString("D"))).ConfigureAwait(false);
            }

            touched.Add(project);
        }

        foreach (var project in touched)
        {
            await TouchAsync(connection, project, now, cancellationToken).ConfigureAwait(false);
        }

        return touched;
    }

    /// <summary>Returns the part of <paramref name="relative"/> after the folder/file whose path key is <paramref name="prefixKey"/> ("" or "/sub/file"), or null.</summary>
    private static string? SuffixAfterPrefix(string relative, string prefixKey)
    {
        for (var n = 0; n <= relative.Length; n++)
        {
            if ((n == relative.Length || relative[n] == '/') && PathKey(relative[..n]) == prefixKey)
            {
                return relative[n..];
            }
        }

        return null;
    }

    // ---- relocate ----

    private FileLocation? FindReplacement(FileLocation missing, bool recursive, CancellationToken cancellationToken)
    {
        var check = Policy.Resolve(missing, FileAccessKind.Read);
        if (!check.Allowed || check.FullPath is null)
        {
            return null;
        }

        if (File.Exists(check.FullPath))
        {
            return Policy.ToLocation(check.FullPath) ?? missing;
        }

        // start at the nearest folder that still exists (never above the root)
        var folder = missing.Parent;
        string? searchPath = null;
        while (folder is not null)
        {
            var folderCheck = Policy.Resolve(folder, FileAccessKind.List);
            if (folderCheck.Allowed && folderCheck.FullPath is not null && Directory.Exists(folderCheck.FullPath))
            {
                searchPath = folderCheck.FullPath;
                break;
            }

            folder = folder.Parent;
        }

        if (searchPath is null)
        {
            return null;
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };
        FileLocation? best = null;
        foreach (var path in Directory.EnumerateFiles(searchPath, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(Path.GetFileName(path), missing.Name, comparer) || !Policy.Check(path, FileAccessKind.Read).Allowed)
            {
                continue;
            }

            var location = Policy.ToLocation(path);
            if (location is null || !string.Equals(location.RootName, missing.RootName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // shallowest match wins, then alphabetical (deterministic)
            if (best is null || CompareCandidates(location, best) < 0)
            {
                best = location;
            }
        }

        return best;
    }

    private static int CompareCandidates(FileLocation a, FileLocation b)
    {
        var depth = a.RelativePath.Count(c => c == '/').CompareTo(b.RelativePath.Count(c => c == '/'));
        return depth != 0 ? depth : string.CompareOrdinal(a.RelativePath, b.RelativePath);
    }

    private void RaiseChanged(Guid projectId)
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action<Guid>>())
        {
            try
            {
                handler(projectId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Project change subscriber failed");
            }
        }
    }
}
