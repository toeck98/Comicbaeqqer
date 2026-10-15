using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>Raw outcome of the classic identifier (Python <c>IssueIdentifier.Result</c>, spec 06 §2).</summary>
public enum IdentificationOutcome
{
    /// <summary>Exactly one candidate with distance &lt; 16.</summary>
    SingleGoodMatch,

    /// <summary>No candidate.</summary>
    NoMatches,

    /// <summary>Exactly one candidate, distance ≥ 16.</summary>
    SingleBadCoverScore,

    /// <summary>Several candidates, best distance ≥ 16.</summary>
    MultipleBadCoverScores,

    /// <summary>Several candidates with good scores.</summary>
    MultipleGoodMatches,

    /// <summary>Identification could not run (not a comic, not enough info, fetch/rate-limit error). See <see cref="IdentificationResult.Status"/>.</summary>
    Failed,
}

/// <summary>Match status of an auto-tag result (Python <c>MatchStatus</c>).</summary>
public enum MatchStatus
{
    /// <summary>good_match.</summary>
    GoodMatch,

    /// <summary>no_match.</summary>
    NoMatch,

    /// <summary>multiple_match.</summary>
    MultipleMatch,

    /// <summary>low_confidence_match (also for a SAVED single low-confidence match, ID-B15 fix).</summary>
    LowConfidenceMatch,
}

/// <summary>Search scope of identification (docs/plans/05-autotag-volume-id.md "Suchbereich").</summary>
public enum IdentificationScope
{
    /// <summary>Series search by name/year/publisher (classic, spec 06 §3).</summary>
    Auto,

    /// <summary>Only the given Comic Vine volumes (<see cref="IdentifierOptions.VolumeIds"/>), no series search.</summary>
    FixedVolumes,

    /// <summary>Per file the volume id found in its tags (IMetadataSource.FindSeriesId); files without id fall back to Auto.</summary>
    FromExistingTags,
}

/// <summary>Identifier options (Python <c>IssueIdentifierOptions</c>, spec 06 §3.1 + plan 05). Built from AppSettings + job options.</summary>
public sealed record IdentifierOptions
{
    /// <summary>Metadata source id.</summary>
    public string SourceId { get; init; } = "comicvine";

    /// <summary>Passed to the series search (default 90).</summary>
    public int SeriesMatchSearchThreshold { get; init; } = 90;

    /// <summary>Threshold for filtering series by name (default 91).</summary>
    public int SeriesMatchIdentifyThreshold { get; init; } = 91;

    /// <summary>Apply the publisher exclusion filter.</summary>
    public bool UsePublisherFilter { get; init; }

    /// <summary>Excluded publishers (trimmed, compared case-folded).</summary>
    public IReadOnlyList<string> PublisherFilter { get; init; } = [];

    /// <summary>Preferred/required publisher (#603), null = none.</summary>
    public string? PreferredPublisher { get; init; }

    /// <summary>Border crop percentage for the cropped cover variant (default 10).</summary>
    public int BorderCropPercent { get; init; } = 10;

    /// <summary>TPB detection filter.</summary>
    public bool TpbDetection { get; init; }

    /// <summary>Year tolerance ± (default 1, #638).</summary>
    public int YearTolerance { get; init; } = 1;

    /// <summary>Bypass the online cache.</summary>
    public bool RefreshCache { get; init; }

    /// <summary>Search scope (plan 05).</summary>
    public IdentificationScope Scope { get; init; } = IdentificationScope.Auto;

    /// <summary>Volume (series) ids for <see cref="IdentificationScope.FixedVolumes"/>: plain source ids without "4050-" prefix (several: one API request with "volume:id1|id2").</summary>
    public IReadOnlyList<string> VolumeIds { get; init; } = [];

    /// <summary>Volume path: confirm a unique number match by cover comparison (mismatch -> LowConfidence). Default true ("Nummer genügt" = false).</summary>
    public bool RequireCoverConfirmation { get; init; } = true;

    /// <summary>Volume path without issue number: compare the cover with ALL issues of the volume (slow; default false -> NoMatch "keine Heftnummer").</summary>
    public bool CompareAllCoversWhenNoNumber { get; init; }

    /// <summary>Distance ≥ this = bad cover score (16).</summary>
    public int MinScoreThreshold { get; init; } = 16;

    /// <summary>Round-2 results kept only if distance &lt; this (12).</summary>
    public int MinAlternateScoreThreshold { get; init; } = 12;

    /// <summary>Results with distance &gt; best + this are pared (4).</summary>
    public int MinScoreDistance { get; init; } = 4;

    /// <summary>A distance ≤ this stops further comparisons for an issue (8).</summary>
    public int StrongScoreThreshold { get; init; } = 8;

