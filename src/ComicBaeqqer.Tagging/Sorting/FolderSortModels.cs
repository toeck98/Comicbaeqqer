using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.Sorting;

/// <summary>Which folder the files are sorted into (plan 14 14.1).</summary>
public enum FolderSortBase
{
    /// <summary>The rule: the (deepest) download folder containing the file, else the library target folder containing it, else the file's own folder.</summary>
    Auto,

    /// <summary>The folder the file lies in.</summary>
    OwnFolder,

    /// <summary>A chosen folder (<see cref="FolderSortRequest.CustomBaseFolder"/>); the root of a share is valid.</summary>
    Custom,
}

/// <summary>State of one preview row.</summary>
public enum FolderSortStatus
{
    /// <summary>The file is moved to <see cref="FolderSortRow.Target"/>.</summary>
    WillMove,

    /// <summary>The file already lies in its folder (folder names compared normalised, case ignored): nothing happens.</summary>
    AlreadySorted,

    /// <summary>Required fields are missing or the template yields no folder: the file is not moved (see <see cref="FolderSortRow.MissingFields"/>).</summary>
    MissingData,

    /// <summary>A file with the target name exists: skipped or numbered (<see cref="FolderSortRow.ConflictChoice"/>); never overwritten.</summary>
    TargetExists,

    /// <summary>
    /// The file is moved into a NEW folder, but a similar folder exists next to it (<see cref="FolderSortRow.SimilarFolders"/>). Only a
    /// suggestion: pass the chosen folder in <see cref="FolderSortRequest.SimilarChoices"/> and build the preview again to use it.
    /// </summary>
    SimilarFolder,

    /// <summary>The file cannot be sorted (<see cref="FolderSortRow.ErrorKind"/>, <see cref="FolderSortRow.Error"/>).</summary>
    Error,
}

/// <summary>Why a row has the status <see cref="FolderSortStatus.Error"/>.</summary>
public enum FolderSortErrorKind
{
    /// <summary>No error.</summary>
    None,

    /// <summary>The file does not exist (any more).</summary>
    NotFound,

    /// <summary>The tags cannot be read.</summary>
    ReadFailed,

    /// <summary>The folder (or rename) template is invalid.</summary>
    TemplateInvalid,

    /// <summary>The base folder is not writable (read-only share, outside the shares) or does not exist.</summary>
    BaseNotWritable,

    /// <summary>The file itself may not be moved (read-only share).</summary>
    SourceNotWritable,

    /// <summary>The target path cannot be used (outside the shares, too long, invalid name).</summary>
    InvalidTarget,
}

/// <summary>What to do with a row whose target exists. Overwriting is never offered.</summary>
public enum FolderSortConflictChoice
{
    /// <summary>Leave the file where it is (default; always in the automatic mode).</summary>
    Skip,

    /// <summary>Sort it under a free name with " (1)", " (2)" ... (<c>GetUniquePath</c> scheme).</summary>
    Number,
}

/// <summary>Inputs of a sorting preview (plan 14 14.2).</summary>
public sealed record FolderSortRequest
{
    /// <summary>Comic files (or folder archives) to sort; folders of a selection are expanded by the caller.</summary>
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>Settings snapshot and formats.</summary>
    public required TaggingContext Context { get; init; }

    /// <summary>Own folder template for this run; null/empty = the setting (<c>FolderSortSettings.EffectiveTemplate</c>).</summary>
    public string? FolderTemplate { get; init; }

    /// <summary>Own required fields for this run; null = the setting (default the series).</summary>
    public IReadOnlyList<string>? RequiredFields { get; init; }

    /// <summary>Base folder choice (default the rule download folder, target folder, own folder).</summary>
    public FolderSortBase BaseFolder { get; init; } = FolderSortBase.Auto;

    /// <summary>Absolute path of the base folder with <see cref="FolderSortBase.Custom"/> (must exist and be writable; the root of a share is valid).</summary>
    public string? CustomBaseFolder { get; init; }

    /// <summary>"Dabei auch umbenennen": the file name comes from the rename template (only its last part; its folder parts are ignored); default off = the name stays.</summary>
    public bool AlsoRename { get; init; }

    /// <summary>Rename template for <see cref="AlsoRename"/>; null/empty = the rename template of the settings.</summary>
    public string? RenameTemplate { get; init; }

    /// <summary>Remove folders left empty at the old place (null = the setting).</summary>
    public bool? RemoveEmptyFolders { get; init; }

    /// <summary>Conflict choice per source path (default <see cref="FolderSortConflictChoice.Skip"/>).</summary>
    public IReadOnlyDictionary<string, FolderSortConflictChoice>? ConflictChoices { get; init; }

    /// <summary>Similar existing folder (absolute path, one of the row's <see cref="FolderSortRow.SimilarFolders"/>) to use instead of a new folder, per source path.</summary>
    public IReadOnlyDictionary<string, string>? SimilarChoices { get; init; }

