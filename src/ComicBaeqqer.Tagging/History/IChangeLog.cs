using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Tagging.History;

/// <summary>What caused a change-log entry (plan 07 section 7.1 "Was protokolliert wird"). Stored by name.</summary>
public enum ChangeAction
{
    /// <summary>Tags saved (editor, bulk write).</summary>
    SaveTags,

    /// <summary>Tags removed.</summary>
    RemoveTags,

    /// <summary>Tags copied between formats.</summary>
    CopyTags,

    /// <summary>Auto-tag run.</summary>
    AutoTag,

    /// <summary>A chosen online match was applied.</summary>
    ApplyMatch,

    /// <summary>Bulk edit.</summary>
    BulkEdit,

    /// <summary>Metadata parsed from the file name.</summary>
    ParseFilename,

    /// <summary>CBL transform applied.</summary>
    ApplyCbl,

    /// <summary>File renamed or moved.</summary>
    Rename,

    /// <summary>Archive converted (the original goes to the trash).</summary>
    Convert,

    /// <summary>A restore from the change log (itself a logged change).</summary>
    Restore,

    /// <summary>Cover replaced or added (plan 07 7.9).</summary>
    ReplaceCover,

    /// <summary>Images removed from the archive (plan 07 7.8/7.10); the images go to the trash.</summary>
    RemoveImages,

    /// <summary>Anything else.</summary>
    Other,

    /// <summary>An image was added to the archive (plan 07 7.2).</summary>
    AddImage,

    /// <summary>An image of the archive was replaced; the old image goes to the trash (plan 07 7.2).</summary>
    ReplaceImage,

    /// <summary>An image was moved to another position (plan 07 7.2).</summary>
    MoveImage,

    /// <summary>File filed into the library (plan 09 9.1); the change log can move it back.</summary>
    MoveToLibrary,

    /// <summary>File sorted into a folder by its tags where it lies (plan 14); the change log can move it back.</summary>
    SortIntoFolder,

    /// <summary>A folder was renamed (plan 15 15.6; the undo moves it back).</summary>
    RenameFolder,

    /// <summary>A folder was moved to another parent folder, also across shares (plan 15 15.6; the undo moves it back).</summary>
    MoveFolder,
}

/// <summary>Life cycle of an entry. An entry is created BEFORE the write (Pending).</summary>
public enum ChangeState
{
    /// <summary>Created, the write is running (or the process died before it finished).</summary>
    Pending,

    /// <summary>The write succeeded.</summary>
    Done,

    /// <summary>The write failed or was refused: nothing (or not everything) was executed.</summary>
    NotExecuted,
}

/// <summary>Kind of a stored blob.</summary>
public enum ChangeBlobKind
{
    /// <summary>The original tag entry (e.g. ComicInfo.xml) byte-exact; counts to the LOG area.</summary>
    OriginalTags,

    /// <summary>A removed or replaced image; counts to the TRASH area.</summary>
    TrashImage,

    /// <summary>A removed file or folder (e.g. the original before a conversion); counts to the TRASH area.</summary>
    TrashFile,
}

/// <summary>Accounting area of stored data (separate limits).</summary>
public enum HistoryArea
{
    /// <summary>Change log: database rows and original tag files.</summary>
    Log,

    /// <summary>Trash: removed images and files.</summary>
    Trash,
}

/// <summary>A path as stored in the log: share (root) name + relative path with '/' separators (never an absolute path inside a share).</summary>
/// <param name="Root">Share name, empty if the file is outside every configured root (then <paramref name="Path"/> is the full path).</param>
/// <param name="Path">Relative path.</param>
public sealed record ChangePath(string Root, string Path)
{
    /// <summary>The corresponding <see cref="FileLocation"/> (Root may be empty for foreign paths).</summary>
    public FileLocation ToLocation() => new(Root, Path);
}

/// <summary>One changed field: display text before/after (null = empty).</summary>
/// <param name="Field">Name of the <c>MetadataField</c> (or "Pages" etc.).</param>
/// <param name="Before">Value before.</param>
/// <param name="After">Value after.</param>
public sealed record ChangeFieldValue(string Field, string? Before, string? After);

