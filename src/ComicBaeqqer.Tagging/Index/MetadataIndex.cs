using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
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
public sealed class MetadataIndex : IMetadataIndex, IDisposable
{
    /// <summary>Migrations of component "metadata-index" (v1 = <see cref="AppDatabaseSchema.MetadataIndex"/>; append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations = AppDatabaseSchema.MetadataIndex;

    private const string Columns =
        "root_name, relative_path, file_size, mtime_utc, format, extension_mismatch, has_tags, series, issue, year, publisher, volume, title, " +
        "page_count, cover_hash, source_issue_id, source_series_id, read_error, capabilities_json, indexed_utc";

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

    private static IndexEntry Map(SqliteDataReader r)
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
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO metadata_index (root_name, relative_path, path_key, file_size, mtime_utc, format, extension_mismatch, has_tags,
              series, series_norm, issue, issue_norm, year, publisher, volume, title, page_count, cover_hash, source_issue_id, source_series_id,
              read_error, capabilities_json, indexed_utc)
            VALUES ($root, $rel, $key, $size, $mtime, $format, $mismatch, $tags, $series, $seriesNorm, $issue, $issueNorm, $year, $publisher,
              $volume, $title, $pages, $cover, $issueId, $seriesId, $error, $caps, $indexed)
            """;
        var p = command.Parameters;
        p.AddWithValue("$root", entry.Location.RootName);
        p.AddWithValue("$rel", entry.Location.RelativePath);
        p.AddWithValue("$key", PathKey(entry.Location.RelativePath));
        p.AddWithValue("$size", entry.Version.Length);
        p.AddWithValue("$mtime", FormatUtc(entry.Version.LastWriteUtc));
        p.AddWithValue("$format", entry.Format.ToString());
        p.AddWithValue("$mismatch", entry.ExtensionMismatch ? 1 : 0);
        p.AddWithValue("$tags", entry.HasTags ? 1 : 0);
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
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
            int? year = null, volume = null, pageCount = null;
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
                pageCount = m.PageCount ?? pageCount;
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
    }
}
