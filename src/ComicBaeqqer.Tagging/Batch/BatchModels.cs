using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.Batch;

/// <summary>Batch operation kinds (spec 07 §6.14 "Mapping CLI -> web batch operations").</summary>
public enum BatchKind
{
    /// <summary>Online identification + write (-s -o).</summary>
    AutoTag,

    /// <summary>Rename / move (-r).</summary>
    Rename,

    /// <summary>Convert / export to CBZ or CB7 (-e, plan 01).</summary>
    Convert,

    /// <summary>Remove tags (-d).</summary>
    RemoveTags,

    /// <summary>Convert tag format (-c).</summary>
    CopyTags,

    /// <summary>Bulk edit with variables (IBulkEditService, plan 04; #23, #757).</summary>
    BulkEdit,

    /// <summary>Undo of a bulk edit job (plan 04).</summary>
    Undo,

    /// <summary>Apply filename metadata to files (-s -f).</summary>
    ParseFilenames,

    /// <summary>Apply the CBL transform to files.</summary>
    ApplyCbl,

    /// <summary>Apply chosen matches from the review queue (spec 09 §9).</summary>
    ApplyMatches,

    /// <summary>Replace or add the cover of several files (plan 07 7.9).</summary>
    ReplaceCovers,

    /// <summary>File into the library: move/copy to the target folder of the category (plan 09 9.1).</summary>
    MoveToLibrary,

    /// <summary>Sort files into folders by their tags where they lie (plan 14).</summary>
    SortIntoFolder,

    /// <summary>Move of a folder onto another volume (plan 15 15.6): copy, verify, remove, with progress.</summary>
    MoveFolder,

    /// <summary>Save the tags of one file from the editor or a manual choice (foreground lane, plan 15 15.3).</summary>
    SaveTags,

    /// <summary>Remove blacklisted images from archives (image cleanup, plan 07 7.10; plan 15 12).</summary>
    ImageCleanup,

    /// <summary>Remove duplicate files, keeping one file per group (duplicate finder, plan 15 12).</summary>
    RemoveDuplicates,
}

/// <summary>Overall outcome of a batch (spec 07 §6.2 "Port").</summary>
public enum BatchOutcome
{
    /// <summary>Every file Success or Skipped.</summary>
    Succeeded,

    /// <summary>At least one file with another status.</summary>
    CompletedWithErrors,

    /// <summary>The batch could not run at all (e.g. no source configured).</summary>
    Failed,

    /// <summary>Cancelled; remaining files have status Cancelled.</summary>
    Cancelled,
}

/// <summary>
/// Progress report of a batch. Sent before each file (<see cref="Completed"/> null), after each file (with its result) and
/// for intermediate events (identification log line, rate-limit wait, candidate cover). Consumers marshal to the UI with
/// InvokeAsync and must not block.
/// </summary>
public sealed record BatchProgress
{
    /// <summary>1-based index of the current file (GD-22).</summary>
    public int Index { get; init; }

    /// <summary>Total files.</summary>
    public int Total { get; init; }

    /// <summary>Current file (absolute path; UI shows the display path).</summary>
    public string? CurrentPath { get; init; }

    /// <summary>Result of the file that just finished, if this report marks a completion.</summary>
    public FileResult? Completed { get; init; }

    /// <summary>Log line (English), if any.</summary>
    public string? LogLine { get; init; }

    /// <summary>Rate-limit wait, if any (UI: "Warte auf Rate-Limit (n s)").</summary>
    public RateLimitWait? RateLimit { get; init; }

    /// <summary>Remote candidate cover URL currently compared (auto-tag panel), if any.</summary>
    public string? CandidateCoverUrl { get; init; }
}

/// <summary>Result of a batch: one <see cref="FileResult"/> per input path, in input order (KI-REQ-03).</summary>
public sealed record BatchResult
{
    /// <summary>Kind.</summary>
    public required BatchKind Kind { get; init; }

    /// <summary>Per-file results (derived types such as AutoTagFileResult for auto-tag).</summary>
    public required IReadOnlyList<FileResult> Files { get; init; }

    /// <summary>Outcome.</summary>
    public required BatchOutcome Outcome { get; init; }

    /// <summary>Start time (UTC).</summary>
    public DateTimeOffset StartedUtc { get; init; }

    /// <summary>End time (UTC).</summary>
    public DateTimeOffset FinishedUtc { get; init; }

    /// <summary>Batch level message (e.g. why it failed; attribution text).</summary>
    public string? Message { get; init; }

    /// <summary>Number of files with the given status.</summary>
    public int Count(OperationStatus status) => Files.Count(f => f.Status == status);

    /// <summary>Paths of files whose status is a retryable failure ("Fehlgeschlagene wiederholen").</summary>
    public IReadOnlyList<string> FailedPaths => [.. Files.Where(f => f.Status.IsFailure()).Select(f => f.Path)];
}

/// <summary>Common base of batch options.</summary>
public abstract record BatchOptions
{
    /// <summary>Settings snapshot + formats + dry-run.</summary>
    public required TaggingContext Context { get; init; }
}

