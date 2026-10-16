using System.Collections.Concurrent;
using System.Globalization;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Index;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>One group of a smart project result.</summary>
/// <param name="Key">Group value ("" = no value).</param>
/// <param name="Count">Number of hits in the group.</param>
public sealed record SmartProjectGroup(string Key, int Count);

/// <summary>Result of evaluating a smart project definition against the metadata index.</summary>
/// <param name="Hits">Matching index rows in the order of the definition (group field first, then the sort keys).</param>
/// <param name="Groups">Groups in order (empty without grouping).</param>
/// <param name="PendingReindex">Index rows that are still being upgraded in the background and therefore not considered yet ("X Dateien werden noch indiziert").</param>
public sealed record SmartProjectResult(IReadOnlyList<IndexEntry> Hits, IReadOnlyList<SmartProjectGroup> Groups, int PendingReindex);

/// <summary>Loads the last-action statuses (OperationStatus names) of a project's files for the filter field "Status der letzten Aktion".</summary>
/// <param name="cancellationToken">Cancellation.</param>
public delegate Task<IReadOnlyDictionary<FileLocation, string>?> StatusLoader(CancellationToken cancellationToken);

/// <summary>
/// Evaluates smart project definitions over the metadata index (SQL pre-selection + exact in-memory check), caches hit counts and
/// refreshes tracked projects automatically when the index changes (docs/plans/07 section 7.5). Module tagging-data.
/// </summary>
public interface ISmartProjectEvaluator
{
    /// <summary>Raised (background thread) with the id of a tracked smart project whose hit set changed after an index change.</summary>
    event Action<Guid>? HitsChanged;

    /// <summary>Evaluates a definition; throws <see cref="ArgumentException"/> for an invalid one.</summary>
    Task<SmartProjectResult> EvaluateAsync(SmartProjectDefinition definition, IReadOnlyDictionary<FileLocation, string>? statuses, CancellationToken cancellationToken);

    /// <summary>Number of hits (SQL COUNT when the filter translates exactly).</summary>
    Task<int> CountAsync(SmartProjectDefinition definition, IReadOnlyDictionary<FileLocation, string>? statuses, CancellationToken cancellationToken);

    /// <summary>Cached hit count of a project; starts tracking the project for automatic refresh.</summary>
    Task<int> GetHitCountAsync(Guid projectId, SmartProjectDefinition definition, StatusLoader? statusLoader, CancellationToken cancellationToken);

    /// <summary>Stops tracking a project (deleted or converted).</summary>
    void Forget(Guid projectId);
}

/// <summary>Maps index rows to the flat values the filter evaluator works on.</summary>
public static class FilterItemMapper
{
    /// <summary>Converts an index row; <paramref name="lastStatus"/> is the status of the last batch action when known.</summary>
    public static FilterItem From(IndexEntry entry, string? lastStatus = null) => new()
    {
        Series = entry.Series,
        Number = entry.IssueNumber ?? new ComicBaeqqer.Core.Metadata.IssueString(entry.Issue).Num,
        Title = entry.Title,
        Year = entry.Year,
        Month = entry.Month,
        Publisher = entry.Publisher,
        Imprint = entry.Imprint,
        Genres = entry.Genres,
        Tags = entry.Tags,
        Characters = entry.Characters,
        Teams = entry.Teams,
        Locations = entry.Locations,
        StoryArcs = entry.StoryArcs,
        Credits = entry.Credits,
        Language = entry.Language,
        AgeRating = entry.AgeRating,
        Format = entry.ComicFormat,
        PageCount = entry.PageCount,
        FileSize = entry.Version.Length,
        ArchiveFormat = entry.Format.ToString(),
        HasComicInfo = entry.HasTags,
        HasSourceId = !string.IsNullOrEmpty(entry.SourceIssueId),
        Root = entry.Location.RootName,
        Path = entry.Location.RelativePath,
        Modified = new DateTimeOffset(DateTime.SpecifyKind(entry.Version.LastWriteUtc, DateTimeKind.Utc)),
        Added = entry.CreatedUtc,
        LastStatus = lastStatus,
        ReadError = string.IsNullOrEmpty(entry.ReadError) ? null : entry.ReadError,
        ReadOnly = entry.ReadOnly,
        ExtensionMismatch = entry.ExtensionMismatch,
        HasFrontCover = entry.HasFrontCover,
    };
}

