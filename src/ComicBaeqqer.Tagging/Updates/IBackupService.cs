namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Content of <c>backup.json</c> in a snapshot backup (plan 16 16.3): which version made it, which schema versions the saved data has and
/// when and why it was made.
/// </summary>
/// <param name="Version">Version that was running (and that wrote the data), e.g. "0.1.0".</param>
/// <param name="SettingsSchemaVersion">Schema version of the saved <c>settings.json</c> (<c>AppSettings.SchemaVersion</c>).</param>
/// <param name="DbSchemaVersion">Schema version of the saved database (<c>AppDatabaseSchema.CurrentVersion</c> of the running version).</param>
/// <param name="CreatedAtUtc">Time of the backup (UTC).</param>
/// <param name="Reason">German reason, e.g. "Update auf v0.2.0" or "Manuell".</param>
/// <param name="HasSettings">A copy of <c>settings.json</c> is part of the backup (false: there was none).</param>
/// <param name="HasDatabase">A copy of <c>comicbaeqqer.db</c> is part of the backup (false: there was none).</param>
public sealed record BackupManifest(
    string Version,
    int SettingsSchemaVersion,
    int DbSchemaVersion,
    DateTimeOffset CreatedAtUtc,
    string Reason,
    bool HasSettings = true,
    bool HasDatabase = true);

/// <summary>A complete snapshot backup below <c>&lt;DataDirectory&gt;/backups</c>.</summary>
/// <param name="Name">Folder name, e.g. <c>v0.1.0_20261207-120000</c> (unique key; never a path).</param>
/// <param name="Version">Version that made the backup.</param>
/// <param name="SettingsSchemaVersion">Schema version of the saved settings.</param>
/// <param name="DbSchemaVersion">Schema version of the saved database.</param>
/// <param name="CreatedAtUtc">Time of the backup (UTC).</param>
/// <param name="Reason">German reason.</param>
/// <param name="SizeBytes">Size of all files of the backup.</param>
/// <param name="HasSettings">The backup contains <c>settings.json</c>.</param>
/// <param name="HasDatabase">The backup contains the database.</param>
public sealed record BackupInfo(
    string Name,
    string Version,
    int SettingsSchemaVersion,
    int DbSchemaVersion,
    DateTimeOffset CreatedAtUtc,
    string Reason,
    long SizeBytes = 0,
    bool HasSettings = true,
    bool HasDatabase = true)
{
    /// <summary>True for the safety copy made before a rollback (<see cref="SnapshotBackupService.BeforeRollbackSuffix"/>).</summary>
    public bool IsBeforeRollback => Name.EndsWith("_" + SnapshotBackupService.BeforeRollbackSuffix, StringComparison.Ordinal);
}

/// <summary>A backup could not be made, read or restored. The message is German and contains no absolute paths.</summary>
public sealed class BackupException : Exception
{
    /// <summary>Creates the exception.</summary>
    public BackupException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with its cause (written to the log, never shown).</summary>
    public BackupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Snapshot backups of settings and database before an update or rollback (plan 16 16.3, step U5): atomic (<c>.partial</c> folder, integrity
/// check, rename), consistent (SQLite online backup, not a file copy), with retention and restore. Everything is serialized: only one
/// operation runs at a time.
/// </summary>
public interface IBackupService
{
    /// <summary>
    /// Creates <c>&lt;DataDirectory&gt;/backups/v&lt;Version&gt;_&lt;yyyyMMdd-HHmmss&gt;[_nameSuffix]</c> and then applies the retention rule.
    /// Unfinished work stays in a <c>.partial</c> folder that is deleted on failure; a backup that fails its integrity check is never kept.
    /// </summary>
    /// <param name="reason">German reason written to <c>backup.json</c> ("Update auf v0.2.0", "Manuell").</param>
    /// <param name="nameSuffix">Optional suffix of the folder name, e.g. <see cref="SnapshotBackupService.BeforeRollbackSuffix"/>.</param>
    /// <param name="cancellationToken">Cancellation (leaves nothing behind).</param>
    /// <exception cref="BackupException">The backup failed; nothing was kept and the update must not go on.</exception>
    Task<BackupInfo> CreateBackupAsync(string reason, string? nameSuffix = null, CancellationToken cancellationToken = default);

    /// <summary>Complete backups, newest first. Removes unfinished <c>.partial</c> folders first. Folders without a readable <c>backup.json</c> are not listed.</summary>
    Task<IReadOnlyList<BackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes one backup by its <see cref="BackupInfo.Name"/>; false when it does not exist.</summary>
    /// <exception cref="BackupException">The name is not a plain backup folder name.</exception>
    Task<bool> DeleteBackupAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Total size in bytes of everything below the backup folder (for "Speicher &amp; Verlauf"); 0 when there is none.</summary>
    Task<long> GetTotalSizeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts <c>settings.json</c> and the database of a backup back. Checks the integrity of the backup first (nothing is touched when it is
    /// damaged), closes the SQLite connection pool and removes the old <c>-wal</c>/<c>-shm</c> files. The caller pauses the job service
    /// (maintenance mode) before and restarts the application afterwards.
    /// </summary>
    /// <param name="name">Backup name.</param>
    /// <param name="backupCurrentFirst">First saves the current state as a <c>_vor-rollback</c> backup; when that fails nothing is restored.</param>
    /// <param name="cancellationToken">Cancellation (only honoured before files are replaced).</param>
    /// <exception cref="BackupException">The backup is missing or damaged, or the files could not be replaced.</exception>
    Task RestoreBackupAsync(string name, bool backupCurrentFirst = false, CancellationToken cancellationToken = default);

    /// <summary>Deletes all unfinished <c>*.partial</c> folders; returns how many were removed. Never throws.</summary>
    int CleanupIncompleteBackups();
}
