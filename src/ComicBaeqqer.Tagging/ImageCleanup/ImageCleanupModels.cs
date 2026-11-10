using System.Globalization;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Tagging.ImageCleanup;

/// <summary>Which list an entry belongs to.</summary>
public enum ImageListKind
{
    /// <summary>Images that do not belong to a comic (advertisements, scanner notes); removed automatically.</summary>
    Blacklist,

    /// <summary>Images that do belong to a comic; never offered again.</summary>
    Whitelist,
}

/// <summary>
/// Hashes of one image: exact byte hash (SHA-256, lower-case hex) plus the three perceptual hashes (null when the image cannot be decoded,
/// then only the exact hash can match).
/// </summary>
/// <param name="ByteHash">SHA-256 of the file bytes, lower-case hex.</param>
/// <param name="AHash">Average hash or null.</param>
/// <param name="DHash">Difference hash or null.</param>
/// <param name="PHash">Perceptual hash or null.</param>
public sealed record ImageHashSet(string ByteHash, ulong? AHash, ulong? DHash, ulong? PHash)
{
    /// <summary>True if all three perceptual hashes are present.</summary>
    public bool HasPerceptual => AHash.HasValue && DHash.HasValue && PHash.HasValue;
}

/// <summary>One entry of the blacklist or whitelist.</summary>
/// <param name="Id">Row id (unique per list).</param>
/// <param name="Kind">The list.</param>
/// <param name="Hashes">Hashes.</param>
/// <param name="Threshold">Maximum Hamming distance per perceptual hash that still counts as the same image (0 = exact copy only).</param>
/// <param name="Thumbnail">PNG thumbnail or null.</param>
/// <param name="Origin">Where the entry came from ("review", "import", "manual").</param>
/// <param name="AddedUtc">Creation time.</param>
/// <param name="Note">User note.</param>
public sealed record ImageListEntry(long Id, ImageListKind Kind, ImageHashSet Hashes, int Threshold, byte[]? Thumbnail, string Origin, DateTime AddedUtc, string Note);

/// <summary>Data of a new list entry.</summary>
/// <param name="Hashes">Hashes.</param>
/// <param name="Threshold">Distance threshold (see <see cref="ImageListEntry.Threshold"/>).</param>
/// <param name="Thumbnail">PNG thumbnail or null.</param>
/// <param name="Origin">Origin text.</param>
/// <param name="Note">User note.</param>
public sealed record NewImageListEntry(ImageHashSet Hashes, int Threshold = ImageMatcher.DefaultThreshold, byte[]? Thumbnail = null, string Origin = "manual", string Note = "");

/// <summary>Why an image was proposed for review.</summary>
[Flags]
public enum CandidateReason
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>Found in many archives.</summary>
    Frequency = 1,

    /// <summary>Unusual pixel size or aspect ratio compared to the other pages of its archive, at the start or end.</summary>
    AspectAnomaly = 2,

    /// <summary>Very small file.</summary>
    TinyFile = 4,

    /// <summary>Page type "Advertisement" in the tags.</summary>
    AdvertisementType = 8,

    /// <summary>Typical file name (zzz..., credits, scan, ad).</summary>
    FileName = 16,
}

/// <summary>State of a queue entry.</summary>
public enum ReviewState
{
    /// <summary>Waiting for a decision.</summary>
    Open,

    /// <summary>User chose "later".</summary>
    Later,
}

/// <summary>The decision about a review candidate.</summary>
public enum ReviewDecision
{
    /// <summary>Does not belong to the comic: goes to the blacklist.</summary>
    NotPartOfComic,

    /// <summary>Belongs to the comic: goes to the whitelist.</summary>
    PartOfComic,

    /// <summary>Decide later: stays in the queue (state <see cref="ReviewState.Later"/>).</summary>
    Later,
}

/// <summary>How often a candidate was seen at a position (labels F1, F2 = from the start, L1, L2 = from the end, "mid").</summary>
/// <param name="Label">Position label.</param>
/// <param name="Count">Number of archives.</param>
public sealed record ImagePosition(string Label, int Count);

