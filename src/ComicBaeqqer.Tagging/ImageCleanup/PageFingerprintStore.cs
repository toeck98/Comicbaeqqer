using System.Globalization;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Data;
using Microsoft.Data.Sqlite;

namespace ComicBaeqqer.Tagging.ImageCleanup;

/// <summary>
/// Page fingerprints of archives, valid per archive version (length + last write time), so a job does not hash every page again
/// (plan 07 section 7.10, table <c>page_fingerprints</c> of <c>comicbaeqqer.db</c>). Also used by the duplicate finder (7.11).
/// </summary>
public interface IPageFingerprintStore
{
    /// <summary>The stored fingerprints of the archive if they were computed for exactly this version; otherwise null (never stale data).</summary>
    Task<IReadOnlyList<PageFingerprint>?> GetAsync(string fullPath, FileVersion version, CancellationToken cancellationToken);

    /// <summary>Replaces the fingerprints of the archive (all pages, for this version).</summary>
    Task SaveAsync(string fullPath, FileVersion version, IReadOnlyList<PageFingerprint> pages, CancellationToken cancellationToken);

    /// <summary>Forgets the fingerprints of the archive.</summary>
    Task RemoveAsync(string fullPath, CancellationToken cancellationToken);

    /// <summary>Number of archives with stored fingerprints.</summary>
    Task<int> CountArchivesAsync(CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IPageFingerprintStore"/>; follows deleted and moved files through the event bus.</summary>
public sealed class PageFingerprintStore : IPageFingerprintStore, IDisposable
{
    /// <summary>Component name in <c>schema_versions</c>.</summary>
    public const string Component = "image-cleanup";

    /// <summary>Migrations of the image cleanup component (the lists append their tables as version 2 in the same component).</summary>
    public static IReadOnlyList<SchemaMigration> Migrations { get; } = ImageCleanupSchema.Migrations;

    private readonly IAppDatabase _database;
    private readonly IFileAccessPolicy _policy;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private readonly IDisposable? _subscription;
    private volatile bool _schemaReady;

    /// <summary>Creates the store (no I/O).</summary>
    public PageFingerprintStore(IAppDatabase database, IFileAccessPolicy policy, IFileEventBus? events = null)
    {
        _database = database;
        _policy = policy;
        _subscription = events?.Subscribe(OnFileEvent);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PageFingerprint>?> GetAsync(string fullPath, FileVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!TryKey(fullPath, out var root, out var key))
        {
            return null;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT idx, entry_name, size_bytes, width, height, byte_hash, ahash, dhash, phash, version_length, version_mtime_ticks
            FROM page_fingerprints WHERE root = $root AND path_key = $key ORDER BY idx
            """;
        command.Parameters.AddWithValue("$root", root);
        command.Parameters.AddWithValue("$key", key);
        var result = new List<PageFingerprint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (reader.GetInt64(9) != version.Length || reader.GetInt64(10) != version.LastWriteUtc.Ticks)
            {
                return null; // stale
            }

            var perceptual = !reader.IsDBNull(6);
            var hashes = new ImageHashSet(
                reader.GetString(5),
                perceptual ? unchecked((ulong)reader.GetInt64(6)) : null,
                perceptual ? unchecked((ulong)reader.GetInt64(7)) : null,
                perceptual ? unchecked((ulong)reader.GetInt64(8)) : null);
            result.Add(new PageFingerprint(reader.GetInt32(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt32(3), reader.GetInt32(4), hashes));
        }

        return result.Count == 0 ? null : result;
    }

    /// <inheritdoc />
    public async Task SaveAsync(string fullPath, FileVersion version, IReadOnlyList<PageFingerprint> pages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(pages);
        if (!TryKey(fullPath, out var root, out var key))
        {
            return;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM page_fingerprints WHERE root = $root AND path_key = $key";
            delete.Parameters.AddWithValue("$root", root);
            delete.Parameters.AddWithValue("$key", key);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var page in pages)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO page_fingerprints (root, path_key, idx, entry_name, size_bytes, width, height, byte_hash, ahash, dhash, phash, version_length, version_mtime_ticks)
                VALUES ($root, $key, $idx, $name, $size, $w, $h, $bh, $ah, $dh, $ph, $vl, $vt)
                """;
            insert.Parameters.AddWithValue("$root", root);
            insert.Parameters.AddWithValue("$key", key);
            insert.Parameters.AddWithValue("$idx", page.Index);
            insert.Parameters.AddWithValue("$name", page.EntryName);
            insert.Parameters.AddWithValue("$size", page.SizeBytes);
            insert.Parameters.AddWithValue("$w", page.Width);
            insert.Parameters.AddWithValue("$h", page.Height);
            insert.Parameters.AddWithValue("$bh", page.Hashes.ByteHash);
            insert.Parameters.AddWithValue("$ah", page.Hashes.AHash is { } a ? unchecked((long)a) : DBNull.Value);
            insert.Parameters.AddWithValue("$dh", page.Hashes.DHash is { } d ? unchecked((long)d) : DBNull.Value);
            insert.Parameters.AddWithValue("$ph", page.Hashes.PHash is { } p ? unchecked((long)p) : DBNull.Value);
            insert.Parameters.AddWithValue("$vl", version.Length);
            insert.Parameters.AddWithValue("$vt", version.LastWriteUtc.Ticks);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string fullPath, CancellationToken cancellationToken)
    {
        if (!TryKey(fullPath, out var root, out var key))
        {
            return;
        }

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM page_fingerprints WHERE root = $root AND path_key = $key";
        command.Parameters.AddWithValue("$root", root);
        command.Parameters.AddWithValue("$key", key);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> CountArchivesAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM (SELECT 1 FROM page_fingerprints GROUP BY root, path_key)";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public void Dispose() => _subscription?.Dispose();

    /// <summary>Applies a file event (deleted: forget, moved: follow). Public for tests; the bus handler calls it without waiting.</summary>
    internal async Task HandleEventAsync(FileEvent fileEvent)
    {
        switch (fileEvent.Kind)
        {
            case FileEventKind.Deleted:
                await RemoveAsync(fileEvent.Path, CancellationToken.None).ConfigureAwait(false);
                break;
            case FileEventKind.Moved when !string.IsNullOrEmpty(fileEvent.NewPath):
                if (!TryKey(fileEvent.Path, out var oldRoot, out var oldKey) || !TryKey(fileEvent.NewPath, out var newRoot, out var newKey))
                {
                    break;
                }

                await EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
                await using (var connection = await _database.OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    await using var delete = connection.CreateCommand();
                    delete.CommandText = "DELETE FROM page_fingerprints WHERE root = $root AND path_key = $key";
                    delete.Parameters.AddWithValue("$root", newRoot);
                    delete.Parameters.AddWithValue("$key", newKey);
                    await delete.ExecuteNonQueryAsync().ConfigureAwait(false);
                    await using var update = connection.CreateCommand();
                    update.CommandText = "UPDATE page_fingerprints SET root = $nr, path_key = $nk WHERE root = $or AND path_key = $ok";
                    update.Parameters.AddWithValue("$nr", newRoot);
                    update.Parameters.AddWithValue("$nk", newKey);
                    update.Parameters.AddWithValue("$or", oldRoot);
                    update.Parameters.AddWithValue("$ok", oldKey);
                    await update.ExecuteNonQueryAsync().ConfigureAwait(false);
                }

                break;
            default:
                break;
        }
    }

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind is not (FileEventKind.Deleted or FileEventKind.Moved))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await HandleEventAsync(fileEvent).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Page fingerprint store could not follow '{fileEvent.Path}': {ex.Message}");
            }
        });
    }

    private bool TryKey(string fullPath, out string root, out string key)
    {
        root = "";
        key = "";
        if (string.IsNullOrEmpty(fullPath) || _policy.ToLocation(fullPath) is not { } location)
        {
            return false;
        }

        root = location.RootName;
        key = OperatingSystem.IsWindows() ? UnicodeText.CaseFold(location.RelativePath) : location.RelativePath;
        return true;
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

/// <summary>Schema of the image cleanup tables (component <c>image-cleanup</c>); versions are only appended.</summary>
public static class ImageCleanupSchema
{
    /// <summary>Migrations: v1 = fingerprints, image lists and review queue.</summary>
    public static IReadOnlyList<SchemaMigration> Migrations { get; } =
    [
        new(PageFingerprintStore.Component, 1, """
            CREATE TABLE page_fingerprints (
              root TEXT NOT NULL COLLATE NOCASE,
              path_key TEXT NOT NULL,
              idx INTEGER NOT NULL,
              entry_name TEXT NOT NULL,
              size_bytes INTEGER NOT NULL,
              width INTEGER NOT NULL,
              height INTEGER NOT NULL,
              byte_hash TEXT NOT NULL,
              ahash INTEGER,
              dhash INTEGER,
              phash INTEGER,
              version_length INTEGER NOT NULL,
              version_mtime_ticks INTEGER NOT NULL,
              PRIMARY KEY (root, path_key, idx)
            );
            CREATE INDEX ix_page_fingerprints_hash ON page_fingerprints(byte_hash);
            CREATE TABLE image_blacklist (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              byte_hash TEXT NOT NULL,
              ahash INTEGER,
              dhash INTEGER,
              phash INTEGER,
              threshold INTEGER NOT NULL,
              thumbnail BLOB,
              origin TEXT NOT NULL DEFAULT '',
              added_utc TEXT NOT NULL,
              note TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX ix_image_blacklist_hash ON image_blacklist(byte_hash);
            CREATE TABLE image_whitelist (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              byte_hash TEXT NOT NULL,
              ahash INTEGER,
              dhash INTEGER,
              phash INTEGER,
              threshold INTEGER NOT NULL,
              thumbnail BLOB,
              origin TEXT NOT NULL DEFAULT '',
              added_utc TEXT NOT NULL,
              note TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX ix_image_whitelist_hash ON image_whitelist(byte_hash);
            CREATE TABLE image_review_queue (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              byte_hash TEXT NOT NULL,
              ahash INTEGER,
              dhash INTEGER,
              phash INTEGER,
              thumbnail BLOB,
              archive_count INTEGER NOT NULL,
              positions TEXT NOT NULL,
              examples TEXT NOT NULL,
              reasons INTEGER NOT NULL,
              state INTEGER NOT NULL,
              detected_utc TEXT NOT NULL
            );
            CREATE INDEX ix_image_review_queue_hash ON image_review_queue(byte_hash);
            """),
    ];
}
