using System.Globalization;
using System.Text;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.History;

/// <summary>
/// Default <see cref="IChangeLog"/> (module change-log). SQLite metadata in <c>comicbaeqqer.db</c>, blobs as files under
/// <c>&lt;DataDirectory&gt;/history/originals/&lt;entryId&gt;</c> and <c>.../trash/&lt;entryId&gt;</c>. Constructor does no I/O; the schema is
/// created lazily. Subscribes to <see cref="IFileEventBus"/> to keep the path history (create it early via the hosted activator).
/// </summary>
public sealed class ChangeLog : IChangeLog, IDisposable
{
    private const long RowBaseBytes = 256;
    private const long PathRowBytes = 160;
    private const long MegaByte = 1024L * 1024L;
    private static readonly TimeSpan PendingProtection = TimeSpan.FromDays(1);

    private readonly IAppDatabase _db;
    private readonly IAppPaths _paths;
    private readonly IFileAccessPolicy _policy;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<ChangeLog> _logger;
    private readonly IDisposable _subscription;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly SemaphoreSlim _cleanupGate = new(1, 1);
    private volatile bool _schemaReady;
    private int _countersLoaded;
    private long _logBytes;
    private long _trashBytes;
    private int _warned;

    /// <summary>Creates the change log (no I/O).</summary>
    public ChangeLog(IAppDatabase db, IAppPaths paths, IFileAccessPolicy policy, ISettingsStore settings, IFileEventBus events, TimeProvider time, ILogger<ChangeLog> logger)
    {
        _db = db;
        _paths = paths;
        _policy = policy;
        _settings = settings;
        _time = time;
        _logger = logger;
        _subscription = events.Subscribe(OnFileEvent);
    }

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>The folder with all blobs.</summary>
    public string HistoryDirectory => Path.Combine(_paths.DataDirectory, "history");

    /// <inheritdoc />
    public void Dispose() => _subscription.Dispose();

    // ------------------------------------------------------------------ scope

    /// <inheritdoc />
    public IDisposable BeginScope(ChangeLogScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var outerJob = ChangeLogContext.Current?.JobId;
        var inner = ChangeLogContext.Push(scope);
        var ownsJob = scope.JobId is not null && scope.JobId != outerJob;
        return new ScopeHandle(inner, ownsJob ? CleanupInBackground : null);
    }

