using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

/// <summary>Whether a filing target already exists.</summary>
public enum FilingConflict
{
    /// <summary>The target is free.</summary>
    None,

    /// <summary>The target exists and is the same file (same content checksum): a duplicate.</summary>
    Duplicate,

    /// <summary>The target exists and is a different file.</summary>
    Different,
}

/// <summary>What to do with a row whose target exists.</summary>
public enum FilingResolution
{
    /// <summary>Leave source and target alone (default).</summary>
    Skip,

    /// <summary>File the source under a name with the suffix " (1)", " (2)" ... next to the existing file.</summary>
    KeepBoth,

    /// <summary>Move the existing target to the trash, then file the source in its place (different files only).</summary>
    Replace,

    /// <summary>The target is the same file: move the SOURCE to the trash (duplicates only).</summary>
    TrashSource,
}

/// <summary>A warning of one preview row (<see cref="Code"/> is stable for the UI, <see cref="Message"/> is English).</summary>
/// <param name="Code">One of <see cref="FilingWarnings"/>.</param>
/// <param name="Message">English text.</param>
public sealed record FilingWarning(string Code, string Message);

/// <summary>Codes of <see cref="FilingWarning"/>.</summary>
public static class FilingWarnings
{
    /// <summary>A name component is too long for the file system.</summary>
    public const string NameTooLong = "name-too-long";

    /// <summary>Values contain characters that are not allowed in file names; they are replaced.</summary>
    public const string InvalidCharacters = "invalid-characters";

    /// <summary>The target folder lies in a read-only share.</summary>
    public const string ReadOnlyTarget = "read-only-target";

    /// <summary>No target folder is configured for the category.</summary>
    public const string NoTargetFolder = "no-target-folder";

    /// <summary>The file already is at its target.</summary>
    public const string AlreadyInPlace = "already-in-place";

    /// <summary>The Manga field of the file contradicts the category of its download folder (plan 11 11.1); the folder wins unless the user changes the library.</summary>
    public const string FieldContradictsFolder = "field-contradicts-folder";

    /// <summary>A similar folder exists in the target folder (plan 11 11.3); the user may use it instead of creating a new one.</summary>
    public const string SimilarFolder = "similar-folder";

    /// <summary>The series tag of the file cannot be written (read-only source), so it gets no format suffix (plan 15 15.5).</summary>
    public const string FormatSuffixNotWritable = "format-suffix-not-writable";

    /// <summary>The library of the file is not decided yet (general folder, no choice): the user must choose one; such rows are not moved.</summary>
    public const string LibraryUndecided = "library-undecided";
}

/// <summary>One preview row: source -> target of one file.</summary>
public sealed record FilingRow
{
    /// <summary>Absolute source path.</summary>
    public required string Source { get; init; }

    /// <summary>Series name from the tags (grouping in the preview; empty = unknown).</summary>
    public string Series { get; init; } = "";

    /// <summary>Category id (see LibraryCategories) the file is filed under.</summary>
    public string Category { get; init; } = LibraryCategories.Comic;

    /// <summary>
    /// True when no library could be determined (general folder or outside every download folder, and no choice): the user must pick
    /// one in the preview, <see cref="Category"/> is empty and the row is not moved (plan 11 11.1).
    /// </summary>
    public bool Undecided { get; init; }

    /// <summary>Where <see cref="Category"/> came from.</summary>
    public LibrarySource CategorySource { get; init; } = LibrarySource.Field;

    /// <summary>Category of the effective download folder (comic or manga), null for general folders and files outside every download folder.</summary>
    public string? FolderCategory { get; init; }

    /// <summary>Absolute target path (null if it cannot be determined, see <see cref="Error"/>).</summary>
    public string? Target { get; init; }

    /// <summary>Format found by the detection (plan 15 15.5); <see cref="FormatDetection.Empty"/> when nothing was detected.</summary>
    public FormatDetection Detected { get; init; } = FormatDetection.Empty;

    /// <summary>Choice of the user for the format suffix (default: automatic).</summary>
    public FormatChoice FormatChoice { get; init; } = new();

    /// <summary>Format that is appended to the series name (the choice, or the detection in automatic mode and when the setting is on).</summary>
    public FormatKind AppliedFormat { get; init; }