/// <summary>A stored blob of an entry.</summary>
public sealed record ChangeBlob(long Id, long EntryId, ChangeBlobKind Kind, HistoryArea Area, string? FormatId, string Name, long SizeBytes);

/// <summary>One change-log entry.</summary>
public sealed record ChangeLogEntry
{
    /// <summary>Id (increasing = chronological).</summary>
    public required long Id { get; init; }

    /// <summary>Creation time (UTC).</summary>
    public required DateTimeOffset TimestampUtc { get; init; }

    /// <summary>User name (empty without authentication).</summary>
    public string User { get; init; } = "";

    /// <summary>Triggering action.</summary>
    public required ChangeAction Action { get; init; }

    /// <summary>Job id (bulk edit, batch) or null.</summary>
    public Guid? JobId { get; init; }

    /// <summary>State.</summary>
    public required ChangeState State { get; init; }

    /// <summary>Failure/skip message or null.</summary>
    public string? Message { get; init; }

    /// <summary>All tag formats the write covered (e.g. "cr"); undo restores each of them.</summary>
    public IReadOnlyList<string> Formats { get; init; } = [];

    /// <summary>Primary tag format of the entry (the one the field list refers to) or null.</summary>
    public string? FormatId { get; init; }

    /// <summary>Path before the change.</summary>
    public required ChangePath Before { get; init; }

    /// <summary>Path after the change (null while pending/failed, equal to <see cref="Before"/> if the file was not moved).</summary>
    public ChangePath? After { get; init; }

    /// <summary>File version right after the write (for "changed since" checks) or null.</summary>
    public FileVersion? VersionAfter { get; init; }

    /// <summary>Estimated size of the database rows of this entry in bytes.</summary>
    public long RowBytes { get; init; }

    /// <summary>When the entry was reverted by an undo (null = not reverted).</summary>
    public DateTimeOffset? RevertedUtc { get; init; }
}

/// <summary>Blob to store with a new entry.</summary>
/// <param name="Kind">Kind.</param>
/// <param name="FormatId">Tag format (OriginalTags) or null.</param>
/// <param name="Name">Original name (file name inside the archive or of the file).</param>
/// <param name="Bytes">Content (null if <paramref name="SourcePath"/> is used).</param>
/// <param name="SourcePath">File or folder to take over into the trash instead of bytes.</param>
/// <param name="MoveSource">True: move the source into the trash (it disappears from its place); false: copy it.</param>
public sealed record ChangeBlobInput(ChangeBlobKind Kind, string? FormatId, string Name, byte[]? Bytes = null, string? SourcePath = null, bool MoveSource = false);

/// <summary>Request for a new (pending) entry.</summary>
public sealed record ChangeLogRequest
{
    /// <summary>Action (the ambient scope's <see cref="ChangeLogScope.ActionOverride"/> wins).</summary>
    public required ChangeAction Action { get; init; }

    /// <summary>Full path of the file before the change.</summary>
    public required string PathBefore { get; init; }

    /// <summary>All tag formats the write covers.</summary>
    public IReadOnlyList<string> Formats { get; init; } = [];

    /// <summary>Primary tag format (the one the field list refers to) or null.</summary>
    public string? FormatId { get; init; }

    /// <summary>Field values BEFORE the change (field name to display text); kept in memory and diffed at completion.</summary>
    public IReadOnlyDictionary<string, string?>? FieldsBefore { get; init; }

    /// <summary>Blobs stored right away (original tags). Trash blobs are skipped if the scope or settings disable the trash.</summary>
    public IReadOnlyList<ChangeBlobInput> Blobs { get; init; } = [];

    /// <summary>Job id; defaults to the ambient scope's job id.</summary>
    public Guid? JobId { get; init; }

    /// <summary>Optional message.</summary>
    public string? Message { get; init; }
}

