using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// What can be done with a comic in this installation (docs/plans/01-7zip-integration.md "ArchiveCapabilities"). UI and batch
/// jobs decide EXCLUSIVELY on this record (enable/disable actions, statuses Unsupported/Skipped).
/// </summary>
/// <param name="CanRead">Pages and tags can be read (false: unknown format, 7-Zip missing, encrypted, unreadable).</param>
/// <param name="CanWriteTags">Tags can be written in place (format writable, 7-Zip available for 7z/tar, policy + file system allow writes).</param>
/// <param name="NeedsConversionToWrite">Writing requires a confirmed conversion (RAR/CBR -> CBZ default or CB7, plan 01).</param>
/// <param name="CanRename">Rename/move allowed (policy + file system only, independent of the format, B-19).</param>
/// <param name="UnsupportedReason">English reason when <paramref name="CanRead"/> is false ("7-Zip not configured", "password protected", ...).</param>
/// <param name="ReadOnlyReason">English reason why tags cannot be written ("root is read-only", "file is read-only", "directory not writable", "RAR cannot be written").</param>
public sealed record ArchiveCapabilities(bool CanRead, bool CanWriteTags, bool NeedsConversionToWrite, bool CanRename, string? UnsupportedReason, string? ReadOnlyReason)
{
    /// <summary>Capabilities of an unreadable/unsupported file.</summary>
    public static ArchiveCapabilities Unsupported(string reason) => new(false, false, false, false, reason, reason);
}

/// <summary>Bytes of one page image, or the reason it could not be read (never the "nocover" logo, B-20).</summary>
/// <param name="Index">Archive page index.</param>
/// <param name="EntryName">Entry name ("" if out of range).</param>
/// <param name="Data">Image bytes or null.</param>
/// <param name="ContentType">MIME type detected from magic bytes (not the extension), e.g. "image/jpeg".</param>
/// <param name="Error">Reason when <paramref name="Data"/> is null (out of range, corrupt entry, unsupported compression).</param>
public sealed record PageReadResult(int Index, string EntryName, byte[]? Data, string? ContentType, string? Error)
{
    /// <summary>True if data is available.</summary>
    public bool Success => Data is not null;
}

/// <summary>Options for <see cref="IComicArchive.GetArchiveInfoAsync"/> (Python apply_archive_info_to_metadata flags).</summary>
public sealed record ArchiveInfoOptions
{
    /// <summary>Measure byte size and pixel dimensions of every page (header-only decode).</summary>
    public bool CalculatePageSizes { get; init; } = true;

    /// <summary>Set DoublePage from the dimensions (w &gt;= h).</summary>
    public bool DetectDoublePages { get; init; } = true;

    /// <summary>Hash algorithm for the original hash ("" = none). Supported: md5, sha1, sha256, sha384, sha512, sha3_256/384/512 (if supported), shake_128/256 (if supported). Case-insensitive.</summary>
    public string HashAlgorithm { get; init; } = "";
}

/// <summary>Per-page facts of an archive version.</summary>
/// <param name="ArchiveIndex">Index in the natural-sorted page list.</param>
/// <param name="EntryName">Entry name.</param>
/// <param name="ByteSize">Size in bytes (null if unreadable).</param>
/// <param name="Width">Pixel width (null if not decodable).</param>
/// <param name="Height">Pixel height.</param>
/// <param name="Error">Why the page could not be read/measured (shown as "page unreadable" marker, KI-REQ-11).</param>
public sealed record PageImageInfo(int ArchiveIndex, string EntryName, long? ByteSize, int? Width, int? Height, string? Error);

/// <summary>
/// Archive facts computed ONCE per archive version (path + length + last write time) and cached (SRC-13,
/// docs/spec/03-archives.md §4.9 Port).
/// </summary>
/// <param name="PageNames">Natural-sorted image entry names.</param>
/// <param name="Pages">Per page info (empty when sizes were not requested).</param>
/// <param name="OriginalHash">Hash of the archive file (null if not requested / not hashable / failed).</param>
/// <param name="Warnings">Problems (hash algorithm unsupported, unreadable pages...).</param>
public sealed record ArchiveInfo(IReadOnlyList<string> PageNames, IReadOnlyList<PageImageInfo> Pages, FileHash? OriginalHash, IReadOnlyList<string> Warnings);

/// <summary>Options for <see cref="IComicArchive.WriteTagsAsync"/>.</summary>
public sealed record WriteTagsOptions
{
    /// <summary>Re-measure pages / fill page list before writing (Python write_tags behaviour). Default true.</summary>
    public bool ApplyArchiveInfo { get; init; } = true;

    /// <summary>Hash algorithm for the original hash; only used when the metadata has none ("" = never compute).</summary>
    public string HashAlgorithm { get; init; } = "";

    /// <summary>Keep the archive's last write time (option from #851, KI-REQ-02).</summary>
    public bool PreserveLastWriteTime { get; init; }

