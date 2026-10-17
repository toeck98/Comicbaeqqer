using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>
/// Per-call context: an immutable settings snapshot plus the selected read/write formats (KI-REQ-12: jobs keep their
/// snapshot; settings changes apply to new operations only).
/// </summary>
public sealed record TaggingContext
{
    /// <summary>Settings snapshot (never mutated by services).</summary>
    public required AppSettings Settings { get; init; }

    /// <summary>Formats to read, in overlay order (later wins).</summary>
    public IReadOnlyList<string> ReadFormats { get; init; } = ["cr"];

    /// <summary>Formats to write.</summary>
    public IReadOnlyList<string> WriteFormats { get; init; } = ["cr"];

    /// <summary>Do not modify any file; return what would happen.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// The user confirmed replacing an archive comment that is not ComicBookInfo when writing "cbl" (plan 09 9.3). False: such
    /// files end as Skipped with Detail "foreign-comment" and the comment stays untouched.
    /// </summary>
    public bool OverwriteForeignComment { get; init; }

    /// <summary>
    /// The user confirmed converting files that cannot be written in place (RAR/CBR) to
    /// <c>Settings.Archives.ConversionTargetFormat</c> before writing (plan 01). False: such files end as Unsupported with
    /// Detail "needs-conversion".
    /// </summary>
    public bool AllowConversion { get; init; }

    /// <summary>
    /// Target format chosen in the "Datei konvertieren?" dialog; null = <c>Settings.Archives.ConversionTargetFormat</c> (default CBZ).
    /// Only used when <see cref="AllowConversion"/> is true.
    /// </summary>
    public ConversionTargetFormat? ConversionTarget { get; init; }

    /// <summary>
    /// "Original nach erfolgreicher Konvertierung löschen" as chosen in the dialog; null = <c>Settings.Archives.DeleteOriginalAfterConversion</c>.
    /// Only used when <see cref="AllowConversion"/> is true. Without deletion the converted file is a NEW file next to the original
    /// (FileEventKind.Created); with deletion FileEventKind.Moved(old, new) is published so projects/index follow the file.
    /// </summary>
    public bool? DeleteOriginalAfterConversion { get; init; }

    /// <summary>Effective conversion target (dialog choice or settings).</summary>
    public ConversionTargetFormat EffectiveConversionTarget => ConversionTarget ?? Settings.Archives.ConversionTargetFormat;

    /// <summary>Effective "delete original" flag (dialog choice or settings).</summary>
    public bool EffectiveDeleteOriginalAfterConversion => DeleteOriginalAfterConversion ?? Settings.Archives.DeleteOriginalAfterConversion;

    /// <summary>Creates a context with the formats stored in the settings (Ui.ReadTags / Ui.WriteTags).</summary>
    public static TaggingContext FromSettings(AppSettings settings) => new()
    {
        Settings = settings,
        ReadFormats = [.. settings.Ui.ReadTags],
        WriteFormats = [.. settings.Ui.WriteTags],
    };
}

/// <summary>Options of <see cref="ITaggingService.ReadLocalMetadataAsync"/> (spec 07 §6.5 create_local_metadata).</summary>
public sealed record ReadMetadataOptions
{
    /// <summary>Merge filename data: Never, WhenNoTags (GUI default: only when the file has no tags) or Always (CLI -f).</summary>
    public FilenameUse UseFilename { get; init; } = FilenameUse.WhenNoTags;

    /// <summary>Filename overlays tags (else only fills gaps).</summary>
    public bool PreferFilename { get; init; }

    /// <summary>Split words before parsing (per job).</summary>
    public bool SplitWords { get; init; }

    /// <summary>Explicit edits applied last (KI-REQ-01), null = none.</summary>
    public MetadataPatch? UserEdits { get; init; }
}

/// <summary>When to merge filename metadata.</summary>
public enum FilenameUse
{
    /// <summary>Never.</summary>
    Never,

    /// <summary>Only when no format could be read / all are empty.</summary>
    WhenNoTags,

    /// <summary>Always (fills missing fields, or overlays with PreferFilename).</summary>
    Always,
}

/// <summary>Result of reading the local metadata of one file.</summary>
public sealed record LocalMetadataResult
{
    /// <summary>Path.</summary>
    public required string Path { get; init; }

    /// <summary>Merged metadata (new instance; default page list applied).</summary>
    public required GenericMetadata Metadata { get; init; }

    /// <summary>Success, or ReadFailed (archive unreadable / not a comic) with <see cref="Message"/>.</summary>
    public OperationStatus Status { get; init; } = OperationStatus.Success;

