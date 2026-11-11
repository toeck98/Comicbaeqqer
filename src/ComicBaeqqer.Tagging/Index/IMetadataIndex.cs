using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;

namespace ComicBaeqqer.Tagging.Index;

/// <summary>
/// One metadata index row (docs/plans/02-dateiexplorer.md "Metadaten-Index"; plan 03/05 additionally need the Comic Vine ids).
/// Valid while <see cref="Version"/> matches the file.
/// </summary>
public sealed record IndexEntry
{
    /// <summary>Root-relative location (key together with the version).</summary>
    public required FileLocation Location { get; init; }

    /// <summary>Size + mtime the row was computed for.</summary>
    public required FileVersion Version { get; init; }

    /// <summary>Content format.</summary>
    public ArchiveFormat Format { get; init; }

    /// <summary>Extension does not match the content (#820).</summary>
    public bool ExtensionMismatch { get; init; }

    /// <summary>Any metadata format present.</summary>
    public bool HasTags { get; init; }

    /// <summary>
    /// Kinds of tag blocks present as bit flags (<see cref="IndexTagKinds"/>); 0 = unknown (rows indexed before plan 09 or
    /// a format that is not classified). Stored in the same column as <see cref="HasTags"/> (any non-zero value = has tags).
    /// </summary>
    public int TagKinds { get; init; }

    /// <summary>Series.</summary>
    public string? Series { get; init; }

    /// <summary>Issue number (as stored).</summary>
    public string? Issue { get; init; }

    /// <summary>Year.</summary>
    public int? Year { get; init; }

    /// <summary>Publisher.</summary>
    public string? Publisher { get; init; }

    /// <summary>Volume.</summary>
    public int? Volume { get; init; }

    /// <summary>Title.</summary>
    public string? Title { get; init; }

    /// <summary>Page count.</summary>
    public int? PageCount { get; init; }

    /// <summary>Hash of the cover image (thumbnail cache key / duplicate hints).</summary>
    public string? CoverHash { get; init; }

    /// <summary>Comic Vine issue id found in the tags (CBL import, plan 03).</summary>
    public string? SourceIssueId { get; init; }

    /// <summary>Comic Vine series/volume id found in the tags (plan 05).</summary>
    public string? SourceSeriesId { get; init; }

    /// <summary>Read error (stored so it is not retried endlessly; "Erneut prüfen" forces a re-read).</summary>
    public string? ReadError { get; init; }

    /// <summary>Capabilities at index time (7-Zip status may change: re-evaluated on display when Format needs 7-Zip).</summary>
    public ArchiveCapabilities? Capabilities { get; init; }

    /// <summary>When the row was written (UTC).</summary>
    public DateTimeOffset IndexedUtc { get; init; }

    // ---- additional fields for smart projects (docs/plans/07 section 7.5; schema version 2) ----

    /// <summary>Cover month.</summary>
    public int? Month { get; init; }

    /// <summary>Imprint.</summary>
    public string? Imprint { get; init; }

    /// <summary>Genres.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>Tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Characters.</summary>
    public IReadOnlyList<string> Characters { get; init; } = [];

    /// <summary>Teams.</summary>
    public IReadOnlyList<string> Teams { get; init; } = [];

    /// <summary>Locations.</summary>
    public IReadOnlyList<string> Locations { get; init; } = [];

    /// <summary>Story arcs.</summary>
    public IReadOnlyList<string> StoryArcs { get; init; } = [];

    /// <summary>Credits (person + role).</summary>
    public IReadOnlyList<FilterCredit> Credits { get; init; } = [];

    /// <summary>Language.</summary>
    public string? Language { get; init; }

    /// <summary>Age rating (maturity rating).</summary>
    public string? AgeRating { get; init; }

    /// <summary>Comic format (e.g. "Trade Paperback").</summary>
    public string? ComicFormat { get; init; }

    /// <summary>A page has the type FrontCover.</summary>
    public bool HasFrontCover { get; init; }

    /// <summary>The archive cannot be written without a conversion (CBR).</summary>
    public bool ReadOnly { get; init; }

    /// <summary>File creation time (UTC; "added" in smart project filters).</summary>
    public DateTimeOffset? CreatedUtc { get; init; }

    /// <summary>Numeric part of the issue number.</summary>
    public double? IssueNumber { get; init; }

    /// <summary>"Count" of the tags (planned number of issues of the series; reader compatibility check, plan 15 I1).</summary>
    public int? IssueCount { get; init; }
}

/// <summary>
/// SQLite metadata index in <c>comicbaeqqer.db</c> (component "metadata-index") keyed by (root, relative path) and validated by
/// size+mtime (plan 02). Updated immediately by own writes (subscribes to IFileEventBus: Changed -> re-index, Moved -> move
/// row, Deleted -> delete). Thread-safe singleton. Module tagging-data.
/// </summary>
public interface IMetadataIndex
{
    /// <summary>
    /// Returns valid rows for the given files (entries whose version differs or which are missing are omitted). The dictionary
    /// uses <see cref="FileLocation.Comparer"/> (case-insensitive on Windows).
    /// </summary>
    Task<IReadOnlyDictionary<FileLocation, IndexEntry>> GetAsync(IReadOnlyCollection<(FileLocation Location, FileVersion Version)> files, CancellationToken cancellationToken);

