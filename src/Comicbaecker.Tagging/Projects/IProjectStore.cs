using Comicbaecker.Core.Cbl;
using Comicbaecker.Core.FileSystem;
using Comicbaecker.Core.Results;
using Comicbaecker.Tagging.Data;
using Comicbaecker.Tagging.Index;

namespace Comicbaecker.Tagging.Projects;

/// <summary>A project (docs/plans/03-projektansicht.md "Speicherung", table <c>projects</c>).</summary>
public sealed record Project
{
    /// <summary>Id (GUID).</summary>
    public required Guid Id { get; init; }

    /// <summary>Name.</summary>
    public required string Name { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>Owner user name with Windows auth; null = shared by everybody (no auth or created before auth was enabled).</summary>
    public string? Owner { get; init; }

    /// <summary>With auth: visible to everybody.</summary>
    public bool Shared { get; init; }

    /// <summary>Number of items (incl. placeholders).</summary>
    public int ItemCount { get; init; }

    /// <summary>Created (UTC).</summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>Modified (UTC).</summary>
    public DateTimeOffset ModifiedUtc { get; init; }
}

/// <summary>Placeholder data of a CBL import entry without a file ("fehlt im Bestand", plan 03 last stage).</summary>
/// <param name="Series">Series.</param>
/// <param name="Number">Issue number.</param>
/// <param name="Volume">Volume.</param>
/// <param name="Year">Year.</param>
/// <param name="Databases">Source ids.</param>
public sealed record ProjectPlaceholder(string? Series, string? Number, string? Volume, string? Year, IReadOnlyList<ReadingListDatabaseRef> Databases);

/// <summary>A project item (table <c>project_items</c>): a file reference (root name + relative path) or a placeholder.</summary>
public sealed record ProjectItem
{
    /// <summary>Item id (GUID, primary key – prepared for placeholders).</summary>
    public required Guid ItemId { get; init; }

    /// <summary>Project.</summary>
    public required Guid ProjectId { get; init; }

    /// <summary>File location; null for placeholders.</summary>
    public FileLocation? Location { get; init; }

    /// <summary>Placeholder data; null for files.</summary>
    public ProjectPlaceholder? Placeholder { get; init; }

    /// <summary>Custom order (drag &amp; drop, CBL reading order).</summary>
    public int SortOrder { get; init; }

    /// <summary>Added (UTC).</summary>
    public DateTimeOffset AddedUtc { get; init; }

    /// <summary>Status of the last action on this item (KI-REQ-04).</summary>
    public OperationStatus? LastStatus { get; init; }

    /// <summary>Message of the last action.</summary>
    public string? LastMessage { get; init; }

    /// <summary>Time of the last action (UTC).</summary>
    public DateTimeOffset? LastRunUtc { get; init; }
}

/// <summary>Result of adding files to a project.</summary>
/// <param name="Added">Number of new items.</param>
/// <param name="AlreadyPresent">Duplicates ignored ("3 Dateien waren bereits im Projekt").</param>
public sealed record ProjectAddResult(int Added, int AlreadyPresent);

/// <summary>
/// Project persistence in <c>comicbaecker.db</c> (component "projects"; DDL in docs/plans/03-projektansicht.md "Speicherung"
/// incl. item_id primary key, placeholder_json, shared flag, partial unique index; duplicates case-insensitive on Windows).
/// Visibility: no auth -> all projects; Windows auth -> own + shared + owner-less. Subscribes to IFileEventBus (Moved updates
/// items; removed roots show "Freigabe nicht verfügbar", never deleted). Thread-safe singleton (WAL, short-lived connections).
/// Module tagging-data.
/// </summary>
public interface IProjectStore
{
    /// <summary>
    /// Raised (on a background thread, after the change is committed) with the id of a project whose data or items changed –
    /// by any user, a job status write or a followed file move. ProjectsPanel / ProjectFileSet of every circuit refresh with
    /// InvokeAsync (plan 03 "Offene Ansichten anderer Benutzer werden ebenfalls benachrichtigt").
    /// </summary>
    event Action<Guid>? Changed;