    /// <summary>True when "(Digital)" is appended (the check box, or the detection when "Digital automatisch erkennen" is on).</summary>
    public bool AppliedDigital { get; init; }

    /// <summary>
    /// The series name WITH the suffix, written to the series tag before the file is moved (null = the series tag stays as it is: no
    /// suffix, or the name already carries it).
    /// </summary>
    public string? NewSeries { get; init; }

    /// <summary>True when all required fields are present.</summary>
    public bool Ready { get; init; } = true;

    /// <summary>Required fields that are missing (ids of FilingFields).</summary>
    public IReadOnlyList<string> MissingFields { get; init; } = [];

    /// <summary>State of the target.</summary>
    public FilingConflict Conflict { get; init; }

    /// <summary>Chosen resolution when <see cref="Conflict"/> is not None.</summary>
    public FilingResolution Resolution { get; init; } = FilingResolution.Skip;

    /// <summary>Warnings.</summary>
    public IReadOnlyList<FilingWarning> Warnings { get; init; } = [];

    /// <summary>Why the row cannot be executed (English); null if it can.</summary>
    public string? Error { get; init; }

    /// <summary>True when the file already is at its target.</summary>
    public bool AlreadyInPlace { get; init; }

    /// <summary>True when the row is executed (not ready or erroneous rows start deselected).</summary>
    public bool Selected { get; init; }

    /// <summary>True when the row can be executed at all.</summary>
    public bool CanRun => Error is null && Target is not null && !AlreadyInPlace && !Undecided;
}

/// <summary>The preview of a filing run.</summary>
/// <param name="Rows">One row per input file, in input order.</param>
/// <param name="Template">The filing template that was used.</param>
/// <param name="TemplateError">Template error (shown once; every row carries it as error), null if valid.</param>
public sealed record FilingPreview(IReadOnlyList<FilingRow> Rows, string Template, string? TemplateError)
{
    /// <summary>Rows that will be executed.</summary>
    public IEnumerable<FilingRow> Selected => Rows.Where(r => r.Selected && r.CanRun);

    /// <summary>Whole folders that are taken along (plan 11 11.3); empty in the mode single files.</summary>
    public IReadOnlyList<FolderPlan> FolderPlans { get; init; } = [];

    /// <summary>Similar existing folders next to a proposed new series folder (plan 11 11.3): only suggestions, the user decides.</summary>
    public IReadOnlyList<SimilarFolderSuggestion> SimilarFolders { get; init; } = [];

    /// <summary>Folders that are executed.</summary>
    public IEnumerable<FolderPlan> SelectedFolders => FolderPlans.Where(f => f.Selected && f.CanRun && f.SelectedEntries.Any());

    /// <summary>True when anything will be executed (files or whole folders).</summary>
    public bool AnySelected => Selected.Any() || SelectedFolders.Any();
}

/// <summary>Inputs of a preview.</summary>
public sealed record FilingRequest
{
    /// <summary>Settings snapshot and formats.</summary>
    public required TaggingContext Context { get; init; }

    /// <summary>Own template for this run; null/empty = the library setting, then the rename template.</summary>
    public string? Template { get; init; }

    /// <summary>Own required fields for this run; null = the library setting.</summary>
    public IReadOnlyList<string>? RequiredFields { get; init; }

    /// <summary>Category per source path overriding the Manga field (preview switch per file or series).</summary>
    public IReadOnlyDictionary<string, string>? CategoryOverrides { get; init; }

    /// <summary>Format suffix choice per source path (plan 15 15.5); files without an entry use the detection.</summary>
    public IReadOnlyDictionary<string, FormatChoice>? FormatChoices { get; init; }

    /// <summary>
    /// Choice for files of general download folders and files outside every download folder (see <see cref="GeneralLibraryChoices"/>).
    /// Default <see cref="GeneralLibraryChoices.ByField"/> (the behaviour before plan 11); pass <see cref="GeneralLibraryChoices.Undecided"/>
    /// to make such rows undecided (mandatory choice in the preview).
    /// </summary>
    public string GeneralChoice { get; init; } = GeneralLibraryChoices.ByField;