    /// <summary>Look for similar folders (suggestions); off in the automatic mode, which only ever reuses folders with the same name.</summary>
    public bool SuggestSimilarFolders { get; init; } = true;
}

/// <summary>One preview row: source -> target of one file.</summary>
public sealed record FolderSortRow
{
    /// <summary>Absolute source path (as given).</summary>
    public required string Source { get; init; }

    /// <summary>Status.</summary>
    public FolderSortStatus Status { get; init; }

    /// <summary>Absolute base folder the file is sorted into (null if it cannot be determined).</summary>
    public string? BaseFolder { get; init; }

    /// <summary>Absolute target path (null when it cannot be determined; equal to the source when already sorted).</summary>
    public string? Target { get; init; }

    /// <summary>Folder of <see cref="Target"/>.</summary>
    public string? TargetFolder => Target is null ? null : Path.GetDirectoryName(Target);

    /// <summary>Required fields that are missing (ids of <c>FilingFields</c>).</summary>
    public IReadOnlyList<string> MissingFields { get; init; } = [];

    /// <summary>True when the template yields no folder (all its parts are empty).</summary>
    public bool EmptyFolderName { get; init; }

    /// <summary>Folders that would be created (absolute, shallowest first); empty = the target folder exists.</summary>
    public IReadOnlyList<string> NewFolders { get; init; } = [];

    /// <summary>True when the target folder is new ("neu").</summary>
    public bool CreatesFolder => NewFolders.Count > 0;

    /// <summary>Existing similar folders (absolute) next to the first new folder; only suggestions.</summary>
    public IReadOnlyList<string> SimilarFolders { get; init; } = [];

    /// <summary>The similar folder that is used because the user chose it (<see cref="FolderSortRequest.SimilarChoices"/>), null otherwise.</summary>
    public string? UsedSimilarFolder { get; init; }

    /// <summary>What happens when the target exists.</summary>
    public FolderSortConflictChoice ConflictChoice { get; init; } = FolderSortConflictChoice.Skip;

    /// <summary>Error kind when <see cref="Status"/> is <see cref="FolderSortStatus.Error"/>.</summary>
    public FolderSortErrorKind ErrorKind { get; init; }

    /// <summary>English detail of the error, null without error.</summary>
    public string? Error { get; init; }

    /// <summary>True when the row is executed (starts true for every row that can run).</summary>
    public bool Selected { get; init; }

    /// <summary>True when executing the row moves the file.</summary>
    public bool CanRun => Target is not null
        && (Status is FolderSortStatus.WillMove or FolderSortStatus.SimilarFolder || (Status == FolderSortStatus.TargetExists && ConflictChoice == FolderSortConflictChoice.Number));
}

/// <summary>The approved input of <see cref="IFolderSortService.ExecuteAsync"/>: the preview rows and the options they were built with.</summary>
public sealed record FolderSortPlan
{
    /// <summary>One row per input path, in input order.</summary>
    public required IReadOnlyList<FolderSortRow> Rows { get; init; }

    /// <summary>Settings snapshot and formats of the preview.</summary>
    public required TaggingContext Context { get; init; }

    /// <summary>The folder template that was used.</summary>
    public required string FolderTemplate { get; init; }

    /// <summary>Template error (shown once), null if valid.</summary>
    public string? TemplateError { get; init; }

    /// <summary>The template error with its code (the UI translates it); null if valid or when only <see cref="TemplateError"/> is set.</summary>
    public ComicBaeqqer.Core.Templates.TemplateErrorInfo? TemplateErrorDetail { get; init; }

    /// <summary>True when the file names come from the rename template.</summary>
    public bool AlsoRename { get; init; }

    /// <summary>Remove folders left empty at the old place.</summary>
    public bool RemoveEmptyFolders { get; init; } = true;

    /// <summary>Rows that will be executed.</summary>
    public IEnumerable<FolderSortRow> Selected => Rows.Where(r => r.Selected && r.CanRun);

    /// <summary>Number of files that will be moved.</summary>
    public int MovingCount => Selected.Count();

    /// <summary>Number of distinct target folders of the files that will be moved.</summary>
    public int TargetFolderCount => Selected.Select(r => r.TargetFolder!).Distinct(Library.FilingSupport.PathComparer).Count();

    /// <summary>Number of distinct target folders of the files that will be moved that do not exist yet.</summary>
    public int NewTargetFolderCount => Selected.Where(r => r.CreatesFolder).Select(r => r.TargetFolder!).Distinct(Library.FilingSupport.PathComparer).Count();

    /// <summary>Number of files that already lie in their folder.</summary>
    public int AlreadySortedCount => Rows.Count(r => r.Status == FolderSortStatus.AlreadySorted);

    /// <summary>Number of files with missing data.</summary>
    public int MissingDataCount => Rows.Count(r => r.Status == FolderSortStatus.MissingData);