    private void CleanupInBackground()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await CleanupAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Change log cleanup after a job failed");
            }
        });
    }

    private sealed class ScopeHandle(IDisposable inner, Action? onEnd) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                inner.Dispose();
                onEnd?.Invoke();
            }
        }
    }

    // ------------------------------------------------------------------ writing

    /// <inheritdoc />
    public async Task<ChangeLogHandle> BeginAsync(ChangeLogRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(request.PathBefore);
        var scope = ChangeLogContext.Current;
        var action = scope?.ActionOverride ?? request.Action;
        var job = request.JobId ?? scope?.JobId;
        var before = ToChangePath(request.PathBefore);
        var rowBytes = RowBaseBytes + (2L * Utf8(before.Path)) + Utf8(scope?.User) + Utf8(request.Message);
        long id;
        await using (var connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            id = await InsertEntryAsync(connection, action, job, scope?.User ?? "", request, before, rowBytes, cancellationToken).ConfigureAwait(false);
        }

        await EnsureCountersAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _logBytes, rowBytes);
        var handle = new ChangeLogHandle(id, request.FieldsBefore, request.PathBefore);
        try
        {
            foreach (var blob in request.Blobs)
            {
                await AttachCoreAsync(id, blob, scope?.SkipTrash ?? false, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await DiscardQuietlyAsync(id).ConfigureAwait(false);
            throw;
        }

        RaiseChanged();
        return handle;
    }

    private async Task<long> InsertEntryAsync(SqliteConnection connection, ChangeAction action, Guid? job, string user, ChangeLogRequest request, ChangePath before, long rowBytes, CancellationToken cancellationToken)
    {
        await using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO change_log(timestamp_utc, user_name, action, job_id, state, message, format_id, formats, root_before, path_before, key_before, row_bytes)
            VALUES($ts, $user, $action, $job, 'Pending', $msg, $format, $formats, $root, $path, $key, $bytes);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$ts", Now(_time));
        insert.Parameters.AddWithValue("$user", user);
        insert.Parameters.AddWithValue("$action", action.ToString());
        insert.Parameters.AddWithValue("$job", Db(job?.ToString("D")));
        insert.Parameters.AddWithValue("$msg", Db(request.Message));
        insert.Parameters.AddWithValue("$format", Db(request.FormatId));
        insert.Parameters.AddWithValue("$formats", string.Join(",", request.Formats));
        insert.Parameters.AddWithValue("$root", before.Root);
        insert.Parameters.AddWithValue("$path", before.Path);
        insert.Parameters.AddWithValue("$key", Key(before.Path));
        insert.Parameters.AddWithValue("$bytes", rowBytes);
        return Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task<ChangeBlob?> AttachBlobAsync(ChangeLogHandle handle, ChangeBlobInput blob, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(blob);
        var stored = await AttachCoreAsync(handle.Id, blob, ChangeLogContext.Current?.SkipTrash ?? false, cancellationToken).ConfigureAwait(false);
        RaiseChanged();
        return stored;
    }

    private async Task<ChangeBlob?> AttachCoreAsync(long entryId, ChangeBlobInput blob, bool skipTrash, CancellationToken cancellationToken)
    {
        var area = blob.Kind == ChangeBlobKind.OriginalTags ? HistoryArea.Log : HistoryArea.Trash;
        if (area == HistoryArea.Trash && (skipTrash || !_settings.Current.History.KeepTrash))
        {
            return null;
        }

        var folder = Path.Combine(HistoryDirectory, area == HistoryArea.Log ? "originals" : "trash", entryId.ToString(CultureInfo.InvariantCulture));
        var fileName = Guid.NewGuid().ToString("N")[..8] + "-" + SanitizeName(blob.Name);
        var target = Path.Combine(folder, fileName);
        Directory.CreateDirectory(folder);
        long size;
        try
        {
            if (blob.Bytes is { } bytes)
            {
                await File.WriteAllBytesAsync(target, bytes, cancellationToken).ConfigureAwait(false);
                size = bytes.LongLength;
            }
            else if (blob.SourcePath is { } source)
            {
                size = TakeOver(source, target, blob.MoveSource);
            }
            else
            {
                throw new ArgumentException("A blob needs bytes or a source path.", nameof(blob));
            }
        }
        catch
        {
            TryDeletePath(target);
            throw;
        }

        long id;
        var relative = Path.GetRelativePath(HistoryDirectory, target).Replace('\\', '/');
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO change_log_blobs(entry_id, kind, area, format_id, name, rel_path, size_bytes) VALUES($e, $k, $a, $f, $n, $p, $s);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$e", entryId);
            insert.Parameters.AddWithValue("$k", blob.Kind.ToString());
            insert.Parameters.AddWithValue("$a", area.ToString());
            insert.Parameters.AddWithValue("$f", Db(blob.FormatId));
            insert.Parameters.AddWithValue("$n", blob.Name);
            insert.Parameters.AddWithValue("$p", relative);
            insert.Parameters.AddWithValue("$s", size);
            id = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        catch
        {
            if (blob.SourcePath is null || !blob.MoveSource)
            {
                TryDeletePath(target);
            }

            throw;
        }

        await EnsureCountersAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref area == HistoryArea.Log ? ref _logBytes : ref _trashBytes, size);
        return new ChangeBlob(id, entryId, blob.Kind, area, blob.FormatId, blob.Name, size);
    }

    private static long TakeOver(string source, string target, bool move)
    {
        if (Directory.Exists(source))
        {
            if (move)
            {
                try
                {
                    Directory.Move(source, target);
                }
                catch (IOException)
                {
                    CopyDirectory(source, target);
                    Directory.Delete(source, recursive: true);
                }
            }
            else
            {
                CopyDirectory(source, target);
            }

            return DirectorySize(target);
        }

        if (!File.Exists(source))
        {
            throw new FileNotFoundException($"Cannot store '{source}' in the history: it does not exist.", source);
        }

        if (move)
        {
            File.Move(source, target);
        }
        else
        {
            File.Copy(source, target);
        }

        return new FileInfo(target).Length;
    }

    /// <inheritdoc />
    public async Task CompleteAsync(ChangeLogHandle handle, ChangeLogCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(completion);
        var after = completion.PathAfter is null ? ToChangePath(handle.PathBefore) : ToChangePath(completion.PathAfter);
        var fields = Diff(handle.FieldsBefore, completion.FieldsAfter);
        var fieldBytes = fields.Sum(f => 64L + Utf8(f.Field) + Utf8(f.Before) + Utf8(f.After));
        long delta;
        await using (var connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            long oldBytes;
            await using (var read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT row_bytes FROM change_log WHERE id = $id";
                read.Parameters.AddWithValue("$id", handle.Id);
                oldBytes = await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long b ? b : 0;
            }

            var newBytes = oldBytes + fieldBytes + (2L * Utf8(after.Path)) + Utf8(completion.Message);
            delta = newBytes - oldBytes;
            await using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE change_log SET state = 'Done', root_after = $root, path_after = $path, key_after = $key,
                      version_length = $len, version_mtime_ticks = $ticks, row_bytes = $bytes,
                      message = COALESCE($msg, message)
                    WHERE id = $id
                    """;
                update.Parameters.AddWithValue("$root", after.Root);
                update.Parameters.AddWithValue("$path", after.Path);
                update.Parameters.AddWithValue("$key", Key(after.Path));
                update.Parameters.AddWithValue("$len", Db(completion.VersionAfter?.Length));
                update.Parameters.AddWithValue("$ticks", Db(completion.VersionAfter?.LastWriteUtc.Ticks));
                update.Parameters.AddWithValue("$bytes", newBytes);
                update.Parameters.AddWithValue("$msg", Db(completion.Message));
                update.Parameters.AddWithValue("$id", handle.Id);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var field in fields)
            {
                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT OR REPLACE INTO change_log_fields(entry_id, field, before_value, after_value) VALUES($id, $f, $b, $a)";
                insert.Parameters.AddWithValue("$id", handle.Id);
                insert.Parameters.AddWithValue("$f", field.Field);
                insert.Parameters.AddWithValue("$b", Db(field.Before));
                insert.Parameters.AddWithValue("$a", Db(field.After));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await EnsureCountersAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _logBytes, delta);
        RaiseChanged();
        await EnforceAfterWriteAsync(handle.Id).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task FailAsync(ChangeLogHandle handle, string message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        await using (var connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var update = connection.CreateCommand();
            update.CommandText = "UPDATE change_log SET state = 'NotExecuted', message = $msg WHERE id = $id";
            update.Parameters.AddWithValue("$msg", Db(message));
            update.Parameters.AddWithValue("$id", handle.Id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        RaiseChanged();
        await EnforceAfterWriteAsync(handle.Id).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DiscardAsync(ChangeLogHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        await using (var connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            await DeleteEntriesAsync(connection, [handle.Id], cancellationToken).ConfigureAwait(false);
        }

        RaiseChanged();
    }

    private async Task DiscardQuietlyAsync(long id)
    {
        try
        {
            await using var connection = await OpenAsync(CancellationToken.None).ConfigureAwait(false);
            await DeleteEntriesAsync(connection, [id], CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cannot remove the incomplete change log entry {Id}", id);
        }
    }

    /// <inheritdoc />
    public async Task MarkRevertedAsync(IReadOnlyList<long> entryIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        if (entryIds.Count == 0)
        {
            return;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in entryIds)
        {
            await using var update = connection.CreateCommand();
            update.CommandText = "UPDATE change_log SET reverted_utc = $ts WHERE id = $id";
            update.Parameters.AddWithValue("$ts", Now(_time));
            update.Parameters.AddWithValue("$id", id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public async Task SetVersionAfterAsync(Guid jobId, string path, FileVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(version);
        var location = ToChangePath(path);
        var key = Key(location.Path);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE change_log SET version_length = $len, version_mtime_ticks = $ticks
            WHERE job_id = $job AND ((root_after = $root AND key_after = $key) OR (root_before = $root AND key_before = $key))
            """;
        update.Parameters.AddWithValue("$len", version.Length);
        update.Parameters.AddWithValue("$ticks", version.LastWriteUtc.Ticks);
        update.Parameters.AddWithValue("$job", jobId.ToString("D"));
        update.Parameters.AddWithValue("$root", location.Root);
        update.Parameters.AddWithValue("$key", key);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static List<ChangeFieldValue> Diff(IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?>? after)
    {
        var result = new List<ChangeFieldValue>();
        if (before is null || after is null)
        {
            return result;
        }

        foreach (var name in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal))
        {
            var b = before.GetValueOrDefault(name);
            var a = after.GetValueOrDefault(name);
            if (!string.Equals(b ?? "", a ?? "", StringComparison.Ordinal))
            {
                result.Add(new ChangeFieldValue(name, string.IsNullOrEmpty(b) ? null : b, string.IsNullOrEmpty(a) ? null : a));
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ reading

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChangeLogEntry>> QueryAsync(ChangeLogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var where = new List<string>();
        await using var command = connection.CreateCommand();
        if (query.From is { } from)
        {
            where.Add("timestamp_utc >= $from");
            command.Parameters.AddWithValue("$from", from.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
        }

        if (query.To is { } to)
        {
            where.Add("timestamp_utc < $to");
            command.Parameters.AddWithValue("$to", to.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
        }

        if (query.User is not null)
        {
            where.Add("user_name = $user");
            command.Parameters.AddWithValue("$user", query.User);
        }

        if (query.Actions is { Count: > 0 } actions)
        {
            where.Add("action IN (" + string.Join(",", actions.Select((_, i) => "$a" + i)) + ")");
            for (var i = 0; i < actions.Count; i++)
            {
                command.Parameters.AddWithValue("$a" + i, actions[i].ToString());
            }
        }

        if (query.States is { Count: > 0 } states)
        {
            where.Add("state IN (" + string.Join(",", states.Select((_, i) => "$s" + i)) + ")");
            for (var i = 0; i < states.Count; i++)
            {
                command.Parameters.AddWithValue("$s" + i, states[i].ToString());
            }
        }

        if (query.JobId is { } job)
        {
            where.Add("job_id = $job");
            command.Parameters.AddWithValue("$job", job.ToString("D"));
        }

        if (query.Reverted is { } reverted)
        {
            where.Add(reverted ? "reverted_utc IS NOT NULL" : "reverted_utc IS NULL");
        }

        if (query.BeforeId is { } beforeId)
        {
            where.Add(query.OldestFirst ? "id > $bid" : "id < $bid");
            command.Parameters.AddWithValue("$bid", beforeId);
        }

        if (query.FolderPath is { Length: > 0 } folder)
        {
            var location = ToChangePath(folder);
            var key = Key(location.Path);
            var pattern = key.Length == 0 ? "%" : EscapeLike(key) + "/%";
            where.Add("((root_before = $froot AND (key_before LIKE $fpat ESCAPE '\\' OR key_before = $fkey)) OR (root_after = $froot AND (key_after LIKE $fpat ESCAPE '\\' OR key_after = $fkey)))");
            command.Parameters.AddWithValue("$froot", location.Root);
            command.Parameters.AddWithValue("$fpat", pattern);
            command.Parameters.AddWithValue("$fkey", key);
        }

        if (query.FilePath is { Length: > 0 } file)
        {
            var names = await FileNamesAsync(connection, ToChangePath(file), cancellationToken).ConfigureAwait(false);
            var parts = new List<string>();
            for (var i = 0; i < names.Count; i++)
            {
                parts.Add($"(root_before = $nr{i} AND key_before = $nk{i}) OR (root_after = $nr{i} AND key_after = $nk{i})");
                command.Parameters.AddWithValue("$nr" + i, names[i].Root);
                command.Parameters.AddWithValue("$nk" + i, Key(names[i].Path));
            }

            where.Add("(" + string.Join(" OR ", parts) + ")");
        }

        var limit = Math.Clamp(query.Limit, 1, 100000);
        command.CommandText = SelectEntry + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
            + (query.OldestFirst ? " ORDER BY id ASC" : " ORDER BY id DESC") + " LIMIT " + limit.ToString(CultureInfo.InvariantCulture);
        var list = new List<ChangeLogEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadEntry(reader));
        }

        return list;
    }

    private const string SelectEntry = """
        SELECT id, timestamp_utc, user_name, action, job_id, state, message, format_id, root_before, path_before, root_after, path_after,
               version_length, version_mtime_ticks, row_bytes, reverted_utc, formats
        FROM change_log
        """;

    private static ChangeLogEntry ReadEntry(SqliteDataReader reader)
    {
        FileVersion? version = reader.IsDBNull(12) || reader.IsDBNull(13) ? null : new FileVersion(reader.GetInt64(12), new DateTime(reader.GetInt64(13), DateTimeKind.Utc));
        return new ChangeLogEntry
        {
            Id = reader.GetInt64(0),
            TimestampUtc = ParseTime(reader.GetString(1)),
            User = reader.GetString(2),
            Action = Enum.TryParse<ChangeAction>(reader.GetString(3), out var action) ? action : ChangeAction.Other,
            JobId = reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
            State = Enum.TryParse<ChangeState>(reader.GetString(5), out var state) ? state : ChangeState.NotExecuted,
            Message = reader.IsDBNull(6) ? null : reader.GetString(6),
            FormatId = reader.IsDBNull(7) ? null : reader.GetString(7),
            Formats = reader.IsDBNull(16) || reader.GetString(16).Length == 0 ? [] : reader.GetString(16).Split(','),
            Before = new ChangePath(reader.GetString(8), reader.GetString(9)),
            After = reader.IsDBNull(10) ? null : new ChangePath(reader.GetString(10), reader.GetString(11)),
            VersionAfter = version,
            RowBytes = reader.GetInt64(14),
            RevertedUtc = reader.IsDBNull(15) ? null : ParseTime(reader.GetString(15)),
        };
    }

    /// <inheritdoc />
    public async Task<ChangeLogEntry?> GetAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = SelectEntry + " WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadEntry(reader) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChangeFieldValue>> GetFieldsAsync(long entryId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT field, before_value, after_value FROM change_log_fields WHERE entry_id = $id ORDER BY field";
        command.Parameters.AddWithValue("$id", entryId);
        var list = new List<ChangeFieldValue>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new ChangeFieldValue(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChangeBlob>> GetBlobsAsync(long entryId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, entry_id, kind, area, format_id, name, size_bytes FROM change_log_blobs WHERE entry_id = $id ORDER BY id";
        command.Parameters.AddWithValue("$id", entryId);
        var list = new List<ChangeBlob>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new ChangeBlob(
                reader.GetInt64(0),
                reader.GetInt64(1),
                Enum.Parse<ChangeBlobKind>(reader.GetString(2)),
                Enum.Parse<HistoryArea>(reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetInt64(6)));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<string?> GetBlobPathAsync(long blobId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT rel_path FROM change_log_blobs WHERE id = $id";
        command.Parameters.AddWithValue("$id", blobId);
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not string relative)
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(HistoryDirectory, relative));
        return File.Exists(full) || Directory.Exists(full) ? full : null;
    }

    /// <inheritdoc />
    public async Task<byte[]?> ReadBlobAsync(long blobId, CancellationToken cancellationToken)
    {
        var path = await GetBlobPathAsync(blobId, cancellationToken).ConfigureAwait(false);
        return path is not null && File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> GetJobIdsAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT job_id FROM change_log WHERE job_id IS NOT NULL GROUP BY job_id ORDER BY MAX(id) DESC LIMIT $limit";
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 10000));
        var list = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(Guid.Parse(reader.GetString(0)));
        }

        return list;
    }

    // ------------------------------------------------------------------ path history

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind != FileEventKind.Moved || string.IsNullOrEmpty(fileEvent.NewPath) || string.IsNullOrEmpty(fileEvent.Path))
        {
            return;
        }

        try
        {
            var oldPath = ToChangePath(fileEvent.Path);
            var newPath = ToChangePath(fileEvent.NewPath);
            if (string.Equals(oldPath.Root, newPath.Root, StringComparison.OrdinalIgnoreCase) && string.Equals(oldPath.Path, newPath.Path, StringComparison.Ordinal))
            {
                return;
            }

            using var connection = OpenAsync(CancellationToken.None).GetAwaiter().GetResult();
            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO change_log_paths(timestamp_utc, old_root, old_path, old_key, new_root, new_path, new_key)
                VALUES($ts, $or, $op, $ok, $nr, $np, $nk)
                """;
            insert.Parameters.AddWithValue("$ts", Now(_time));
            insert.Parameters.AddWithValue("$or", oldPath.Root);
            insert.Parameters.AddWithValue("$op", oldPath.Path);
            insert.Parameters.AddWithValue("$ok", Key(oldPath.Path));
            insert.Parameters.AddWithValue("$nr", newPath.Root);
            insert.Parameters.AddWithValue("$np", newPath.Path);
            insert.Parameters.AddWithValue("$nk", Key(newPath.Path));
            insert.ExecuteNonQuery();
            if (Volatile.Read(ref _countersLoaded) == 1)
            {
                Interlocked.Add(ref _logBytes, PathRowBytes);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cannot record the move of {Path} in the path history", fileEvent.Path);
        }
    }

    /// <inheritdoc />
    public async Task<string?> ResolveCurrentPathAsync(ChangePath path, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var current = await ResolveForwardAsync(connection, path, 0, since, cancellationToken).ConfigureAwait(false);
        return ToFullPath(current);
    }

    /// <inheritdoc />
    public string? ToFullPath(ChangePath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Root.Length == 0)
        {
            return path.Path;
        }

        var root = _policy.Roots.FirstOrDefault(r => string.Equals(r.Name, path.Root, StringComparison.OrdinalIgnoreCase));
        return root is null ? null : path.Path.Length == 0 ? root.FullPath : Path.Combine(root.FullPath, path.Path.Replace('/', Path.DirectorySeparatorChar));
    }

    private static async Task<ChangePath> ResolveForwardAsync(SqliteConnection connection, ChangePath start, long afterId, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var current = start;
        var last = afterId;
        for (var i = 0; i < 64; i++)
        {
            var next = await FindMoveAsync(connection, current, last, forward: true, since, cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            current = next.Value.Path;
            last = next.Value.Id;
        }

        return current;
    }

    /// <summary>Finds the next (forward: id &gt; bound, oldest first) or previous (id &lt; bound, newest first) move that touches the path or one of its parent folders.</summary>
    private static async Task<(long Id, ChangePath Path)?> FindMoveAsync(SqliteConnection connection, ChangePath path, long bound, bool forward, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var key = Key(path.Path);
        await using var command = connection.CreateCommand();
        var (matchRoot, matchKey, otherRoot, otherPath, otherKey) = forward ? ("old_root", "old_key", "new_root", "new_path", "old_path") : ("new_root", "new_key", "old_root", "old_path", "new_path");
        _ = otherKey;
        command.CommandText = $"""
            SELECT id, {matchKey}, {otherRoot}, {otherPath}
            FROM change_log_paths
            WHERE id {(forward ? ">" : "<")} $bound AND ($since IS NULL OR timestamp_utc >= $since) AND {matchRoot} = $root
              AND ({matchKey} = $key OR substr($key, 1, length({matchKey}) + 1) = {matchKey} || '/')
            ORDER BY id {(forward ? "ASC" : "DESC")} LIMIT 1
            """;
        command.Parameters.AddWithValue("$bound", bound);
        command.Parameters.AddWithValue("$since", since is { } s ? (object)s.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("$root", path.Root);
        command.Parameters.AddWithValue("$key", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var id = reader.GetInt64(0);
        var matched = reader.GetString(1);
        var targetRoot = reader.GetString(2);
        var targetPath = reader.GetString(3);
        if (string.Equals(matched, key, StringComparison.Ordinal))
        {
            return (id, new ChangePath(targetRoot, targetPath));
        }

        // The path is below a moved folder: keep the segments after the folder.
        var folderSegments = matched.Length == 0 ? 0 : matched.Count(c => c == '/') + 1;
        var rest = string.Join('/', path.Path.Split('/').Skip(folderSegments));
        return (id, new ChangePath(targetRoot, targetPath.Length == 0 ? rest : targetPath + "/" + rest));
    }

    private static async Task<List<ChangePath>> FileNamesAsync(SqliteConnection connection, ChangePath input, CancellationToken cancellationToken)
    {
        var current = await ResolveForwardAsync(connection, input, 0, null, cancellationToken).ConfigureAwait(false);
        var names = new List<ChangePath> { current };
        var bound = long.MaxValue;
        var walk = current;
        for (var i = 0; i < 64; i++)
        {
            var previous = await FindMoveAsync(connection, walk, bound, forward: false, null, cancellationToken).ConfigureAwait(false);
            if (previous is null)
            {
                break;
            }

            names.Add(previous.Value.Path);
            walk = previous.Value.Path;
            bound = previous.Value.Id;
        }

        if (!names.Any(n => string.Equals(n.Root, input.Root, StringComparison.OrdinalIgnoreCase) && string.Equals(Key(n.Path), Key(input.Path), StringComparison.Ordinal)))
        {
            names.Add(input);
        }

        return names;
    }

    // ------------------------------------------------------------------ usage and limits

    /// <inheritdoc />
    public ChangeLogLimits GetLimits()
    {
        var h = _settings.Current.History;
        return new ChangeLogLimits(
            Math.Max(0, h.MaxLogSizeMb) * MegaByte,
            Math.Max(0, h.MaxTrashSizeMb) * MegaByte,
            h.DeleteOldEntries && h.MaxAgeDays > 0 ? TimeSpan.FromDays(h.MaxAgeDays) : null);
    }

    /// <inheritdoc />
    public async Task<ChangeLogUsage> GetUsageAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = new Dictionary<(HistoryArea, ChangeAction), (int Entries, long Bytes)>();
        var count = 0;
        DateTimeOffset? oldest = null;
        await using (var summary = connection.CreateCommand())
        {
            summary.CommandText = "SELECT COUNT(*), MIN(timestamp_utc) FROM change_log";
            await using var reader = await summary.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                count = reader.GetInt32(0);
                oldest = reader.IsDBNull(1) ? null : ParseTime(reader.GetString(1));
            }
        }

        await using (var perAction = connection.CreateCommand())
        {
            perAction.CommandText = "SELECT action, COUNT(*), SUM(row_bytes) FROM change_log GROUP BY action";
            await using var reader = await perAction.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var action = Enum.TryParse<ChangeAction>(reader.GetString(0), out var a) ? a : ChangeAction.Other;
                rows[(HistoryArea.Log, action)] = (reader.GetInt32(1), reader.GetInt64(2));
            }
        }

        await using (var blobs = connection.CreateCommand())
        {
            blobs.CommandText = """
                SELECT b.area, e.action, COUNT(DISTINCT e.id), SUM(b.size_bytes)
                FROM change_log_blobs b JOIN change_log e ON e.id = b.entry_id GROUP BY b.area, e.action
                """;
            await using var reader = await blobs.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var area = Enum.Parse<HistoryArea>(reader.GetString(0));
                var action = Enum.TryParse<ChangeAction>(reader.GetString(1), out var a) ? a : ChangeAction.Other;
                var bytes = reader.GetInt64(3);
                if (area == HistoryArea.Log)
                {
                    var existing = rows.GetValueOrDefault((area, action));
                    rows[(area, action)] = (existing.Entries, existing.Bytes + bytes);
                }
                else
                {
                    rows[(area, action)] = (reader.GetInt32(2), bytes);
                }
            }
        }

        long pathBytes;
        await using (var paths = connection.CreateCommand())
        {
            paths.CommandText = "SELECT COUNT(*) FROM change_log_paths";
            pathBytes = Convert.ToInt64(await paths.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) * PathRowBytes;
        }

        if (pathBytes > 0)
        {
            var existing = rows.GetValueOrDefault((HistoryArea.Log, ChangeAction.Other));
            rows[(HistoryArea.Log, ChangeAction.Other)] = (existing.Entries, existing.Bytes + pathBytes);
        }

        var limits = GetLimits();
        var list = rows.Select(r => new ChangeLogUsageRow(r.Key.Item1, r.Key.Item2, r.Value.Entries, r.Value.Bytes))
            .OrderBy(r => r.Area).ThenByDescending(r => r.Bytes).ToList();
        var usage = new ChangeLogUsage
        {
            LogBytes = list.Where(r => r.Area == HistoryArea.Log).Sum(r => r.Bytes),
            TrashBytes = list.Where(r => r.Area == HistoryArea.Trash).Sum(r => r.Bytes),
            LogLimitBytes = limits.MaxLogBytes,
            TrashLimitBytes = limits.MaxTrashBytes,
            EntryCount = count,
            OldestEntryUtc = oldest,
            ByAction = list,
        };
        Interlocked.Exchange(ref _logBytes, usage.LogBytes);
        Interlocked.Exchange(ref _trashBytes, usage.TrashBytes);
        Volatile.Write(ref _countersLoaded, 1);
        return usage;
    }

    /// <inheritdoc />
    public async Task<JobFitResult> CheckJobFitAsync(long estimatedLogBytes, long estimatedTrashBytes, CancellationToken cancellationToken)
    {
        var limits = GetLimits();
        var logFits = limits.MaxLogBytes == 0 || estimatedLogBytes <= limits.MaxLogBytes;
        var trashFits = limits.MaxTrashBytes == 0 || estimatedTrashBytes <= limits.MaxTrashBytes;
        await Task.CompletedTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new JobFitResult(logFits && trashFits, logFits, trashFits, estimatedLogBytes, limits.MaxLogBytes, estimatedTrashBytes, limits.MaxTrashBytes);
    }

    private async Task EnforceAfterWriteAsync(long protectedId)
    {
        try
        {
            var limits = GetLimits();
            await EnsureCountersAsync(CancellationToken.None).ConfigureAwait(false);
            var log = Interlocked.Read(ref _logBytes);
            var trash = Interlocked.Read(ref _trashBytes);
            if (limits.MaxLogBytes > 0 && log >= limits.MaxLogBytes * 0.9 || limits.MaxTrashBytes > 0 && trash >= limits.MaxTrashBytes * 0.9)
            {
                if (Interlocked.Exchange(ref _warned, 1) == 0)
                {
                    _logger.LogWarning("The change log or its trash reached 90 percent of its limit; the oldest entries will be deleted soon");
                }
            }

            var over = limits.MaxLogBytes > 0 && log > limits.MaxLogBytes || limits.MaxTrashBytes > 0 && trash > limits.MaxTrashBytes;
            if (over && await _cleanupGate.WaitAsync(0).ConfigureAwait(false))
            {
                try
                {
                    await CleanupCoreAsync(limits, protectedId, apply: true, CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    _cleanupGate.Release();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Enforcing the change log limits failed");
        }
    }

    /// <inheritdoc />
    public Task<ChangeLogCleanupResult> PreviewCleanupAsync(ChangeLogLimits? limits, CancellationToken cancellationToken) =>
        CleanupCoreAsync(limits ?? GetLimits(), null, apply: false, cancellationToken);

    /// <inheritdoc />
    public Task<ChangeLogCleanupResult> CleanupAsync(CancellationToken cancellationToken) => CleanupAsync(GetLimits(), cancellationToken);

    /// <inheritdoc />
    public async Task<ChangeLogCleanupResult> CleanupAsync(ChangeLogLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);
        await _cleanupGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await CleanupCoreAsync(limits, null, apply: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _cleanupGate.Release();
        }
    }

    private sealed record Row(long Id, DateTimeOffset Time, ChangeState State, long LogBytes, long TrashBytes);

    private async Task<ChangeLogCleanupResult> CleanupCoreAsync(ChangeLogLimits limits, long? protectedId, bool apply, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<Row>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT e.id, e.timestamp_utc, e.state,
                  e.row_bytes + COALESCE((SELECT SUM(size_bytes) FROM change_log_blobs b WHERE b.entry_id = e.id AND b.area = 'Log'), 0),
                  COALESCE((SELECT SUM(size_bytes) FROM change_log_blobs b WHERE b.entry_id = e.id AND b.area = 'Trash'), 0)
                FROM change_log e ORDER BY e.id
                """;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new Row(
                    reader.GetInt64(0),
                    ParseTime(reader.GetString(1)),
                    Enum.TryParse<ChangeState>(reader.GetString(2), out var state) ? state : ChangeState.NotExecuted,
                    reader.GetInt64(3),
                    reader.GetInt64(4)));
            }
        }

        long pathRows;
        await using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM change_log_paths";
            pathRows = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        var now = _time.GetUtcNow();
        bool Protected(Row row) => row.Id == protectedId || (row.State == ChangeState.Pending && now - row.Time < PendingProtection);
        var remove = new HashSet<long>();
        long logFreed = 0;
        long trashFreed = 0;
        var logTotal = rows.Sum(r => r.LogBytes) + (pathRows * PathRowBytes);
        var trashTotal = rows.Sum(r => r.TrashBytes);

        void Remove(Row row)
        {
            if (remove.Add(row.Id))
            {
                logTotal -= row.LogBytes;
                trashTotal -= row.TrashBytes;
                logFreed += row.LogBytes;
                trashFreed += row.TrashBytes;
            }
        }

        if (limits.MaxAge is { } age)
        {
            foreach (var row in rows.Where(r => now - r.Time > age && !Protected(r)))
            {
                Remove(row);
            }
        }

        if (limits.MaxLogBytes > 0)
        {
            foreach (var row in rows)
            {
                if (logTotal <= limits.MaxLogBytes)
                {
                    break;
                }

                if (!remove.Contains(row.Id) && !Protected(row))
                {
                    Remove(row);
                }
            }
        }

        var emptied = new List<long>();
        if (limits.MaxTrashBytes > 0)
        {
            foreach (var row in rows)
            {
                if (trashTotal <= limits.MaxTrashBytes)
                {
                    break;
                }

                if (row.TrashBytes > 0 && !remove.Contains(row.Id) && !Protected(row))
                {
                    emptied.Add(row.Id);
                    trashTotal -= row.TrashBytes;
                    trashFreed += row.TrashBytes;
                }
            }
        }

        var result = new ChangeLogCleanupResult
        {
            EntriesRemoved = remove.Count,
            TrashEntriesEmptied = emptied.Count,
            LogBytesFreed = logFreed,
            TrashBytesFreed = trashFreed,
            Preview = !apply,
        };
        if (!apply || (remove.Count == 0 && emptied.Count == 0 && pathRows == 0))
        {
            return result;
        }

        if (remove.Count > 0)
        {
            await DeleteEntriesAsync(connection, [.. remove], cancellationToken).ConfigureAwait(false);
        }

        foreach (var id in emptied)
        {
            await DeleteTrashBlobsAsync(connection, id, cancellationToken).ConfigureAwait(false);
        }

        await PrunePathHistoryAsync(connection, cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _countersLoaded, 0);
        Interlocked.Exchange(ref _warned, 0);
        if (remove.Count > 0 || emptied.Count > 0)
        {
            _logger.LogInformation("Change log cleanup removed {Entries} entries and emptied the trash of {Trash} entries", remove.Count, emptied.Count);
            RaiseChanged();
        }

        return result;
    }

    private static async Task PrunePathHistoryAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        // A move older than the oldest remaining entry can never be needed to find a file of an entry.
        await using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM change_log_paths WHERE timestamp_utc < COALESCE((SELECT MIN(timestamp_utc) FROM change_log), '9999')";
        await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteTrashBlobsAsync(SqliteConnection connection, long entryId, CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT rel_path FROM change_log_blobs WHERE entry_id = $id AND area = 'Trash'";
            select.Parameters.AddWithValue("$id", entryId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                paths.Add(reader.GetString(0));
            }
        }

        await using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM change_log_blobs WHERE entry_id = $id AND area = 'Trash'";
            delete.Parameters.AddWithValue("$id", entryId);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var relative in paths)
        {
            TryDeletePath(Path.Combine(HistoryDirectory, relative));
        }

        TryDeleteEmptyDirectory(Path.Combine(HistoryDirectory, "trash", entryId.ToString(CultureInfo.InvariantCulture)));
    }

    private async Task DeleteEntriesAsync(SqliteConnection connection, IReadOnlyList<long> ids, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        long logBytes = 0;
        long trashBytes = 0;
        foreach (var chunk in ids.Chunk(400))
        {
            var parameters = string.Join(",", chunk.Select((_, i) => "$i" + i));
            await using (var select = connection.CreateCommand())
            {
                select.CommandText = $"SELECT rel_path, area, size_bytes FROM change_log_blobs WHERE entry_id IN ({parameters})";
                for (var i = 0; i < chunk.Length; i++)
                {
                    select.Parameters.AddWithValue("$i" + i, chunk[i]);
                }

                await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    files.Add(reader.GetString(0));
                    if (reader.GetString(1) == nameof(HistoryArea.Log))
                    {
                        logBytes += reader.GetInt64(2);
                    }
                    else
                    {
                        trashBytes += reader.GetInt64(2);
                    }
                }
            }

            await using var delete = connection.CreateCommand();
            delete.CommandText = $"""
                SELECT COALESCE(SUM(row_bytes), 0) FROM change_log WHERE id IN ({parameters});
                DELETE FROM change_log WHERE id IN ({parameters});
                """;
            for (var i = 0; i < chunk.Length; i++)
            {
                delete.Parameters.AddWithValue("$i" + i, chunk[i]);
            }

            logBytes += Convert.ToInt64(await delete.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        foreach (var relative in files)
        {
            TryDeletePath(Path.Combine(HistoryDirectory, relative));
        }

        foreach (var id in ids)
        {
            var name = id.ToString(CultureInfo.InvariantCulture);
            TryDeleteEmptyDirectory(Path.Combine(HistoryDirectory, "originals", name));
            TryDeleteEmptyDirectory(Path.Combine(HistoryDirectory, "trash", name));
        }

        if (Volatile.Read(ref _countersLoaded) == 1)
        {
            Interlocked.Add(ref _logBytes, -logBytes);
            Interlocked.Add(ref _trashBytes, -trashBytes);
        }
    }

    // ------------------------------------------------------------------ helpers

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        if (!_schemaReady)
        {
            await _schemaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_schemaReady)
                {
                    await _db.EnsureSchemaAsync(ChangeLogSchema.Migrations, cancellationToken).ConfigureAwait(false);
                    _schemaReady = true;
                }
            }
            finally
            {
                _schemaGate.Release();
            }
        }

        return await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureCountersAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _countersLoaded) == 1)
        {
            return;
        }

        await GetUsageAsync(cancellationToken).ConfigureAwait(false);
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A change log listener failed");
        }
    }

    private ChangePath ToChangePath(string fullPath)
    {
        var full = fullPath;
        try
        {
            full = Path.GetFullPath(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // keep the raw text
        }

        FileLocation? location = null;
        try
        {
            location = _policy.ToLocation(full);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Cannot map {Path} to a share", full);
        }

        return location is null ? new ChangePath("", full) : new ChangePath(location.RootName, location.RelativePath);
    }

    private static string Key(string relativePath) => OperatingSystem.IsWindows() ? UnicodeText.CaseFold(relativePath) : relativePath;

    private static string EscapeLike(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static string Now(TimeProvider time) => time.GetUtcNow().UtcDateTime.ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal);

    private static object Db(object? value) => value ?? DBNull.Value;

    private static long Utf8(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);

    private static string SanitizeName(string name)
    {
        var builder = new StringBuilder();
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var c in Path.GetFileName(name.Replace('\\', '/').TrimEnd('/')))
        {
            builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        var text = builder.Length == 0 ? "blob" : builder.ToString();
        return text.Length > 80 ? text[^80..] : text;
    }

    private static long DirectorySize(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: an undeletable leftover must not stop the cleanup
        }
    }

    private static void TryDeleteEmptyDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
