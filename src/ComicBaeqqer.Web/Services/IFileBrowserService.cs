using System.Runtime.CompilerServices;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Shell;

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

/// <summary>
/// Default <see cref="IFileBrowserService"/> (module web-explorer-editor). Never throws for access problems: listings carry an
/// <see cref="DirectoryListing.Error"/>, locked sub folders are flagged. <see cref="ListFoldersAsync"/> returns an empty list for
/// a folder that cannot be listed (the tree shows it as locked via <see cref="TryListFoldersAsync"/>).
/// </summary>
public sealed class FileBrowserService : IFileBrowserService
{
    /// <summary>Extensions treated as comic archives.</summary>
    public static readonly IReadOnlySet<string> ComicExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar",
    };

    private static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".jxl", ".tif", ".tiff",
    };

    private const int FolderComicProbeLimit = 64;

    private readonly ISettingsStore? _settings;

    /// <summary>Creates the service.</summary>
    public FileBrowserService(IFileAccessPolicy policy)
        : this(policy, null)
    {
    }

    /// <summary>Creates the service (settings decide whether folders of images count as comics).</summary>
    public FileBrowserService(IFileAccessPolicy policy, ISettingsStore? settings)
    {
        Policy = policy;
        _settings = settings;
    }

    /// <summary>Policy.</summary>
    public IFileAccessPolicy Policy { get; }

    private bool ShowFolderComics => _settings?.Current.Explorer.ShowFolderComics ?? true;

    /// <inheritdoc />
    public IReadOnlyList<FileRoot> GetRoots() => Policy.Roots;

    /// <inheritdoc />
    public Task<DirectoryListing> ListAsync(FileLocation folder, bool includeAllFiles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return Task.Run(() => List(folder, includeAllFiles, probeFolders: true, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BrowserEntry>> ListFoldersAsync(FileLocation folder, CancellationToken cancellationToken)
    {
        var listing = await TryListFoldersAsync(folder, cancellationToken).ConfigureAwait(false);
        return listing.Directories;
    }

    /// <summary>Sub folders (no file listing, no probing of the children) together with the listing error, if any (tree).</summary>
    public Task<DirectoryListing> TryListFoldersAsync(FileLocation folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return Task.Run(() => List(folder, includeAllFiles: false, probeFolders: false, cancellationToken, foldersOnly: true), cancellationToken);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BrowserEntry> EnumerateComicsRecursiveAsync(
        FileLocation folder,
        int maxDepth,
        int maxResults,
        StrongBox<bool> truncated,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(truncated);
        truncated.Value = false;
        var check = Policy.Resolve(folder, FileAccessKind.List);
        if (!check.Allowed || check.FullPath is null || check.Root is null)
        {
            yield break;
        }

        var root = check.Root;
        var showHidden = Policy.ShowHiddenFiles;
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((check.FullPath, 0));
        var count = 0;
        var sinceYield = 0;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (dir, depth) = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = [.. new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(e => showHidden || !IsHidden(e))];
            }
            catch (Exception ex) when (IsAccessProblem(ex))
            {
                continue; // locked or vanished folder: skip, never abort the whole scan
            }

            entries.Sort((a, b) => NaturalSort.Compare(a.Name, b.Name));
            var subDirs = new List<string>();
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo)
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue; // links are not followed in recursive scans (loops, escaping the root)
                    }

                    subDirs.Add(entry.FullName);
                    continue;
                }

                if (!ComicExtensions.Contains(entry.Extension))
                {
                    continue;
                }

                if (count >= maxResults)
                {
                    truncated.Value = true;
                    yield break;
                }

                var location = Policy.ToLocation(entry.FullName);
                if (location is null || !string.Equals(location.RootName, root.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                count++;
                yield return ToEntry(entry, location, isComic: true);
                if (++sinceYield >= 200)
                {
                    sinceYield = 0;
                    await Task.Yield();
                }
            }

            if (subDirs.Count > 0)
            {
                if (depth >= maxDepth)
                {
                    truncated.Value = true;
                    continue;
                }

                for (var i = subDirs.Count - 1; i >= 0; i--)
                {
                    pending.Push((subDirs[i], depth + 1));
                }
            }
        }
    }

    private DirectoryListing List(FileLocation folder, bool includeAllFiles, bool probeFolders, CancellationToken ct, bool foldersOnly = false)
    {
        var check = Policy.Resolve(folder, FileAccessKind.List);
        if (!check.Allowed || check.FullPath is null)
        {
            return new DirectoryListing(folder, check.Root, [], [], "Access denied: " + (check.DenialReason ?? "not allowed"));
        }

        var root = check.Root;
        if (root is { Available: false })
        {
            return new DirectoryListing(folder, root, [], [], "Share not available");
        }

        var showHidden = Policy.ShowHiddenFiles;
        var showFolderComics = ShowFolderComics && probeFolders;
        var directories = new List<BrowserEntry>();
        var files = new List<BrowserEntry>();
        try
        {
            foreach (var entry in new DirectoryInfo(check.FullPath).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (!showHidden && IsHidden(entry))
                {
                    continue;
                }

                var location = folder.Combine(entry.Name);
                if (entry is DirectoryInfo dir)
                {
                    var denied = false;
                    var isFolderComic = false;
                    if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) && !Policy.Check(dir.FullName, FileAccessKind.List).Allowed)
                    {
                        denied = true; // link pointing outside the roots: shown locked
                    }
                    else if (probeFolders)
                    {
                        (denied, isFolderComic) = Probe(dir.FullName, showFolderComics, ct);
                    }

                    directories.Add(ToEntry(dir, location, isFolderComic, denied));
                }
                else if (!foldersOnly)
                {
                    var isComic = ComicExtensions.Contains(entry.Extension);
                    if (isComic || includeAllFiles)
                    {
                        files.Add(ToEntry(entry, location, isComic));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            var error = ex is DirectoryNotFoundException or FileNotFoundException ? "Folder not found" : "Access denied: " + ex.Message;
            return new DirectoryListing(folder, root, [], [], error);
        }

        directories.Sort((a, b) => NaturalSort.Compare(a.Name, b.Name));
        files.Sort((a, b) => NaturalSort.Compare(a.Name, b.Name));
        return new DirectoryListing(folder, root, directories, files, null);
    }

    private static (bool Denied, bool HasImages) Probe(string fullPath, bool lookForImages, CancellationToken ct)
    {
        try
        {
            var seen = 0;
            foreach (var child in new DirectoryInfo(fullPath).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (!lookForImages)
                {
                    return (false, false);
                }

                if (child is FileInfo && ImageExtensions.Contains(child.Extension))
                {
                    return (false, true);
                }

                if (++seen >= FolderComicProbeLimit)
                {
                    break;
                }
            }

            return (false, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            return (true, false);
        }
    }

    private static BrowserEntry ToEntry(FileSystemInfo info, FileLocation location, bool isComic, bool denied = false)
    {
        var isDir = info is DirectoryInfo;
        long? size = null;
        DateTimeOffset? written = null;
        try
        {
            size = info is FileInfo file ? file.Length : null;
            written = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            // vanished between listing and stat: keep the row with unknown size/date
        }

        return new BrowserEntry(info.Name, location, info.FullName, isDir, size, written, isComic, denied);
    }

    private static bool IsHidden(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.Hidden) || entry.Attributes.HasFlag(FileAttributes.System))
        {
            return true;
        }

        return !OperatingSystem.IsWindows() && entry.Name.StartsWith('.');
    }

    private static bool IsAccessProblem(Exception ex) =>
        ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or NotSupportedException or ArgumentException;
}