    /// <summary>Builds the options from settings.</summary>
    public static IdentifierOptions FromSettings(AppSettings settings) => new()
    {
        SourceId = settings.Sources.Source,
        SeriesMatchSearchThreshold = settings.IssueIdentifier.SeriesMatchSearchThreshold,
        SeriesMatchIdentifyThreshold = settings.IssueIdentifier.SeriesMatchIdentifyThreshold,
        UsePublisherFilter = settings.AutoTag.UsePublisherFilter,
        PublisherFilter = [.. settings.AutoTag.PublisherFilter],
        BorderCropPercent = settings.IssueIdentifier.BorderCropPercent,
        TpbDetection = settings.IssueIdentifier.TpbDetection,
        YearTolerance = settings.IssueIdentifier.YearTolerance,
        RequireCoverConfirmation = settings.AutoTag.RequireCoverConfirmation,
        CompareAllCoversWhenNoNumber = settings.AutoTag.CompareAllCoversWhenNoNumber,
    };
}

/// <summary>
/// Search hints that only influence identification and are NEVER written (GD-26, SRC-01, SRC-03): series override,
/// assumed issue "1", year suppression, leading-number stripping (applied once, only to filename-derived series, GD-25).
/// </summary>
public sealed record IdentificationHints
{
    /// <summary>Series search override from the auto-tag dialog (trimmed; empty = none, GD-21).</summary>
    public string? SeriesOverride { get; init; }

    /// <summary>Use the year in the search (Auto_Tag.use_year_when_identifying).</summary>
    public bool UseYear { get; init; } = true;

    /// <summary>Empty issue number -> "1" (else the volume as text, spec 09 §7 step 7).</summary>
    public bool AssumeIssueOne { get; init; }

    /// <summary>Strip leading "[\d.]+" from a filename-derived series, then trim; keep the original if the result is empty (vectors gui-dialogs-leading-numbers.json "recommended").</summary>
    public bool IgnoreLeadingNumbers { get; init; }

    /// <summary>True if the series came from the file name (only then <see cref="IgnoreLeadingNumbers"/> applies).</summary>
    public bool SeriesFromFilename { get; init; }
}

/// <summary>Identification progress (spec 06 §3.14).</summary>
/// <param name="Current">Current step.</param>
/// <param name="Total">Total steps.</param>
/// <param name="CandidateCoverUrl">URL of the remote cover being compared (UI shows it via the image endpoint), null if none.</param>
/// <param name="LogLine">Log text (the "-----> Series #1 ..." lines of spec 06 §3.4/§3.13), null if none.</param>
public sealed record IdentifyProgress(int Current, int Total, string? CandidateCoverUrl, string? LogLine);

/// <summary>Result of <see cref="IIssueIdentifier.IdentifyAsync"/>.</summary>
public sealed record IdentificationResult
{
    /// <summary>Raw outcome.</summary>
    public required IdentificationOutcome Outcome { get; init; }

    /// <summary>Mapped per-file status (spec 06 §4.2 table, KI-REQ-04): Success (single good), LowConfidence, MultipleMatches, NoMatch, FetchFailed, RateLimited, ReadFailed.</summary>
    public required OperationStatus Status { get; init; }

    /// <summary>Final candidates (best first; for MultipleGoodMatches the full list, spec 06 §3.4 step 10).</summary>
    public IReadOnlyList<IssueResult> Candidates { get; init; } = [];

    /// <summary>Reason for failures / informative message (English).</summary>
    public string? Message { get; init; }

    /// <summary>Log lines of the run (for the job log).</summary>
    public IReadOnlyList<string> Log { get; init; } = [];

    /// <summary>Structured detail for the UI (volume path: issue/volume that was not found, no issue number, ...), null if none.</summary>
    public IdentificationDetail? Detail { get; init; }
}

/// <summary>A volume (series) mentioned by an <see cref="IdentificationDetail"/>.</summary>
/// <param name="Id">Plain source id (no "4050-" prefix).</param>
/// <param name="Name">Series name, null if the volume does not exist.</param>
/// <param name="StartYear">Start year, if known.</param>
/// <param name="IssueCount">Number of issues in the volume, if known.</param>
public sealed record IdentifiedVolume(string Id, string? Name, int? StartYear, int? IssueCount);

/// <summary>
/// Machine readable reason of a volume-path result so the UI can build a localised message (plan 05).
/// Codes: "issue-not-in-volume", "volume-not-found", "no-issue-number", "not-enough-info", "no-volume".
/// </summary>
/// <param name="Code">Reason code.</param>
/// <param name="IssueNumber">Normalised issue number that was searched, if any.</param>
/// <param name="Volumes">Volumes involved.</param>
/// <param name="Reloaded">True if the issue list was reloaded fresh once (#846).</param>
public sealed record IdentificationDetail(string Code, string? IssueNumber, IReadOnlyList<IdentifiedVolume> Volumes, bool Reloaded);

