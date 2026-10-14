using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Web.Services;

/// <summary>State of a file list row.</summary>
public enum FileEntryState
{
    /// <summary>Listed from the file system; index data not loaded yet (columns fill progressively).</summary>
    Listed,

    /// <summary>Index data available.</summary>
    Indexed,

    /// <summary>File vanished / moved outside ComicBaeqqer ("fehlt", #187, #19).</summary>
    Missing,

    /// <summary>Root of the item is not configured anymore ("Freigabe nicht verfügbar", projects).</summary>
    RootUnavailable,

    /// <summary>Project placeholder from a CBL import ("fehlt im Bestand").</summary>
    Placeholder,

    /// <summary>Could not be read (reason in <see cref="FileEntry.Error"/>).</summary>
    Error,
}

/// <summary>
/// One file of the active file set (docs/plans/02-dateiexplorer.md "FileEntry-DTO": RootName, RelativePath, Name, Format,
/// Größe, mtime, Indexdaten, Capabilities). Immutable snapshot; the file set replaces rows when data arrives.
/// </summary>
public sealed record FileEntry
{
    /// <summary>Root-relative location (null only for placeholders).</summary>
    public FileLocation? Location { get; init; }

    /// <summary>Absolute server path (server side only; never rendered).</summary>
    public string? FullPath { get; init; }

    /// <summary>Display name.</summary>
    public required string Name { get; init; }

    /// <summary>True for a folder of images shown as "Ordner-Comic".</summary>
    public bool IsFolderComic { get; init; }

    /// <summary>Row state.</summary>
    public FileEntryState State { get; init; } = FileEntryState.Listed;

    /// <summary>File version (size + mtime).</summary>
    public FileVersion? Version { get; init; }

    /// <summary>Index row (format by content, tags, series, number, year, publisher, pages ...) when available.</summary>
    public IndexEntry? Index { get; init; }

    /// <summary>Capabilities (read-only roots, 7-Zip missing, needs conversion ...) when known.</summary>
    public ArchiveCapabilities? Capabilities { get; init; }

    /// <summary>Project item (project views only).</summary>
    public ProjectItem? ProjectItem { get; init; }

    /// <summary>Status of the last action (job/save) on this file in this session or from the project item.</summary>
    public OperationStatus? LastStatus { get; init; }

    /// <summary>Message of the last action.</summary>
    public string? LastMessage { get; init; }

    /// <summary>Error text for <see cref="FileEntryState.Error"/>.</summary>
    public string? Error { get; init; }

    /// <summary>Stable key for selection/virtualisation (location text, or the project item id for placeholders).</summary>
    public string Key => Location?.ToString() ?? ProjectItem?.ItemId.ToString() ?? Name;
}

/// <summary>Kind of a file set.</summary>
public enum FileSetKind
{
    /// <summary>A folder of the explorer (optionally recursive).</summary>
    Folder,

    /// <summary>A project.</summary>
    Project,
}

/// <summary>
/// A source of files the list, the editor and all actions work on (docs/plans/02-dateiexplorer.md "Auswirkungen": explorer
/// and project behave identically). Implementations stream the base list fast (name/size/date), then request indexing
/// (IIndexingQueue, visible rows first) and update rows progressively; they follow IFileEventBus events (moves, changes)
/// and, for local folders, a debounced FileSystemWatcher. Raise <see cref="Changed"/> after updates (background threads;
/// components use InvokeAsync). Dispose stops watchers and cancels pending indexing ("Die Arbeit bricht ab, wenn der Ordner
/// verlassen wird"). Per circuit.
/// </summary>
public interface IFileSet : IAsyncDisposable
{
    /// <summary>Kind.</summary>
    FileSetKind Kind { get; }

    /// <summary>German title (folder breadcrumb text or project name).</summary>
    string Title { get; }

    /// <summary>Folder of a folder set (null for projects).</summary>
    FileLocation? Folder { get; }

    /// <summary>Project id of a project set (null for folders).</summary>
    Guid? ProjectId { get; }

    /// <summary>"Unterordner einbeziehen" (folder sets).</summary>
    bool Recursive { get; }

    /// <summary>Sub folders (folder sets, non-recursive view); empty for projects.</summary>
    IReadOnlyList<BrowserEntry> Subfolders { get; }

