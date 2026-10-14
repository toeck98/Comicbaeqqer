using Comicbaecker.Core.Archives;
using Comicbaecker.Core.FileSystem;
using Comicbaecker.Tagging.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Comicbaecker.Tagging.Index;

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
}

/// <summary>
/// SQLite metadata index in <c>comicbaecker.db</c> (component "metadata-index") keyed by (root, relative path) and validated by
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
}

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

/// <summary>Default <see cref="IMetadataIndex"/> (module tagging-data).</summary>
public sealed class MetadataIndex : IMetadataIndex
{
    /// <summary>Migrations of component "metadata-index" (v1 = <see cref="AppDatabaseSchema.MetadataIndex"/>; append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations = AppDatabaseSchema.MetadataIndex;

    /// <summary>Creates the index (no I/O in the constructor).</summary>
    public MetadataIndex(IAppDatabase database, IComicArchiveFactory archives, IFileAccessPolicy policy, IFileEventBus events)
    {
        Database = database;
        Archives = archives;
        Policy = policy;
        Events = events;
    }

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<FileLocation, IndexEntry>> GetAsync(IReadOnlyCollection<(FileLocation Location, FileVersion Version)> files, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/02-dateiexplorer.md (Metadaten-Index)");

    /// <inheritdoc />
    public Task<IndexEntry> IndexFileAsync(string fullPath, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/02-dateiexplorer.md (Metadaten-Index)");

    /// <inheritdoc />
    public Task<IReadOnlyList<IndexEntry>> FindByIssueIdAsync(string sourceIssueId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (CBL-Import, Zuordnung)");

    /// <inheritdoc />
    public Task<IReadOnlyList<IndexEntry>> FindBySeriesAsync(string series, string issue, int? year, int yearTolerance, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (CBL-Import, Zuordnung), KI-REQ-09");

    /// <inheritdoc />
    public Task<(int NotIndexed, int WithoutTags)> CountCoverageAsync(IReadOnlyCollection<string> rootNames, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (CBL-Import, Zuordnung)");

    /// <inheritdoc />
    public Task InvalidateAsync(FileLocation location, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/02-dateiexplorer.md (Index-Tests: erneute Prüfung)");
}

/// <summary>Hosted indexing worker + <see cref="IIndexingQueue"/> (module tagging-data). The stub idles so the host starts.</summary>
public sealed class MetadataIndexingService : BackgroundService, IIndexingQueue
{
    private readonly ILogger<MetadataIndexingService> _logger;

    /// <summary>Creates the service.</summary>
    public MetadataIndexingService(IMetadataIndex index, ILogger<MetadataIndexingService> logger)
    {
        Index = index;
        _logger = logger;
    }

    /// <summary>Index.</summary>
    public IMetadataIndex Index { get; }

#pragma warning disable CS0067 // stub: raised once indexing is implemented (tagging-data)
    /// <inheritdoc />
    public event Action<IndexEntry>? Indexed;
#pragma warning restore CS0067

    /// <inheritdoc />
    public void Request(IEnumerable<string> fullPaths, IndexPriority priority, CancellationToken scope)
    {
        _logger.LogTrace("Indexing requested ({Priority})", priority);
        throw new NotImplementedException("tagging-data: see docs/plans/02-dateiexplorer.md (Metadaten-Index: Vorrang, max N parallel, Abbruch)");
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
}
