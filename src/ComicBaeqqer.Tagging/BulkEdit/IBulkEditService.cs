using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.BulkEdit;

/// <summary>One file of a bulk edit request (list order = current list sorting).</summary>
/// <param name="Path">Absolute path.</param>
/// <param name="ProjectOrder">Custom project order, null outside projects.</param>
public sealed record BulkEditTarget(string Path, int? ProjectOrder = null);

/// <summary>Preview of a bulk edit (plan 04 "Vorschau"): exactly what <see cref="IBulkEditService.ApplyAsync"/> will write.</summary>
/// <param name="Rows">Evaluated rows in counter order.</param>
/// <param name="SpecErrors">Spec-level errors (bad regex, unknown variable) – nothing can be applied.</param>
/// <param name="Blocked">Files that will not be written: path -> reason (read-only, missing, unsupported, needs conversion without confirmation).</param>
/// <param name="Inputs">
/// The evaluator inputs that produced <paramref name="Rows"/> (copies of the metadata read from the files, list order). The preview
/// dialog re-evaluates them in memory with <see cref="BulkEditEvaluator.Evaluate"/> when the user re-sorts or changes the counter
/// options ("{n} wird live neu berechnet") without reading the files again.
/// </param>
public sealed record BulkEditPreview(IReadOnlyList<BulkEditFileResult> Rows, IReadOnlyList<string> SpecErrors, IReadOnlyDictionary<string, string> Blocked, IReadOnlyList<BulkEditFile> Inputs);

/// <summary>
/// Bulk edit with variables (docs/plans/04-massenbearbeitung.md): reads local metadata of every file (ITaggingService), builds
/// <see cref="BulkEditFile"/> inputs (incl. filename parser results), evaluates with <see cref="BulkEditEvaluator"/>, and applies
/// as a batch through the SAME write path as everywhere (ITaggingService.SaveMetadataAsync: verified atomic writes, locks,
/// KI-REQ-01 explicit values win), recording the undo journal first. Excluded files (preview checkboxes) are passed via
/// the excludedPaths argument of ApplyAsync. Module bulk-edit.
/// </summary>
public interface IBulkEditService
{
    /// <summary>Computes the preview (no writes).</summary>
    Task<BulkEditPreview> PreviewAsync(IReadOnlyList<BulkEditTarget> files, BulkEditSpec spec, TaggingContext context, CancellationToken cancellationToken);

    /// <summary>Applies the spec as a batch (Kind BulkEdit); the job id is the undo journal id.</summary>
    Task<BatchResult> ApplyAsync(Guid jobId, IReadOnlyList<BulkEditTarget> files, BulkEditSpec spec, IReadOnlyCollection<string> excludedPaths, TaggingContext context, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>One undo journal entry.</summary>
/// <param name="Path">File path at the time of the edit.</param>
/// <param name="VersionAfterEdit">Size+mtime right after the edit (undo asks before overwriting files changed since).</param>
/// <param name="FormatId">Metadata format.</param>
/// <param name="OriginalEntryBytes">
/// Byte-exact original entry (e.g. ComicInfo.xml incl. foreign elements) read with IComicArchive.ReadRawTagBytesAsync; null if
/// the file had none. Restored with IComicArchive.WriteRawTagsAsync (null = remove the entry).
/// </param>
public sealed record UndoEntry(string Path, FileVersion? VersionAfterEdit, string FormatId, byte[]? OriginalEntryBytes);

/// <summary>Undo outcome per file.</summary>
/// <param name="Results">Per-file results (Skipped with Detail "changed-since" when not confirmed).</param>
public sealed record UndoResult(IReadOnlyList<FileResult> Results);

/// <summary>
/// Undo journal in <c>&lt;DataDirectory&gt;/undo/&lt;jobId&gt;/</c> (plan 04 "Rückgängig machen"): original entries stored
/// byte-exact before writing; restore asks (via the confirmChanged callback) before overwriting files changed since;
/// retention (default 30 days) and max size cleanup. Files renamed/converted after the edit are followed through
/// IFileEventBus (FileEventKind.Moved; the journal subscribes in its constructor – the singleton is created at startup by
/// MaintenanceService). Module bulk-edit.
/// </summary>
public interface IUndoJournal
{
    /// <summary>Records the original state of a file before it is written (call before the write).</summary>
    Task RecordAsync(Guid jobId, UndoEntry entry, CancellationToken cancellationToken);

    /// <summary>Updates the post-edit version after a successful write.</summary>
    Task SetVersionAfterEditAsync(Guid jobId, string path, FileVersion version, CancellationToken cancellationToken);

    /// <summary>True if an undo journal exists for the job.</summary>
    bool CanUndo(Guid jobId);

    /// <summary>Restores all files of a job (atomic, verified writes; paths moved since are followed via IFileEventBus history where possible).</summary>
    Task<UndoResult> UndoAsync(Guid jobId, Func<IReadOnlyList<string>, Task<bool>> confirmChanged, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Removes journals older than the retention / above the size limit; returns the number of removed jobs.</summary>
    Task<int> CleanupAsync(CancellationToken cancellationToken);
}

/// <summary>A named bulk edit preset (plan 04 "Vorlagen").</summary>
/// <param name="Name">Unique name.</param>
/// <param name="Spec">Spec.</param>
/// <param name="UpdatedUtc">Last update.</param>
public sealed record BulkEditPreset(string Name, BulkEditSpec Spec, DateTimeOffset UpdatedUtc);

/// <summary>
/// Bulk edit presets in <c>comicbaeqqer.db</c> (component "bulk-edit-presets", table <c>bulk_edit_presets</c>, DDL in
/// <see cref="AppDatabaseSchema.BulkEditPresets"/>; spec serialized with System.Text.Json web defaults + string enums), server-wide.
/// Module bulk-edit.
/// </summary>
public interface IBulkEditPresetStore
{
    /// <summary>All presets ordered by name.</summary>
    Task<IReadOnlyList<BulkEditPreset>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Creates or replaces a preset.</summary>
    Task SaveAsync(string name, BulkEditSpec spec, CancellationToken cancellationToken);

    /// <summary>Deletes a preset.</summary>
    Task DeleteAsync(string name, CancellationToken cancellationToken);
}
