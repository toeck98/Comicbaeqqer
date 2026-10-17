using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Archives.SevenZip;

/// <summary>
/// RAR/CBR (read-only), 7z/CB7 and TAR/CBT (read + write) through the 7-Zip console tool (docs/plans/01-7zip-integration.md
/// "Befehle"): listing via <c>l -slt</c>, single entries (ComicInfo.xml, cover) via <c>e -so</c>, page access and full scans via
/// <see cref="IExtractCache"/>; writes (7z/tar) on a temp copy in the same folder: <c>d</c> + <c>a</c>, verify, atomic replace.
/// Encrypted archives -> "passwortgeschützt – nicht unterstützt". 7-Zip unavailable -> every read throws
/// <see cref="ArchiveReadException"/> whose inner <see cref="SevenZipException"/> has <see cref="SevenZipErrorKind.NotAvailable"/>.
/// Module core-archives.
/// </summary>
public sealed class SevenZipArchiver : IArchiver
{
    private SevenZipListing? _listing;
    private IReadOnlyList<string>? _names;
    private FileVersion? _version;

    /// <summary>Creates the archiver (no I/O).</summary>
    public SevenZipArchiver(string path, ArchiveFormat format, ISevenZipRunner runner, IExtractCache extractCache)
    {
        Path = path;
        Format = format;
        Runner = runner;
        ExtractCache = extractCache;
    }

    /// <summary>7-Zip runner.</summary>
    public ISevenZipRunner Runner { get; }

    /// <summary>Extract cache.</summary>
    public IExtractCache ExtractCache { get; }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveFormat Format { get; }

    /// <inheritdoc />
    public string Name => Format switch
    {
        ArchiveFormat.Rar => "RAR",
        ArchiveFormat.SevenZip => "7Z",
        ArchiveFormat.Tar => "TAR",
        _ => Format.ToString(),
    };

    /// <inheritdoc />
    public string PreferredExtension => Format switch
    {
        ArchiveFormat.Rar => ".cbr",
        ArchiveFormat.SevenZip => ".cb7",
        ArchiveFormat.Tar => ".cbt",
        _ => "",
    };

    /// <inheritdoc />
    public bool IsHashable => true;

    /// <inheritdoc />
    public bool SupportsComment => Format == ArchiveFormat.Rar;

    /// <inheritdoc />
    public bool SupportsFiles => true;

    /// <inheritdoc />
    public bool IsWritable
    {
        get
        {
            EnsureStatusChecked();
            return Format != ArchiveFormat.Rar && Runner.Status.Supports(Format);
        }
    }

    /// <inheritdoc />
    public string? ReadOnlyReason
    {
        get
        {
            EnsureStatusChecked();
            if (Format == ArchiveFormat.Rar)
            {
                return "RAR cannot be written (7-Zip cannot create RAR); convert to CBZ or CB7";
            }

            var status = Runner.Status;
            if (!status.Available)
            {
                return status.Message ?? "7-Zip is not configured";
            }

            return status.Supports(Format) ? null : $"this 7-Zip build cannot handle {Name} archives";
        }
    }

    /// <summary>Archive type reported by 7-Zip ("Rar5", "7z", "tar" ...), null before the first listing.</summary>
    public string? ListingType => _listing?.Type;

    /// <summary>True if the archive contains encrypted entries ("passwortgeschützt – nicht unterstützt"); lists the archive if needed.</summary>
    public bool IsEncrypted => EnsureListing().IsEncrypted;

    /// <inheritdoc />
    public IReadOnlyList<string> GetEntryNames() =>
        _names ??= [.. EnsureListing().Entries.Where(e => !e.IsDirectory).Select(e => e.Path)];