/// <summary>
/// A batch operation (spec 07 §6.3 batch loop): processes paths in order, isolates per-file errors, checks cancellation
/// between files (and inside long files), reports progress, returns a <see cref="BatchResult"/> with one entry per path
/// (cancelled remainder = Cancelled). Never throws except ArgumentException for invalid options. Writers hold path locks.
/// A path that does not exist (e.g. a file of a project that was moved/deleted outside ComicBaeqqer) yields Skipped with
/// Detail "missing" and is not counted as a failure (plan 03 "Fehlende Dateien"). A result for a renamed/converted file carries
/// <c>NewPath</c>; the operation publishes FileEventKind.Moved/Created before reporting the result.
/// </summary>
/// <typeparam name="TOptions">Options type.</typeparam>
public interface IBatchOperation<in TOptions>
    where TOptions : BatchOptions
{
    /// <summary>Kind of the operation.</summary>
    BatchKind Kind { get; }

    /// <summary>Runs the batch.</summary>
    Task<BatchResult> RunAsync(IReadOnlyList<string> paths, TOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Auto-tag batch options.</summary>
public sealed record AutoTagBatchOptions : BatchOptions
{
    /// <summary>Per-file options (from the auto-tag start dialog).</summary>
    public AutoTagOptions AutoTag { get; init; } = new();
}

/// <summary>Rename batch options (spec 09 §10, spec 07 §6.10).</summary>
public sealed record RenameBatchOptions : BatchOptions
{
    /// <summary>Renamer options (template, padding, cleanup, move, platform, replacements).</summary>
    public FileRenamerOptions Renamer { get; init; } = new();

    /// <summary>Use the archive's natural extension (fixes .cbr containing ZIP, #820).</summary>
    public bool AutoExtension { get; init; } = true;

    /// <summary>Target directory when moving (null/"" = archive folder).</summary>
    public string? Directory { get; init; }

    /// <summary>
    /// The preview the user confirmed. When set, EXACTLY its non-error rows are executed (GD-30, GD-32); targets are
    /// re-validated and claimed atomically at execution time. When null the batch computes a fresh preview.
    /// </summary>
    public RenamePreview? ApprovedPreview { get; init; }
}

/// <summary>One rename preview row.</summary>
/// <param name="Target">Resolved target incl. unchanged/case-only/conflict/error flags.</param>
/// <param name="ReadError">Tag read error of this file (row excluded, shown red).</param>
/// <param name="Writable">False if the file cannot be renamed (shown "übersprungen (nicht beschreibbar)").</param>
public sealed record RenamePreviewItem(RenameTarget Target, string? ReadError, bool Writable)
{
    /// <summary>True if the row will be executed.</summary>
    public bool WillRename => ReadError is null && Writable && Target.Error is null && !Target.Unchanged && Target.TargetPath is not null;
}

/// <summary>Rename preview (rebuilt from scratch on every preview, GD-30).</summary>
/// <param name="Items">Rows in input order.</param>
/// <param name="TemplateError">Template error (shown once, disables OK, GD-32).</param>
public sealed record RenamePreview(IReadOnlyList<RenamePreviewItem> Items, string? TemplateError)
{
    /// <summary>The template error with its code (the UI translates it); null if valid. <see cref="TemplateError"/> is its English message.</summary>
    public ComicBaeqqer.Core.Templates.TemplateErrorInfo? TemplateErrorDetail { get; init; }
}

/// <summary>Rename batch with preview.</summary>
public interface IRenameOperation : IBatchOperation<RenameBatchOptions>
{
    /// <summary>Computes the preview (reads tags with the context's read formats, filename fallback, renamer, ResolveTarget).</summary>
    Task<RenamePreview> PreviewAsync(IReadOnlyList<string> paths, RenameBatchOptions options, CancellationToken cancellationToken);
}

/// <summary>Convert/export batch options.</summary>
public sealed record ConvertBatchOptions : BatchOptions
{
    /// <summary>Converter options.</summary>
    public ArchiveConversionOptions Conversion { get; init; } = new();
}

/// <summary>Remove-tags batch options.</summary>
public sealed record RemoveTagsBatchOptions : BatchOptions
{
    /// <summary>Formats to remove (default: the context's write formats).</summary>
    public IReadOnlyList<string>? Formats { get; init; }
}

/// <summary>Copy-tags batch options.</summary>
public sealed record CopyTagsBatchOptions : BatchOptions
{
    /// <summary>Copy options.</summary>
    public required CopyTagsOptions Copy { get; init; }
}

/// <summary>Parse-filenames batch options (offline "-s -f").</summary>
public sealed record ParseFilenamesBatchOptions : BatchOptions
{
    /// <summary>Parser options (null = settings).</summary>
    public FilenameParserOptions? Parser { get; init; }

    /// <summary>Filename overlays tags (else fills gaps).</summary>
    public bool PreferFilename { get; init; }
}

/// <summary>Apply-CBL batch options.</summary>
public sealed record ApplyCblBatchOptions : BatchOptions
{
    /// <summary>Transform switches (null = settings).</summary>
    public CblOptions? Cbl { get; init; }
}

/// <summary>Apply-matches batch options (review queue).</summary>
public sealed record ApplyMatchesBatchOptions : BatchOptions
{
    /// <summary>Path -> chosen match (paths not in the map are Skipped).</summary>
    public required IReadOnlyDictionary<string, OnlineMatchRef> Matches { get; init; }

    /// <summary>Apply options.</summary>
    public ApplyMatchOptions Apply { get; init; } = new();
}
