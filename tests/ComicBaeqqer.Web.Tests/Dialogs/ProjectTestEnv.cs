using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Temp folder with two shares ("Comics", "Archiv") behind a real <see cref="FileAccessPolicy"/> for project tests.</summary>
internal sealed class ProjectTestEnv : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "cbq-proj-" + Guid.NewGuid().ToString("N"));

    public ProjectTestEnv(bool secondRoot = true)
    {
        Directory.CreateDirectory(Path.Combine(_base, "c"));
        Directory.CreateDirectory(Path.Combine(_base, "a"));
        var roots = new List<FileRootOptions> { new() { Name = "Comics", Path = Path.Combine(_base, "c") } };
        if (secondRoot)
        {
            roots.Add(new FileRootOptions { Name = "Archiv", Path = Path.Combine(_base, "a") });
        }

        Policy = new FileAccessPolicy(Options.Create(new FileAccessOptions { Roots = roots }), NullLogger<FileAccessPolicy>.Instance);
    }

    public FileAccessPolicy Policy { get; }

    public IMetadataIndex Index { get; } = Substitute.For<IMetadataIndex>();

    public IIndexingQueue Queue { get; } = Substitute.For<IIndexingQueue>();

    public FileEventBus Bus { get; } = new();

    public IProjectStore Store { get; } = Substitute.For<IProjectStore>();

    public Guid ProjectId { get; } = Guid.NewGuid();

    /// <summary>Creates a file below the share and returns its location.</summary>
    public FileLocation Touch(string root, string relative, int length = 4)
    {
        var full = Path.Combine(_base, root == "Comics" ? "c" : "a", relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, new byte[length]);
        return new FileLocation(root, relative);
    }

    public string FullPath(FileLocation location) => Policy.Resolve(location, FileAccessKind.Read).FullPath!;

    public ProjectItem Item(FileLocation? location, int order, OperationStatus? status = null, string? message = null, ProjectPlaceholder? placeholder = null) => new()
    {
        ItemId = Guid.NewGuid(),
        ProjectId = ProjectId,
        Location = location,
        Placeholder = placeholder,
        SortOrder = order,
        LastStatus = status,
        LastMessage = message,
    };

    public Project Project(string name = "X-Men Crossover", int count = 0, string? description = null) => new() { Id = ProjectId, Name = name, ItemCount = count, Description = description };

    /// <summary>Configures the store substitute to return this project and these items.</summary>
    public void Setup(IReadOnlyList<ProjectItem> items, string name = "X-Men Crossover", string? description = null)
    {
        Store.GetProjectAsync(ProjectId, Arg.Any<CancellationToken>()).Returns(Project(name, items.Count, description));
        Store.GetItemsAsync(ProjectId, Arg.Any<CancellationToken>()).Returns(items);
        Index.GetAsync(Arg.Any<IReadOnlyCollection<(FileLocation, FileVersion)>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<FileLocation, IndexEntry>(FileLocation.Comparer));
    }

    public ProjectFileSet CreateSet(TimeSpan? debounce = null) => new(ProjectId, Store, Policy, Index, Queue, Bus) { Debounce = debounce ?? TimeSpan.FromMilliseconds(20) };

    public IndexEntry IndexRow(FileLocation location, string? series = null, string? issue = null, ArchiveFormat format = ArchiveFormat.Zip) => new()
    {
        Location = location,
        Version = FileVersion.Of(FullPath(location))!,
        Format = format,
        Series = series,
        Issue = issue,
        HasTags = series is not null,
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_base, true);
        }
        catch (IOException)
        {
            // temp folder, best effort
        }
    }
}