/// <summary>Default <see cref="ISmartProjectEvaluator"/>.</summary>
public sealed class SmartProjectEvaluator : ISmartProjectEvaluator, IDisposable
{
    private const string EpochUtc = "0001-01-01T00:00:00.0000000Z";
    private const int UpgradeBatch = 5000;

    private readonly IAppDatabase _database;
    private readonly TimeProvider _time;
    private readonly IIndexingQueue? _queue;
    private readonly IFileAccessPolicy? _policy;
    private readonly ILogger<SmartProjectEvaluator> _logger;
    private readonly TimeSpan _refreshDelay;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, Tracked> _tracked = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IIndexChangeNotifier? _notifier;
    private readonly Lock _timerLock = new();
    private readonly Timer _timer;
    private volatile bool _schemaReady;
    private bool _timerPending;
    private long _version;
    private int _upgradeRunning;
    private DateTimeOffset _lastUpgrade = DateTimeOffset.MinValue;

    /// <summary>Creates the evaluator (no I/O; subscribes to index changes).</summary>
    public SmartProjectEvaluator(
        IAppDatabase database,
        TimeProvider? time = null,
        IIndexChangeNotifier? notifier = null,
        IIndexingQueue? queue = null,
        IFileAccessPolicy? policy = null,
        ILogger<SmartProjectEvaluator>? logger = null,
        TimeSpan? refreshDelay = null)
    {
        _database = database;
        _time = time ?? TimeProvider.System;
        _queue = queue;
        _policy = policy;
        _logger = logger ?? NullLogger<SmartProjectEvaluator>.Instance;
        _refreshDelay = refreshDelay ?? TimeSpan.FromMilliseconds(1500);
        _timer = new Timer(_ => _ = RefreshTrackedAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _notifier = notifier;
        if (notifier is not null)
        {
            notifier.IndexChanged += OnIndexChanged;
        }
    }

    /// <inheritdoc />
    public event Action<Guid>? HitsChanged;

    /// <inheritdoc />
    public async Task<SmartProjectResult> EvaluateAsync(SmartProjectDefinition definition, IReadOnlyDictionary<FileLocation, string>? statuses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var compiled = Prepare(definition);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var sql = SmartFilterSql.Translate(definition.Filter, definition.Scope, now);

        var rows = new List<(IndexEntry Entry, FilterItem Item)>();
        int pending;
        await using (var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = $"SELECT {MetadataIndex.SelectColumns} FROM metadata_index WHERE detail_level >= {MetadataIndex.CurrentDetailLevel} AND ({sql.Where})";
                Bind(command, sql);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var entry = MetadataIndex.Map(reader);
                    var item = FilterItemMapper.From(entry, StatusOf(statuses, entry.Location));
                    if (sql.Exact || compiled.Matches(item, now))
                    {
                        rows.Add((entry, item));
                    }
                }
            }

            pending = await PendingAsync(connection, cancellationToken).ConfigureAwait(false);
        }

        if (pending > 0)
        {
            StartUpgrade();
        }

        var comparer = SmartProjectSorter.CreateComparer(definition);
        rows.Sort((a, b) => comparer.Compare(a.Item, b.Item));
        var groups = new List<SmartProjectGroup>();
        if (definition.GroupBy is not null)
        {
            foreach (var (_, item) in rows)
            {
                var key = SmartProjectSorter.GroupKey(definition, item) ?? "";
                if (groups.Count > 0 && string.Equals(groups[^1].Key, key, StringComparison.Ordinal))
                {
                    groups[^1] = groups[^1] with { Count = groups[^1].Count + 1 };
                }
                else
                {
                    groups.Add(new SmartProjectGroup(key, 1));
                }
            }
        }