    /// <summary>Failure reason.</summary>
    public string? Message { get; init; }

    /// <summary>Formats that contributed (non-empty).</summary>
    public IReadOnlyList<string> FormatsRead { get; init; } = [];

    /// <summary>Formats whose entry exists but could not be parsed -> writing must be confirmed (SRC-14).</summary>
    public IReadOnlyDictionary<string, string> FormatErrors { get; init; } = new Dictionary<string, string>();

    /// <summary>True if filename data was merged.</summary>
    public bool UsedFilename { get; init; }

    /// <summary>True if the file has an entry of any read format (independent of emptiness, B-09).</summary>
    public bool HasTags { get; init; }

    /// <summary>Read warnings (per-field problems).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Reference to an online issue to apply.</summary>
/// <param name="SourceId">Metadata source id.</param>
/// <param name="IssueId">Issue id (preferred).</param>
/// <param name="SeriesId">Series id (with <paramref name="IssueNumber"/> when no issue id is known).</param>
/// <param name="IssueNumber">Issue number.</param>
public sealed record OnlineMatchRef(string SourceId, string? IssueId, string? SeriesId = null, string? IssueNumber = null);

/// <summary>Options when applying an online match (spec 06 §5.1 prepare_metadata + KI-REQ-01).</summary>
public sealed record ApplyMatchOptions
{
    /// <summary>Clear existing metadata for this step only (Auto_Tag.clear_tags), null = settings value.</summary>
    public bool? ClearExisting { get; init; }

    /// <summary>Auto imprint, null = settings value.</summary>
    public bool? AutoImprint { get; init; }

    /// <summary>Explicit user edits applied after the online data (always win).</summary>
    public MetadataPatch? UserEdits { get; init; }

    /// <summary>
    /// Series name template (plan 09 section 9.2, "append text" short form or full template with {series}); null = settings value,
    /// empty = leave the name unchanged.
    /// </summary>
    public string? SeriesNameTemplate { get; init; }

    /// <summary>Rate-limit wait reports.</summary>
    public IProgress<RateLimitWait>? RateLimitProgress { get; init; }

    /// <summary>Bypass the cache.</summary>
    public bool RefreshCache { get; init; }
}

/// <summary>Result of merging online data into metadata (editor path, no write).</summary>
/// <param name="Status">Success, FetchFailed or RateLimited.</param>
/// <param name="Metadata">Merged metadata (null when the fetch failed – nothing changes, SRC-02).</param>
/// <param name="Message">Failure reason.</param>
/// <param name="AttributionHtml">Source attribution to display.</param>
public sealed record OnlineMergeResult(OperationStatus Status, GenericMetadata? Metadata, string? Message, string? AttributionHtml);

/// <summary>Per-file auto-tag options (spec 09 §6.2 AutoTagSettings + spec 07 §6.14 "-s -o" options).</summary>
public sealed record AutoTagOptions
{
    /// <summary>Write single low-confidence matches.</summary>
    public bool SaveOnLowConfidence { get; init; }

    /// <summary>Search hints (series override, use year, assume issue 1, ignore leading numbers).</summary>
    public IdentificationHints Hints { get; init; } = new();

    /// <summary>Series match identify threshold override (dialog spin box), null = settings.</summary>
    public int? SeriesMatchIdentifyThreshold { get; init; }

    /// <summary>Clear existing tags when applying (honoured, GD-20).</summary>
    public bool ClearExistingTags { get; init; }

    /// <summary>Auto imprint.</summary>
    public bool AutoImprint { get; init; }

    /// <summary>Split words in file names.</summary>
    public bool SplitWords { get; init; }

    /// <summary>Filename usage for the local metadata.</summary>
    public FilenameUse UseFilename { get; init; } = FilenameUse.WhenNoTags;

    /// <summary>Filename overlays tags.</summary>
    public bool PreferFilename { get; init; }

    /// <summary>Fixed issue id for every file ("--id"), null = identify.</summary>
    public string? IssueId { get; init; }

    /// <summary>Re-use an issue id stored in the file (Notes "[Issue ID n]" / Web link, #233) instead of searching.</summary>
    public bool UseStoredIssueId { get; init; } = true;

    /// <summary>Try quick-tag first.</summary>
    public bool UseQuickTag { get; init; }

    /// <summary>Skip files that already have tags in a write format.</summary>
    public bool SkipExistingTags { get; init; }

    /// <summary>Explicit edits applied last.</summary>
    public MetadataPatch? UserEdits { get; init; }

    /// <summary>Bypass the online cache.</summary>
    public bool RefreshCache { get; init; }