    /// <summary>
    /// Concurrent-change check (plan 02): when set and the file's current version differs, nothing is written and the result
    /// is WriteFailed with Detail "modified-externally" (UI: "Datei wurde zwischenzeitlich geändert – neu laden / trotzdem speichern").
    /// </summary>
    public ComicBaeqqer.Core.FileSystem.FileVersion? ExpectedVersion { get; init; }

    /// <summary>
    /// Allows replacing an archive comment that is not ComicBookInfo when writing "cbl" (default false: such a write is
    /// Skipped with Detail "foreign-comment" and the comment stays untouched; the UI asks before retrying with true).
    /// </summary>
    public bool OverwriteForeignComment { get; init; }

    /// <summary>Do not write, only validate and return what would be written (dry-run).</summary>
    public bool DryRun { get; init; }
}

/// <summary>
/// The comic facade (Python <c>ComicArchive</c>, docs/spec/03-archives.md §4) over an <see cref="IArchiver"/> and the
/// metadata formats. Opened per operation via <see cref="IComicArchiveFactory"/>; caches page list / archive info per
/// archive version; thread-safe for concurrent reads (one SemaphoreSlim per instance, GM-29). Every method validates the
/// path with IFileAccessPolicy; writers hold the IPathLockProvider lock. Exceptions: ArchiveReadException /
/// ArchiveWriteException / FileAccessDeniedException with file + reason. Module core-archives.
/// </summary>
public interface IComicArchive : IDisposable
{
    /// <summary>Absolute canonical path.</summary>
    string Path { get; }

    /// <summary>Detected container format (by content).</summary>
    ArchiveFormat Format { get; }

    /// <summary>Format display name ("ZIP", "RAR", "Seven Zip", "TAR", "Folder", "Unknown").</summary>
    string FormatName { get; }

    /// <summary>Natural extension of the format (".cbz", ...; "" for folders).</summary>
    string PreferredExtension { get; }

    /// <summary>True if the content is ZIP.</summary>
    bool IsZip { get; }

    /// <summary>Extension does not match content (#820 marker).</summary>
    bool ExtensionMismatch { get; }

    /// <summary>Detection result incl. read error (#701: distinct messages for unreadable/unsupported/no images).</summary>
    ArchiveDetectionResult Detection { get; }

    /// <summary>File version at open time (length + mtime) – cache key and concurrent-change baseline (plan 02).</summary>
    ComicBaeqqer.Core.FileSystem.FileVersion? Version { get; }

    /// <summary>
    /// Capabilities: format (+ 7-Zip availability, encryption), policy (inside roots, root not read-only) and file system
    /// (read-only attribute, parent directory writable). Computed once per instance; never throws.
    /// </summary>
    ArchiveCapabilities GetCapabilities();

    /// <summary>Known format AND at least one page AND readable (spec 03 §4.6). Never throws.</summary>
    bool SeemsToBeAComicArchive();

    /// <summary>Natural-sorted image entry names (PageList.FromEntries). Cached per version.</summary>
    IReadOnlyList<string> GetPageNames();

    /// <summary>Number of pages.</summary>
    int PageCount { get; }

    /// <summary>Reads one page; negative or out-of-range index -> result with Error (B-16), never wraps.</summary>
    Task<PageReadResult> ReadPageAsync(int index, CancellationToken cancellationToken);

    /// <summary>Scanner-credit page guess for the last page (spec 03 §4.8); null if none.</summary>
    int? GetScannerPageIndex();

    /// <summary>Ids of metadata formats whose entry exists in the archive (case-insensitive root lookup, B-07).</summary>
    IReadOnlyList<string> GetPresentFormats();

    /// <summary>True if the entry of the format exists (even if it cannot be parsed – B-08: such tags can still be removed).</summary>
    bool HasTags(string formatId);

    /// <summary>
    /// Reads and parses one format; the archive page list is applied to the result (ApplyDefaultPageList) and its warnings
    /// merged. Absent entry -> empty metadata, no error. Returns a NEW instance on every call (SRC-28).
    /// </summary>
    Task<TagReadResult> ReadTagsAsync(string formatId, CancellationToken cancellationToken);

    /// <summary>Raw text of a format's entry ("" if absent).</summary>
    Task<string> ReadRawTagsAsync(string formatId, CancellationToken cancellationToken);

    /// <summary>
    /// Byte-exact content of a format's entry (e.g. ComicInfo.xml incl. foreign elements, BOM and whitespace), null if the
    /// entry is absent. Used by the bulk edit undo journal (plan 04 "Rückgängig machen").
    /// </summary>
    Task<byte[]?> ReadRawTagBytesAsync(string formatId, CancellationToken cancellationToken);