/// <summary>Handle of a pending entry returned by <see cref="IChangeLog.BeginAsync"/>.</summary>
public sealed class ChangeLogHandle
{
    internal ChangeLogHandle(long id, IReadOnlyDictionary<string, string?>? fieldsBefore, string pathBefore)
    {
        Id = id;
        FieldsBefore = fieldsBefore;
        PathBefore = pathBefore;
    }

    /// <summary>Entry id.</summary>
    public long Id { get; }

    internal IReadOnlyDictionary<string, string?>? FieldsBefore { get; }

    internal string PathBefore { get; }
}

/// <summary>Completion data of an entry.</summary>
public sealed record ChangeLogCompletion
{
    /// <summary>Full path after the change (null = unchanged path).</summary>
    public string? PathAfter { get; init; }

    /// <summary>Field values AFTER the change; the stored field rows are the differences to <see cref="ChangeLogRequest.FieldsBefore"/>.</summary>
    public IReadOnlyDictionary<string, string?>? FieldsAfter { get; init; }

    /// <summary>File version after the write.</summary>
    public FileVersion? VersionAfter { get; init; }

    /// <summary>Optional message.</summary>
    public string? Message { get; init; }
}

/// <summary>Filter of <see cref="IChangeLog.QueryAsync"/> (plan 07 7.1 "Global": period, user, action, share/folder, job).</summary>
public sealed record ChangeLogQuery
{
    /// <summary>Earliest time (inclusive).</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Latest time (exclusive).</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Only this user.</summary>
    public string? User { get; init; }

    /// <summary>Only these actions (null/empty = all).</summary>
    public IReadOnlyList<ChangeAction>? Actions { get; init; }

    /// <summary>Only this job.</summary>
    public Guid? JobId { get; init; }

    /// <summary>Only entries below this folder (full path); includes files under their former names.</summary>
    public string? FolderPath { get; init; }

    /// <summary>Only this file (full path, any of its former or current names via the path history).</summary>
    public string? FilePath { get; init; }

    /// <summary>Only entries in these states (null = all).</summary>
    public IReadOnlyList<ChangeState>? States { get; init; }

    /// <summary>null = all, false = only entries that were not reverted by an undo, true = only reverted ones.</summary>
    public bool? Reverted { get; init; }

    /// <summary>Only entries with an id below this (paging, newest first).</summary>
    public long? BeforeId { get; init; }

    /// <summary>Page size (default 200, max 100000).</summary>
    public int Limit { get; init; } = 200;

    /// <summary>Oldest first instead of newest first.</summary>
    public bool OldestFirst { get; init; }
}

/// <summary>Ambient data of the current job/request, set by callers that know it (job runner, bulk edit, UI).</summary>
public sealed record ChangeLogScope
{
    /// <summary>Job id applied to every entry created inside the scope.</summary>
    public Guid? JobId { get; init; }

    /// <summary>User name (empty = without authentication).</summary>
    public string? User { get; init; }

    /// <summary>Replaces the action of entries created inside (e.g. a bulk edit saves through SaveMetadata but is a BulkEdit).</summary>
    public ChangeAction? ActionOverride { get; init; }

    /// <summary>Do not keep trash copies (user decided "ohne Papierkorb fortfahren").</summary>
    public bool SkipTrash { get; init; }
}

/// <summary>Used bytes per area and action.</summary>
public sealed record ChangeLogUsageRow(HistoryArea Area, ChangeAction Action, int Entries, long Bytes);

/// <summary>Usage of the change log (plan 07 7.1 "Anzeige des Verbrauchs").</summary>
public sealed record ChangeLogUsage
{
    /// <summary>Bytes used by the log area.</summary>
    public long LogBytes { get; init; }

    /// <summary>Limit of the log area in bytes (0 = unlimited).</summary>
    public long LogLimitBytes { get; init; }

    /// <summary>Bytes used by the trash.</summary>
    public long TrashBytes { get; init; }

    /// <summary>Limit of the trash in bytes (0 = unlimited).</summary>
    public long TrashLimitBytes { get; init; }