    /// <summary>Projects visible to <paramref name="userName"/> (null = no authentication; web: IUserContext.GetProjectOwnerAsync).</summary>
    Task<IReadOnlyList<Project>> GetProjectsAsync(string? userName, CancellationToken cancellationToken);

    /// <summary>One project or null.</summary>
    Task<Project?> GetProjectAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Creates a project.</summary>
    Task<Project> CreateAsync(string name, string? description, string? owner, bool shared, CancellationToken cancellationToken);

    /// <summary>Renames / re-describes / shares.</summary>
    Task<Project> UpdateAsync(Guid projectId, string name, string? description, bool shared, CancellationToken cancellationToken);

    /// <summary>Duplicates a project (items copied, statuses cleared).</summary>
    Task<Project> DuplicateAsync(Guid projectId, string newName, string? owner, CancellationToken cancellationToken);

    /// <summary>Deletes the project (never the files).</summary>
    Task DeleteAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Items in custom order.</summary>
    Task<IReadOnlyList<ProjectItem>> GetItemsAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Adds files (duplicates ignored, appended at the end of the custom order).</summary>
    Task<ProjectAddResult> AddFilesAsync(Guid projectId, IReadOnlyList<FileLocation> files, CancellationToken cancellationToken);

    /// <summary>Adds placeholders (CBL import).</summary>
    Task AddPlaceholdersAsync(Guid projectId, IReadOnlyList<(ProjectPlaceholder Placeholder, int SortOrder)> placeholders, CancellationToken cancellationToken);

    /// <summary>Assigns a file to a placeholder item.</summary>
    Task AssignPlaceholderAsync(Guid itemId, FileLocation file, CancellationToken cancellationToken);

    /// <summary>Removes items (references only).</summary>
    Task RemoveItemsAsync(Guid projectId, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken);

