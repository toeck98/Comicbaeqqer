namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Options for <see cref="IComicFileScanner.ScanAsync"/>.</summary>
public sealed record ScanOptions
{
    /// <summary>Descend into sub directories (default true). Directory symlinks/junctions are never followed (spec 02 §1.13).</summary>
    public bool Recursive { get; init; } = true;

    /// <summary>
    /// Pre-filter by extension (case-insensitive). Default: <c>.cbz .zip .cbr .rar .cb7 .7z .cbt .tar</c> (spec 08 §3.2).
    /// Empty = every file.
    /// </summary>
    public IReadOnlyList<string> Extensions { get; init; } = [".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar"];

    /// <summary>When true, a directory given directly is returned as a folder archive instead of being expanded ("Open folder as comic").</summary>
    public bool DirectoriesAsComics { get; init; }
}

/// <summary>One scan hit or problem.</summary>
/// <param name="Path">Absolute path of the file (or directory/root that failed).</param>
/// <param name="Error">Null for a hit; otherwise the reason the path could not be scanned (inaccessible dir, outside roots, vanished).</param>
public sealed record ScanItem(string Path, string? Error = null);

/// <summary>
/// Expands user selected files/folders into candidate comic files (utils.get_recursive_filelist, spec 02 §1.13;
/// file list add, spec 08 §3.2). Every result is validated by <see cref="IFileAccessPolicy"/> (after resolving links);
/// results are de-duplicated (case-insensitively on Windows) and returned in NaturalPathComparer order per directory.
/// Glob characters are literal (#449). Errors never abort the scan. Module core-filesystem.
/// </summary>
public interface IComicFileScanner
{
    /// <summary>Scans the given paths. Cancellation stops promptly.</summary>
    IAsyncEnumerable<ScanItem> ScanAsync(IEnumerable<string> paths, ScanOptions options, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IComicFileScanner"/> (module core-filesystem).</summary>
public sealed class ComicFileScanner : IComicFileScanner
{
    /// <summary>Creates the scanner.</summary>
    public ComicFileScanner(IFileAccessPolicy policy)
    {
        Policy = policy;
    }

    /// <summary>The policy used for every check.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public IAsyncEnumerable<ScanItem> ScanAsync(IEnumerable<string> paths, ScanOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/02-utils-issuestring-publishers.md §1.13, docs/spec/08-gui-main-window.md §3.2");
}
