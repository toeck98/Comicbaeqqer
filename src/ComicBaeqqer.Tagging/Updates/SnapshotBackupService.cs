using System.Globalization;
using System.Text;
using System.Text.Json;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Retention rule of the snapshot backups (plan 16 16.3): the newest N backups plus the newest backup of every version are kept, all others go.
/// A pure function so it can be tested without a file system.
/// </summary>
public static class BackupRetention
{
    /// <summary>Default of <see cref="GeneralSettings.BackupsToKeep"/>.</summary>
    public const int DefaultKeep = 5;

    /// <summary>The backups to delete: everything that is neither among the newest <paramref name="keep"/> (at least 1) nor the newest of its version.</summary>
    public static IReadOnlyList<BackupInfo> SelectForDeletion(IReadOnlyList<BackupInfo> backups, int keep)
    {
        ArgumentNullException.ThrowIfNull(backups);
        var ordered = backups.OrderByDescending(b => b.CreatedAtUtc).ThenByDescending(b => b.Name, StringComparer.Ordinal).ToList();
        var kept = new HashSet<string>(ordered.Take(Math.Max(1, keep)).Select(b => b.Name), StringComparer.Ordinal);
        foreach (var version in ordered.GroupBy(b => b.Version, StringComparer.OrdinalIgnoreCase))
        {
            kept.Add(version.First().Name);
        }

        return [.. ordered.Where(b => !kept.Contains(b.Name))];
    }
}

/// <summary>
/// <see cref="IBackupService"/> below <c>&lt;DataDirectory&gt;/backups</c> (plan 16 16.3, step U5). The database is saved with the SQLite online
/// backup (<see cref="SqliteConnection.BackupDatabase(SqliteConnection)"/>), never by copying the file, because the newest data may still be
/// in the <c>-wal</c> file. A backup is written into <c>&lt;name&gt;.partial</c>, checked with <c>PRAGMA integrity_check</c> and only then renamed.
/// </summary>
public sealed class SnapshotBackupService : IBackupService
{
    /// <summary>Name of the folder below the data directory.</summary>
    public const string DirectoryName = "backups";

    /// <summary>Name suffix of the safety copy that is made before a rollback restores a backup.</summary>
    public const string BeforeRollbackSuffix = "vor-rollback";

    /// <summary>File name of the manifest in every backup.</summary>
    public const string ManifestFileName = "backup.json";

    /// <summary>File name of the settings copy in a backup.</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>File name of the database copy in a backup.</summary>
    public const string DatabaseFileName = "comicbaeqqer.db";

    private const string PartialSuffix = ".partial";
    private const string RestoreSuffix = ".restore";

    private static readonly JsonSerializerOptions ManifestOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IAppPaths _paths;
    private readonly ISettingsStore _settings;
    private readonly IUpdateService _updates;
    private readonly TimeProvider _time;
    private readonly ILogger<SnapshotBackupService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the service (no I/O).</summary>
    public SnapshotBackupService(IAppPaths paths, ISettingsStore settings, IUpdateService updates, TimeProvider time, ILogger<SnapshotBackupService> logger)
    {
        _paths = paths;
        _settings = settings;
        _updates = updates;
        _time = time;
        _logger = logger;
    }

    private string Root => Path.Combine(_paths.DataDirectory, DirectoryName);