    /// <summary>Number of entries.</summary>
    public int EntryCount { get; init; }

    /// <summary>Time of the oldest entry.</summary>
    public DateTimeOffset? OldestEntryUtc { get; init; }

    /// <summary>Bytes grouped by area and action.</summary>
    public IReadOnlyList<ChangeLogUsageRow> ByAction { get; init; } = [];

    /// <summary>True from 90 percent of the log limit ("Älteste Einträge werden bald gelöscht").</summary>
    public bool LogNearLimit => LogLimitBytes > 0 && LogBytes >= LogLimitBytes * 0.9;

    /// <summary>True from 90 percent of the trash limit.</summary>
    public bool TrashNearLimit => TrashLimitBytes > 0 && TrashBytes >= TrashLimitBytes * 0.9;

    /// <summary>Sum of <see cref="ByAction"/> bytes of one area.</summary>
    public long BytesOf(HistoryArea area) => ByAction.Where(r => r.Area == area).Sum(r => r.Bytes);
}

/// <summary>Limits in bytes (0 = unlimited) plus age rule.</summary>
public sealed record ChangeLogLimits(long MaxLogBytes, long MaxTrashBytes, TimeSpan? MaxAge);

/// <summary>Result (or preview) of a cleanup.</summary>
public sealed record ChangeLogCleanupResult
{
    /// <summary>Whole entries removed (by size or age).</summary>
    public int EntriesRemoved { get; init; }

    /// <summary>Entries that only lost their trash content.</summary>
    public int TrashEntriesEmptied { get; init; }

    /// <summary>Bytes freed in the log area.</summary>
    public long LogBytesFreed { get; init; }

    /// <summary>Bytes freed in the trash.</summary>
    public long TrashBytesFreed { get; init; }

    /// <summary>True if the cleanup only simulated.</summary>
    public bool Preview { get; init; }

    /// <summary>True if something was (or would be) removed.</summary>
    public bool Any => EntriesRemoved > 0 || TrashEntriesEmptied > 0;
}

/// <summary>Whether a job fits into the limits (plan 07 7.1 "Passt ein einzelner Job allein nicht in das Limit, wird vorher gewarnt").</summary>
public sealed record JobFitResult(bool Fits, bool LogFits, bool TrashFits, long NeededLogBytes, long LogLimitBytes, long NeededTrashBytes, long TrashLimitBytes);

/// <summary>
/// The change log ("Änderungsprotokoll", plan 07 section 7.1): every write is recorded BEFORE it happens (<see cref="BeginAsync"/>),
/// then completed or marked not executed. Metadata is stored in <c>comicbaeqqer.db</c> (<c>change_log</c>, <c>change_log_fields</c>,
/// <c>change_log_blobs</c>, <c>change_log_paths</c>); blobs (original tag files, trashed images/files) live under
/// <c>&lt;DataDirectory&gt;/history</c>. Limits are by size (oldest entries are removed first, never an entry being written).
/// </summary>
public interface IChangeLog
{
    /// <summary>Raised after entries were added, completed or removed (UI refresh). May be raised from any thread.</summary>
    event Action? Changed;

    /// <summary>
    /// Opens an ambient scope (job id, user, action override, trash switch) for everything logged inside. Scopes nest; unset values
    /// are inherited from the outer scope. Disposing the outermost scope of a job runs the cleanup (fire and forget).
    /// </summary>
    IDisposable BeginScope(ChangeLogScope scope);

    /// <summary>Creates a pending entry BEFORE the write. Throws if the entry cannot be stored (the caller must not write then).</summary>
    Task<ChangeLogHandle> BeginAsync(ChangeLogRequest request, CancellationToken cancellationToken);

    /// <summary>Stores a further blob (e.g. a removed image) for a pending entry; returns null if the trash is disabled.</summary>
    Task<ChangeBlob?> AttachBlobAsync(ChangeLogHandle handle, ChangeBlobInput blob, CancellationToken cancellationToken);

