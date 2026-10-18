using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Core.FileSystem;

/// <summary>Kind of file system access that is checked by <see cref="IFileAccessPolicy"/>.</summary>
public enum FileAccessKind
{
    /// <summary>Read a file or archive.</summary>
    Read,

    /// <summary>List a directory.</summary>
    List,

    /// <summary>Modify an existing file in place (atomic replace).</summary>
    Write,

    /// <summary>Create a new file or directory (export target, rename target, temp file).</summary>
    Create,

    /// <summary>Delete a file or directory (delete original after export).</summary>
    Delete,
}

/// <summary>A configured root after validation (absolute, normalized full path without trailing separator).</summary>
/// <param name="Name">Display name.</param>
/// <param name="FullPath">Canonical absolute path.</param>
/// <param name="ReadOnly">True if writes are forbidden below this root.</param>
/// <param name="Available">False if the directory did not exist / was not accessible at startup (shown greyed in the UI).</param>
public sealed record FileRoot(string Name, string FullPath, bool ReadOnly, bool Available = true);

/// <summary>Result of a policy check.</summary>
/// <param name="Allowed">True if the access is allowed.</param>
/// <param name="FullPath">Canonical absolute path (null if the input could not be normalized).</param>
/// <param name="Root">Root containing the path (null if outside every root).</param>
/// <param name="DenialReason">English reason when denied (e.g. "outside configured roots", "root is read-only", "'..' not allowed", "symlink target outside roots").</param>
public sealed record PathCheckResult(bool Allowed, string? FullPath, FileRoot? Root, string? DenialReason)
{
    /// <summary>Creates an allowed result.</summary>
    public static PathCheckResult Allow(string fullPath, FileRoot root) => new(true, fullPath, root, null);

    /// <summary>Creates a denied result.</summary>
    public static PathCheckResult Deny(string? fullPath, string reason, FileRoot? root = null) => new(false, fullPath, root, reason);
}

/// <summary>
/// Single gatekeeper for every file system access of the application (KI-REQ-07, docs/ARCHITECTURE.md
/// "Cross-cutting rules"). Rules:
/// <list type="bullet">
/// <item>Input paths are made absolute with <c>Path.GetFullPath</c>; raw input containing a <c>..</c> segment is rejected (not silently normalized).</item>
/// <item>The canonical path must be equal to or below a root; comparison is case-insensitive on Windows, ordinal on Linux.</item>
/// <item>Symlinks/junctions (on the path itself and on every existing parent below the root) are resolved and the final target re-checked unless <see cref="FileAccessOptions.FollowSymlinksOutsideRoots"/>.</item>
/// <item>Write/Create/Delete are denied below read-only roots. Deleting or replacing the root directory itself is always denied.
/// To check a directory that receives new entries, use <see cref="CheckWritableDirectory"/>; the root itself is a valid target
/// directory (plan 12).</item>
/// <item>Alternate data streams (<c>:</c> after the drive), device names (CON, NUL, ...) and NUL characters are rejected.</item>
/// </list>
/// Thread-safe singleton. Implemented by module core-filesystem.
/// </summary>
public interface IFileAccessPolicy
{
    /// <summary>The configured roots in configuration order.</summary>
    IReadOnlyList<FileRoot> Roots { get; }

    /// <summary>True if file access is possible at all (at least one available root).</summary>
    bool HasRoots { get; }

    /// <summary>Whether hidden files are shown (<see cref="FileAccessOptions.ShowHiddenFiles"/>).</summary>
    bool ShowHiddenFiles { get; }

    /// <summary>Checks a path for the given access kind. Never throws.</summary>
    PathCheckResult Check(string path, FileAccessKind kind);

    /// <summary>
    /// Checks a directory in which entries are created, moved, copied, renamed or deleted (plan 12 12.2): "write into this
    /// directory", not "modify this directory". Allowed when the path passes the read/list checks (inside an available root,
    /// no '..', device names, ADS, symlinks escaping the roots), its root is not read-only (denial "root is read-only") and it is
    /// the root itself or a directory below it. Unlike <see cref="Check"/> with <see cref="FileAccessKind.Create"/> the root
    /// directory is explicitly allowed. Whether the directory exists is not checked. The objects inside the directory are still
    /// checked with <see cref="Check"/> / <see cref="ResolveBelow"/>. Never throws.
    /// </summary>
    PathCheckResult CheckWritableDirectory(string path);

    /// <summary>
    /// Root-relative variant of <see cref="CheckWritableDirectory"/> (same location rules as <see cref="Resolve"/>); an empty
    /// relative path addresses the root, which is a valid target directory (plan 12).
    /// </summary>
    PathCheckResult ResolveWritableDirectory(FileLocation location);

    /// <summary>Like <see cref="Check"/> but throws <see cref="FileAccessDeniedException"/> when denied; returns the canonical full path.</summary>
    string EnsureAllowed(string path, FileAccessKind kind);

    /// <summary>Returns the root that contains <paramref name="fullPath"/> or null.</summary>
    FileRoot? FindRoot(string fullPath);

    /// <summary>
    /// Resolves a root-relative location (plan 02: every browser request is "RootName + relative path") to the canonical
    /// absolute path and checks it for <paramref name="kind"/>. Unknown root, "..", absolute segments, ADS (':') -> denied.
    /// </summary>
    PathCheckResult Resolve(FileLocation location, FileAccessKind kind);

    /// <summary>Converts an absolute path inside a root to its <see cref="FileLocation"/>; null if outside every root.</summary>
    FileLocation? ToLocation(string fullPath);

    /// <summary>
    /// Resolves an archive entry name / template output (<paramref name="relativePath"/>, may contain '/' or '\')
    /// below <paramref name="targetDirectory"/> and guarantees the result stays inside it and inside a root
    /// (zip-slip protection SRC-10, B-27, rename traversal R-4). Rejects absolute names, drive letters, '..' and '.' segments.
    /// </summary>
    /// <exception cref="FileAccessDeniedException">When the result would escape.</exception>
    string ResolveBelow(string targetDirectory, string relativePath, FileAccessKind kind);

    /// <summary>Display form <c>"RootName:/relative/path"</c> (never reveal absolute server paths to the browser, spec 02 §1.11).</summary>
    string ToDisplayPath(string fullPath);

    /// <summary>Inverse of <see cref="ToDisplayPath"/>; null if the root name is unknown.</summary>
    string? FromDisplayPath(string displayPath);

    /// <summary>
    /// File-system writability check: policy allows Write, file is not read-only (attribute) and the parent directory
    /// accepts new files (needed for the atomic temp-file rewrite). Returns null if writable, else the reason.
    /// </summary>
    string? GetWriteBlockReason(string fullPath);
}

/// <summary>Thrown when a path is outside the configured roots or the access kind is not allowed (KI-REQ-07).</summary>
public sealed class FileAccessDeniedException : ComicBaeqqerException
{
    /// <summary>Creates the exception.</summary>
    public FileAccessDeniedException(string path, string reason)
        : base($"Access denied for '{path}': {reason}", path, OperationStatus.ReadFailed)
    {
        Reason = reason;
    }

    /// <summary>English denial reason.</summary>
    public string Reason { get; }
}