    /// <summary>
    /// Restores a format's entry byte-exactly (plan 04 undo): <paramref name="content"/> = new entry bytes, null = remove the
    /// entry. Same guarantees as <see cref="WriteTagsAsync"/> (path lock, capabilities, <see cref="WriteTagsOptions.ExpectedVersion"/>,
    /// one atomic verified rewrite, FileEventKind.Changed); the bytes are NOT re-serialised and the page list is not touched
    /// (<see cref="WriteTagsOptions.ApplyArchiveInfo"/> and <see cref="WriteTagsOptions.HashAlgorithm"/> are ignored).
    /// RAR -> Unsupported (Detail "needs-conversion").
    /// </summary>
    Task<FileResult> WriteRawTagsAsync(string formatId, byte[]? content, WriteTagsOptions options, CancellationToken cancellationToken);

    /// <summary>Computes (or returns cached) <see cref="ArchiveInfo"/>; uses ReadAllEntries for solid archives.</summary>
    Task<ArchiveInfo> GetArchiveInfoAsync(ArchiveInfoOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a COPY of <paramref name="metadata"/> with page count, default page list, page sizes/dimensions/double flags
    /// and (if missing) the original hash applied (spec 03 §4.9 Port: unreadable pages keep null values, B-20/B-21).
    /// </summary>
    Task<GenericMetadata> ApplyArchiveInfoAsync(GenericMetadata metadata, ArchiveInfoOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Writes ALL given formats in ONE atomic, verified archive rewrite (KI-REQ-02, CLI-11): takes the path lock, checks
    /// capabilities and <see cref="WriteTagsOptions.ExpectedVersion"/>, applies archive info to a CLONE (caller's object
    /// untouched, SRC-13), serialises each format using the existing entry as template, writes, re-reads and re-parses every
    /// written entry (#810/#822), publishes FileEventKind.Changed. Returns Success, WriteFailed (with reason), Skipped
    /// (read-only, with reason) or Unsupported (Detail "needs-conversion" for RAR – the caller converts first, plan 01).
    /// </summary>
    Task<FileResult> WriteTagsAsync(GenericMetadata metadata, IReadOnlyList<string> formatIds, WriteTagsOptions options, CancellationToken cancellationToken);

    /// <summary>Removes the entries of the given formats (also unparseable ones, B-08) in one atomic rewrite; publishes Changed.</summary>
    Task<FileResult> RemoveTagsAsync(IReadOnlyList<string> formatIds, CancellationToken cancellationToken);

    /// <summary>Archive comment ("" if none).</summary>
    string GetComment();

    // ---- Page operations (plan 07 section 7.2, additive, see docs/contract-changes/page-operations.md) ----
    // All four take the path lock, check capabilities like tag writes (read-only -> Skipped/"read-only", RAR ->
    // Unsupported/"needs-conversion"), reject invalid results (Skipped, Detail "rejected": no pages left, fewer than
    // MinimumPages, front cover removed, invalid index/image), write ONE atomic verified rewrite that also updates the
    // Pages list and PageCount of every present tag format, keep file names natural-sort compatible and publish Changed.

    /// <summary>Removes the pages with the given archive indices (zero based, in the current natural page order).</summary>
    Task<FileResult> RemovePagesAsync(IReadOnlyList<int> indices, PageOperationOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Adds an image so that it becomes page <paramref name="position"/> (0..PageCount) of the result. The file name's extension
    /// decides the stored extension; the stored name is derived from the neighbouring page names.
    /// </summary>
    Task<FileResult> AddPageAsync(byte[] data, string fileName, int position, PageOperationOptions options, CancellationToken cancellationToken);

    /// <summary>Replaces the content of page <paramref name="index"/>; <paramref name="fileName"/> (optional) only supplies the extension.</summary>
    Task<FileResult> ReplacePageAsync(int index, byte[] data, string? fileName, PageOperationOptions options, CancellationToken cancellationToken);

    /// <summary>Moves page <paramref name="from"/> so that it becomes page <paramref name="to"/> of the result.</summary>
    Task<FileResult> MovePageAsync(int from, int to, PageOperationOptions options, CancellationToken cancellationToken);
}

/// <summary>Opens comics (module core-archives).</summary>
public interface IComicArchiveFactory
{
    /// <summary>
    /// Opens a comic: policy check (Read), format detection, archiver creation (ZIP/folder in-process, RAR/7z/TAR through
    /// 7-Zip). Never throws for unreadable/unknown/unsupported files – those yield an archive whose capabilities say why.
    /// </summary>
    /// <exception cref="ComicBaeqqer.Core.FileSystem.FileAccessDeniedException">Path outside roots.</exception>
    IComicArchive Open(string path);
}

/// <summary>
/// Pseudo format id for the raw archive comment (plan 15 H1, item 20): <see cref="IComicArchive.WriteRawTagsAsync"/> with this id writes the
/// comment text verbatim (null = empty), so a foreign comment replaced by a ComicBookInfo write can be given back from the change log.
/// </summary>
public static class ArchiveComment
{
    /// <summary>The pseudo format id.</summary>
    public const string FormatId = "comment";
}
