using System.Runtime.CompilerServices;
using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Web.Services;

/// <summary>One file or directory in the server-side browser.</summary>
/// <param name="Name">Name.</param>
/// <param name="Location">Root-relative location (what URLs, projects and the UI use).</param>
/// <param name="FullPath">Absolute server path (server side only; never rendered).</param>
/// <param name="IsDirectory">Directory flag.</param>
/// <param name="Size">File size.</param>
/// <param name="LastWriteUtc">Last write time.</param>
/// <param name="IsComicCandidate">Comic extension (or a folder of images = folder comic).</param>
/// <param name="AccessDenied">Sub folder that could not be opened (shown locked, listing continues).</param>
public sealed record BrowserEntry(string Name, FileLocation Location, string FullPath, bool IsDirectory, long? Size, DateTimeOffset? LastWriteUtc, bool IsComicCandidate, bool AccessDenied = false);

/// <summary>Listing of one directory.</summary>
/// <param name="Folder">Directory.</param>
/// <param name="Root">Root containing the directory (read-only flag for the lock icon).</param>
/// <param name="Directories">Sub directories (natural order).</param>
/// <param name="Files">Files (natural order; non-comic files only with includeAllFiles).</param>
/// <param name="Error">Listing error (access denied, vanished, unknown root) – never an exception to the UI.</param>
public sealed record DirectoryListing(FileLocation Folder, FileRoot? Root, IReadOnlyList<BrowserEntry> Directories, IReadOnlyList<BrowserEntry> Files, string? Error);

/// <summary>
/// Server-side file browser restricted to the configured roots (docs/plans/02-dateiexplorer.md "Dateisystem-Zugriff"): every
/// request is RootName + relative path, resolved and checked with IFileAccessPolicy (symlinks/junctions re-checked, "..",
/// absolute paths and ADS rejected); entries streamed with Directory.EnumerateFileSystemEntries; per-subfolder access errors
/// become locked folders; hidden files per FileAccessOptions.ShowHiddenFiles; natural sort. Singleton. Module web-explorer-editor.
/// </summary>
public interface IFileBrowserService
{
    /// <summary>Configured roots ("Freigaben"; unavailable ones flagged).</summary>
    IReadOnlyList<FileRoot> GetRoots();

    /// <summary>Lists a directory.</summary>
    Task<DirectoryListing> ListAsync(FileLocation folder, bool includeAllFiles, CancellationToken cancellationToken);

    /// <summary>Sub folders only (lazy tree in the left column).</summary>
    Task<IReadOnlyList<BrowserEntry>> ListFoldersAsync(FileLocation folder, CancellationToken cancellationToken);

    /// <summary>
    /// "Unterordner einbeziehen": all comic files below <paramref name="folder"/>, depth/result limited (settings Explorer);
    /// stops when the token is cancelled (folder changed). The last item has IsTruncated semantics via <paramref name="truncated"/>.
    /// </summary>
    IAsyncEnumerable<BrowserEntry> EnumerateComicsRecursiveAsync(FileLocation folder, int maxDepth, int maxResults, StrongBox<bool> truncated, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IFileBrowserService"/> (module web-explorer-editor).</summary>
public sealed class FileBrowserService : IFileBrowserService
{
    /// <summary>Creates the service.</summary>
    public FileBrowserService(IFileAccessPolicy policy)
    {
        Policy = policy;
    }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public IReadOnlyList<FileRoot> GetRoots() => Policy.Roots;

    /// <inheritdoc />
    public Task<DirectoryListing> ListAsync(FileLocation folder, bool includeAllFiles, CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Dateisystem-Zugriff), KI-REQ-07");

    /// <inheritdoc />
    public Task<IReadOnlyList<BrowserEntry>> ListFoldersAsync(FileLocation folder, CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Linke Spalte, Baum)");

    /// <inheritdoc />
    public IAsyncEnumerable<BrowserEntry> EnumerateComicsRecursiveAsync(FileLocation folder, int maxDepth, int maxResults, StrongBox<bool> truncated, CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Unterordner einbeziehen)");
}
