using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Batch;

namespace ComicBaeqqer.Tagging.Folders;

/// <summary>Outcome class of a folder operation.</summary>
public enum FolderOperationStatus
{
    /// <summary>The operation ran.</summary>
    Success,

    /// <summary>Nothing to do (same name or same parent).</summary>
    Unchanged,

    /// <summary>The folder must not be renamed or moved (share root, configured download/library folder, read-only share, ...).</summary>
    Blocked,

    /// <summary>The new name is not usable as a folder name.</summary>
    InvalidName,

    /// <summary>The target already exists (folders are never merged).</summary>
    TargetExists,

    /// <summary>A file in the folder is in use by a running job or another program; nothing was moved.</summary>
    Locked,

    /// <summary>The folder (or the target parent) does not exist.</summary>
    NotFound,

    /// <summary>The operation failed; see <see cref="FolderOperationResult.Code"/>.</summary>
    Failed,

    /// <summary>The operation was cancelled; a partial copy was removed again.</summary>
    Cancelled,
}

/// <summary>
/// Result of a folder operation. <see cref="Code"/> is a stable id the UI maps to German text; <see cref="Message"/> is English (log,
/// details).
/// </summary>
/// <param name="Status">Outcome class.</param>
/// <param name="Code">Stable code: ok, same, root, role-folder, contains-role-folder, read-only, denied, invalid-name, target-exists,
/// locked, not-found, target-missing, target-inside-source, contains-links, source-not-removed, cancelled, error.</param>
/// <param name="Message">English description naming the folder.</param>
/// <param name="Folder">The folder the operation was asked for.</param>
public sealed record FolderOperationResult(FolderOperationStatus Status, string Code, string Message, FileLocation Folder)
{
    /// <summary>True when the operation ran.</summary>
    public bool Success => Status == FolderOperationStatus.Success;

    /// <summary>New location after a successful operation.</summary>
    public FileLocation? NewLocation { get; init; }

    /// <summary>Old full path.</summary>
    public string? OldPath { get; init; }

    /// <summary>New full path after a successful operation.</summary>
    public string? NewPath { get; init; }

    /// <summary>Id of the change log entry (for the undo); null when the change log is not available.</summary>
    public long? ChangeEntryId { get; init; }

    /// <summary>True when the folder was copied, verified and removed (move onto another volume).</summary>
    public bool Copied { get; init; }

    /// <summary>Number of files taken along (copy route only).</summary>
    public int FileCount { get; init; }
}

/// <summary>
/// Renames, moves and creates folders (plan 15 15.6). Every access is checked by <see cref="IFileAccessPolicy"/>; a share root and a
/// configured download or library folder (or a folder containing one) are never touched; an existing target is never merged; the files
/// of the folder are locked for the duration (a running job makes the operation fail with nothing moved). Moving onto another volume
/// copies every file, verifies size and SHA-256 and only then removes the source. Success is published as one
/// <see cref="FileEventKind.Moved"/> event for the folder and logged as <see cref="History.ChangeAction.RenameFolder"/> /
/// <see cref="History.ChangeAction.MoveFolder"/>, which the undo reverts.
/// </summary>
public interface IFolderOperationService
{
    /// <summary>Why <paramref name="name"/> is no usable folder name (code "invalid-name"), or null.</summary>
    string? ValidateName(string? name);

    /// <summary>Null when the folder may be renamed or moved, otherwise a result with status <see cref="FolderOperationStatus.Blocked"/> or not-found.</summary>
    FolderOperationResult? CheckFolder(FileLocation folder);

    /// <summary>True when moving <paramref name="folder"/> below <paramref name="targetParent"/> needs the copy route (another volume).</summary>
    bool RequiresCopy(FileLocation folder, FileLocation targetParent);

    /// <summary>Renames the folder within its parent (a case-only change works on Windows).</summary>
    Task<FolderOperationResult> RenameAsync(FileLocation folder, string newName, CancellationToken cancellationToken);

    /// <summary>Moves the folder below <paramref name="targetParent"/> (also into another share); <paramref name="progress"/> reports the files of the copy route.</summary>
    Task<FolderOperationResult> MoveAsync(FileLocation folder, FileLocation targetParent, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Creates a folder below <paramref name="parent"/>.</summary>
    Task<FolderOperationResult> CreateAsync(FileLocation parent, string name, CancellationToken cancellationToken);

    /// <summary>Moves the folder of a logged rename/move back (never overwrites; the move back is logged as a restore).</summary>
    Task<FolderOperationResult> UndoAsync(long changeEntryId, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);
}