    /// <summary>Reads the file (tags via IComicArchive) and stores/returns its row; read errors are stored in the row.</summary>
    Task<IndexEntry> IndexFileAsync(string fullPath, CancellationToken cancellationToken);

    /// <summary>Finds indexed files by Comic Vine issue id (CBL import, plan 03).</summary>
    Task<IReadOnlyList<IndexEntry>> FindByIssueIdAsync(string sourceIssueId, CancellationToken cancellationToken);

    /// <summary>Finds indexed files by normalised series + issue number (+ optional year ± tolerance), restricted to roots (CBL import).</summary>
    Task<IReadOnlyList<IndexEntry>> FindBySeriesAsync(string series, string issue, int? year, int yearTolerance, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken);

    /// <summary>Counts files in the given roots that are not indexed or have no tags (CBL import dialog hint).</summary>
    Task<(int NotIndexed, int WithoutTags)> CountCoverageAsync(IReadOnlyCollection<string> rootNames, CancellationToken cancellationToken);

    /// <summary>Removes a row (forces a re-read on next access, "Erneut prüfen").</summary>
    Task InvalidateAsync(FileLocation location, CancellationToken cancellationToken);

    /// <summary>
    /// Brings the tag-kind column of an existing, still valid row up to date after the archive was read elsewhere (plan 15 item 20):
    /// rows indexed before plan 09 or with only the configured read formats know nothing about CR/CIX vs CBL blocks. No re-index
    /// happens; a missing, stale (size/mtime differ) or already correct row is left alone.
    /// </summary>
    /// <param name="fullPath">The archive.</param>
    /// <param name="presentFormatIds">Format ids of the tag blocks found in the archive (<c>IComicArchive.GetPresentFormats</c>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The updated row, or null when nothing changed.</returns>
    Task<IndexEntry?> RefreshTagKindsAsync(string fullPath, IReadOnlyCollection<string> presentFormatIds, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the rows of files that no longer exist (plan 15 item 7). Only roots that are available <b>and</b> currently
    /// reachable are touched: a root whose directory is missing or empty while the index holds rows for it (disconnected NAS
    /// share, unmounted volume) is skipped and reported, never pruned. Rows the policy denies are kept.
    /// </summary>
    /// <param name="scope">Folder to check (null = every root).</param>
    /// <param name="recursive">Include subfolders (ignored when <paramref name="scope"/> is null; then everything is checked).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IndexPruneResult> PruneMissingAsync(FileLocation? scope, bool recursive, CancellationToken cancellationToken);
}

/// <summary>Raised after <see cref="IMetadataIndex.RefreshTagKindsAsync"/> changed a row (lists update the tags column live). Implemented by <see cref="MetadataIndex"/>.</summary>
public interface IIndexRowRefreshNotifier
{
    /// <summary>Raised on the calling thread after a row was updated.</summary>
    event Action<IndexEntry>? RowRefreshed;
}

/// <summary>Result of <see cref="IMetadataIndex.PruneMissingAsync"/>.</summary>
/// <param name="Removed">Rows removed.</param>
/// <param name="SkippedRoots">Names of the roots that were not checked because they are unavailable or look disconnected.</param>
public sealed record IndexPruneResult(int Removed, IReadOnlyList<string> SkippedRoots);

/// <summary>Priority of an indexing request.</summary>
public enum IndexPriority
{
    /// <summary>Visible rows of an open folder (first).</summary>
    Visible,

    /// <summary>Rest of the open folder.</summary>
    Normal,

    /// <summary>Background coverage (e.g. CBL import preparation).</summary>
    Background,
}

/// <summary>
/// Background indexing queue (plan 02: "Ein Hintergrunddienst liest dann die ComicInfo.xml der Dateien ohne gültigen
/// Indexeintrag ... Der sichtbare Bereich hat Vorrang, parallel laufen höchstens N Dateien. Die Arbeit bricht ab, wenn der
/// Ordner verlassen wird.").
/// </summary>
public interface IIndexingQueue
{
    /// <summary>Requests indexing; cancelling <paramref name="scope"/> drops the not yet started requests of this caller.</summary>
    void Request(IEnumerable<string> fullPaths, IndexPriority priority, CancellationToken scope);

    /// <summary>Raised (on a background thread) after a row was written; views refresh their columns with InvokeAsync.</summary>
    event Action<IndexEntry>? Indexed;
}

/// <summary>
/// Raised after the metadata index changed (row written, deleted or moved). Smart projects use it for automatic refresh
/// (docs/plans/07 section 7.5). Implemented by <see cref="MetadataIndex"/>.
/// </summary>
public interface IIndexChangeNotifier
{
    /// <summary>Raised on a background thread after a change was committed.</summary>
    event Action? IndexChanged;
}
