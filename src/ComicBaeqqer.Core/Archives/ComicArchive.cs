using System.Diagnostics;
using ComicBaeqqer.Core.Diagnostics;
using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;

namespace ComicBaeqqer.Core.Archives;

/// <summary>Default <see cref="IComicArchive"/> (module core-archives). See the interface for the contract.</summary>
public sealed partial class ComicArchive : IComicArchive
{
    /// <summary>Maximum size of a metadata entry (ComicInfo.xml) in bytes (zip-bomb protection, §7.5).</summary>
    public const int MaxTagBytes = 16 * 1024 * 1024;

    private const string WriteTagsVerb = "write tags to";

    /// <summary>Marks a <see cref="ArchiveDetectionResult.ReadOnlyReason"/> that carries the reason an archiver could not be created.</summary>
    internal const string OpenFailurePrefix = "cannot open ";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, ArchiveInfo> _infoCache = [];
    private IReadOnlyList<string>? _pageNames;
    private ArchiveCapabilities? _capabilities;
    private string? _readFailure;
    private FileVersion? _version;

    /// <summary>Creates the facade (no I/O except what the caller already did for detection).</summary>
    public ComicArchive(
        string path,
        ArchiveDetectionResult detection,
        IArchiver? archiver,
        IMetadataFormatRegistry formats,
        IFileAccessPolicy policy,
        IPathLockProvider locks,
        ISafeFileOperations fileOperations,
        IFileEventBus events)
    {
        Events = events;
        Path = path;
        Detection = detection;
        Archiver = archiver;
        Formats = formats;
        Policy = policy;
        Locks = locks;
        FileOperations = fileOperations;
        try
        {
            _version = FileVersion.Of(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _version = null;
        }
    }

    /// <summary>The low-level archiver (null for unknown/unreadable files).</summary>
    public IArchiver? Archiver { get; }

    /// <summary>Format registry.</summary>
    public IMetadataFormatRegistry Formats { get; }

    /// <summary>File access policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Per-path locks.</summary>
    public IPathLockProvider Locks { get; }

    /// <summary>Atomic file operations.</summary>
    public ISafeFileOperations FileOperations { get; }

    /// <summary>File events (publish Changed after writes).</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveDetectionResult Detection { get; }

    /// <inheritdoc />
    public ArchiveFormat Format => Detection.Format;

    /// <inheritdoc />
    public string FormatName => Archiver?.Name ?? "Unknown";

    /// <inheritdoc />
    public string PreferredExtension => Archiver?.PreferredExtension ?? "";

    /// <inheritdoc />
    public bool IsZip => Format == ArchiveFormat.Zip;

    /// <inheritdoc />
    public bool ExtensionMismatch => Detection.ExtensionMismatch;

    /// <inheritdoc />
    public int PageCount => GetPageNames().Count;

    /// <inheritdoc />
    public FileVersion? Version => _version;

    /// <inheritdoc />
    public ArchiveCapabilities GetCapabilities()
    {
        lock (_cacheLock)
        {
            if (_capabilities is not null)
            {
                return _capabilities;
            }
        }

        var computed = ComputeCapabilities();
        lock (_cacheLock)
        {
            return _capabilities ??= computed;
        }
    }

    /// <inheritdoc />
    public bool SeemsToBeAComicArchive()
    {
        try
        {
            return Archiver is not null && GetCapabilities().CanRead && GetPageNames().Count > 0;
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetPageNames()
    {
        lock (_cacheLock)
        {
            if (_pageNames is not null)
            {
                return _pageNames;
            }
        }

        if (Archiver is null)
        {
            return [];
        }

        _gate.Wait();
        try
        {
            var names = PageList.FromEntries(Archiver.GetEntryNames());
            lock (_cacheLock)
            {
                // An empty list is cached as well (unlike the original, where [] doubled as "not computed").
                return _pageNames = names;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<PageReadResult> ReadPageAsync(int index, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> names;
        try
        {
            names = GetPageNames();
        }
        catch (ArchiveReadException ex)
        {
            return new PageReadResult(index, "", null, null, ex.Message);
        }

        // Negative indices never wrap around (B-16).
        if (index < 0 || index >= names.Count || Archiver is null)
        {
            return new PageReadResult(index, "", null, null, $"page index {index} is out of range (archive has {names.Count} pages)");
        }

        var name = names[index];
        using var readSpan = ComicTelemetry.Start("archive read page");
        readSpan?.SetTag("archive.format", Format.ToString());
        readSpan?.SetTag("page.index", index);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var data = await Task.Run(() => Archiver.ReadEntry(name, cancellationToken), cancellationToken).ConfigureAwait(false);
            return new PageReadResult(index, name, data, ImageFormatSniffer.DetectContentType(data), null);
        }
        catch (ArchiveReadException ex)
        {
            // The caller shows a placeholder; the real image data is never replaced by a logo (B-20).
            return new PageReadResult(index, name, null, null, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public int? GetScannerPageIndex() => PageList.GuessScannerPageIndex(GetPageNames());

    /// <inheritdoc />
    public IReadOnlyList<string> GetPresentFormats()
    {
        try
        {
            return [.. Formats.Enabled.Where(HasFormatBlock).Select(f => f.Id)];
        }
        catch (ArchiveReadException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public bool HasTags(string formatId)
    {
        try
        {
            return Formats.Find(formatId) is { Enabled: true } format && HasFormatBlock(format);
        }
        catch (ArchiveReadException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<TagReadResult> ReadTagsAsync(string formatId, CancellationToken cancellationToken)
    {
        if (Formats.Find(formatId) is not { } format)
        {
            return TagReadResult.Failed($"Unknown metadata format '{formatId}'");
        }

        using var tagSpan = ComicTelemetry.Start("archive read tags");
        tagSpan?.SetTag("archive.format", Format.ToString());
        tagSpan?.SetTag("tags.format", formatId);
        byte[]? bytes;
        try
        {
            bytes = format.Enabled ? await ReadEntryBytesAsync(format, cancellationToken).ConfigureAwait(false) : null;
        }
        catch (ArchiveReadException ex)
        {
            return TagReadResult.Failed(ex.Message);
        }

        if (bytes is null)
        {
            return new TagReadResult(new GenericMetadata(), []);
        }

        var parsed = format.Read(bytes);
        if (!parsed.Success)
        {
            return parsed;
        }

        // One read path that always applies the page list (B-15); a fresh instance on every call (SRC-28).
        var metadata = parsed.Metadata;
        var warnings = metadata.ApplyDefaultPageList(GetPageNames());
        return new TagReadResult(metadata, [.. parsed.Warnings, .. warnings]);
    }

    /// <inheritdoc />
    public async Task<string> ReadRawTagsAsync(string formatId, CancellationToken cancellationToken)
    {
        if (Formats.Find(formatId) is not { Enabled: true } format)
        {
            return "";
        }

        var bytes = await ReadEntryBytesAsync(format, cancellationToken).ConfigureAwait(false);
        return bytes is null ? "" : format.ReadRaw(bytes);
    }

    /// <inheritdoc />
    public async Task<byte[]?> ReadRawTagBytesAsync(string formatId, CancellationToken cancellationToken)
    {
        var format = Formats.Find(formatId) ?? throw new KeyNotFoundException($"Unknown metadata format '{formatId}'.");
        return await ReadEntryBytesAsync(format, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<FileResult> WriteRawTagsAsync(string formatId, byte[]? content, WriteTagsOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.Equals(formatId, ArchiveComment.FormatId, StringComparison.Ordinal))
        {
            return await WriteRawCommentAsync(content, options, cancellationToken).ConfigureAwait(false);
        }

        if (Formats.Find(formatId) is not { } format)
        {
            return FileResult.Fail(Path, OperationStatus.WriteFailed, $"Cannot write tags to '{Path}': unknown metadata format '{formatId}'");
        }

        return await WriteLockedAsync(
            options.ExpectedVersion,
            options.PreserveLastWriteTime,
            () =>
            {
                var changes = new ArchiveChangeSet();
                if (format.StoredInArchiveComment)
                {
                    return Task.FromResult<(ArchiveChangeSet?, List<string>)>((BuildCommentChange(format, content, options.OverwriteForeignComment), []));
                }

                var existing = FindEntryName(format);
                if (content is null && existing is null)
                {
                    return Task.FromResult<(ArchiveChangeSet?, List<string>)>((null, []));
                }

                changes.Entries[format.EntryName] = content is null ? null : [.. content];
                changes.Verify = archiver =>
                {
                    var name = FindRootEntry(archiver, format.EntryName);
                    return content is null ? name is null : name is not null && archiver.ReadEntry(name).AsSpan().SequenceEqual(content);
                };
                return Task.FromResult<(ArchiveChangeSet?, List<string>)>((changes, []));
            },
            options.DryRun,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the archive comment verbatim (ZIP only), used to give back a foreign comment that a ComicBookInfo write replaced.</summary>
    private Task<FileResult> WriteRawCommentAsync(byte[]? content, WriteTagsOptions options, CancellationToken cancellationToken)
    {
        if (Archiver is null || Format != ArchiveFormat.Zip)
        {
            return Task.FromResult(FileResult.Fail(Path, OperationStatus.WriteFailed, $"Cannot write the archive comment of '{Path}': only ZIP/CBZ archives can be written"));
        }

        var text = content is null ? "" : Encoding.UTF8.GetString(content);
        return WriteLockedAsync(
            options.ExpectedVersion,
            options.PreserveLastWriteTime,
            () =>
            {
                string existing;
                _gate.Wait();
                try
                {
                    existing = Archiver.GetComment();
                }
                finally
                {
                    _gate.Release();
                }

                if (string.Equals(existing, text, StringComparison.Ordinal))
                {
                    return Task.FromResult<(ArchiveChangeSet?, List<string>)>((null, []));
                }

                return Task.FromResult<(ArchiveChangeSet?, List<string>)>((new ArchiveChangeSet { NewComment = text, Verify = a => string.Equals(a.GetComment(), text, StringComparison.Ordinal) }, []));
            },
            options.DryRun,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ArchiveInfo> GetArchiveInfoAsync(ArchiveInfoOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var algorithm = (options.HashAlgorithm ?? "").Trim().ToLowerInvariant();
        var key = $"{options.CalculatePageSizes}|{algorithm}";
        lock (_cacheLock)
        {
            if (_infoCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var names = GetPageNames();
        var warnings = new List<string>();
        var pages = new List<PageImageInfo>();
        FileHash? hash = null;

        if (SeemsToBeAComicArchive())
        {
            if (options.CalculatePageSizes)
            {
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    pages = await Task.Run(() => MeasurePages(names, cancellationToken), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }

                foreach (var page in pages.Where(p => p.Error is not null))
                {
                    warnings.Add($"Page {page.ArchiveIndex} ('{page.EntryName}') is unreadable: {page.Error}");
                }
            }

            if (algorithm.Length > 0 && Archiver is { IsHashable: true })
            {
                if (!FileHashing.SupportedAlgorithms.Contains(algorithm))
                {
                    warnings.Add($"Hash algorithm '{options.HashAlgorithm}' is not supported on this platform; supported: {string.Join(", ", FileHashing.SupportedAlgorithms)}");
                }
                else
                {
                    try
                    {
                        hash = await FileHashing.ComputeAsync(Path, algorithm, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"Failed to calculate the original hash of '{Path}': {ex.Message}");
                    }
                }
            }
        }

        var info = new ArchiveInfo(names, pages, hash, warnings);
        lock (_cacheLock)
        {
            _infoCache[key] = info;
        }

        return info;
    }

    /// <inheritdoc />
    public async Task<GenericMetadata> ApplyArchiveInfoAsync(GenericMetadata metadata, ArchiveInfoOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);

        // The caller's object is never modified (SRC-13).
        var copy = metadata.Clone();
        var names = GetPageNames();
        copy.PageCount = names.Count;
        copy.ApplyDefaultPageList(names);
        if (!SeemsToBeAComicArchive())
        {
            return copy;
        }

        var wantHash = !string.IsNullOrWhiteSpace(options.HashAlgorithm) && (copy.OriginalHash is null || !copy.OriginalHash.IsValid);
        var info = await GetArchiveInfoAsync(
            options with { HashAlgorithm = wantHash ? options.HashAlgorithm : "" },
            cancellationToken).ConfigureAwait(false);

        if (wantHash && info.OriginalHash is not null)
        {
            copy.OriginalHash = info.OriginalHash;
        }

        if (options.CalculatePageSizes)
        {
            foreach (var page in copy.Pages)
            {
                if (page.ByteSize is not null && page.Height is not null && page.Width is not null && page.DoublePage is not null)
                {
                    continue;
                }

                // Unreadable or out-of-range pages keep null values: never size 0 or placeholder dimensions (B-20, B-21).
                if (page.ArchiveIndex < 0 || page.ArchiveIndex >= info.Pages.Count)
                {
                    continue;
                }

                var measured = info.Pages[page.ArchiveIndex];
                if (measured.Error is not null)
                {
                    continue;
                }

                page.ByteSize = measured.ByteSize;
                page.Width = measured.Width;
                page.Height = measured.Height;
                if (options.DetectDoublePages && measured.Width is not null && measured.Height is not null)
                {
                    page.DoublePage = page.IsDoublePage();
                }
            }
        }

        return copy;
    }

    /// <inheritdoc />
    public async Task<FileResult> WriteTagsAsync(GenericMetadata metadata, IReadOnlyList<string> formatIds, WriteTagsOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(formatIds);
        ArgumentNullException.ThrowIfNull(options);

        var formats = new List<IMetadataFormat>();
        foreach (var id in formatIds.Distinct(StringComparer.Ordinal))
        {
            var format = Formats.Find(id);
            if (format is null)
            {
                return FileResult.Fail(Path, OperationStatus.WriteFailed, $"Cannot write tags to '{Path}': unknown metadata format '{id}'");
            }

            if (!format.Enabled)
            {
                return FileResult.Fail(Path, OperationStatus.WriteFailed, $"Cannot write tags to '{Path}': metadata format '{id}' is not enabled");
            }

            if (!formats.Contains(format))
            {
                formats.Add(format);
            }
        }

        if (formats.Count == 0)
        {
            return FileResult.Fail(Path, OperationStatus.Skipped, $"No metadata format selected for '{Path}'") with { Detail = "no-format" };
        }

        return await WriteLockedAsync(
            options.ExpectedVersion,
            options.PreserveLastWriteTime,
            async () =>
            {
                var clone = options.ApplyArchiveInfo
                    ? await ApplyArchiveInfoAsync(metadata, new ArchiveInfoOptions { CalculatePageSizes = true, DetectDoublePages = true, HashAlgorithm = options.HashAlgorithm }, cancellationToken).ConfigureAwait(false)
                    : metadata.Clone();

                var changes = new ArchiveChangeSet();
                var warnings = new List<string>();
                var written = new Dictionary<string, (IMetadataFormat Format, byte[] Data)>(StringComparer.OrdinalIgnoreCase);
                (IMetadataFormat Format, byte[] Data)? commentBlock = null;
                foreach (var format in formats)
                {
                    // Formats sharing one entry (Comic Rack + Comic Info XML): only the highest schema is written.
                    if (formats.Any(o => !ReferenceEquals(o, format)
                        && string.Equals(o.EntryName, format.EntryName, StringComparison.OrdinalIgnoreCase)
                        && (o.SchemaRank > format.SchemaRank || (o.SchemaRank == format.SchemaRank && formats.IndexOf(o) < formats.IndexOf(format)))))
                    {
                        continue;
                    }

                    var existing = await ReadEntryBytesAsync(format, cancellationToken).ConfigureAwait(false);
                    var result = format.Write(clone, existing ?? []);
                    warnings.AddRange(result.Warnings);
                    if (format.StoredInArchiveComment)
                    {
                        var commentChange = BuildCommentChange(format, result.Data, options.OverwriteForeignComment);
                        changes.NewComment = commentChange!.NewComment;
                        commentBlock = (format, result.Data);
                        continue;
                    }

                    changes.Entries[format.EntryName] = result.Data;
                    written[format.EntryName] = (format, result.Data);
                }

                // Re-read and re-parse every written entry in the temp result before it replaces the original (#810/#822).
                changes.Verify = archiver =>
                {
                    if (commentBlock is { } block && !CommentMatches(archiver, block.Format, block.Data))
                    {
                        return false;
                    }

                    foreach (var (entryName, (format, data)) in written)
                    {
                        var name = FindRootEntry(archiver, entryName);
                        if (name is null)
                        {
                            return false;
                        }

                        var stored = archiver.ReadEntry(name);
                        if (!stored.AsSpan().SequenceEqual(data) || !format.IsValid(stored) || !format.Read(stored).Success)
                        {
                            return false;
                        }
                    }

                    return true;
                };
                return (changes, warnings);
            },
            options.DryRun,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<FileResult> RemoveTagsAsync(IReadOnlyList<string> formatIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(formatIds);
        var formats = new List<IMetadataFormat>();
        foreach (var id in formatIds.Distinct(StringComparer.Ordinal))
        {
            if (Formats.Find(id) is not { } format)
            {
                return FileResult.Fail(Path, OperationStatus.WriteFailed, $"Cannot remove tags from '{Path}': unknown metadata format '{id}'");
            }

            formats.Add(format);
        }

        return await WriteLockedAsync(
            null,
            false,
            () =>
            {
                var changes = new ArchiveChangeSet();
                foreach (var format in formats)
                {
                    if (format.StoredInArchiveComment)
                    {
                        if (HasFormatBlock(format))
                        {
                            changes.NewComment = "";
                        }

                        continue;
                    }

                    // Removed whenever the entry exists, even if it cannot be parsed (B-08).
                    if (FindEntryName(format) is not null)
                    {
                        changes.Entries[format.EntryName] = null;
                    }
                }

                if (changes.IsEmpty)
                {
                    return Task.FromResult<(ArchiveChangeSet?, List<string>)>((null, []));
                }

                changes.Verify = archiver => formats.All(f => f.StoredInArchiveComment
                    ? archiver.GetComment().Length == 0 || !f.IsValid(Encoding.UTF8.GetBytes(archiver.GetComment()))
                    : FindRootEntry(archiver, f.EntryName) is null);
                return Task.FromResult<(ArchiveChangeSet?, List<string>)>((changes, []));
            },
            false,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public string GetComment()
    {
        if (Archiver is null)
        {
            return "";
        }

        _gate.Wait();
        try
        {
            return Archiver.GetComment();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Archiver?.Dispose();
        _gate.Dispose();
    }

    private static string? FindRootEntry(IArchiver archiver, string entryName)
    {
        string? found = null;
        foreach (var name in archiver.GetEntryNames())
        {
            if (!name.Contains('/') && string.Equals(name, entryName, StringComparison.OrdinalIgnoreCase))
            {
                found = name; // the last duplicate wins, like on reading
            }
        }

        return found;
    }

    private string? FindEntryName(IMetadataFormat format) =>
        !format.StoredInArchiveComment && Archiver is { SupportsFiles: true } archiver ? FindRootEntry(archiver, format.EntryName) : null;

    /// <summary>True if the format's block exists (entry present, or a valid ComicBookInfo archive comment).</summary>
    private bool HasFormatBlock(IMetadataFormat format) =>
        format.StoredInArchiveComment ? ReadCommentBlock(format) is not null : FindEntryName(format) is not null;

    /// <summary>
    /// UTF-8 bytes of the archive comment when it is a valid block of <paramref name="format"/> (ZIP and RAR only, comment
    /// decoded tolerantly, SRC-09); null otherwise. A comment of another kind is NOT a block and is never touched.
    /// </summary>
    private byte[]? ReadCommentBlock(IMetadataFormat format)
    {
        if (Archiver is not { SupportsComment: true } archiver || Format is not (ArchiveFormat.Zip or ArchiveFormat.Rar))
        {
            return null;
        }

        string comment;
        _gate.Wait();
        try
        {
            comment = archiver.GetComment();
        }
        finally
        {
            _gate.Release();
        }

        if (comment.Length == 0)
        {
            return null;
        }

        var bytes = Encoding.UTF8.GetBytes(comment);
        return bytes.Length <= MaxTagBytes && format.IsValid(bytes) ? bytes : null;
    }

    /// <summary>
    /// Change set that stores <paramref name="content"/> as archive comment (null removes a block of the format). Only ZIP can
    /// be written; a foreign comment is kept unless <paramref name="overwriteForeign"/>; a comment over 65535 bytes is refused
    /// instead of being cut (the JSON would be broken). Returns null if nothing changes.
    /// </summary>
    private ArchiveChangeSet? BuildCommentChange(IMetadataFormat format, byte[]? content, bool overwriteForeign)
    {
        if (Archiver is null || Format != ArchiveFormat.Zip)
        {
            if (content is null)
            {
                return null;
            }

            throw new ArchiveWriteException(Path, $"{format.DisplayName} tags are stored in the archive comment and can only be written to ZIP/CBZ");
        }

        var current = ReadCommentBlock(format);
        if (content is null)
        {
            return current is null ? null : new ArchiveChangeSet { NewComment = "", Verify = a => a.GetComment().Length == 0 };
        }

        if (content.Length > ComicBookInfoFormat.MaxCommentBytes)
        {
            throw new ArchiveWriteException(Path, $"{format.DisplayName} data is {content.Length} bytes; a ZIP comment holds at most {ComicBookInfoFormat.MaxCommentBytes}");
        }

        if (current is null && !overwriteForeign)
        {
            string existing;
            _gate.Wait();
            try
            {
                existing = Archiver.GetComment();
            }
            finally
            {
                _gate.Release();
            }

            if (existing.Length > 0)
            {
                throw new ForeignCommentException(Path);
            }
        }

        return new ArchiveChangeSet { NewComment = Encoding.UTF8.GetString(content), Verify = a => CommentMatches(a, format, content) };
    }

    private static bool CommentMatches(IArchiver archiver, IMetadataFormat format, byte[] data)
    {
        var stored = Encoding.UTF8.GetBytes(archiver.GetComment());
        return stored.AsSpan().SequenceEqual(data) && format.IsValid(stored) && format.Read(stored).Success;
    }

    /// <summary>The archive has a comment that is not a block of the requested format (never overwritten silently).</summary>
    private sealed class ForeignCommentException(string path) : Exception($"'{path}' has an archive comment that is not ComicBookInfo; it was not overwritten");

    private async Task<byte[]?> ReadEntryBytesAsync(IMetadataFormat format, CancellationToken cancellationToken)
    {
        if (Archiver is null)
        {
            return null;
        }

        if (format.StoredInArchiveComment)
        {
            return await Task.Run(() => ReadCommentBlock(format), cancellationToken).ConfigureAwait(false);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                () =>
                {
                    var name = FindEntryName(format);
                    if (name is null)
                    {
                        return null;
                    }

                    var data = Archiver.ReadEntry(name, cancellationToken);
                    return data.Length > MaxTagBytes
                        ? throw new ArchiveReadException(Path, $"metadata entry is larger than {MaxTagBytes} bytes", name)
                        : data;
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private List<PageImageInfo> MeasurePages(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var results = new PageImageInfo?[names.Count];
        var indices = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < names.Count; i++)
        {
            if (!indices.TryGetValue(names[i], out var list))
            {
                indices[names[i]] = list = [];
            }

            list.Add(i);
        }

        void Measure(string name, Stream content)
        {
            PageImageInfo info;
            try
            {
                var head = new byte[ImageHeaderReader.HeaderWindow];
                var filled = 0;
                long total = 0;
                var scratch = new byte[81920];
                int read;
                while ((read = content.Read(scratch, 0, scratch.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    total += read;
                    var room = Math.Min(read, head.Length - filled);
                    if (room > 0)
                    {
                        Array.Copy(scratch, 0, head, filled, room);
                        filled += room;
                    }
                }

                var ok = ImageHeaderReader.TryGetSize(head.AsSpan(0, filled), out var w, out var h);
                info = new PageImageInfo(0, name, total, ok ? w : null, ok ? h : null, null);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ComicBaeqqerException)
            {
                info = new PageImageInfo(0, name, null, null, null, ex.Message);
            }

            foreach (var index in indices[name])
            {
                results[index] ??= info with { ArchiveIndex = index };
            }
        }

        if (Archiver is ZipArchiver or FolderArchiver)
        {
            foreach (var name in indices.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // ReadEntry verifies the CRC, so a damaged page is reported as unreadable (B-20).
                    using var stream = new MemoryStream(Archiver.ReadEntry(name, cancellationToken), writable: false);
                    Measure(name, stream);
                }
                catch (ComicBaeqqerException ex)
                {
                    foreach (var index in indices[name])
                    {
                        results[index] ??= new PageImageInfo(index, name, null, null, null, ex.Message);
                    }
                }
            }
        }
        else
        {
            // Solid archives: one forward pass instead of N random reads (fixes O(n^2), §7.5).
            foreach (var (name, content) in Archiver!.ReadAllEntries(cancellationToken))
            {
                if (indices.ContainsKey(name))
                {
                    Measure(name, content);
                }
            }
        }

        return [.. results.Select((r, i) => r ?? new PageImageInfo(i, names[i], null, null, null, "page was not found while scanning the archive"))];
    }

    private ArchiveCapabilities ComputeCapabilities()
    {
        var canRename = Policy.Check(Path, FileAccessKind.Write).Allowed;
        if (Archiver is null)
        {
            var reason = Detection.Error ?? (Detection.Format == ArchiveFormat.Unknown
                ? "unknown or unsupported archive format"
                : Detection.ReadOnlyReason is { } failure && failure.StartsWith(OpenFailurePrefix, StringComparison.Ordinal)
                    ? failure
                    : $"{Detection.Format} archives cannot be opened (7-Zip is not available)");
            _readFailure = Detection.Error;
            return new ArchiveCapabilities(false, false, false, canRename, reason, reason);
        }

        try
        {
            // The file was detected a moment ago; if it vanishes while listing it is most likely being replaced by an
            // atomic tag write of another operation (File.Replace window under load), so wait for it a little longer.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    _ = Archiver.GetEntryNames();
                    break;
                }
                catch (ArchiveReadException ex) when (attempt < 20 && ex.InnerException is FileNotFoundException or DirectoryNotFoundException)
                {
                    Thread.Sleep(50);
                }
            }

            if (Archiver is ZipArchiver { HasEncryptedEntries: true } or SevenZip.SevenZipArchiver { IsEncrypted: true })
            {
                const string encrypted = "password protected archive";
                return new ArchiveCapabilities(false, false, false, canRename, encrypted, encrypted);
            }

            string? readOnly;
            if (!Archiver.IsWritable)
            {
                readOnly = Archiver.ReadOnlyReason ?? Detection.ReadOnlyReason ?? "archive format is read-only";
            }
            else if (Format == ArchiveFormat.Folder)
            {
                var check = Policy.Check(Path, FileAccessKind.Write);
                readOnly = check.Allowed ? null : check.DenialReason;
            }
            else
            {
                readOnly = Policy.GetWriteBlockReason(Path);
            }

            return new ArchiveCapabilities(true, readOnly is null, Format == ArchiveFormat.Rar, canRename, null, readOnly);
        }
        catch (ArchiveReadException ex)
        {
            _readFailure = ex.Message;
            return new ArchiveCapabilities(false, false, false, canRename, ex.Message, ex.Message);
        }
    }

    /// <summary>
    /// Shared write path: capability checks, path lock, concurrent-change check, one atomic verified rewrite, events.
    /// <paramref name="build"/> prepares the change set while the lock is held;
    /// a null change set means "nothing to do".
    /// </summary>
    private async Task<FileResult> WriteLockedAsync(
        FileVersion? expectedVersion,
        bool preserveLastWriteTime,
        Func<Task<(ArchiveChangeSet? Changes, List<string> Warnings)>> build,
        bool dryRun,
        CancellationToken cancellationToken,
        string verb = WriteTagsVerb)
    {
        var caps = GetCapabilities();
        if (!caps.CanRead)
        {
            var status = _readFailure is not null ? OperationStatus.ReadFailed : OperationStatus.Unsupported;
            return FileResult.Fail(Path, status, $"Cannot {verb} '{Path}': {caps.UnsupportedReason}");
        }

        if (caps.NeedsConversionToWrite)
        {
            return FileResult.Fail(Path, OperationStatus.Unsupported, $"Cannot {verb} '{Path}': {caps.ReadOnlyReason}") with { Detail = "needs-conversion" };
        }

        if (!caps.CanWriteTags)
        {
            return FileResult.Fail(Path, OperationStatus.Skipped, $"Cannot {verb} '{Path}': {caps.ReadOnlyReason}") with { Detail = "read-only" };
        }

        try
        {
            Policy.EnsureAllowed(Path, FileAccessKind.Write);
            await using var pathLock = await Locks.AcquireAsync(Path, cancellationToken).ConfigureAwait(false);

            if (expectedVersion is not null && !Equals(FileVersion.Of(Path), expectedVersion))
            {
                return FileResult.Fail(Path, OperationStatus.WriteFailed, $"'{Path}' was modified since it was loaded; nothing was written") with { Detail = "modified-externally" };
            }

            var (changes, warnings) = await build().ConfigureAwait(false);
            if (changes is null)
            {
                return FileResult.Ok(Path) with { Detail = "unchanged", Warnings = warnings };
            }

            if (dryRun)
            {
                return FileResult.Fail(Path, OperationStatus.Skipped, $"Dry run: '{Path}' was not modified") with { Detail = "dry-run", Warnings = warnings };
            }

            changes.PreserveLastWriteTime = preserveLastWriteTime;
            using var writeSpan = ComicTelemetry.Start("archive write");
            writeSpan?.SetTag("archive.format", Format.ToString());
            ComicTelemetry.SetFile(writeSpan, Path);
            var verifyInner = changes.Verify;
            if (verifyInner is not null)
            {
                changes.Verify = archiver =>
                {
                    using var verifySpan = ComicTelemetry.Start("archive verify");
                    var ok = false;
                    try
                    {
                        ok = verifyInner(archiver);
                        return ok;
                    }
                    finally
                    {
                        verifySpan?.SetTag("verify.ok", ok);
                        if (!ok)
                        {
                            verifySpan?.SetStatus(ActivityStatusCode.Error, "verification failed");
                        }
                    }
                };
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Task.Run(() => Archiver!.WriteChanges(changes, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ComicTelemetry.SetError(writeSpan, ex);
                throw;
            }
            finally
            {
                _gate.Release();
            }

            lock (_cacheLock)
            {
                _pageNames = null;
                _infoCache.Clear();
                _version = FileVersion.Of(Path);
            }

            Events.Publish(new FileEvent(FileEventKind.Changed, Path));
            return FileResult.Ok(Path) with { Warnings = warnings };
        }
        catch (OperationCanceledException)
        {
            return FileResult.Fail(Path, OperationStatus.Cancelled, verb == WriteTagsVerb ? $"Writing tags to '{Path}' was cancelled" : $"Changing pages of '{Path}' was cancelled");
        }
        catch (PageOperationRejectedException ex)
        {
            return FileResult.Fail(Path, OperationStatus.Skipped, $"Cannot change pages of '{Path}': {ex.Message}") with { Detail = "rejected" };
        }
        catch (ForeignCommentException ex)
        {
            return FileResult.Fail(Path, OperationStatus.Skipped, ex.Message) with { Detail = "foreign-comment" };
        }
        catch (ArchiveWriteException ex)
        {
            return FileResult.Fail(Path, OperationStatus.WriteFailed, ex.Message);
        }
        catch (ArchiveReadException ex)
        {
            return FileResult.Fail(Path, OperationStatus.ReadFailed, ex.Message);
        }
        catch (FileAccessDeniedException ex)
        {
            return FileResult.Fail(Path, OperationStatus.Skipped, ex.Message) with { Detail = "read-only" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return FileResult.Fail(Path, OperationStatus.WriteFailed, $"Cannot {verb} '{Path}': {ex.Message}");
        }
    }
}

/// <summary>Default <see cref="IComicArchiveFactory"/> (module core-archives).</summary>
public sealed class ComicArchiveFactory : IComicArchiveFactory
{
    /// <summary>Creates the factory.</summary>
    public ComicArchiveFactory(
        IArchiveDetector detector,
        IEnumerable<IArchiverFactory> archiverFactories,
        IMetadataFormatRegistry formats,
        IFileAccessPolicy policy,
        IPathLockProvider locks,
        ISafeFileOperations fileOperations,
        IFileEventBus events)
    {
        Events = events;
        Detector = detector;
        ArchiverFactories = [.. archiverFactories];
        Formats = formats;
        Policy = policy;
        Locks = locks;
        FileOperations = fileOperations;
    }

    /// <summary>Detector.</summary>
    public IArchiveDetector Detector { get; }

    /// <summary>Archiver factories in registration order.</summary>
    public IReadOnlyList<IArchiverFactory> ArchiverFactories { get; }

    /// <summary>Format registry.</summary>
    public IMetadataFormatRegistry Formats { get; }

    /// <summary>File access policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Locks.</summary>
    public IPathLockProvider Locks { get; }

    /// <summary>Atomic file operations.</summary>
    public ISafeFileOperations FileOperations { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public IComicArchive Open(string path)
    {
        var full = Policy.EnsureAllowed(path, FileAccessKind.Read);
        using var openSpan = ComicTelemetry.Start("archive open");
        ComicTelemetry.SetFile(openSpan, full);
        var detection = Detector.Detect(full);
        openSpan?.SetTag("archive.format", detection.Format.ToString());
        if (detection.Format == ArchiveFormat.Unknown && detection.Error == "file not found" && Locks.IsLocked(full))
        {
            // Another operation is rewriting this very file (File.Replace leaves a window in which the name does not resolve; under heavy
            // load it can outlast the detector's short retry). Wait for its path lock (bounded: the caller may hold it itself) and look again.
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                var held = Locks.TryAcquireAsync(full, TimeSpan.FromSeconds(5), wait.Token).AsTask().GetAwaiter().GetResult();
                if (held is not null)
                {
                    held.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    detection = Detector.Detect(full);
                }
            }
            catch (OperationCanceledException)
            {
                // keep the first result
            }
        }

        IArchiver? archiver = null;
        if (detection.Format != ArchiveFormat.Unknown)
        {
            var factory = ArchiverFactories.FirstOrDefault(f => f.Formats.Contains(detection.Format));
            if (factory is not null)
            {
                try
                {
                    archiver = factory.Open(full, detection.Format);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A broken or not yet available archiver (e.g. 7-Zip) must not make Open throw: the capabilities say why.
                    detection = detection with { ReadOnlyReason = $"{ComicArchive.OpenFailurePrefix}{detection.Format} archive: {ex.Message}" };
                }
            }
        }

        return new ComicArchive(full, detection, archiver, Formats, Policy, Locks, FileOperations, Events);
    }
}
