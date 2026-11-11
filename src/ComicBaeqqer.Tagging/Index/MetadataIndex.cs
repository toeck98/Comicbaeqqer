using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Index;

/// <summary>Default <see cref="IMetadataIndex"/> (module tagging-data).</summary>
public sealed class MetadataIndex : IMetadataIndex, IIndexChangeNotifier, IIndexRowRefreshNotifier, IDisposable
{
    /// <summary>Marker of rows that carry all columns of the current schema (<c>detail_level</c>; 2 = with <c>issue_count</c>, plan 15 I1); older rows are re-indexed in the background.</summary>
    public const int CurrentDetailLevel = 2;

    /// <summary>Migrations of component "metadata-index" (v1 = <see cref="AppDatabaseSchema.MetadataIndex"/>; later versions are appended here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations =
    [
        .. AppDatabaseSchema.MetadataIndex,
        new(AppDatabaseSchema.MetadataIndexComponent, 2, """
            ALTER TABLE metadata_index ADD COLUMN month INTEGER;
            ALTER TABLE metadata_index ADD COLUMN imprint TEXT;
            ALTER TABLE metadata_index ADD COLUMN genres TEXT;
            ALTER TABLE metadata_index ADD COLUMN tags TEXT;
            ALTER TABLE metadata_index ADD COLUMN characters TEXT;
            ALTER TABLE metadata_index ADD COLUMN teams TEXT;
            ALTER TABLE metadata_index ADD COLUMN locations TEXT;
            ALTER TABLE metadata_index ADD COLUMN story_arcs TEXT;
            ALTER TABLE metadata_index ADD COLUMN credits TEXT;
            ALTER TABLE metadata_index ADD COLUMN language TEXT;
            ALTER TABLE metadata_index ADD COLUMN age_rating TEXT;
            ALTER TABLE metadata_index ADD COLUMN comic_format TEXT;
            ALTER TABLE metadata_index ADD COLUMN has_front_cover INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE metadata_index ADD COLUMN read_only INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE metadata_index ADD COLUMN created_utc TEXT;
            ALTER TABLE metadata_index ADD COLUMN issue_num REAL;
            ALTER TABLE metadata_index ADD COLUMN detail_level INTEGER NOT NULL DEFAULT 0;
            CREATE INDEX ix_metadata_index_year ON metadata_index(year);
            CREATE INDEX ix_metadata_index_publisher ON metadata_index(publisher);
            """),
        new(AppDatabaseSchema.MetadataIndexComponent, 3, """
            ALTER TABLE metadata_index ADD COLUMN issue_count INTEGER;
            """),
    ];

    private const string Columns =
        "root_name, relative_path, file_size, mtime_utc, format, extension_mismatch, has_tags, series, issue, year, publisher, volume, title, " +
        "page_count, cover_hash, source_issue_id, source_series_id, read_error, capabilities_json, indexed_utc, " +
        "month, imprint, genres, tags, characters, teams, locations, story_arcs, credits, language, age_rating, comic_format, " +
        "has_front_cover, read_only, created_utc, issue_num, issue_count";

    /// <summary>The column list (in <see cref="Map"/> order) for queries on <c>metadata_index</c>.</summary>
    internal static string SelectColumns => Columns;

    private static readonly string[] ComicExtensions = [".cbz", ".cbr", ".cb7", ".cbt", ".zip", ".rar", ".7z", ".tar"];

    private readonly IMetadataSourceRegistry? _sources;
    private readonly ISettingsStore? _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<MetadataIndex> _logger;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly ConcurrentDictionary<int, Task> _pendingEvents = new();
    private readonly IDisposable _subscription;
    private volatile bool _schemaReady;
    private int _eventSequence;

    /// <summary>Creates the index (no I/O in the constructor).</summary>
    public MetadataIndex(
        IAppDatabase database,
        IComicArchiveFactory archives,
        IFileAccessPolicy policy,
        IFileEventBus events,
        IMetadataSourceRegistry? sources = null,
        ISettingsStore? settings = null,
        TimeProvider? time = null,
        ILogger<MetadataIndex>? logger = null)
    {
        Database = database;
        Archives = archives;
        Policy = policy;
        Events = events;
        _sources = sources;
        _settings = settings;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<MetadataIndex>.Instance;
        _subscription = events.Subscribe(OnFileEvent);
    }