    /// <inheritdoc />
    public byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default)
    {
        var entry = FindEntry(entryName);
        if (entry.Encrypted)
        {
            throw PasswordProtected(entryName);
        }

        if (entry.Size > ZipArchiver.MaxEntryBytes)
        {
            throw new ArchiveReadException(Path, $"entry is too large ({entry.Size} bytes, limit {ZipArchiver.MaxEntryBytes})", entryName);
        }

        if (entry.Size == 0)
        {
            return [];
        }

        if (entry.Path.StartsWith('@'))
        {
            // "@name" would be taken as a 7-Zip list file on the command line: read it from the extracted copy instead.
            using var stream = OpenEntry(entryName);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        try
        {
            return Runner.ReadEntryAsync(Path, entry.Path, ZipArchiver.MaxEntryBytes, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (SevenZipException ex)
        {
            throw Wrap(ex, entryName);
        }
    }

    /// <inheritdoc />
    public Stream OpenEntry(string entryName)
    {
        var entry = FindEntry(entryName);
        if (entry.Encrypted)
        {
            throw PasswordProtected(entryName);
        }

        var directory = ExtractedDirectory(CancellationToken.None);
        return OpenExtracted(directory, entry.Path, entryName);
    }

    /// <inheritdoc />
    public string GetComment()
    {
        // RAR archive comment from the "Comment = ..." header line of the listing (read only; ComicBookInfo, plan 09 9.3).
        if (Format != ArchiveFormat.Rar)
        {
            return "";
        }

        try
        {
            return EnsureListing().Comment;
        }
        catch (ArchiveReadException)
        {
            return "";
        }
    }

    /// <inheritdoc />
    public void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (!IsWritable)
        {
            throw new ArchiveWriteException(Path, ReadOnlyReason ?? "archive format is read-only");
        }

        if (changes.IsEmpty)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            SevenZipRewriter.Apply(this, changes, cancellationToken);
        }
        finally
        {
            // the file changed (or may have): listings and the version snapshot are stale
            _listing = null;
            _names = null;
            _version = null;
        }
    }

    /// <inheritdoc />
    public IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default)
    {
        var listing = EnsureListing();
        var directory = ExtractedDirectory(cancellationToken);
        foreach (var entry in listing.Entries.Where(e => !e.IsDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Encrypted)
            {
                throw PasswordProtected(entry.Path);
            }

            using var stream = OpenExtracted(directory, entry.Path, entry.Path);
            yield return (entry.Path, stream);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private void EnsureStatusChecked()
    {
        if (Runner.Status.CheckedUtc == DateTimeOffset.MinValue)
        {
            try
            {
                Runner.CheckAsync(CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // the status then stays "not available" with the reason
            }
        }
    }

    private SevenZipListing EnsureListing()
    {
        if (_listing is not null)
        {
            return _listing;
        }

        EnsureStatusChecked();
        var status = Runner.Status;
        if (!status.Available)
        {
            var reason = status.Message ?? "7-Zip is not available";
            throw new ArchiveReadException(Path, reason, null, new SevenZipException(Path, SevenZipErrorKind.NotAvailable, $"Cannot process '{Path}': {reason}"));
        }

        if (!status.Supports(Format))
        {
            var reason = $"this 7-Zip build cannot read {Name} archives ({status.Message}); a full 7z.exe/7zz is needed";
            throw new ArchiveReadException(Path, reason, null, new SevenZipException(Path, SevenZipErrorKind.NotAvailable, $"Cannot process '{Path}': {reason}"));
        }

        _version = FileVersion.Of(Path) ?? throw new ArchiveReadException(Path, "file not found", null, new FileNotFoundException("file not found", Path));
        try
        {
            _listing = Runner.ListAsync(Path, CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (SevenZipException ex)
        {
            throw Wrap(ex, null);
        }

        return _listing;
    }

    private SevenZipListEntry FindEntry(string entryName)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        var wanted = entryName.Replace('\\', '/');
        var entries = EnsureListing().Entries;
        var found = entries.LastOrDefault(e => !e.IsDirectory && string.Equals(e.Path, wanted, StringComparison.Ordinal))
            ?? entries.LastOrDefault(e => !e.IsDirectory && string.Equals(e.Path, wanted, StringComparison.OrdinalIgnoreCase));
        return found ?? throw new ArchiveReadException(Path, "entry not found in the archive", entryName);
    }

    private string ExtractedDirectory(CancellationToken cancellationToken)
    {
        EnsureListing();
        try
        {
            return ExtractCache.GetExtractedDirectoryAsync(Path, _version!, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (SevenZipException ex)
        {
            throw Wrap(ex, null);
        }
    }

    /// <summary>Opens an extracted entry; its path must stay inside the extracted directory (zip-slip, SRC-10).</summary>
    private FileStream OpenExtracted(string directory, string entryPath, string entryName)
    {
        var root = System.IO.Path.GetFullPath(directory).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, entryPath.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(root, comparison))
        {
            throw new ArchiveReadException(Path, "suspicious archive: the entry points outside the extraction directory", entryName);
        }

        try
        {
            return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
        }
        catch (FileNotFoundException ex)
        {
            throw new ArchiveReadException(Path, "the entry was not extracted (name not representable on this file system?)", entryName, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, $"the extracted entry could not be opened ({ex.Message})", entryName, ex);
        }
    }

    private ArchiveReadException PasswordProtected(string entryName) =>
        new(Path, "password protected archive (not supported)", entryName, new SevenZipException(Path, SevenZipErrorKind.PasswordProtected, $"Archive '{Path}' is password protected (not supported)"));

    private ArchiveReadException Wrap(SevenZipException ex, string? entryName) =>
        ex.Kind == SevenZipErrorKind.PasswordProtected
            ? new ArchiveReadException(Path, "password protected archive (not supported)", entryName, ex)
            : new ArchiveReadException(Path, ex.Message, entryName, ex);
}

/// <summary>Factory for <see cref="SevenZipArchiver"/> (complete).</summary>
public sealed class SevenZipArchiverFactory(ISevenZipRunner runner, IExtractCache extractCache) : IArchiverFactory
{
    /// <inheritdoc />
    public IReadOnlySet<ArchiveFormat> Formats { get; } = new HashSet<ArchiveFormat> { ArchiveFormat.Rar, ArchiveFormat.SevenZip, ArchiveFormat.Tar };

    /// <inheritdoc />
    public IArchiver Open(string path, ArchiveFormat format) => new SevenZipArchiver(path, format, runner, extractCache);
}