    /// <inheritdoc />
    public async Task<BackupInfo> CreateBackupAsync(string reason, string? nameSuffix = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var info = await CreateCoreAsync(reason.Trim(), nameSuffix, cancellationToken).ConfigureAwait(false);
            ApplyRetention();
            return info;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CleanupCore();
            return ListCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteBackupAsync(string name, CancellationToken cancellationToken = default)
    {
        var path = ResolvePath(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(path))
            {
                return false;
            }

            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete backup {Name}", name);
            throw new BackupException("Das Backup konnte nicht gelöscht werden.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<long> GetTotalSizeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Directory.Exists(Root) ? SizeOf(Root) : 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public int CleanupIncompleteBackups()
    {
        _gate.Wait();
        try
        {
            return CleanupCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task RestoreBackupAsync(string name, bool backupCurrentFirst = false, CancellationToken cancellationToken = default)
    {
        var path = ResolvePath(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(path))
            {
                throw new BackupException("Das Backup wurde nicht gefunden.");
            }

            var info = ReadInfo(path) ?? throw new BackupException("Das Backup ist unvollständig oder beschädigt und kann nicht eingespielt werden.");
            var databaseCopy = Path.Combine(path, DatabaseFileName);
            var settingsCopy = Path.Combine(path, SettingsFileName);
            if (info.HasDatabase && !await Task.Run(() => IsIntact(databaseCopy), cancellationToken).ConfigureAwait(false))
            {
                throw new BackupException("Die Datenbank im Backup ist beschädigt (Integritätsprüfung fehlgeschlagen). Es wurde nichts verändert.");
            }

            if (info.HasSettings && !File.Exists(settingsCopy))
            {
                throw new BackupException("Das Backup ist unvollständig (Einstellungen fehlen). Es wurde nichts verändert.");
            }

            if (backupCurrentFirst)
            {
                await CreateCoreAsync($"Vor der Wiederherstellung des Backups {info.Name}", BeforeRollbackSuffix, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ReplaceDatabase(info.HasDatabase ? databaseCopy : null);
                ReplaceSettings(info.HasSettings ? settingsCopy : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
            {
                _logger.LogError(ex, "Restoring backup {Name} failed", info.Name);
                throw new BackupException("Das Backup konnte nicht eingespielt werden. Bitte die Sicherung vor dem Wiederherstellen prüfen.", ex);
            }

            _logger.LogInformation("Restored backup {Name} (version {Version})", info.Name, info.Version);
        }
        finally
        {
            _gate.Release();
        }

        await ReloadSettingsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>SQLite online backup of <paramref name="source"/> into the new file <paramref name="destination"/> (one self-contained file, no <c>-wal</c>).</summary>
    internal static void CopyDatabase(string source, string destination)
    {
        using var from = new SqliteConnection(ConnectionString(source, SqliteOpenMode.ReadWrite));
        using var to = new SqliteConnection(ConnectionString(destination, SqliteOpenMode.ReadWriteCreate));
        from.Open();
        to.Open();
        from.BackupDatabase(to);
        using var mode = to.CreateCommand();
        mode.CommandText = "PRAGMA journal_mode = DELETE;";
        mode.ExecuteScalar();
    }

    /// <summary><c>PRAGMA integrity_check</c> of a database file; false when it reports anything but "ok" or the file cannot be read as a database.</summary>
    internal static bool IsIntact(string file)
    {
        try
        {
            using var connection = new SqliteConnection(ConnectionString(file, SqliteOpenMode.ReadOnly));
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check;";
            using var reader = command.ExecuteReader();
            var rows = 0;
            var ok = false;
            while (reader.Read())
            {
                rows++;
                ok = string.Equals(reader.GetString(0), "ok", StringComparison.Ordinal);
            }

            return rows == 1 && ok;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static string ConnectionString(string file, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false, DefaultTimeout = 30 }.ToString();

    private async Task<BackupInfo> CreateCoreAsync(string reason, string? nameSuffix, CancellationToken cancellationToken)
    {
        var installed = _updates.GetInstalled();
        var now = _time.GetUtcNow();
        string name;
        try
        {
            Directory.CreateDirectory(Root);
            name = UniqueName(installed.Version, now, nameSuffix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The backup folder is not usable");
            throw new BackupException("Der Ordner für Backups kann nicht angelegt werden. Es wurde nichts verändert.", ex);
        }

        var partialDir = Path.Combine(Root, name + PartialSuffix);
        var finalDir = Path.Combine(Root, name);
        try
        {
            Directory.CreateDirectory(partialDir);
            cancellationToken.ThrowIfCancellationRequested();

            var hasSettings = File.Exists(_paths.SettingsFile);
            var settingsSchema = installed.SettingsSchemaVersion;
            if (hasSettings)
            {
                var copy = Path.Combine(partialDir, SettingsFileName);
                await using (var input = new FileStream(_paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                await using (var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }

                settingsSchema = ReadSettingsSchema(copy) ?? settingsSchema;
            }

            var hasDatabase = File.Exists(_paths.AppDatabase);
            if (hasDatabase)
            {
                var copy = Path.Combine(partialDir, DatabaseFileName);
                await Task.Run(() => CopyDatabase(_paths.AppDatabase, copy), cancellationToken).ConfigureAwait(false);
                if (!await Task.Run(() => IsIntact(copy), cancellationToken).ConfigureAwait(false))
                {
                    throw new BackupException("Die Prüfung der gesicherten Datenbank ist fehlgeschlagen. Das Backup wurde verworfen.");
                }
            }

            var manifest = new BackupManifest(installed.Version, settingsSchema, installed.DatabaseSchemaVersion, now, reason, hasSettings, hasDatabase);
            await File.WriteAllTextAsync(Path.Combine(partialDir, ManifestFileName), JsonSerializer.Serialize(manifest, ManifestOptions), Encoding.UTF8, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(partialDir, finalDir);
            _logger.LogInformation("Created backup {Name} ({Reason})", name, reason);
            return ToInfo(name, manifest, SizeOf(finalDir));
        }
        catch (Exception ex)
        {
            TryDelete(partialDir);
            if (ex is OperationCanceledException or BackupException)
            {
                throw;
            }

            _logger.LogError(ex, "Creating backup {Name} failed", name);
            throw new BackupException($"Das Backup konnte nicht angelegt werden ({ex.GetType().Name}). Es wurde nichts verändert.", ex);
        }
    }

    private void ApplyRetention()
    {
        try
        {
            var keep = _settings.Current.General.BackupsToKeep;
            foreach (var old in BackupRetention.SelectForDeletion(ListCore(), keep))
            {
                TryDelete(Path.Combine(Root, old.Name));
                _logger.LogInformation("Removed old backup {Name}", old.Name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not apply the backup retention");
        }
    }

    // never throws for file system problems
    private int CleanupCore()
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(Root))
            {
                return 0;
            }

            foreach (var directory in Directory.EnumerateDirectories(Root, "*" + PartialSuffix))
            {
                if (TryDelete(directory))
                {
                    removed++;
                    _logger.LogInformation("Removed unfinished backup {Name}", Path.GetFileName(directory));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not clean up unfinished backups");
        }

        return removed;
    }

    private List<BackupInfo> ListCore()
    {
        var result = new List<BackupInfo>();
        if (!Directory.Exists(Root))
        {
            return result;
        }

        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            if (directory.EndsWith(PartialSuffix, StringComparison.Ordinal) || ReadInfo(directory) is not { } info)
            {
                continue;
            }

            result.Add(info);
        }

        return [.. result.OrderByDescending(b => b.CreatedAtUtc).ThenByDescending(b => b.Name, StringComparer.Ordinal)];
    }

    // null when backup.json is missing/unreadable or a file the manifest promises is missing: such a folder is not a usable backup
    private BackupInfo? ReadInfo(string directory)
    {
        try
        {
            var manifestFile = Path.Combine(directory, ManifestFileName);
            if (!File.Exists(manifestFile))
            {
                return null;
            }

            var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestFile, Encoding.UTF8), ManifestOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || manifest.SettingsSchemaVersion < 0 || manifest.DbSchemaVersion < 0)
            {
                return null;
            }

            if ((manifest.HasDatabase && !File.Exists(Path.Combine(directory, DatabaseFileName))) || (manifest.HasSettings && !File.Exists(Path.Combine(directory, SettingsFileName))))
            {
                return null;
            }

            return ToInfo(Path.GetFileName(directory), manifest, SizeOf(directory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "Backup folder {Name} is not readable", Path.GetFileName(directory));
            return null;
        }
    }

    private static BackupInfo ToInfo(string name, BackupManifest manifest, long size) =>
        new(name, manifest.Version, manifest.SettingsSchemaVersion, manifest.DbSchemaVersion, manifest.CreatedAtUtc, manifest.Reason ?? "", size, manifest.HasSettings, manifest.HasDatabase);

    private string UniqueName(string version, DateTimeOffset now, string? suffix)
    {
        var baseName = $"v{Sanitize(version)}_{now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(suffix))
        {
            baseName += "_" + Sanitize(suffix);
        }

        var name = baseName;
        for (var counter = 2; Directory.Exists(Path.Combine(Root, name)) || Directory.Exists(Path.Combine(Root, name + PartialSuffix)); counter++)
        {
            name = $"{baseName}-{counter.ToString(CultureInfo.InvariantCulture)}";
        }

        return name;
    }

    // letters, digits, '.', '-' stay; everything else (also path characters) becomes '_'
    private static string Sanitize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_');
        }

        return builder.Length == 0 ? "_" : builder.ToString();
    }

    // a backup is addressed by its plain folder name; anything with separators or dots-only is refused (no path escapes)
    private string ResolvePath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith(PartialSuffix, StringComparison.Ordinal)
            || name.Trim('.').Length == 0 || name.IndexOfAny(['/', '\\', ':']) >= 0 || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
        {
            throw new BackupException("Ungültiger Name des Backups.");
        }

        return Path.Combine(Root, name);
    }

    private static int? ReadSettingsSchema(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase) && property.Value.TryGetInt32(out var version))
                {
                    return version;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // a damaged settings file is saved as it is; the schema falls back to the running version
        }

        return null;
    }

    private static long SizeOf(string directory)
    {
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a file that vanished while counting does not matter
            }
        }

        return total;
    }

    private bool TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete {Name}", Path.GetFileName(directory));
            return false;
        }
    }

    // Replaces comicbaeqqer.db: copy next to it first, close the pool, remove the stale -wal/-shm/-journal (a leftover WAL would be
    // applied to the restored file and corrupt it), then swap. Afterwards WAL mode is set again, as the application expects.
    private void ReplaceDatabase(string? backupFile)
    {
        var database = _paths.AppDatabase;
        var temporary = database + RestoreSuffix;
        if (backupFile is not null)
        {
            File.Copy(backupFile, temporary, overwrite: true);
        }

        SqliteConnection.ClearAllPools();
        foreach (var stale in new[] { database + "-wal", database + "-shm", database + "-journal" })
        {
            File.Delete(stale);
        }

        if (backupFile is null)
        {
            File.Delete(database);
            return;
        }

        File.Move(temporary, database, overwrite: true);
        using var connection = new SqliteConnection(ConnectionString(database, SqliteOpenMode.ReadWrite));
        connection.Open();
        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteScalar();
        }

        using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA integrity_check;";
        if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
        {
            throw new BackupException("Die wiederhergestellte Datenbank hat die Integritätsprüfung nicht bestanden.");
        }
    }

    private void ReplaceSettings(string? backupFile)
    {
        var settings = _paths.SettingsFile;
        if (backupFile is null)
        {
            File.Delete(settings);
            return;
        }

        var temporary = settings + RestoreSuffix;
        File.Copy(backupFile, temporary, overwrite: true);
        File.Move(temporary, settings, overwrite: true);
    }

    private async Task ReloadSettingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not reload the settings after restoring a backup");
        }
    }
}