/// <summary>A candidate in the review queue.</summary>
/// <param name="Id">Row id.</param>
/// <param name="Hashes">Hashes of the representative image.</param>
/// <param name="Thumbnail">PNG thumbnail or null.</param>
/// <param name="ArchiveCount">In how many archives it was found.</param>
/// <param name="Positions">Positions with counts.</param>
/// <param name="ExamplePaths">Example archives (full paths; the UI converts them to locations).</param>
/// <param name="ExamplePageIndices">Page index inside the example archive, parallel to <paramref name="ExamplePaths"/>.</param>
/// <param name="Reasons">Why it was proposed.</param>
/// <param name="State">Queue state.</param>
/// <param name="DetectedUtc">First detection.</param>
public sealed record ReviewCandidate(
    long Id,
    ImageHashSet Hashes,
    byte[]? Thumbnail,
    int ArchiveCount,
    IReadOnlyList<ImagePosition> Positions,
    IReadOnlyList<string> ExamplePaths,
    IReadOnlyList<int> ExamplePageIndices,
    CandidateReason Reasons,
    ReviewState State,
    DateTime DetectedUtc);

/// <summary>Data to put (or merge) into the review queue.</summary>
/// <param name="Hashes">Hashes.</param>
/// <param name="Thumbnail">Thumbnail.</param>
/// <param name="ArchiveCount">Archives in which it was found.</param>
/// <param name="Positions">Positions.</param>
/// <param name="ExamplePaths">Example archives.</param>
/// <param name="ExamplePageIndices">Page indices parallel to the example paths.</param>
/// <param name="Reasons">Reasons.</param>
public sealed record NewReviewCandidate(
    ImageHashSet Hashes,
    byte[]? Thumbnail,
    int ArchiveCount,
    IReadOnlyList<ImagePosition> Positions,
    IReadOnlyList<string> ExamplePaths,
    IReadOnlyList<int> ExamplePageIndices,
    CandidateReason Reasons);

/// <summary>Fingerprint of one page of an archive (cached per archive version).</summary>
/// <param name="Index">Archive page index (natural order).</param>
/// <param name="EntryName">Entry name inside the archive.</param>
/// <param name="SizeBytes">Size of the image bytes.</param>
/// <param name="Width">Pixel width (0 when not decodable).</param>
/// <param name="Height">Pixel height (0 when not decodable).</param>
/// <param name="Hashes">Hashes.</param>
public sealed record PageFingerprint(int Index, string EntryName, long SizeBytes, int Width, int Height, ImageHashSet Hashes)
{
    /// <summary>Width / height (0 when unknown).</summary>
    public double AspectRatio => Height > 0 ? (double)Width / Height : 0;
}

/// <summary>Options of the candidate detection.</summary>
public sealed record DetectionOptions
{
    /// <summary>A recurring image becomes a candidate when it occurs in at least this many archives (default 3).</summary>
    public int MinArchives { get; init; } = 3;

    /// <summary>Maximum Hamming distance (per perceptual hash) for two images to count as the same (0..3, default 2).</summary>
    public int ClusterDistance { get; init; } = 2;

    /// <summary>Files up to this size count as "very small" (default 8 KiB).</summary>
    public long TinyFileBytes { get; init; } = 8 * 1024;

    /// <summary>A first/last page whose aspect ratio differs from the archive median by more than this factor is unusual (default 0.35 = 35 %).</summary>
    public double AspectTolerance { get; init; } = 0.35;

    /// <summary>Also propose single images that are only unusual (small, odd shape, advertisement type, file name) and not frequent.</summary>
    public bool IncludeAnomalies { get; init; } = true;

    /// <summary>Degree of parallelism of the hashing (default 2; the work is CPU heavy).</summary>
    public int MaxParallelism { get; init; } = 2;
}

/// <summary>Progress of a job.</summary>
/// <param name="Done">Archives finished.</param>
/// <param name="Total">Archives in the job.</param>
/// <param name="CurrentPath">Archive being processed.</param>
/// <param name="Last">Result of the archive that just finished (set on the report after each archive of a cleanup run), null otherwise.</param>
public sealed record CleanupProgress(int Done, int Total, string CurrentPath, CleanupFileResult? Last = null);