    /// <inheritdoc />
    public event Action? IndexChanged;

    /// <inheritdoc />
    public event Action<IndexEntry>? RowRefreshed;

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<FileLocation, IndexEntry>> GetAsync(IReadOnlyCollection<(FileLocation Location, FileVersion Version)> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var result = new Dictionary<FileLocation, IndexEntry>(FileLocation.Comparer);
        if (files.Count == 0)
        {
            return result;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM metadata_index WHERE root_name = $root AND path_key = $key";
        var root = command.Parameters.Add("$root", SqliteType.Text);
        var key = command.Parameters.Add("$key", SqliteType.Text);
        foreach (var (location, version) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            root.Value = location.RootName;
            key.Value = PathKey(location.RelativePath);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var entry = Map(reader);
                if (entry.Version.Length == version.Length && entry.Version.LastWriteUtc == NormalizeUtc(version.LastWriteUtc))
                {
                    result[location] = entry;
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IndexEntry> IndexFileAsync(string fullPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(fullPath);
        var path = Policy.EnsureAllowed(fullPath, FileAccessKind.Read);
        var location = Policy.ToLocation(path) ?? throw new FileAccessDeniedException(fullPath, "outside configured roots");
        var version = FileVersion.Of(path) ?? throw new FileNotFoundException("File does not exist.", Path.GetFileName(path));

        var entry = await ReadEntryAsync(path, location, version, cancellationToken).ConfigureAwait(false);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await StoreAsync(entry, cancellationToken).ConfigureAwait(false);
        return entry;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IndexEntry>> FindByIssueIdAsync(string sourceIssueId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sourceIssueId))
        {
            return [];
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM metadata_index WHERE source_issue_id = $id ORDER BY root_name, relative_path";
        command.Parameters.AddWithValue("$id", sourceIssueId.Trim());
        return await ReadAllAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IndexEntry>> FindBySeriesAsync(string series, string issue, int? year, int yearTolerance, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken)
    {
        var seriesNorm = UnicodeText.NormalizeForSearch(series ?? "");
        var issueNorm = IssueString.Normalize(issue);
        if (seriesNorm.Length == 0 || issueNorm is null || rootNames is { Count: 0 })
        {
            return [];
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var sql = new System.Text.StringBuilder($"SELECT {Columns} FROM metadata_index WHERE series_norm = $series AND issue_norm = $issue");
        command.Parameters.AddWithValue("$series", seriesNorm);
        command.Parameters.AddWithValue("$issue", issueNorm);
        if (year is { } y)
        {
            var tolerance = Math.Max(0, yearTolerance);
            sql.Append(" AND year IS NOT NULL AND year BETWEEN $yearMin AND $yearMax");
            command.Parameters.AddWithValue("$yearMin", y - tolerance);
            command.Parameters.AddWithValue("$yearMax", y + tolerance);
        }

        if (rootNames is not null)
        {
            var names = new List<string>();
            var i = 0;
            foreach (var name in rootNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var parameter = "$r" + i++.ToString(CultureInfo.InvariantCulture);
                command.Parameters.AddWithValue(parameter, name);
                names.Add(parameter);
            }

            sql.Append(" AND root_name IN (").Append(string.Join(", ", names)).Append(')');
        }

        sql.Append(" ORDER BY root_name, relative_path");
        command.CommandText = sql.ToString();
        return await ReadAllAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<(int NotIndexed, int WithoutTags)> CountCoverageAsync(IReadOnlyCollection<string> rootNames, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rootNames);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var notIndexed = 0;
        var withoutTags = 0;
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var name in rootNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = Policy.Roots.FirstOrDefault(r => r.Available && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            if (root is null)
            {
                continue;
            }

            var rows = new Dictionary<string, (long Size, DateTime Mtime, bool HasTags, bool HasError)>(StringComparer.Ordinal);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT path_key, file_size, mtime_utc, has_tags, read_error FROM metadata_index WHERE root_name = $root";
                command.Parameters.AddWithValue("$root", root.Name);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows[reader.GetString(0)] = (reader.GetInt64(1), ParseUtc(reader.GetString(2)), reader.GetInt64(3) != 0, !reader.IsDBNull(4));
                }
            }

            foreach (var file in EnumerateComics(root.FullPath, cancellationToken))
            {
                var location = Policy.ToLocation(file);
                var version = FileVersion.Of(file);
                if (location is null || version is null)
                {
                    continue;
                }

                if (rows.TryGetValue(PathKey(location.RelativePath), out var row) && row.Size == version.Length && row.Mtime == NormalizeUtc(version.LastWriteUtc))
                {
                    if (!row.HasTags && !row.HasError)
                    {
                        withoutTags++;
                    }
                }
                else
                {
                    notIndexed++;
                }
            }
        }

        return (notIndexed, withoutTags);
    }

    /// <inheritdoc />
    public async Task InvalidateAsync(FileLocation location, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(location);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM metadata_index WHERE root_name = $root AND path_key = $key";
        command.Parameters.AddWithValue("$root", location.RootName);
        command.Parameters.AddWithValue("$key", PathKey(location.RelativePath));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        RaiseIndexChanged();
    }

    /// <inheritdoc />
    public async Task<IndexEntry?> RefreshTagKindsAsync(string fullPath, IReadOnlyCollection<string> presentFormatIds, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(fullPath);
        ArgumentNullException.ThrowIfNull(presentFormatIds);
        var check = Policy.Check(fullPath, FileAccessKind.Read);
        if (!check.Allowed || check.FullPath is null || Policy.ToLocation(check.FullPath) is not { } location || FileVersion.Of(check.FullPath) is not { } version)
        {
            return null;
        }

        var kinds = IndexTagKinds.Of(presentFormatIds);
        var stored = presentFormatIds.Count == 0 ? 0 : Math.Max(1, kinds);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (var update = connection.CreateCommand())
        {
            // only a row of exactly this file version, and only when the value differs
            update.CommandText = "UPDATE metadata_index SET has_tags = $tags WHERE root_name = $root AND path_key = $key AND file_size = $size AND mtime_utc = $mtime AND has_tags <> $tags";
            update.Parameters.AddWithValue("$tags", stored);
            update.Parameters.AddWithValue("$root", location.RootName);
            update.Parameters.AddWithValue("$key", PathKey(location.RelativePath));
            update.Parameters.AddWithValue("$size", version.Length);
            update.Parameters.AddWithValue("$mtime", FormatUtc(version.LastWriteUtc));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                return null;
            }
        }

        IndexEntry? entry = null;
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = $"SELECT {Columns} FROM metadata_index WHERE root_name = $root AND path_key = $key";
            select.Parameters.AddWithValue("$root", location.RootName);
            select.Parameters.AddWithValue("$key", PathKey(location.RelativePath));
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                entry = Map(reader);
            }
        }

        RaiseIndexChanged();
        if (entry is not null)
        {
            try
            {
                RowRefreshed?.Invoke(entry);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A row refresh subscriber failed");
            }
        }

        return entry;
    }

    /// <inheritdoc />
    public async Task<IndexPruneResult> PruneMissingAsync(FileLocation? scope, bool recursive, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var removed = 0;
        var skipped = new List<string>();
        var roots = Policy.Roots.Where(r => scope is null || string.Equals(r.Name, scope.RootName, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsReachable(root))
            {
                skipped.Add(root.Name);
                continue;
            }

            var prefix = scope?.RelativePath.Trim('/') ?? string.Empty;
            if (scope is not null && prefix.Length > 0 && !(Policy.Resolve(scope, FileAccessKind.List) is { Allowed: true, FullPath: { } folderPath } && Directory.Exists(folderPath)))
            {
                skipped.Add(root.Name);
                continue;
            }

            var stale = new List<string>();
            var rows = new List<(string Relative, string Key)>();
            await using (var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                await using var select = connection.CreateCommand();
                select.CommandText = "SELECT relative_path, path_key FROM metadata_index WHERE root_name = $root";
                select.Parameters.AddWithValue("$root", root.Name);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            foreach (var (relative, key) in rows)
            {
                if (scope is not null && !InScope(relative, prefix, scope is not null && recursive))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var check = Policy.Resolve(new FileLocation(root.Name, relative), FileAccessKind.Read);
                if (!check.Allowed || check.FullPath is null)
                {
                    continue; // denied rows are kept: nothing proves the file is gone
                }

                if (!File.Exists(check.FullPath) && !Directory.Exists(check.FullPath))
                {
                    stale.Add(key);
                }
            }

            if (stale.Count == 0)
            {
                continue;
            }

            await using var deleteConnection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await deleteConnection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            foreach (var key in stale)
            {
                await using var delete = deleteConnection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM metadata_index WHERE root_name = $root AND path_key = $key";
                delete.Parameters.AddWithValue("$root", root.Name);
                delete.Parameters.AddWithValue("$key", key);
                removed += await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (removed > 0)
        {
            RaiseIndexChanged();
        }

        return new IndexPruneResult(removed, skipped);
    }

    private static bool InScope(string relative, string prefix, bool recursive)
    {
        var rest = relative;
        if (prefix.Length > 0)
        {
            if (!relative.StartsWith(prefix + "/", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return false;
            }

            rest = relative[(prefix.Length + 1)..];
        }

        return recursive || !rest.Contains('/', StringComparison.Ordinal);
    }

    /// <summary>
    /// A root is reachable when it is available, its directory exists and it is not empty: an empty directory is what an
    /// unmounted share or a disconnected drive looks like, so nothing is pruned there.
    /// </summary>
    private static bool IsReachable(FileRoot root)
    {
        if (!root.Available)
        {
            return false;
        }

        try
        {
            return Directory.Exists(root.FullPath) && Directory.EnumerateFileSystemEntries(root.FullPath).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Waits until all file event handlers started so far finished (tests, shutdown).</summary>
    public async Task WaitForPendingEventsAsync()
    {
        while (true)
        {
            var tasks = _pendingEvents.Values.ToArray();
            if (tasks.Length == 0)
            {
                return;
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // _schemaLock is intentionally not disposed: background event handlers may still be running and a
        // SemaphoreSlim without a wait handle holds no unmanaged resources.
        _subscription.Dispose();
    }

    private static string PathKey(string relativePath) => OperatingSystem.IsWindows() ? UnicodeText.CaseFold(relativePath) : relativePath;

    private static DateTime NormalizeUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string FormatUtc(DateTime value) => NormalizeUtc(value).ToString("o", CultureInfo.InvariantCulture);

    private static DateTime ParseUtc(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    private static IEnumerable<string> EnumerateComics(string root, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ComicExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }
    }

    internal static IndexEntry Map(SqliteDataReader r)
    {
        string? Str(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        int? Int(int i) => r.IsDBNull(i) ? null : checked((int)r.GetInt64(i));
        ArchiveCapabilities? capabilities = null;
        if (Str(18) is { } json)
        {
            try
            {
                capabilities = JsonSerializer.Deserialize<ArchiveCapabilities>(json);
            }
            catch (JsonException)
            {
                // Stale/corrupt capabilities are re-evaluated by the caller.
            }
        }

        return new IndexEntry
        {
            Location = new FileLocation(r.GetString(0), r.GetString(1)),
            Version = new FileVersion(r.GetInt64(2), ParseUtc(r.GetString(3))),
            Format = Enum.TryParse<ArchiveFormat>(r.GetString(4), out var format) ? format : ArchiveFormat.Unknown,
            ExtensionMismatch = r.GetInt64(5) != 0,
            HasTags = r.GetInt64(6) != 0,
            TagKinds = (int)Math.Max(0, r.GetInt64(6)),
            Series = Str(7),
            Issue = Str(8),
            Year = Int(9),
            Publisher = Str(10),
            Volume = Int(11),
            Title = Str(12),
            PageCount = Int(13),
            CoverHash = Str(14),
            SourceIssueId = Str(15),
            SourceSeriesId = Str(16),
            ReadError = Str(17),
            Capabilities = capabilities,
            IndexedUtc = DateTimeOffset.Parse(r.GetString(19), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            Month = Int(20),
            Imprint = Str(21),
            Genres = IndexLists.DecodeList(Str(22)),
            Tags = IndexLists.DecodeList(Str(23)),
            Characters = IndexLists.DecodeList(Str(24)),
            Teams = IndexLists.DecodeList(Str(25)),
            Locations = IndexLists.DecodeList(Str(26)),
            StoryArcs = IndexLists.DecodeList(Str(27)),
            Credits = IndexLists.DecodeCredits(Str(28)),
            Language = Str(29),
            AgeRating = Str(30),
            ComicFormat = Str(31),
            HasFrontCover = r.GetInt64(32) != 0,
            ReadOnly = r.GetInt64(33) != 0,
            CreatedUtc = Str(34) is { } created ? DateTimeOffset.Parse(created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null,
            IssueNumber = r.IsDBNull(35) ? null : r.GetDouble(35),
            IssueCount = Int(36),
        };
    }

    private static async Task<IReadOnlyList<IndexEntry>> ReadAllAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var list = new List<IndexEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(Map(reader));
        }

        return list;
    }

    private static object DbValue(object? value) => value ?? DBNull.Value;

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

    private async Task StoreAsync(IndexEntry entry, CancellationToken cancellationToken)
    {
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await WriteRowAsync(connection, null, entry, cancellationToken).ConfigureAwait(false);
        RaiseIndexChanged();
    }

    /// <summary>Writes many rows in one transaction (bulk import, tests with large synthetic indexes).</summary>
    internal async Task StoreManyAsync(IReadOnlyList<IndexEntry> entries, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            await WriteRowAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        RaiseIndexChanged();
    }

    private async Task WriteRowAsync(SqliteConnection connection, SqliteTransaction? transaction, IndexEntry entry, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR REPLACE INTO metadata_index (root_name, relative_path, path_key, file_size, mtime_utc, format, extension_mismatch, has_tags,
              series, series_norm, issue, issue_norm, year, publisher, volume, title, page_count, cover_hash, source_issue_id, source_series_id,
              read_error, capabilities_json, indexed_utc, month, imprint, genres, tags, characters, teams, locations, story_arcs, credits,
              language, age_rating, comic_format, has_front_cover, read_only, created_utc, issue_num, detail_level, issue_count)
            VALUES ($root, $rel, $key, $size, $mtime, $format, $mismatch, $tags, $series, $seriesNorm, $issue, $issueNorm, $year, $publisher,
              $volume, $title, $pages, $cover, $issueId, $seriesId, $error, $caps, $indexed, $month, $imprint, $genres, $tagList, $characters, $teams, $locations, $arcs, $credits,
              $language, $age, $cformat, $frontCover, $readOnly, $created, $issueNum, $detail, $issueCount)
            """;
        var p = command.Parameters;
        p.AddWithValue("$root", entry.Location.RootName);
        p.AddWithValue("$rel", entry.Location.RelativePath);
        p.AddWithValue("$key", PathKey(entry.Location.RelativePath));
        p.AddWithValue("$size", entry.Version.Length);
        p.AddWithValue("$mtime", FormatUtc(entry.Version.LastWriteUtc));
        p.AddWithValue("$format", entry.Format.ToString());
        p.AddWithValue("$mismatch", entry.ExtensionMismatch ? 1 : 0);
        p.AddWithValue("$tags", !entry.HasTags ? 0 : Math.Max(1, entry.TagKinds));
        p.AddWithValue("$series", DbValue(entry.Series));
        p.AddWithValue("$seriesNorm", DbValue(string.IsNullOrWhiteSpace(entry.Series) ? null : UnicodeText.NormalizeForSearch(entry.Series)));
        p.AddWithValue("$issue", DbValue(entry.Issue));
        p.AddWithValue("$issueNorm", DbValue(IssueString.Normalize(entry.Issue)));
        p.AddWithValue("$year", DbValue(entry.Year));
        p.AddWithValue("$publisher", DbValue(entry.Publisher));
        p.AddWithValue("$volume", DbValue(entry.Volume));
        p.AddWithValue("$title", DbValue(entry.Title));
        p.AddWithValue("$pages", DbValue(entry.PageCount));
        p.AddWithValue("$cover", DbValue(entry.CoverHash));
        p.AddWithValue("$issueId", DbValue(entry.SourceIssueId));
        p.AddWithValue("$seriesId", DbValue(entry.SourceSeriesId));
        p.AddWithValue("$error", DbValue(entry.ReadError));
        p.AddWithValue("$caps", DbValue(entry.Capabilities is null ? null : JsonSerializer.Serialize(entry.Capabilities)));
        p.AddWithValue("$indexed", entry.IndexedUtc.ToString("o", CultureInfo.InvariantCulture));
        p.AddWithValue("$month", DbValue(entry.Month));
        p.AddWithValue("$imprint", DbValue(entry.Imprint));
        p.AddWithValue("$genres", DbValue(IndexLists.EncodeList(entry.Genres)));
        p.AddWithValue("$tagList", DbValue(IndexLists.EncodeList(entry.Tags)));
        p.AddWithValue("$characters", DbValue(IndexLists.EncodeList(entry.Characters)));
        p.AddWithValue("$teams", DbValue(IndexLists.EncodeList(entry.Teams)));
        p.AddWithValue("$locations", DbValue(IndexLists.EncodeList(entry.Locations)));
        p.AddWithValue("$arcs", DbValue(IndexLists.EncodeList(entry.StoryArcs)));
        p.AddWithValue("$credits", DbValue(IndexLists.EncodeCredits(entry.Credits)));
        p.AddWithValue("$language", DbValue(entry.Language));
        p.AddWithValue("$age", DbValue(entry.AgeRating));
        p.AddWithValue("$cformat", DbValue(entry.ComicFormat));
        p.AddWithValue("$frontCover", entry.HasFrontCover ? 1 : 0);
        p.AddWithValue("$readOnly", entry.ReadOnly ? 1 : 0);
        p.AddWithValue("$created", DbValue(entry.CreatedUtc?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture)));
        p.AddWithValue("$issueNum", DbValue(entry.IssueNumber ?? new IssueString(entry.Issue).Num));
        p.AddWithValue("$detail", CurrentDetailLevel);
        p.AddWithValue("$issueCount", DbValue(entry.IssueCount));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private void RaiseIndexChanged()
    {
        try
        {
            IndexChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "An index change subscriber failed");
        }
    }

    private async Task<IndexEntry> ReadEntryAsync(string path, FileLocation location, FileVersion version, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(path);
        var now = _time.GetUtcNow();
        IndexEntry Failed(string error, ArchiveFormat format = ArchiveFormat.Unknown, bool mismatch = false, ArchiveCapabilities? caps = null) => new()
        {
            Location = location,
            Version = version,
            Format = format,
            ExtensionMismatch = mismatch,
            ReadError = error,
            Capabilities = caps,
            IndexedUtc = now,
            CreatedUtc = CreatedOf(path),
            ReadOnly = caps is { CanRead: true, CanWriteTags: false },
        };

        try
        {
            using var archive = Archives.Open(path);
            var caps = archive.GetCapabilities();
            if (!caps.CanRead)
            {
                return Failed($"Cannot read '{name}': {caps.UnsupportedReason ?? "unsupported archive"}", archive.Format, archive.ExtensionMismatch, caps);
            }

            if (!archive.SeemsToBeAComicArchive())
            {
                return Failed($"'{name}' is not a comic archive (no page images found)", archive.Format, archive.ExtensionMismatch, caps);
            }

            string? series = null, issue = null, publisher = null, title = null, issueId = null, seriesId = null;
            int? year = null, volume = null, pageCount = null, issueCount = null;
            string? imprint = null, language = null, ageRating = null, comicFormat = null;
            int? month = null;
            IReadOnlyList<string> genres = [], tags = [], characters = [], teams = [], locations = [], arcs = [];
            IReadOnlyList<FilterCredit> credits = [];
            var frontCover = false;
            var errors = new List<string>();
            var formats = (_settings?.Current.Ui.ReadTags ?? ["cr"]).Distinct(StringComparer.Ordinal).ToList();
            foreach (var formatId in formats)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!archive.HasTags(formatId))
                {
                    continue;
                }

                var read = await archive.ReadTagsAsync(formatId, cancellationToken).ConfigureAwait(false);
                if (!read.Success)
                {
                    errors.Add($"Cannot read '{formatId}' tags of '{name}': {read.Error}");
                    continue;
                }

                var m = read.Metadata; // later formats win, but only with non-empty values
                series = NonEmpty(m.Series) ?? series;
                issue = NonEmpty(m.Issue) ?? issue;
                publisher = NonEmpty(m.Publisher) ?? publisher;
                title = NonEmpty(m.Title) ?? title;
                year = m.Year ?? year;
                volume = m.Volume ?? volume;
                issueCount = m.IssueCount ?? issueCount;
                pageCount = m.PageCount ?? pageCount;
                imprint = NonEmpty(m.Imprint) ?? imprint;
                language = NonEmpty(m.Language) ?? language;
                ageRating = NonEmpty(m.MaturityRating) ?? ageRating;
                comicFormat = NonEmpty(m.Format) ?? comicFormat;
                month = m.Month ?? month;
                genres = NonEmptyList(m.Genres) ?? genres;
                tags = NonEmptyList(m.Tags) ?? tags;
                characters = NonEmptyList(m.Characters) ?? characters;
                teams = NonEmptyList(m.Teams) ?? teams;
                locations = NonEmptyList(m.Locations) ?? locations;
                arcs = NonEmptyList(m.StoryArcs) ?? arcs;
                if (m.Credits.Count > 0)
                {
                    credits = [.. m.Credits.Where(c => !string.IsNullOrWhiteSpace(c.Person)).Select(c => new FilterCredit(c.Person.Trim(), c.Role?.Trim() ?? ""))];
                }

                frontCover |= m.Pages.Any(pg => string.Equals(pg.Type, PageType.FrontCover, StringComparison.OrdinalIgnoreCase));
                issueId = FindId(s => s.FindIssueId(m)) ?? issueId;
                seriesId = FindId(s => s.FindSeriesId(m)) ?? seriesId;
            }

            var coverHash = await HashCoverAsync(archive, cancellationToken).ConfigureAwait(false);
            return new IndexEntry
            {
                Location = location,
                Version = version,
                Format = archive.Format,
                ExtensionMismatch = archive.ExtensionMismatch,
                HasTags = archive.GetPresentFormats().Count > 0,
                TagKinds = IndexTagKinds.Of(archive.GetPresentFormats()),
                Series = series,
                Issue = issue,
                Year = year,
                Publisher = publisher,
                Volume = volume,
                Title = title,
                PageCount = archive.PageCount > 0 ? archive.PageCount : pageCount,
                CoverHash = coverHash,
                SourceIssueId = issueId,
                SourceSeriesId = seriesId,
                ReadError = errors.Count == 0 ? null : string.Join("; ", errors),
                Capabilities = caps,
                IndexedUtc = now,
                Month = month,
                Imprint = imprint,
                Genres = genres,
                Tags = tags,
                Characters = characters,
                Teams = teams,
                Locations = locations,
                StoryArcs = arcs,
                Credits = credits,
                Language = language,
                AgeRating = ageRating,
                ComicFormat = comicFormat,
                HasFrontCover = frontCover,
                ReadOnly = !caps.CanWriteTags,
                CreatedUtc = CreatedOf(path),
                IssueNumber = new IssueString(issue).Num,
                IssueCount = issueCount,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileAccessDeniedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indexing failed for {Location}", location);
            return Failed($"Cannot read '{name}': {ex.Message}");
        }
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static IReadOnlyList<string>? NonEmptyList(IEnumerable<string> values)
    {
        var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
        return list.Count == 0 ? null : list;
    }

    private static DateTimeOffset? CreatedOf(string path)
    {
        try
        {
            var created = File.GetCreationTimeUtc(path);
            return created.Year < 1700 ? null : new DateTimeOffset(DateTime.SpecifyKind(created, DateTimeKind.Utc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? FindId(Func<IMetadataSource, string?> finder)
    {
        if (_sources is null)
        {
            return null;
        }

        foreach (var source in _sources.All)
        {
            try
            {
                if (finder(source) is { Length: > 0 } id)
                {
                    return id;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Source {Source} failed to find an id", source.Id);
            }
        }

        return null;
    }

    private static async Task<string?> HashCoverAsync(IComicArchive archive, CancellationToken cancellationToken)
    {
        if (archive.PageCount == 0)
        {
            return null;
        }

        var page = await archive.ReadPageAsync(0, cancellationToken).ConfigureAwait(false);
        return page.Data is null ? null : Convert.ToHexStringLower(SHA256.HashData(page.Data))[..32];
    }

    // ---- file events (handlers run synchronously on the publisher: do the work in the background) ----

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind is FileEventKind.Created)
        {
            return;
        }

        var id = Interlocked.Increment(ref _eventSequence);
        var task = Task.Run(async () =>
        {
            try
            {
                await HandleEventAsync(fileEvent).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Metadata index failed to handle {Kind} of {Path}", fileEvent.Kind, Path.GetFileName(fileEvent.Path));
            }
            finally
            {
                _pendingEvents.TryRemove(id, out _);
            }
        });
        _pendingEvents[id] = task;
    }

    private async Task HandleEventAsync(FileEvent e)
    {
        var token = CancellationToken.None;
        var oldLocation = Policy.ToLocation(e.Path);
        switch (e.Kind)
        {
            case FileEventKind.Deleted when oldLocation is not null:
                await DeleteTreeAsync(oldLocation, token).ConfigureAwait(false);
                break;
            case FileEventKind.Changed when oldLocation is not null:
                if (File.Exists(e.Path))
                {
                    await IndexFileAsync(e.Path, token).ConfigureAwait(false);
                }
                else
                {
                    await DeleteTreeAsync(oldLocation, token).ConfigureAwait(false);
                }

                break;
            case FileEventKind.Moved when oldLocation is not null:
                var newLocation = e.NewPath is null ? null : Policy.ToLocation(e.NewPath);
                if (newLocation is null)
                {
                    await DeleteTreeAsync(oldLocation, token).ConfigureAwait(false);
                }
                else
                {
                    await MoveTreeAsync(oldLocation, newLocation, token).ConfigureAwait(false);
                }

                break;
        }
    }

    private async Task DeleteTreeAsync(FileLocation location, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var key = PathKey(location.RelativePath);
        command.CommandText = "DELETE FROM metadata_index WHERE root_name = $root AND (path_key = $key OR substr(path_key, 1, $len) = $prefix)";
        command.Parameters.AddWithValue("$root", location.RootName);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$len", key.Length + 1);
        command.Parameters.AddWithValue("$prefix", key + "/");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        RaiseIndexChanged();
    }

    private async Task MoveTreeAsync(FileLocation from, FileLocation to, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var fromKey = PathKey(from.RelativePath);
        var affected = new List<(string RelativePath, string Key)>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT relative_path, path_key FROM metadata_index WHERE root_name = $root AND (path_key = $key OR substr(path_key, 1, $len) = $prefix)";
            select.Parameters.AddWithValue("$root", from.RootName);
            select.Parameters.AddWithValue("$key", fromKey);
            select.Parameters.AddWithValue("$len", fromKey.Length + 1);
            select.Parameters.AddWithValue("$prefix", fromKey + "/");
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                affected.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (relativePath, key) in affected)
        {
            var newRelative = to.RelativePath + relativePath[from.RelativePath.Length..];
            var newKey = PathKey(newRelative);
            var sameRow = newKey == key && string.Equals(to.RootName, from.RootName, StringComparison.OrdinalIgnoreCase);
            if (!sameRow)
            {
                await using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM metadata_index WHERE root_name = $root AND path_key = $key";
                delete.Parameters.AddWithValue("$root", to.RootName);
                delete.Parameters.AddWithValue("$key", newKey);
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE metadata_index SET root_name = $newRoot, relative_path = $newRel, path_key = $newKey WHERE root_name = $root AND path_key = $key";
            update.Parameters.AddWithValue("$newRoot", to.RootName);
            update.Parameters.AddWithValue("$newRel", newRelative);
            update.Parameters.AddWithValue("$newKey", newKey);
            update.Parameters.AddWithValue("$root", from.RootName);
            update.Parameters.AddWithValue("$key", key);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        RaiseIndexChanged();
    }
}
