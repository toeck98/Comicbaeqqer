namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Whether the in-app update and rollback can work in this installation (plan 16 16.1 and 16.3 "Fehlerfälle"). The reason is German, tells
/// the user what to do instead and never contains an absolute server path.
/// </summary>
/// <param name="IsAvailable">The native layout (<c>releases/</c> and the <c>current</c> link) exists and is writable.</param>
/// <param name="Reason">Why not (null when available).</param>
/// <param name="Hosting">Hosting kind the decision is based on.</param>
public sealed record ReleaseStoreCapability(bool IsAvailable, string? Reason, HostingKind Hosting)
{
    /// <summary>The in-app actions work.</summary>
    public static ReleaseStoreCapability Available(HostingKind hosting) => new(true, null, hosting);

    /// <summary>The in-app actions do not work, for the given reason.</summary>
    public static ReleaseStoreCapability Unavailable(HostingKind hosting, string reason) => new(false, reason, hosting);
}

/// <summary>A program version below <c>releases/</c> (plan 16 16.2 <c>GetInstalledReleases</c>).</summary>
/// <param name="Version">Version without "v" (folder <c>v0.2.0</c> becomes "0.2.0").</param>
/// <param name="DirectoryName">Folder name below <c>releases/</c> (never a path).</param>
/// <param name="IsCurrent"><c>current</c> points to this version: it is the one that starts next.</param>
/// <param name="IsRunning">This is the version of the running process.</param>
/// <param name="Manifest"><c>release-manifest.json</c> of the folder; null when it has none or it cannot be read (e.g. unpacked by hand).</param>
/// <param name="InstalledAtUtc">When the folder was put in place (time of the manifest file, otherwise of the folder).</param>
public sealed record InstalledRelease(string Version, string DirectoryName, bool IsCurrent, bool IsRunning, ReleaseManifest? Manifest, DateTimeOffset? InstalledAtUtc)
{
    /// <summary>The version as semantic version.</summary>
    public SemanticVersion? Semantic => SemanticVersion.TryParse(Version);

    /// <summary>The folder must not be deleted: it is the active one or the one that runs.</summary>
    public bool IsProtected => IsCurrent || IsRunning;
}

/// <summary>A step of an update or rollback, for the progress display.</summary>
public enum UpdateStep
{
    /// <summary>Checks before anything is changed.</summary>
    Checking,

    /// <summary>Waiting for running jobs (maintenance mode).</summary>
    Maintenance,

    /// <summary>Snapshot backup of settings and database.</summary>
    Backup,

    /// <summary>Restoring a backup (rollback with schema downgrade).</summary>
    Restore,

    /// <summary>Downloading the archive.</summary>
    Download,

    /// <summary>Checking the SHA-256 sum.</summary>
    Verify,

    /// <summary>Unpacking into <c>releases/vX.Y.Z.partial</c> and renaming.</summary>
    Extract,

    /// <summary>Switching <c>current</c> and cleaning up old versions.</summary>
    Switch,

    /// <summary>Done: the application ends itself so that the service manager starts the new version.</summary>
    Restart,
}

/// <summary>Progress message of <see cref="IUpdateInstaller"/>.</summary>
/// <param name="Step">Current step.</param>
/// <param name="Message">German text for the progress display.</param>
/// <param name="Fraction">Share of the step that is done (0..1); null when unknown.</param>
public sealed record UpdateProgress(UpdateStep Step, string Message, double? Fraction = null);

/// <summary>Kind of an <see cref="UpdatePlan"/>.</summary>
public enum UpdatePlanKind
{
    /// <summary>Forward update to a newer version.</summary>
    Update,

    /// <summary>Back to an older, installed version.</summary>
    Rollback,
}

/// <summary>
/// What an update or rollback would do and whether it may start (plan 16 16.2 "PrepareAsync"): nothing is changed to compute it. Shown in
/// the confirmation dialog.
/// </summary>
/// <param name="Kind">Update or rollback.</param>
/// <param name="Version">Target version without "v".</param>
/// <param name="CurrentVersion">Running version without "v".</param>
/// <param name="CanProceed">The action may start (<see cref="BlockReason"/> is null).</param>
/// <param name="Summary">German summary, e.g. "Update von v0.1.0 auf v0.2.0".</param>
/// <param name="Changelog">Release text in Markdown (untrusted: render with the sanitizing renderer only); empty for a rollback.</param>
/// <param name="Warnings">German warnings the user must read (schema upgrade, data loss, ...).</param>
/// <param name="BlockReason">German reason when the action may not start.</param>
/// <param name="RequiresBackup">A snapshot backup is made first (always for updates, for a rollback only with a restore).</param>
/// <param name="RequiresDataLoss">The rollback restores a backup: everything since then is lost (the user must confirm this explicitly).</param>
/// <param name="RestoreBackup">Rollback with restore: the backup that is put back; otherwise null.</param>
/// <param name="NeedsDownload">The version is not installed yet and is downloaded first.</param>
/// <param name="DownloadSize">Size of the archive in bytes (0 when unknown or nothing to download).</param>
/// <param name="HasSchemaUpgrade">The update raises a schema version (going back needs the backup afterwards).</param>
public sealed record UpdatePlan(
    UpdatePlanKind Kind,
    string Version,
    string CurrentVersion,
    bool CanProceed,
    string Summary,
    string Changelog,
    IReadOnlyList<string> Warnings,
    string? BlockReason,
    bool RequiresBackup,
    bool RequiresDataLoss,
    BackupInfo? RestoreBackup,
    bool NeedsDownload,
    long DownloadSize,
    bool HasSchemaUpgrade)
{
    /// <summary>A plan that may not start.</summary>
    public static UpdatePlan Blocked(UpdatePlanKind kind, string version, string currentVersion, string reason) =>
        new(kind, version, currentVersion, false, reason, "", [], reason, false, false, null, false, 0, false);
}

/// <summary>Result of an update or rollback. A failed result never throws: the message says what happened and that nothing important was changed.</summary>
/// <param name="Success">The new version is activated (<c>current</c> was switched).</param>
/// <param name="Message">German message for the user.</param>
/// <param name="RestartRequested">The application ends itself shortly; the service manager starts the new version.</param>
/// <param name="Backup">Backup made on the way (null when none).</param>
public sealed record UpdateResult(bool Success, string Message, bool RestartRequested, BackupInfo? Backup = null)
{
    /// <summary>A failed result.</summary>
    public static UpdateResult Failure(string message, BackupInfo? backup = null) => new(false, message, false, backup);
}
