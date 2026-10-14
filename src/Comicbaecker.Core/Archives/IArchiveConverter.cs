using Comicbaecker.Core.Archives.SevenZip;
using Comicbaecker.Core.FileSystem;
using Comicbaecker.Core.Results;

namespace Comicbaecker.Core.Archives;

/// <summary>Writable target formats of a conversion (plan 01: default CBZ, CB7 selectable in the settings).</summary>
public enum ConversionTargetFormat
{
    /// <summary>ZIP/CBZ (in-process).</summary>
    Cbz,

    /// <summary>7z/CB7 (through 7-Zip).</summary>
    Cb7,
}

/// <summary>Options of "Als CBZ exportieren / konvertieren" (spec 08 §8 export window, spec 07 §6.11, plan 01).</summary>
public sealed record ArchiveConversionOptions
{
    /// <summary>Target format (default CBZ).</summary>
    public ConversionTargetFormat TargetFormat { get; init; } = ConversionTargetFormat.Cbz;

    /// <summary>
    /// What to do when the target name exists: <see cref="ConflictPolicy.Fail"/> = skip ONLY if it exists (fixes GM-08),
    /// <see cref="ConflictPolicy.CreateUnique"/> = " (n)" suffix. Overwrite is not offered in the UI.
    /// </summary>
    public ConflictPolicy Conflict { get; init; } = ConflictPolicy.CreateUnique;

    /// <summary>Delete the original after the new file was verified (setting "Original nach erfolgreicher Konvertierung löschen", default off; folders only after an extra confirmation).</summary>
    public bool DeleteOriginal { get; init; }

    /// <summary>Target directory; null = next to the original. Must be inside a writable root (export from read-only roots into writable ones is allowed).</summary>
    public string? TargetDirectory { get; init; }

    /// <summary>
    /// Content already in the target format but with a wrong extension (#820): true = fix by renaming (atomic move, no
    /// re-pack); false = skip. Correct ".cbz" ZIPs (or ".cb7" 7z) are always skipped (status Skipped, Detail "already-target-format").
    /// </summary>
    public bool FixExtensionOnly { get; init; } = true;
}

/// <summary>
/// Converts/exports any readable comic to CBZ or CB7 (docs/spec/03-archives.md §4.11 "Port", spec 08 §1.15 "Port (fixes)",
/// spec 07 §6.11, docs/plans/01-7zip-integration.md "Konvertieren nach CBZ/CB7"): target name replaces only KNOWN archive
/// extensions (.cbr .rar .cb7 .7z .cbt .tar .cbz .zip) and appends the extension for folders (GM-10, CLI-12); extracts via 7-Zip
/// into a temp directory when needed (zip-slip checked, SRC-10), writes the target as temp file in the target directory
/// (natural page order kept, ComicInfo.xml kept), verifies (entry count + full read/CRC), moves into place (B-22, #696);
/// deletes the original only after verification; publishes FileEventKind.Created and (with delete) Moved(old, new) so
/// projects/index follow the file. Returns Success (NewPath set), Skipped (Detail set), ReadFailed, WriteFailed or Unsupported.
/// Module core-archives.
/// </summary>
public interface IArchiveConverter
{
    /// <summary>Converts one comic.</summary>
    Task<FileResult> ConvertAsync(string sourcePath, ArchiveConversionOptions options, CancellationToken cancellationToken);

    /// <summary>Target path that would be used (preview / conflict display), without modifying anything.</summary>
    string GetTargetPath(string sourcePath, ArchiveConversionOptions options);
}

/// <summary>Default <see cref="IArchiveConverter"/> (module core-archives).</summary>
public sealed class ArchiveConverter : IArchiveConverter
{
    /// <summary>Creates the converter.</summary>
    public ArchiveConverter(IComicArchiveFactory archives, ISevenZipRunner sevenZip, ISafeFileOperations fileOperations, IPathLockProvider locks, IFileEventBus events)
    {
        Archives = archives;
        SevenZip = sevenZip;
        FileOperations = fileOperations;
        Locks = locks;
        Events = events;
    }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>7-Zip (extraction / CB7 creation).</summary>
    public ISevenZipRunner SevenZip { get; }

    /// <summary>Atomic file operations.</summary>
    public ISafeFileOperations FileOperations { get; }

    /// <summary>Per-path locks.</summary>
    public IPathLockProvider Locks { get; }

    /// <summary>File events.</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public Task<FileResult> ConvertAsync(string sourcePath, ArchiveConversionOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (Konvertieren), docs/spec/03-archives.md §4.11, docs/spec/08-gui-main-window.md §1.15, B-22, GM-08, GM-10");

    /// <inheritdoc />
    public string GetTargetPath(string sourcePath, ArchiveConversionOptions options) =>
        throw new NotImplementedException("core-archives: see docs/spec/08-gui-main-window.md §1.15, GM-10, CLI-12");
}