    /// <summary>Sets the custom order (item ids in the new order).</summary>
    Task ReorderAsync(Guid projectId, IReadOnlyList<Guid> orderedItemIds, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the last-action statuses of a job into the items of a project (matched by location, FileLocation.Comparer). Callers
    /// pass the location of <c>Result.NewPath ?? Result.Path</c> (renamed/converted files: the item already follows the Moved
    /// event, so implementations must apply pending moves before matching). Unmatched results are ignored.
    /// </summary>
    Task UpdateStatusesAsync(Guid projectId, IReadOnlyList<(FileLocation File, FileResult Result)> results, CancellationToken cancellationToken);

    /// <summary>Updates all items referencing <paramref name="oldLocation"/> (rename/convert/move inside Comicbaecker).</summary>
    Task MoveFileAsync(FileLocation oldLocation, FileLocation newLocation, CancellationToken cancellationToken);

    /// <summary>"Erneut suchen" for a missing file: same name in the same root (optionally recursive); returns the found location or null.</summary>
    Task<FileLocation?> RelocateAsync(Guid itemId, bool recursive, CancellationToken cancellationToken);

    /// <summary>CSV export (Ordner, Datei, Serie, Nr., Status).</summary>
    Task ExportCsvAsync(Guid projectId, Stream target, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IProjectStore"/> (module tagging-data).</summary>
public sealed class ProjectStore : IProjectStore
{
    /// <summary>Migrations of component "projects" (v1 = <see cref="AppDatabaseSchema.Projects"/>; append later versions here).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations = AppDatabaseSchema.Projects;

    /// <summary>Creates the store (no I/O in the constructor).</summary>
    public ProjectStore(IAppDatabase database, IFileAccessPolicy policy, IFileEventBus events, TimeProvider timeProvider)
    {
        Database = database;
        Policy = policy;
        Events = events;
        TimeProvider = timeProvider;
    }

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

#pragma warning disable CS0067 // stub: raised once implemented (tagging-data)
    /// <inheritdoc />
    public event Action<Guid>? Changed;
#pragma warning restore CS0067

    /// <inheritdoc />
    public Task<IReadOnlyList<Project>> GetProjectsAsync(string? userName, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Speicherung, Mehrbenutzer)");

    /// <inheritdoc />
    public Task<Project?> GetProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md");

    /// <inheritdoc />
    public Task<Project> CreateAsync(string name, string? description, string? owner, bool shared, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Bedienung)");

    /// <inheritdoc />
    public Task<Project> UpdateAsync(Guid projectId, string name, string? description, bool shared, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Bedienung)");

    /// <inheritdoc />
    public Task<Project> DuplicateAsync(Guid projectId, string newName, string? owner, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Bedienung)");

    /// <inheritdoc />
    public Task DeleteAsync(Guid projectId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Bedienung)");

    /// <inheritdoc />
    public Task<IReadOnlyList<ProjectItem>> GetItemsAsync(Guid projectId, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Projektansicht)");

    /// <inheritdoc />
    public Task<ProjectAddResult> AddFilesAsync(Guid projectId, IReadOnlyList<FileLocation> files, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Dateien hinzufügen)");

    /// <inheritdoc />
    public Task AddPlaceholdersAsync(Guid projectId, IReadOnlyList<(ProjectPlaceholder Placeholder, int SortOrder)> placeholders, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (CBL-Import)");

    /// <inheritdoc />
    public Task AssignPlaceholderAsync(Guid itemId, FileLocation file, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (CBL-Import)");

    /// <inheritdoc />
    public Task RemoveItemsAsync(Guid projectId, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Projektansicht)");

    /// <inheritdoc />
    public Task ReorderAsync(Guid projectId, IReadOnlyList<Guid> orderedItemIds, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Eigene Reihenfolge)");

    /// <inheritdoc />
    public Task UpdateStatusesAsync(Guid projectId, IReadOnlyList<(FileLocation File, FileResult Result)> results, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Job-Ergebnisse)");

    /// <inheritdoc />
    public Task MoveFileAsync(FileLocation oldLocation, FileLocation newLocation, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Pfadänderungen)");

    /// <inheritdoc />
    public Task<FileLocation?> RelocateAsync(Guid itemId, bool recursive, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Fehlende Dateien)");

    /// <inheritdoc />
    public Task ExportCsvAsync(Guid projectId, Stream target, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (Import/Export)");
}

/// <summary>Match quality of a reading list entry.</summary>
public enum ReadingListMatchKind
{
    /// <summary>By Comic Vine issue id (unique).</summary>
    IssueId,

    /// <summary>Series + number + volume/year (±1).</summary>
    SeriesNumberYear,

    /// <summary>Series + number without year, single candidate (uncertain).</summary>
    Uncertain,

    /// <summary>Several candidates – user chooses.</summary>
    Multiple,

    /// <summary>Not found – placeholder.</summary>
    NotFound,
}

/// <summary>One matched reading list entry (preview row).</summary>
/// <param name="Book">List entry.</param>
/// <param name="Position">0-based reading order.</param>
/// <param name="Kind">Match kind.</param>
/// <param name="Candidates">Candidate files (index rows).</param>
public sealed record ReadingListMatch(ReadingListBook Book, int Position, ReadingListMatchKind Kind, IReadOnlyList<IndexEntry> Candidates);

/// <summary>
/// Matches reading list entries to indexed files (docs/plans/03-projektansicht.md "Zuordnung": issue id, then series + number
/// + year ±1, then series + number; normalised series names KI-REQ-09, numbers via IssueString). LAST feature. Module tagging-data.
/// </summary>
public interface IReadingListMatcher
{
    /// <summary>Matches all entries, searching only the given roots (null = all).</summary>
    Task<IReadOnlyList<ReadingListMatch>> MatchAsync(ReadingList list, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IReadingListMatcher"/> (module tagging-data).</summary>
public sealed class ReadingListMatcher(IMetadataIndex index) : IReadingListMatcher
{
    /// <summary>Index.</summary>
    public IMetadataIndex Index { get; } = index;

    /// <inheritdoc />
    public Task<IReadOnlyList<ReadingListMatch>> MatchAsync(ReadingList list, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-data: see docs/plans/03-projektansicht.md (CBL-Import, Zuordnung)");
}
