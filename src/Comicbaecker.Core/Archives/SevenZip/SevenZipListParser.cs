namespace Comicbaecker.Core.Archives.SevenZip;

/// <summary>One entry of a <c>7z l -slt</c> listing.</summary>
/// <param name="Path">Entry path as printed (normalised to '/' separators by the parser).</param>
/// <param name="Size">Uncompressed size (null if not printed).</param>
/// <param name="IsDirectory">Directory flag (Folder = + or attribute D).</param>
/// <param name="Encrypted">Encrypted = +.</param>
/// <param name="Attributes">Raw attribute text.</param>
/// <param name="Modified">Modification time if parsable.</param>
public sealed record SevenZipListEntry(string Path, long? Size, bool IsDirectory, bool Encrypted, string? Attributes, DateTime? Modified);

/// <summary>Parsed listing of an archive.</summary>
/// <param name="ArchivePath">Archive.</param>
/// <param name="Type">Archive type from the "Type = ..." header line ("Rar5", "7z", "tar", "zip" ...).</param>
/// <param name="IsSolid">Solid archive ("Solid = +").</param>
/// <param name="Entries">Entries in archive order.</param>
public sealed record SevenZipListing(string ArchivePath, string? Type, bool IsSolid, IReadOnlyList<SevenZipListEntry> Entries)
{
    /// <summary>True if any entry is encrypted ("passwortgeschützt – nicht unterstützt").</summary>
    public bool IsEncrypted => Entries.Any(e => e.Encrypted);

    /// <summary>Sum of the uncompressed sizes (zip-bomb check before extraction).</summary>
    public long TotalSize => Entries.Sum(e => e.Size ?? 0);
}

/// <summary>
/// Pure parser of <c>7z l -slt [-ba]</c> output (Path/Size/Attributes/Encrypted/Type/Solid blocks; works with and without
/// -ba; Windows 7z, Linux 7zz and p7zip variants; umlauts/spaces/brackets in names). Unit-tested with recorded fixtures,
/// no installed 7-Zip needed (plan 01 "Tests"). Module core-archives.
/// </summary>
public static class SevenZipListParser
{
    /// <summary>Parses the listing text.</summary>
    public static SevenZipListing Parse(string archivePath, string output) =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (Befehle: Inhalt auflisten, Tests)");
}