    /// <summary>Files in display order (folder: natural name order; project: custom order).</summary>
    IReadOnlyList<FileEntry> Entries { get; }

    /// <summary>True while the base list is loading.</summary>
    bool IsLoading { get; }

    /// <summary>Recursive listing hit the depth/result limit (shown as hint).</summary>
    bool IsTruncated { get; }

    /// <summary>Raised after any change of <see cref="Entries"/>/<see cref="Subfolders"/>.</summary>
    event Action? Changed;

    /// <summary>Loads (or reloads) the list ("Aktualisieren").</summary>
    Task LoadAsync(CancellationToken cancellationToken);

    /// <summary>Requests index data for rows that became visible (virtualisation callback).</summary>
    void RequestVisible(IReadOnlyList<FileEntry> visibleEntries);
}

/// <summary>Creates file sets (module web-explorer-editor for folders; ProjectFileSet is implemented by web-dialogs-projects).</summary>
public interface IFileSetFactory
{
    /// <summary>Folder set for the explorer route <c>/explorer/{root}/{**path}</c>.</summary>
    /// <param name="folder">Folder.</param>
    /// <param name="recursive">"Unterordner einbeziehen".</param>
    /// <param name="includeAllFiles">Switch "andere Dateien einblenden" (plan 02): non-comic files are listed too (State Listed, no indexing).</param>
    IFileSet CreateFolderSet(FileLocation folder, bool recursive, bool includeAllFiles = false);

    /// <summary>Project set for <c>/projekt/{id}</c>.</summary>
    IFileSet CreateProjectSet(Guid projectId);
}

/// <summary>Explorer folder file set (module web-explorer-editor).</summary>
public sealed class FolderFileSet : IFileSet
{
    /// <summary>Creates the set (no I/O until <see cref="LoadAsync"/>).</summary>
    public FolderFileSet(FileLocation folder, bool recursive, bool includeAllFiles, IFileBrowserService browser, IMetadataIndex index, IIndexingQueue indexing, IFileEventBus events)
    {
        Folder = folder;
        Recursive = recursive;
        IncludeAllFiles = includeAllFiles;
        Browser = browser;
        Index = index;
        Indexing = indexing;
        Events = events;
    }

    /// <summary>Browser service.</summary>
    public IFileBrowserService Browser { get; }

    /// <summary>Metadata index.</summary>
    public IMetadataIndex Index { get; }

    /// <summary>Indexing queue.</summary>
    public IIndexingQueue Indexing { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public FileSetKind Kind => FileSetKind.Folder;

    /// <inheritdoc />
    public string Title => Folder?.ToString() ?? "";

    /// <inheritdoc />
    public FileLocation? Folder { get; }

    /// <inheritdoc />
    public Guid? ProjectId => null;

    /// <inheritdoc />
    public bool Recursive { get; }

    /// <summary>"Andere Dateien einblenden": non-comic files are listed too.</summary>
    public bool IncludeAllFiles { get; }

    /// <inheritdoc />
    public IReadOnlyList<BrowserEntry> Subfolders { get; private set; } = [];

    /// <inheritdoc />
    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];

    /// <inheritdoc />
    public bool IsLoading { get; private set; }

    /// <inheritdoc />
    public bool IsTruncated { get; private set; }

#pragma warning disable CS0067 // stub: raised once implemented (web-explorer-editor)
    /// <inheritdoc />
    public event Action? Changed;
#pragma warning restore CS0067

    /// <inheritdoc />
    public Task LoadAsync(CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Bedienung: Mitte; Dateisystem-Zugriff; Metadaten-Index)");

    /// <inheritdoc />
    public void RequestVisible(IReadOnlyList<FileEntry> visibleEntries) =>
        throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Metadaten-Index: sichtbarer Bereich hat Vorrang)");

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Default <see cref="IFileSetFactory"/> (complete; scoped).</summary>
public sealed class FileSetFactory(IServiceProvider services) : IFileSetFactory
{
    /// <inheritdoc />
    public IFileSet CreateFolderSet(FileLocation folder, bool recursive, bool includeAllFiles = false) =>
        ActivatorUtilities.CreateInstance<FolderFileSet>(services, folder, recursive, includeAllFiles);

    /// <inheritdoc />
    public IFileSet CreateProjectSet(Guid projectId) =>
        ActivatorUtilities.CreateInstance<ProjectFileSet>(services, projectId);
}