    /// <summary>Marks the entry as done and stores the changed fields.</summary>
    Task CompleteAsync(ChangeLogHandle handle, ChangeLogCompletion completion, CancellationToken cancellationToken);

    /// <summary>Marks the entry as not executed (the write failed or was refused).</summary>
    Task FailAsync(ChangeLogHandle handle, string message, CancellationToken cancellationToken);

    /// <summary>Removes an entry again because nothing was attempted (skipped, dry run, unchanged).</summary>
    Task DiscardAsync(ChangeLogHandle handle, CancellationToken cancellationToken);

    /// <summary>Marks the entries of a job (optionally one file) as reverted by an undo.</summary>
    Task MarkRevertedAsync(IReadOnlyList<long> entryIds, CancellationToken cancellationToken);

    /// <summary>Sets the file version after the write of the entries of a job and file (undo "changed since" check).</summary>
    Task SetVersionAfterAsync(Guid jobId, string path, FileVersion version, CancellationToken cancellationToken);

    /// <summary>Queries entries (newest first unless <see cref="ChangeLogQuery.OldestFirst"/>).</summary>
    Task<IReadOnlyList<ChangeLogEntry>> QueryAsync(ChangeLogQuery query, CancellationToken cancellationToken);

    /// <summary>One entry or null.</summary>
    Task<ChangeLogEntry?> GetAsync(long id, CancellationToken cancellationToken);

    /// <summary>The changed fields of an entry.</summary>
    Task<IReadOnlyList<ChangeFieldValue>> GetFieldsAsync(long entryId, CancellationToken cancellationToken);

    /// <summary>The blobs of an entry (empty after eviction).</summary>
    Task<IReadOnlyList<ChangeBlob>> GetBlobsAsync(long entryId, CancellationToken cancellationToken);

    /// <summary>Full path of a blob in the history folder (file or folder) or null if it was evicted.</summary>
    Task<string?> GetBlobPathAsync(long blobId, CancellationToken cancellationToken);

    /// <summary>Content of a blob file or null if it was evicted or is a folder.</summary>
    Task<byte[]?> ReadBlobAsync(long blobId, CancellationToken cancellationToken);

    /// <summary>The ids of jobs that have entries, newest first (for "Job zurücknehmen").</summary>
    Task<IReadOnlyList<Guid>> GetJobIdsAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Current full path of a file that may have been moved or renamed since (via the path history, only moves at or after <paramref name="since"/>); null if no share path can be built.</summary>
    Task<string?> ResolveCurrentPathAsync(ChangePath path, DateTimeOffset? since, CancellationToken cancellationToken);

    /// <summary>Converts a stored path back to a full path via the current shares (null if the share no longer exists).</summary>
    string? ToFullPath(ChangePath path);

    /// <summary>Usage numbers (bytes per area/action, entries, oldest entry).</summary>
    Task<ChangeLogUsage> GetUsageAsync(CancellationToken cancellationToken);

    /// <summary>Limits derived from the settings.</summary>
    ChangeLogLimits GetLimits();

    /// <summary>Checks whether a job with the estimated sizes fits into the limits (so the UI can warn before it starts).</summary>
    Task<JobFitResult> CheckJobFitAsync(long estimatedLogBytes, long estimatedTrashBytes, CancellationToken cancellationToken);

    /// <summary>What a cleanup with the given (or the configured) limits would remove (for the confirmation when the limit is lowered).</summary>
    Task<ChangeLogCleanupResult> PreviewCleanupAsync(ChangeLogLimits? limits, CancellationToken cancellationToken);

    /// <summary>Applies the limits: oldest entries first, never an entry being written. Returns what was removed.</summary>
    Task<ChangeLogCleanupResult> CleanupAsync(CancellationToken cancellationToken);

    /// <summary>Same as <see cref="CleanupAsync(CancellationToken)"/> with explicit limits.</summary>
    Task<ChangeLogCleanupResult> CleanupAsync(ChangeLogLimits limits, CancellationToken cancellationToken);
}