/// <summary>
/// Classic auto-identification (Python <c>IssueIdentifier.identify</c>, docs/spec/06-identification.md §3): search keys
/// from a COPY of the metadata + hints, series search + filter, candidate issues, cover hash matching in two rounds, TPB
/// filter, decision. Fixes: per-candidate error isolation (SRC-27), network/rate-limit errors are FetchFailed/RateLimited not
/// "no match" (#692), corrupt cover pages skipped (PR #855), cancellation via token never swallowed (ID-B3), cover index
/// handled correctly, extra pages without page list (ID-B11). Vectors: identify-decision.json, identify-search-keys.json,
/// identify-filter-series.json, identify-cover-match-score.json, identify-crop-border.json, identify-tpb.json.
/// Thread-safe singleton (no per-run state in fields, ID-B6). Module tagging-identify.
/// </summary>
public interface IIssueIdentifier
{
    /// <summary>
    /// Identifies one comic. Never mutates <paramref name="localMetadata"/>. Dispatches on <see cref="IdentifierOptions.Scope"/>:
    /// Auto = classic path; FixedVolumes/FromExistingTags = <see cref="IdentifyInVolumesAsync"/> (fallback Auto when no id).
    /// </summary>
    Task<IdentificationResult> IdentifyAsync(
        IComicArchive archive,
        GenericMetadata localMetadata,
        IdentificationHints hints,
        IdentifierOptions options,
        IProgress<IdentifyProgress>? progress,
        IProgress<RateLimitWait>? rateLimitProgress,
        CancellationToken cancellationToken);

    /// <summary>
    /// Volume-restricted identification (docs/plans/05-autotag-volume-id.md "Zuordnung der Hefte innerhalb des Volumes"):
    /// issue number from tags/filename (+ hints), normalised IssueString lookup in the issue list of the volumes (one request
    /// for several volumes), cover confirmation with the same scoring/thresholds/statuses as the classic path, one fresh reload
    /// of the issue list when the number is missing from the cache (#846), clear NoMatch message
    /// ("Heft #13 nicht in X-Men (1991) (4050-4605, 280 Hefte)").
    /// </summary>
    Task<IdentificationResult> IdentifyInVolumesAsync(
        IComicArchive archive,
        GenericMetadata localMetadata,
        IReadOnlyList<string> volumeIds,
        IdentificationHints hints,
        IdentifierOptions options,
        IProgress<IdentifyProgress>? progress,
        IProgress<RateLimitWait>? rateLimitProgress,
        CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IIssueIdentifier"/> (module tagging-identify).</summary>
public sealed partial class IssueIdentifier : IIssueIdentifier
{
    private readonly ILogger<IssueIdentifier> _logger;

    /// <summary>Creates the identifier.</summary>
    public IssueIdentifier(IMetadataSourceRegistry sources, IImageCache images, IImageHasher hasher, ILogger<IssueIdentifier> logger)
    {
        Sources = sources;
        Images = images;
        Hasher = hasher;
        _logger = logger;
    }

    /// <summary>Metadata sources.</summary>
    public IMetadataSourceRegistry Sources { get; }

    /// <summary>Remote cover cache.</summary>
    public IImageCache Images { get; }

    /// <summary>Hasher.</summary>
    public IImageHasher Hasher { get; }

    /// <summary>Pure mapping of spec 06 §4.2 (outcome + save_on_low_confidence -> status/match status).</summary>
    public static (OperationStatus Status, MatchStatus MatchStatus) MapOutcome(IdentificationOutcome outcome, bool saveOnLowConfidence) => outcome switch
    {
        IdentificationOutcome.SingleGoodMatch => (OperationStatus.Success, MatchStatus.GoodMatch),
        IdentificationOutcome.NoMatches => (OperationStatus.NoMatch, MatchStatus.NoMatch),

        // ID-B15: a saved single low-confidence match keeps the LowConfidenceMatch match status.
        IdentificationOutcome.SingleBadCoverScore => saveOnLowConfidence
            ? (OperationStatus.Success, MatchStatus.LowConfidenceMatch)
            : (OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch),
        IdentificationOutcome.MultipleBadCoverScores => (OperationStatus.LowConfidence, MatchStatus.LowConfidenceMatch),
        IdentificationOutcome.MultipleGoodMatches => (OperationStatus.MultipleMatches, MatchStatus.MultipleMatch),
        IdentificationOutcome.Failed => (OperationStatus.FetchFailed, MatchStatus.GoodMatch),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };
}
