using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Web.Services;

/// <summary>Project file set (module web-dialogs-projects).</summary>
public sealed class ProjectFileSet : IFileSet
{
    /// <summary>Creates the set (no I/O until <see cref="LoadAsync"/>).</summary>
    public ProjectFileSet(Guid projectId, IProjectStore projects, IFileAccessPolicy policy, IMetadataIndex index, IIndexingQueue indexing, IFileEventBus events)
    {
        ProjectId = projectId;
        Projects = projects;
        Policy = policy;
        Index = index;
        Indexing = indexing;
        Events = events;
    }

    /// <summary>Project store.</summary>
    public IProjectStore Projects { get; }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Metadata index.</summary>
    public IMetadataIndex Index { get; }

    /// <summary>Indexing queue.</summary>
    public IIndexingQueue Indexing { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public FileSetKind Kind => FileSetKind.Project;

    /// <inheritdoc />
    public string Title { get; private set; } = "";

    /// <inheritdoc />
    public FileLocation? Folder => null;

    /// <inheritdoc />
    public Guid? ProjectId { get; }

    /// <inheritdoc />
    public bool Recursive => false;

    /// <inheritdoc />
    public IReadOnlyList<BrowserEntry> Subfolders => [];

    /// <inheritdoc />
    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];

    /// <inheritdoc />
    public bool IsLoading { get; private set; }

    /// <inheritdoc />
    public bool IsTruncated => false;

#pragma warning disable CS0067 // stub: raised once implemented (web-dialogs-projects)
    /// <inheritdoc />
    public event Action? Changed;
#pragma warning restore CS0067

    /// <inheritdoc />
    public Task LoadAsync(CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-dialogs-projects: see docs/plans/03-projektansicht.md (Projektansicht, Fehlende Dateien, Dienste: ProjectFileSet)");

    /// <inheritdoc />
    public void RequestVisible(IReadOnlyList<FileEntry> visibleEntries) =>
        throw new NotImplementedException("web-dialogs-projects: see docs/plans/02-dateiexplorer.md (Metadaten-Index)");

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
