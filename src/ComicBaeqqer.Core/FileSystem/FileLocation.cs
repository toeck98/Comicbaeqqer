namespace ComicBaeqqer.Core.FileSystem;

/// <summary>
/// Server-path independent address of a file or folder: configured root NAME + path relative to the root with '/'
/// separators (plans 02/03: URLs, projects and the index store this, never absolute server paths). "" = the root itself.
/// Equality: root name case-insensitive; relative path case-insensitive on Windows, ordinal elsewhere (use
/// <see cref="Comparer"/>). Complete value type (FROZEN).
/// </summary>
/// <param name="RootName">Root name (FileRootOptions.Name).</param>
/// <param name="RelativePath">Relative path with '/' separators, no leading/trailing '/', no "." or ".." segments.</param>
public sealed record FileLocation(string RootName, string RelativePath)
{
    /// <summary>Platform-appropriate equality comparer for locations.</summary>
    public static IEqualityComparer<FileLocation> Comparer { get; } = new LocationComparer();

    /// <summary>Last path segment (file or folder name; the root name for the root itself).</summary>
    public string Name => RelativePath.Length == 0 ? RootName : RelativePath[(RelativePath.LastIndexOf('/') + 1)..];

    /// <summary>Location of the containing folder (null for the root itself).</summary>
    public FileLocation? Parent => RelativePath.Length == 0
        ? null
        : new FileLocation(RootName, RelativePath.LastIndexOf('/') is var i and >= 0 ? RelativePath[..i] : "");

    /// <summary>Child location.</summary>
    public FileLocation Combine(string name) => new(RootName, RelativePath.Length == 0 ? name : RelativePath + "/" + name);

    /// <summary>Display form "Root:/rel/path" (spec 02 §1.11).</summary>
    public override string ToString() => RootName + ":/" + RelativePath;

    private sealed class LocationComparer : IEqualityComparer<FileLocation>
    {
        private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        public bool Equals(FileLocation? x, FileLocation? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null &&
            StringComparer.OrdinalIgnoreCase.Equals(x.RootName, y.RootName) && PathComparer.Equals(x.RelativePath, y.RelativePath));

        public int GetHashCode(FileLocation obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.RootName), PathComparer.GetHashCode(obj.RelativePath));
    }
}

/// <summary>
/// Version stamp of a file (length + last write time UTC) used for cache validity (index, extract cache, thumbnails) and
/// the concurrent-change check before saving (plan 02 "Gleichzeitiges Arbeiten"). Complete value type.
/// </summary>
/// <param name="Length">File length in bytes (0 for directories).</param>
/// <param name="LastWriteUtc">Last write time (UTC).</param>
public sealed record FileVersion(long Length, DateTime LastWriteUtc)
{
    /// <summary>Reads the version of an existing file or directory; null if it does not exist.</summary>
    public static FileVersion? Of(string fullPath)
    {
        var file = new FileInfo(fullPath);
        if (file.Exists)
        {
            return new FileVersion(file.Length, file.LastWriteTimeUtc);
        }

        var dir = new DirectoryInfo(fullPath);
        return dir.Exists ? new FileVersion(0, dir.LastWriteTimeUtc) : null;
    }
}