        return new SmartProjectResult([.. rows.Select(r => r.Entry)], groups, pending);
    }

    /// <inheritdoc />
    public async Task<int> CountAsync(SmartProjectDefinition definition, IReadOnlyDictionary<FileLocation, string>? statuses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var compiled = Prepare(definition);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var sql = SmartFilterSql.Translate(definition.Filter, definition.Scope, now);
        if (!sql.Exact)
        {
            return (await EvaluateAsync(definition, statuses, cancellationToken).ConfigureAwait(false)).Hits.Count;
        }

        _ = compiled;
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM metadata_index WHERE detail_level >= {MetadataIndex.CurrentDetailLevel} AND ({sql.Where})";
        Bind(command, sql);
        var count = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (await PendingAsync(connection, cancellationToken).ConfigureAwait(false) > 0)
        {
            StartUpgrade();
        }

        return count;
    }

    /// <inheritdoc />
    public async Task<int> GetHitCountAsync(Guid projectId, SmartProjectDefinition definition, StatusLoader? statusLoader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var json = definition.ToJson();
        var version = Interlocked.Read(ref _version);
        if (_tracked.TryGetValue(projectId, out var cached) && cached.DefinitionJson == json && cached.Version == version)
        {
            return cached.Count;
        }

        var (count, fingerprint) = await MeasureAsync(definition, statusLoader, cancellationToken).ConfigureAwait(false);
        _tracked[projectId] = new Tracked(definition, json, count, fingerprint, version, statusLoader);
        return count;
    }

    /// <inheritdoc />
    public void Forget(Guid projectId) => _tracked.TryRemove(projectId, out _);

    /// <summary>Runs the automatic refresh of tracked projects now (tests; normally triggered by the debounce timer).</summary>
    public Task RefreshNowAsync() => RefreshTrackedAsync();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_notifier is not null)
        {
            _notifier.IndexChanged -= OnIndexChanged;
        }

        _lifetime.Cancel();
        _timer.Dispose();
    }

    private static string? StatusOf(IReadOnlyDictionary<FileLocation, string>? statuses, FileLocation location) =>
        statuses is not null && statuses.TryGetValue(location, out var status) ? status : null;

    private static CompiledFilter Prepare(SmartProjectDefinition definition)
    {
        var errors = definition.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException("Invalid smart project definition: " + string.Join("; ", errors), nameof(definition));
        }

        return FilterEvaluator.Compile(definition.Filter);
    }

    private static void Bind(SqliteCommand command, SqlFilter sql)
    {
        foreach (var (name, value) in sql.Parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
    }

    private static async Task<int> PendingAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM metadata_index WHERE detail_level < {MetadataIndex.CurrentDetailLevel}";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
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
                await _database.EnsureSchemaAsync(MetadataIndex.Migrations, cancellationToken).ConfigureAwait(false);
                _schemaReady = true;
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    // ---- hit count + fingerprint (membership hash) ----

    private async Task<(int Count, ulong Fingerprint)> MeasureAsync(SmartProjectDefinition definition, StatusLoader? statusLoader, CancellationToken cancellationToken)
    {
        var statuses = statusLoader is not null && definition.Filter.UsesField(FilterField.LastStatus)
            ? await statusLoader(cancellationToken).ConfigureAwait(false)
            : null;
        var compiled = Prepare(definition);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var sql = SmartFilterSql.Translate(definition.Filter, definition.Scope, now);
        var count = 0;
        ulong fingerprint = 0;
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql.Exact
            ? $"SELECT root_name, path_key FROM metadata_index WHERE detail_level >= {MetadataIndex.CurrentDetailLevel} AND ({sql.Where})"
            : $"SELECT {MetadataIndex.SelectColumns} FROM metadata_index WHERE detail_level >= {MetadataIndex.CurrentDetailLevel} AND ({sql.Where})";
        Bind(command, sql);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (sql.Exact)
                {
                    count++;
                    fingerprint += Fnv(reader.GetString(0).ToLowerInvariant() + "\n" + reader.GetString(1));
                }
                else
                {
                    var entry = MetadataIndex.Map(reader);
                    if (compiled.Matches(FilterItemMapper.From(entry, StatusOf(statuses, entry.Location)), now))
                    {
                        count++;
                        fingerprint += Fnv(entry.Location.RootName.ToLowerInvariant() + "\n" + SmartFilterSql.PathKey(entry.Location.RelativePath));
                    }
                }
            }
        }

        if (await PendingAsync(connection, cancellationToken).ConfigureAwait(false) > 0)
        {
            StartUpgrade();
        }

        return (count, fingerprint);
    }

    private static ulong Fnv(string text)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in text)
        {
            hash = (hash ^ ch) * 1099511628211UL;
        }

        return hash;
    }

    // ---- automatic refresh ----

    private void OnIndexChanged()
    {
        Interlocked.Increment(ref _version);
        if (_tracked.IsEmpty)
        {
            return;
        }

        lock (_timerLock)
        {
            if (_timerPending)
            {
                return;
            }

            _timerPending = true;
            try
            {
                _timer.Change(_refreshDelay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Shutting down.
            }
        }
    }

    private async Task RefreshTrackedAsync()
    {
        lock (_timerLock)
        {
            _timerPending = false;
        }

        foreach (var (projectId, tracked) in _tracked.ToArray())
        {
            if (_lifetime.IsCancellationRequested)
            {
                return;
            }

            try
            {
                var version = Interlocked.Read(ref _version);
                var (count, fingerprint) = await MeasureAsync(tracked.Definition, tracked.StatusLoader, _lifetime.Token).ConfigureAwait(false);
                var changed = count != tracked.Count || fingerprint != tracked.Fingerprint;
                if (_tracked.TryUpdate(projectId, tracked with { Count = count, Fingerprint = fingerprint, Version = version }, tracked) && changed)
                {
                    HitsChanged?.Invoke(projectId);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Refreshing smart project {ProjectId} failed", projectId);
            }
        }
    }

    // ---- upgrade of rows written before schema version 2 ----

    private void StartUpgrade()
    {
        if (_queue is null || _policy is null)
        {
            return;
        }

        var now = _time.GetUtcNow();
        if (now - _lastUpgrade < TimeSpan.FromSeconds(20) || Interlocked.CompareExchange(ref _upgradeRunning, 1, 0) != 0)
        {
            return;
        }

        _lastUpgrade = now;
        _ = Task.Run(async () =>
        {
            try
            {
                await UpgradeAsync(_lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutting down.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Scheduling the re-indexing of old index rows failed");
            }
            finally
            {
                Interlocked.Exchange(ref _upgradeRunning, 0);
            }
        });
    }

    private async Task UpgradeAsync(CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        var missing = new List<(string Root, string Key)>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = $"SELECT root_name, relative_path, path_key FROM metadata_index WHERE detail_level < {MetadataIndex.CurrentDetailLevel} LIMIT {UpgradeBatch}";
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var root = _policy!.Roots.FirstOrDefault(r => r.Available && string.Equals(r.Name, reader.GetString(0), StringComparison.OrdinalIgnoreCase));
                if (root is null)
                {
                    continue; // share currently unavailable: keep the row
                }

                var full = Path.Combine(root.FullPath, reader.GetString(1).Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full) || Directory.Exists(full))
                {
                    paths.Add(full);
                }
                else
                {
                    missing.Add((reader.GetString(0), reader.GetString(2)));
                }
            }
        }

        foreach (var (root, key) in missing)
        {
            await using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM metadata_index WHERE root_name = $root AND path_key = $key AND detail_level < $level";
            delete.Parameters.AddWithValue("$root", root);
            delete.Parameters.AddWithValue("$key", key);
            delete.Parameters.AddWithValue("$level", MetadataIndex.CurrentDetailLevel);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (paths.Count == 0)
        {
            return;
        }

        // Rows of schema version 1 are "valid" for the index (size+mtime match), so mark them stale; the queue then re-reads them.
        await using (var invalidate = connection.CreateCommand())
        {
            invalidate.CommandText = $"UPDATE metadata_index SET mtime_utc = '{EpochUtc}' WHERE detail_level < {MetadataIndex.CurrentDetailLevel}";
            await invalidate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        _queue!.Request(paths, IndexPriority.Background, _lifetime.Token);
    }

    private sealed record Tracked(SmartProjectDefinition Definition, string DefinitionJson, int Count, ulong Fingerprint, long Version, StatusLoader? StatusLoader);
}