    /// <summary>Filing mode and its options (plan 11 11.3); default: single files without series folder (the behaviour before plan 11).</summary>
    public LibraryFilingOptions Options { get; init; } = new();
}

/// <summary>Options of a filing run.</summary>
public sealed record FilingRunOptions : BatchOptions
{
    /// <summary>Remove download sub folders left empty (null = the library setting).</summary>
    public bool? RemoveEmptyFolders { get; init; }

    /// <summary>Take companion files of the series folder along (null = the library setting).</summary>
    public bool? TakeCompanionFiles { get; init; }

    /// <summary>Job id the change log entries are filed under (for the undo); null = a new id.</summary>
    public Guid? JobId { get; init; }
}

/// <summary>Result of a filing run; <see cref="BatchResult.Files"/> carries source and target (<c>NewPath</c>).</summary>
/// <param name="Batch">The per-file results.</param>
/// <param name="JobId">Id of the change log job (undo with <see cref="ILibraryFilingService.UndoAsync"/>).</param>
/// <param name="RemovedFolders">Empty folders that were removed.</param>
/// <param name="CompanionFiles">Companion files that were taken along.</param>
public sealed record FilingRunResult(BatchResult Batch, Guid JobId, IReadOnlyList<string> RemovedFolders, IReadOnlyList<string> CompanionFiles)
{
    /// <summary>One summary per whole folder that was taken along (plan 11 11.3).</summary>
    public IReadOnlyList<FolderRunSummary> Folders { get; init; } = [];

    /// <summary>Source companion files that were simple copies ("cover (1).jpg") or had the same content as the file in the library and went to the trash (plan 15, item 21).</summary>
    public IReadOnlyList<string> DuplicateCompanionFiles { get; init; } = [];
}

/// <summary>Result of the optional filing step after an auto-tag run.</summary>
/// <param name="Result">The tag result with <c>NewPath</c> of every filed file.</param>
/// <param name="Filed">Number of files that were filed.</param>
/// <param name="NotFiled">Number of successfully tagged files that were not filed (not ready, conflict, error).</param>
/// <param name="JobId">Change log job of the filing, if anything was filed.</param>
public sealed record FilingAfterTagResult(BatchResult Result, int Filed, int NotFiled, Guid? JobId)
{
    /// <summary>New paths (in the library) of the files that were filed; the sorting step after it skips them (plan 14 14.3).</summary>
    public IReadOnlyList<string> FiledPaths { get; init; } = [];
}

/// <summary>Files tagged comics (and whole folders or projects) into the library (plan 09 9.1).</summary>
public interface ILibraryFilingService
{
    /// <summary>Builds the preview: target from the filing template, readiness, conflicts, warnings. Never modifies files.</summary>
    Task<FilingPreview> PreviewAsync(IReadOnlyList<string> paths, FilingRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Executes exactly the selected, executable rows of the approved preview. Same volume: move. Other volume or network:
    /// copy, verify size and checksum, remove the source; on any error the source stays untouched.
    /// </summary>
    Task<FilingRunResult> RunAsync(FilingPreview approved, FilingRunOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Moves the files of a filing job back to their old places (never overwrites; replaced files stay in the trash).</summary>
    Task<BatchResult> UndoAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>Optional step after auto-tag: files every successfully tagged file that is ready and has no conflict.</summary>
    /// <param name="tagged">Result of the tag run.</param>
    /// <param name="context">Settings snapshot.</param>
    /// <param name="jobId">Change log job id the moves are recorded under (the id of the tag job, so one undo covers both); null = a new id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="generalChoice">Choice for files of general folders (see <see cref="GeneralLibraryChoices"/>); <see cref="GeneralLibraryChoices.Undecided"/> = such files are not filed.</param>
    Task<FilingAfterTagResult> FileAfterTaggingAsync(BatchResult tagged, TaggingContext context, Guid? jobId, CancellationToken cancellationToken, string generalChoice = GeneralLibraryChoices.ByField);

    /// <summary>All comic files below a folder (for the folder action "Serie fertig").</summary>
    Task<IReadOnlyList<string>> CollectComicFilesAsync(string folder, CancellationToken cancellationToken);
}