/// <summary>Outcome of the detection.</summary>
/// <param name="FilesScanned">Archives fingerprinted successfully.</param>
/// <param name="FilesFailed">Per-file failures (never aborts the job).</param>
/// <param name="CandidatesAdded">New or merged queue entries.</param>
/// <param name="SkippedAsRated">Candidate groups skipped because the lists already rate them.</param>
/// <param name="Cancelled">True if the job was cancelled.</param>
public sealed record DetectionResult(int FilesScanned, IReadOnlyList<FileResult> FilesFailed, int CandidatesAdded, int SkippedAsRated, bool Cancelled);

/// <summary>Options of the automatic removal.</summary>
public sealed record CleanupOptions
{
    /// <summary>Remove automatically (default true). False: matches are only reported as <see cref="CleanupOutcome.Marked"/>.</summary>
    public bool AutoRemove { get; init; } = true;

    /// <summary>Plan and report only, change nothing.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Keep at least this many pages (default 3); other files go to the check list. The setting
    /// <c>History.MinPagesAfterPageEdit</c> of the page operations is a second, independent lower bound (the larger value wins).
    /// </summary>
    public int MinimumPages { get; init; } = 3;

    /// <summary>The user agreed to convert CBR files to CBZ first (default false: such files are only reported).</summary>
    public bool AllowConversion { get; init; }

    /// <summary>Degree of parallelism of fingerprinting (reserved; files are processed one after another, default 2).</summary>
    public int MaxParallelism { get; init; } = 2;
}

/// <summary>Result category of one file in a cleanup run.</summary>
public enum CleanupOutcome
{
    /// <summary>No blacklisted page.</summary>
    NoMatch,

    /// <summary>Pages were removed.</summary>
    Removed,

    /// <summary>Dry run: pages would be removed.</summary>
    WouldRemove,

    /// <summary>Matches found but auto removal is off: offered for approval.</summary>
    Marked,

    /// <summary>The front cover would be affected: nothing changed, file goes to the check list.</summary>
    CoverProtected,

    /// <summary>Fewer than the minimum pages would remain: nothing changed, file goes to the check list.</summary>
    TooFewPages,

    /// <summary>A CBR (or other not directly writable file) needs the conversion question first.</summary>
    NeedsConversion,

    /// <summary>The file is write protected or the share is read-only.</summary>
    ReadOnly,

    /// <summary>An error occurred (other files continue).</summary>
    Failed,

    /// <summary>Cancelled before this file was processed.</summary>
    Cancelled,
}

/// <summary>A matching page of a file.</summary>
/// <param name="Index">Archive page index.</param>
/// <param name="EntryName">Entry name.</param>
/// <param name="ListEntryId">Blacklist entry that matched.</param>
public sealed record CleanupMatch(int Index, string EntryName, long ListEntryId);

/// <summary>Result of one file.</summary>
/// <param name="Path">Archive path.</param>
/// <param name="Outcome">Category.</param>
/// <param name="Matches">Matching pages (also set for protected/marked/dry-run).</param>
/// <param name="Message">English detail text naming the file.</param>
/// <param name="FileResult">Result of the page operation when one was executed.</param>
public sealed record CleanupFileResult(string Path, CleanupOutcome Outcome, IReadOnlyList<CleanupMatch> Matches, string Message, FileResult? FileResult = null);

/// <summary>Result of a cleanup run.</summary>
/// <param name="JobId">Job id written to the change log entries.</param>
/// <param name="Files">One result per file in input order.</param>
/// <param name="Cancelled">True if cancelled.</param>
public sealed record CleanupResult(Guid JobId, IReadOnlyList<CleanupFileResult> Files, bool Cancelled)
{
    /// <summary>Number of removed (or, in a dry run, removable) pages.</summary>
    public int PageCount => Files.Where(f => f.Outcome is CleanupOutcome.Removed or CleanupOutcome.WouldRemove).Sum(f => f.Matches.Count);

    /// <summary>Files in the given category.</summary>
    public int Count(CleanupOutcome outcome) => Files.Count(f => f.Outcome == outcome);

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Files.Count} files, {PageCount} pages");
}
