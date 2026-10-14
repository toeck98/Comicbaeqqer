namespace Comicbaecker.Core.Archives.SevenZip;

/// <summary>
/// RAR/CBR (read-only), 7z/CB7 and TAR/CBT (read + write) through the 7-Zip console tool (docs/plans/01-7zip-integration.md
/// "Befehle"): listing via <c>l -slt</c>, single entries (ComicInfo.xml, cover) via <c>e -so</c>, page access and full scans via
/// <see cref="IExtractCache"/>; writes (7z/tar) on a temp copy in the same folder: <c>d</c> + <c>a</c>, verify, atomic replace.
/// Encrypted archives -> "passwortgeschützt – nicht unterstützt". 7-Zip unavailable -> every method throws
/// <see cref="SevenZipException"/> with <see cref="SevenZipErrorKind.NotAvailable"/>. Module core-sevenzip.
/// </summary>
public sealed class SevenZipArchiver : IArchiver
{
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
    public bool SupportsComment => false;

    /// <inheritdoc />
    public bool SupportsFiles => true;

    /// <inheritdoc />
    public bool IsWritable => Format != ArchiveFormat.Rar && Runner.Status.Available;

    /// <inheritdoc />
    public string? ReadOnlyReason => Format == ArchiveFormat.Rar
        ? "RAR cannot be written (7-Zip cannot create RAR); convert to CBZ or CB7"
        : Runner.Status.Available ? null : "7-Zip is not configured";

    /// <inheritdoc />
    public IReadOnlyList<string> GetEntryNames() => throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Inhalt auflisten)");

    /// <inheritdoc />
    public byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default) => throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Eine Datei lesen)");

    /// <inheritdoc />
    public Stream OpenEntry(string entryName) => throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Seiten anzeigen)");

    /// <inheritdoc />
    public string GetComment() => "";

    /// <inheritdoc />
    public void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default) => throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (ComicInfo.xml schreiben, Tags löschen)");

    /// <inheritdoc />
    public IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default) => throw new NotImplementedException("core-sevenzip: see docs/plans/01-7zip-integration.md (Entpack-Cache)");

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

/// <summary>Factory for <see cref="SevenZipArchiver"/> (complete).</summary>
public sealed class SevenZipArchiverFactory(ISevenZipRunner runner, IExtractCache extractCache) : IArchiverFactory
{
    /// <inheritdoc />
    public IReadOnlySet<ArchiveFormat> Formats { get; } = new HashSet<ArchiveFormat> { ArchiveFormat.Rar, ArchiveFormat.SevenZip, ArchiveFormat.Tar };

    /// <inheritdoc />
    public IArchiver Open(string path, ArchiveFormat format) => new SevenZipArchiver(path, format, runner, extractCache);
}