    /// <summary>Search scope (plan 05): Auto, FixedVolumes or FromExistingTags.</summary>
    public IdentificationScope Scope { get; init; } = IdentificationScope.Auto;

    /// <summary>
    /// Volume ids for <see cref="IdentificationScope.FixedVolumes"/> (all files): plain source ids without the "4050-" prefix
    /// (<c>ComicVineId.Id</c> from ComicVineIdParser.ParseList), as passed to IMetadataSource.FetchIssuesBySeriesAndNumberAsync.
    /// </summary>
    public IReadOnlyList<string> VolumeIds { get; init; } = [];

    /// <summary>
    /// Per-folder volume ids (key = <c>FileLocation.ToString()</c> of the folder, "Root:/rel", compared like FileLocation.Comparer;
    /// values = plain ids as in <see cref="VolumeIds"/>) overriding <see cref="VolumeIds"/> (projects with several series). Files in
    /// folders without an entry use <see cref="VolumeIds"/> or, when that is empty, Auto (plan 05).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FolderVolumeIds { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Series name template override (plan 09 section 9.2); null = settings value, empty = unchanged name.</summary>
    public string? SeriesNameTemplate { get; init; }

    /// <summary>
    /// Remembered per-folder series name templates (key = <c>FileLocation.ToString()</c> of the folder like <see cref="FolderVolumeIds"/>),
    /// overriding <see cref="SeriesNameTemplate"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> FolderSeriesNameTemplates { get; init; } = new Dictionary<string, string>();

    /// <summary>Further templates (e.g. remembered from earlier runs) whose addition is stripped from series names before searching.</summary>
    public IReadOnlyList<string> SeriesNameStripTemplates { get; init; } = [];

    /// <summary>Confirm number matches by cover (default from settings).</summary>
    public bool RequireCoverConfirmation { get; init; } = true;

    /// <summary>Compare all covers of the volume when no issue number can be determined.</summary>
    public bool CompareAllCoversWhenNoNumber { get; init; }
}

/// <summary>
/// Per-file auto-tag result: status per KI-REQ-04 (Success only after a verified write) plus the candidates for the review
/// dialog (spec 09 §9). The archive path is kept in the result (never looked up via the UI selection, GD-13/GM-19).
/// </summary>
public sealed record AutoTagFileResult(string Path, OperationStatus Status, string? Message = null) : FileResult(Path, Status, Message)
{
    /// <summary>Match status.</summary>
    public MatchStatus? MatchStatus { get; init; }

    /// <summary>Candidates (for LowConfidence / MultipleMatches review).</summary>
    public IReadOnlyList<IssueResult> Candidates { get; init; } = [];

    /// <summary>Quick-tag candidates when quick-tag needs a selection.</summary>
    public IReadOnlyList<QuickTagCandidate> QuickTagCandidates { get; init; } = [];

    /// <summary>Applied source id.</summary>
    public string? SourceId { get; init; }

    /// <summary>Applied issue id.</summary>
    public string? IssueId { get; init; }

    /// <summary>Formats written.</summary>
    public IReadOnlyList<string> FormatsWritten { get; init; } = [];

    /// <summary>Series name template in effect for this file (plan 09 section 9.2), so a later review applies the same addition; null = none.</summary>
    public string? SeriesNameTemplate { get; init; }

    /// <summary>Per-file log lines (identification output).</summary>
    public IReadOnlyList<string> Log { get; init; } = [];
}

/// <summary>Per-file auto-tag progress (identification steps + rate-limit waits).</summary>
/// <param name="Identify">Identifier progress, if any.</param>
/// <param name="RateLimit">Rate-limit wait, if any.</param>
/// <param name="LogLine">Log line, if any.</param>
public sealed record AutoTagFileProgress(IdentifyProgress? Identify, RateLimitWait? RateLimit, string? LogLine);

/// <summary>Options of <see cref="ITaggingService.CopyTagsAsync"/> (spec 07 §6.8, spec 08 §1.15).</summary>
public sealed record CopyTagsOptions
{
    /// <summary>Source formats (overlay order, tag merge settings).</summary>
    public required IReadOnlyList<string> SourceFormats { get; init; }

    /// <summary>Destination formats (sources are removed from this list – on a COPY, GM-06).</summary>
    public required IReadOnlyList<string> DestinationFormats { get; init; }

    /// <summary>Skip destinations that already exist (status Skipped, detail "existing-tags").</summary>
    public bool SkipExisting { get; init; }

    /// <summary>Apply the CBL transform (Metadata_Options.apply_transform_on_bulk_operation).</summary>
    public bool ApplyCblTransform { get; init; }
}
