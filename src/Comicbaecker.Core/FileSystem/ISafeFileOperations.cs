namespace Comicbaecker.Core.FileSystem;

/// <summary>What to do when the target of a move/create already exists.</summary>
public enum ConflictPolicy
{
    /// <summary>Fail / skip (status Skipped, detail "conflict").</summary>
    Fail,

    /// <summary>Append " (1)", " (2)", ... to the ORIGINAL stem until a free name is found (utils.unique_file, spec 02 §1.23), atomically (no TOCTOU, B-13/U-18).</summary>
    CreateUnique,

    /// <summary>Replace the existing target (atomic). Never offered in the UI for exports.</summary>
    Overwrite,
}

/// <summary>Result of <see cref="ISafeFileOperations.MoveAsync"/>.</summary>
/// <param name="FinalPath">Path actually used (may differ from the requested one with <see cref="ConflictPolicy.CreateUnique"/>).</param>
/// <param name="Unchanged">True if source and target are the same file (ordinal full-path compare) – nothing was done ("Filename is already good").</param>
/// <param name="CaseOnly">True if only the casing differed; performed as a two-step rename via a temporary name (SRC-07).</param>
public sealed record MoveResult(string FinalPath, bool Unchanged, bool CaseOnly);

/// <summary>
/// Policy-checked, race-free file operations used by rename, export and the atomic writers (module core-filesystem).
/// Every method validates source and target with <see cref="IFileAccessPolicy"/> (KI-REQ-07) and throws
/// <see cref="FileAccessDeniedException"/> or <see cref="IOException"/> with a message naming the file (KI-REQ-11).
/// Callers hold the <see cref="IPathLockProvider"/> lock of the source.
/// </summary>
public interface ISafeFileOperations
{
    /// <summary>
    /// Moves/renames a file or a folder archive. Creates missing target directories (inside roots only).
    /// Case-only renames work on case-insensitive file systems (SRC-07). Never overwrites unless <see cref="ConflictPolicy.Overwrite"/>;
    /// with <see cref="ConflictPolicy.CreateUnique"/> claims the name atomically (<c>File.Move(overwrite:false)</c> + retry on IOException).
    /// Cross-volume moves copy, verify size, then delete the source.
    /// </summary>
    Task<MoveResult> MoveAsync(string sourcePath, string targetPath, ConflictPolicy conflict, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a new file atomically: writes via <paramref name="write"/> into <c>.&lt;name&gt;.&lt;guid&gt;.tmp</c> in the target
    /// directory, flushes to disk, runs <paramref name="verify"/> on the temp file (optional), then moves it into place
    /// honoring <paramref name="conflict"/>. On any failure the temp file is deleted and an existing target is untouched (KI-REQ-02, B-22, B-23).
    /// </summary>
    /// <returns>The final path.</returns>
    Task<string> CreateFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, ConflictPolicy conflict, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces an existing file atomically (temp file in the same directory, flush, verify, <c>File.Replace</c> on Windows /
    /// <c>File.Move(overwrite:true)</c> elsewhere). Optionally restores the original last-write time. Never deletes the original first (B-23).
    /// </summary>
    Task ReplaceFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, bool preserveLastWriteTime, CancellationToken cancellationToken);

    /// <summary>Returns the first free name for <paramref name="desiredPath"/> using the " (n)" scheme (informational; use the conflict policies for real claims).</summary>
    string GetUniquePath(string desiredPath);

    /// <summary>Deletes a file (or, with <paramref name="recursiveDirectory"/>, a folder archive) after the policy check for <see cref="FileAccessKind.Delete"/>.</summary>
    Task DeleteAsync(string path, bool recursiveDirectory, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="ISafeFileOperations"/> (module core-filesystem).</summary>
public sealed class SafeFileOperations : ISafeFileOperations
{
    /// <summary>Creates the service.</summary>
    public SafeFileOperations(IFileAccessPolicy policy)
    {
        Policy = policy;
    }

    /// <summary>The policy used for every check.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public Task<MoveResult> MoveAsync(string sourcePath, string targetPath, ConflictPolicy conflict, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §4.6, SRC-07, B-13");

    /// <inheritdoc />
    public Task<string> CreateFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, ConflictPolicy conflict, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §4.11, §7.2, KI-REQ-02");

    /// <inheritdoc />
    public Task ReplaceFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, bool preserveLastWriteTime, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/03-archives.md §7.2, KI-REQ-02");

    /// <inheritdoc />
    public string GetUniquePath(string desiredPath) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/02-utils-issuestring-publishers.md §1.23");

    /// <inheritdoc />
    public Task DeleteAsync(string path, bool recursiveDirectory, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-filesystem: see docs/spec/08-gui-main-window.md §1.15 (Export port fixes)");
}
