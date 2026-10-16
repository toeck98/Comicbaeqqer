using System.Globalization;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>Kind of a project (<c>projects.kind</c>).</summary>
public enum ProjectKind
{
    /// <summary>Files are added and removed by hand.</summary>
    Manual,

    /// <summary>Files result from a filter over the metadata index and refresh automatically.</summary>
    Smart,
}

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

    /// <summary>Number of items (incl. placeholders); for smart projects the (cached) hit count.</summary>
    public int ItemCount { get; init; }

    /// <summary>Manual project or smart project (docs/plans/07 section 7.5).</summary>
    public ProjectKind Kind { get; init; } = ProjectKind.Manual;

    /// <summary>Serialized <c>SmartProjectDefinition</c> of a smart project (null for manual projects).</summary>
    public string? FilterJson { get; init; }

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
/// Project persistence in <c>comicbaeqqer.db</c> (component "projects"; DDL in docs/plans/03-projektansicht.md "Speicherung"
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

    /// <summary>Updates all items referencing <paramref name="oldLocation"/> (rename/convert/move inside ComicBaeqqer).</summary>
    Task MoveFileAsync(FileLocation oldLocation, FileLocation newLocation, CancellationToken cancellationToken);

    /// <summary>"Erneut suchen" for a missing file: same name in the same root (optionally recursive); returns the found location or null.</summary>
    Task<FileLocation?> RelocateAsync(Guid itemId, bool recursive, CancellationToken cancellationToken);

    /// <summary>CSV export (Ordner, Datei, Serie, Nr., Status).</summary>
    Task ExportCsvAsync(Guid projectId, Stream target, CancellationToken cancellationToken);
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
    public async Task<IReadOnlyList<ReadingListMatch>> MatchAsync(ReadingList list, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(list);
        var roots = rootNames is null ? null : new HashSet<string>(rootNames, StringComparer.OrdinalIgnoreCase);
        var cache = new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal);
        var result = new List<ReadingListMatch>(list.Books.Count);
        for (var position = 0; position < list.Books.Count; position++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(await MatchBookAsync(list.Books[position], position, rootNames, roots, cache, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    private async Task<ReadingListMatch> MatchBookAsync(
        ReadingListBook book,
        int position,
        IReadOnlyCollection<string>? rootNames,
        HashSet<string>? roots,
        Dictionary<string, IReadOnlyList<IndexEntry>> cache,
        CancellationToken cancellationToken)
    {
        // 1. Comic Vine issue id (unique).
        foreach (var database in book.Databases)
        {
            if (!string.Equals(database.Name?.Trim(), "cv", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(database.IssueId))
            {
                continue;
            }

            var found = await CachedAsync("id|" + database.IssueId!.Trim(), async () =>
                (await Index.FindByIssueIdAsync(database.IssueId!.Trim(), cancellationToken).ConfigureAwait(false)).ToList()).ConfigureAwait(false);
            var candidates = Distinct(found.Where(e => InRoots(e, roots)));
            if (candidates.Count == 1)
            {
                return new ReadingListMatch(book, position, ReadingListMatchKind.IssueId, candidates);
            }

            if (candidates.Count > 1)
            {
                return new ReadingListMatch(book, position, ReadingListMatchKind.Multiple, candidates);
            }
        }

        if (string.IsNullOrWhiteSpace(book.Series) || string.IsNullOrWhiteSpace(book.Number))
        {
            return new ReadingListMatch(book, position, ReadingListMatchKind.NotFound, []);
        }

        // 2. Series + number + year/volume (+-1).
        foreach (var year in YearCandidates(book))
        {
            var candidates = await SearchAsync(book.Series!, book.Number!, year).ConfigureAwait(false);
            if (candidates.Count == 1)
            {
                return new ReadingListMatch(book, position, ReadingListMatchKind.SeriesNumberYear, candidates);
            }

            if (candidates.Count > 1)
            {
                return new ReadingListMatch(book, position, ReadingListMatchKind.Multiple, candidates);
            }
        }

        // 3. Series + number without year: never chosen automatically when ambiguous.
        var any = await SearchAsync(book.Series!, book.Number!, null).ConfigureAwait(false);
        return any.Count switch
        {
            0 => new ReadingListMatch(book, position, ReadingListMatchKind.NotFound, []),
            1 => new ReadingListMatch(book, position, ReadingListMatchKind.Uncertain, any),
            _ => new ReadingListMatch(book, position, ReadingListMatchKind.Multiple, any),
        };

        async Task<IReadOnlyList<IndexEntry>> SearchAsync(string series, string number, int? year)
        {
            var all = new List<IndexEntry>();
            foreach (var variant in SeriesVariants(series))
            {
                var key = string.Join('|', "s", variant, number, year?.ToString(CultureInfo.InvariantCulture) ?? "");
                all.AddRange(await CachedAsync(key, async () =>
                    (await Index.FindBySeriesAsync(variant, number, year, 1, rootNames, cancellationToken).ConfigureAwait(false)).ToList()).ConfigureAwait(false));
            }

            return Distinct(all.Where(e => InRoots(e, roots)));
        }

        async Task<IReadOnlyList<IndexEntry>> CachedAsync(string key, Func<Task<List<IndexEntry>>> load)
        {
            if (!cache.TryGetValue(key, out var value))
            {
                value = await load().ConfigureAwait(false);
                cache[key] = value;
            }

            return value;
        }
    }

    private static bool InRoots(IndexEntry entry, HashSet<string>? roots) => roots is null || roots.Contains(entry.Location.RootName);

    private static List<IndexEntry> Distinct(IEnumerable<IndexEntry> entries)
    {
        var seen = new HashSet<FileLocation>(FileLocation.Comparer);
        return entries.Where(e => seen.Add(e.Location)).OrderBy(e => e.Location.RootName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Location.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Series spellings to query: as written, and with a leading "The" toggled (the index compares the normalised full name).</summary>
    private static IEnumerable<string> SeriesVariants(string series)
    {
        var trimmed = series.Trim();
        yield return trimmed;
        if (trimmed.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4)
        {
            yield return trimmed[4..].TrimStart();
        }
        else
        {
            yield return "The " + trimmed;
        }
    }

    /// <summary>Years to try: the Year attribute, then the Volume attribute when it looks like a year.</summary>
    private static IEnumerable<int> YearCandidates(ReadingListBook book)
    {
        var seen = new HashSet<int>();
        foreach (var text in new[] { book.Year, book.Volume })
        {
            if (int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1800 and <= 2200 && seen.Add(year))
            {
                yield return year;
            }
        }
    }
}