    /// <summary>
    /// Number of files whose target exists and that are not moved. A conflict row with "mit Nummer anhängen" that is selected is moved
    /// (counted in <see cref="MovingCount"/>) and is not counted here a second time.
    /// </summary>
    public int TargetExistsCount => Rows.Count(r => r.Status == FolderSortStatus.TargetExists && !(r.Selected && r.CanRun));

    /// <summary>Number of files that cannot be sorted (errors).</summary>
    public int ErrorCount => Rows.Count(r => r.Status == FolderSortStatus.Error);
}

/// <summary>Result of a sorting run; <see cref="BatchResult.Files"/> carries source and target (<c>NewPath</c>).</summary>
/// <param name="Batch">The per-file results (Detail "unchanged" = already sorted, "conflict" = target exists, "conflict-renamed" = numbered).</param>
/// <param name="JobId">Change log job (undo with <see cref="IFolderSortService.UndoAsync"/>).</param>
/// <param name="RemovedFolders">Folders left empty that were removed.</param>
public sealed record FolderSortRunResult(BatchResult Batch, Guid JobId, IReadOnlyList<string> RemovedFolders)
{
    /// <summary>Number of files that were moved.</summary>
    public int Moved => Batch.Files.Count(f => f.Status == OperationStatus.Success && f.Detail is not ("unchanged" or "dry-run"));
}

/// <summary>A file the automatic step did not sort.</summary>
/// <param name="Path">Its current path.</param>
/// <param name="Reason">German reason ("Ziel existiert", "fehlende Angaben: Serie" ...).</param>
public sealed record FolderSortSkippedFile(string Path, string Reason);

/// <summary>Result of the optional sorting step after an auto-tag run (plan 14 14.3).</summary>
/// <param name="Result">The tag result with <c>NewPath</c> of every sorted file.</param>
/// <param name="Sorted">Number of files that were moved into their folder.</param>
/// <param name="AlreadySorted">Number of files that already lay in their folder.</param>
/// <param name="NotSorted">Number of successfully tagged files that were not sorted (missing data, target exists, error).</param>
/// <param name="NotSortedFiles">The files that were not sorted with their reason.</param>
/// <param name="JobId">Change log job of the sorting, if anything was sorted.</param>
public sealed record FolderSortAfterTagResult(BatchResult Result, int Sorted, int AlreadySorted, int NotSorted, IReadOnlyList<FolderSortSkippedFile> NotSortedFiles, Guid? JobId)
{
    /// <summary>German summary line ("In Ordner einsortiert: 8, schon einsortiert: 2, nicht einsortiert: 1 (batman_07.cbz: Ziel existiert)").</summary>
    public string Summary => FolderSortText.AfterTagSummary(this);
}

/// <summary>Sorts tagged files into folders by their tags where they lie (docs/plans/14-nach-tags-einsortieren.md).</summary>
public interface IFolderSortService
{
    /// <summary>
    /// Builds the preview: base folder, target folder from the folder template (existing folders with the same normalised name are
    /// reused, similar ones only suggested), status per file. Never modifies files. To apply a conflict or similar-folder choice, build
    /// the preview again with the choices in the request.
    /// </summary>
    Task<FolderSortPlan> PreviewAsync(FolderSortRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Moves exactly the selected, executable rows of the approved plan (same volume: move; otherwise copy, verify, remove), never
    /// overwrites, logs every move as <c>ChangeAction.SortIntoFolder</c> under <paramref name="jobId"/> and every created folder,
    /// then removes folders left empty at the old places (never a base, download or target folder or a share root).
    /// </summary>
    Task<FolderSortRunResult> ExecuteAsync(FolderSortPlan plan, Guid jobId, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Moves the sorted files of a job back (never overwrites) and removes the folders the job created once they are empty.</summary>
    Task<BatchResult> UndoAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>True if the change log holds sorting moves of the job that are not undone yet.</summary>
    Task<bool> HasSortMovesAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Optional step after auto-tag (and after the library step): sorts every successfully tagged file that was not filed into the
    /// library. No questions: base folder by the rule, conflicts skipped, only folders with the same name reused (never merely
    /// similar ones), files with missing data stay where they are.
    /// </summary>
    /// <param name="afterLibrary">The tag result as returned by the library step (current paths in <c>NewPath</c>), or the tag result itself.</param>
    /// <param name="context">Settings snapshot.</param>
    /// <param name="jobId">Change log job id (the id of the tag job, so one undo covers everything); null = a new id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="filedIntoLibrary">Current paths of the files the library step filed (<c>FilingAfterTagResult.FiledPaths</c>); they are skipped.</param>
    Task<FolderSortAfterTagResult> SortAfterTaggingAsync(BatchResult afterLibrary, TaggingContext context, Guid? jobId, CancellationToken cancellationToken, IReadOnlyCollection<string>? filedIntoLibrary = null);
}
