using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Archives;

/// <summary>Implementation of <see cref="ArchiveConverter"/> (docs/plans/01-7zip-integration.md "Konvertieren", spec 03 §4.11, spec 08 §1.15).</summary>
public sealed partial class ArchiveConverter
{
    private static readonly string[] KnownExtensions = [".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar", ".cbz", ".zip"];

    private sealed record Staged(long Length, byte[] Hash);

    /// <inheritdoc />
    public async Task<FileResult> ConvertAsync(string sourcePath, ArchiveConversionOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var source = System.IO.Path.GetFullPath(sourcePath);
        var isFolder = Directory.Exists(source);
        if (!isFolder && !File.Exists(source))
        {
            return FileResult.Fail(source, OperationStatus.ReadFailed, $"Cannot convert '{source}': the file does not exist");
        }

        await using var sourceLock = await Locks.AcquireAsync(source, cancellationToken).ConfigureAwait(false);
        try
        {
            return await ConvertLockedAsync(source, isFolder, options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ComicBaeqqerException ex)
        {
            return FileResult.Fail(source, ex.Status, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return FileResult.Fail(source, OperationStatus.WriteFailed, $"Cannot convert '{source}': {ex.Message}");
        }
    }

    /// <inheritdoc />
    public string GetTargetPath(string sourcePath, ArchiveConversionOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        ArgumentNullException.ThrowIfNull(options);
        var desired = DesiredPath(System.IO.Path.GetFullPath(sourcePath), options);
        if (options.Conflict == ConflictPolicy.CreateUnique && (File.Exists(desired) || Directory.Exists(desired)))
        {
            return FileOperations.GetUniquePath(desired);
        }

        return desired;
    }

    private static string TargetExtension(ConversionTargetFormat format) => format == ConversionTargetFormat.Cb7 ? ".cb7" : ".cbz";

    /// <summary>Name without conflict handling: only KNOWN archive extensions are replaced, everything else (folders, "v1.5") gets the extension appended (GM-10, CLI-12).</summary>
    private static string DesiredPath(string source, ArchiveConversionOptions options)
    {
        var trimmed = source.Length > 3 ? source.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) : source;
        var name = System.IO.Path.GetFileName(trimmed);
        var extension = System.IO.Path.GetExtension(name);
        var stem = !Directory.Exists(trimmed) && KnownExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) ? name[..^extension.Length] : name;
        var directory = string.IsNullOrWhiteSpace(options.TargetDirectory)
            ? System.IO.Path.GetDirectoryName(trimmed)!
            : System.IO.Path.GetFullPath(options.TargetDirectory);
        return System.IO.Path.Combine(directory, stem + TargetExtension(options.TargetFormat));
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task<FileResult> ConvertLockedAsync(string source, bool isFolder, ArchiveConversionOptions options, CancellationToken cancellationToken)
    {
        var desired = DesiredPath(source, options);
        var desiredExists = File.Exists(desired) || Directory.Exists(desired);
        var targetFormat = options.TargetFormat == ConversionTargetFormat.Cb7 ? ArchiveFormat.SevenZip : ArchiveFormat.Zip;

        IArchiver? archiver;
        ArchiveFormat format;
        IComicArchive? comic = null;
        try
        {
            comic = Archives.Open(source);
            var capabilities = comic.GetCapabilities();
            if (!capabilities.CanRead)
            {
                comic.Dispose();
                return FileResult.Fail(source, OperationStatus.Unsupported, $"Cannot convert '{source}': {capabilities.UnsupportedReason ?? "the archive cannot be read"}");
            }

            format = comic.Format;
            archiver = (comic as ComicArchive)?.Archiver;
            if (archiver is null)
            {
                comic.Dispose();
                return FileResult.Fail(source, OperationStatus.Unsupported, $"Cannot convert '{source}': unsupported archive");
            }
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            comic?.Dispose();
            return FileResult.Fail(source, ex is ComicBaeqqerException cbe ? cbe.Status : OperationStatus.ReadFailed, ex.Message);
        }

        using (comic)
        {
            // Content already in the target format (#820): never re-pack.
            if (format == targetFormat)
            {
                var extension = System.IO.Path.GetExtension(source);
                if (string.Equals(extension, TargetExtension(options.TargetFormat), StringComparison.OrdinalIgnoreCase))
                {
                    return Skipped(source, "already-target-format", "the file is already in the target format");
                }

                if (!options.FixExtensionOnly)
                {
                    return Skipped(source, "extension-mismatch", "the content is in the target format but the extension is wrong");
                }

                if (desiredExists && options.Conflict != ConflictPolicy.CreateUnique)
                {
                    return Skipped(source, "target-exists", $"the target '{desired}' already exists");
                }

                comic.Dispose();
                var moved = await FileOperations.MoveAsync(source, desired, options.Conflict, cancellationToken).ConfigureAwait(false);
                Events.Publish(new FileEvent(FileEventKind.Moved, source, moved.FinalPath));
                return FileResult.Ok(source, "the file extension was corrected") with { NewPath = moved.FinalPath, Detail = "extension-fixed" };
            }

            if ((desiredExists || SamePath(desired, source)) && options.Conflict != ConflictPolicy.CreateUnique)
            {
                return Skipped(source, "target-exists", $"the target '{desired}' already exists");
            }

            var names = archiver.GetEntryNames();
            foreach (var name in names)
            {
                if (!SevenZipRunner.IsSafeEntryName(name))
                {
                    return FileResult.Fail(source, OperationStatus.ReadFailed, $"Cannot convert '{source}': suspicious archive, entry '{name}' points outside the archive");
                }
            }

            var ordered = names.Select(n => n.Replace('\\', '/')).Distinct(StringComparer.Ordinal).OrderBy(n => n, NaturalPathComparer.Instance).ToList();
            if (PageList.FromEntries(ordered).Count == 0)
            {
                return FileResult.Fail(source, OperationStatus.Unsupported, $"Cannot convert '{source}': the archive contains no pages");
            }

            var comment = archiver.SupportsComment ? archiver.GetComment() : "";
            var staged = new Dictionary<string, Staged>(StringComparer.Ordinal);
            var written = options.TargetFormat == ConversionTargetFormat.Cbz
                ? await FileOperations.CreateFileAtomicAsync(
                    desired,
                    (stream, ct) => Task.Run(() => WriteZip(archiver, ordered, comment, stream, staged, ct), ct),
                    (temp, ct) => Task.Run(() => VerifyZip(temp, ordered, staged, ct), ct),
                    options.Conflict,
                    cancellationToken).ConfigureAwait(false)
                : await FileOperations.CreateFileAtomicAsync(
                    desired,
                    (stream, ct) => WriteSevenZipAsync(archiver, ordered, desired, stream, staged, ct),
                    (temp, ct) => VerifySevenZipAsync(temp, ordered, staged, ct),
                    options.Conflict,
                    cancellationToken).ConfigureAwait(false);

            comic.Dispose();
            var warnings = new List<string>();
            if (options.DeleteOriginal)
            {
                try
                {
                    await FileOperations.DeleteAsync(source, isFolder, CancellationToken.None).ConfigureAwait(false);
                    Events.Publish(new FileEvent(FileEventKind.Moved, source, written));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
                {
                    warnings.Add($"The original '{source}' could not be deleted: {ex.Message}");
                    Events.Publish(new FileEvent(FileEventKind.Created, written));
                }
            }
            else
            {
                Events.Publish(new FileEvent(FileEventKind.Created, written));
            }

            return FileResult.Ok(source, $"converted to '{written}'") with { NewPath = written, Warnings = warnings };
        }
    }

    private static FileResult Skipped(string path, string detail, string message) =>
        new(path, OperationStatus.Skipped, $"'{path}' was skipped: {message}") { Detail = detail };

    // ---- CBZ ------------------------------------------------------------------------------------------------------

    private static void WriteZip(IArchiver archiver, List<string> ordered, string comment, Stream output, Dictionary<string, Staged> staged, CancellationToken cancellationToken)
    {
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var level = IsImage(name) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                var entry = zip.CreateEntry(name, level);
                using var input = OpenSource(archiver, name);
                using var target = entry.Open();
                staged[name] = CopyHashed(input, target, cancellationToken);
            }

            if (!string.IsNullOrEmpty(comment))
            {
                zip.Comment = comment;
            }
        }
    }

    private static bool VerifyZip(string temp, List<string> ordered, Dictionary<string, Staged> staged, CancellationToken cancellationToken)
    {
        using var zip = new ZipArchiver(temp);
        var seen = 0;
        foreach (var (name, content) in zip.ReadAllEntries(cancellationToken))
        {
            if (!staged.TryGetValue(name, out var expected))
            {
                return false;
            }

            var actual = CopyHashed(content, Stream.Null, cancellationToken);
            if (actual.Length != expected.Length || !actual.Hash.AsSpan().SequenceEqual(expected.Hash))
            {
                return false;
            }

            seen++;
        }

        return seen == ordered.Count && zip.GetEntryNames().Count == ordered.Count;
    }

    // ---- CB7 ------------------------------------------------------------------------------------------------------

    private async Task WriteSevenZipAsync(IArchiver archiver, List<string> ordered, string desired, Stream output, Dictionary<string, Staged> staged, CancellationToken cancellationToken)
    {
        var directory = System.IO.Path.GetDirectoryName(desired)!;
        var stem = "." + System.IO.Path.GetFileName(desired) + "." + Guid.NewGuid().ToString("N");
        var staging = System.IO.Path.Combine(directory, stem + ".dir");
        var list = System.IO.Path.Combine(directory, stem + ".lst");
        var result = System.IO.Path.Combine(directory, stem + ".7z");
        try
        {
            Directory.CreateDirectory(staging);
            await Task.Run(() => StageEntries(archiver, ordered, staging, staged, cancellationToken), cancellationToken).ConfigureAwait(false);
            await File.WriteAllLinesAsync(list, ordered, new UTF8Encoding(true), cancellationToken).ConfigureAwait(false);

            // "-mqs=off" keeps the natural page order in the container; "--" is not usable with list files, so "@list" comes last.
            await SevenZip.RunAsync(["a", "-t7z", "-mqs=off", "-spd", "-scsUTF-8", result, "@" + list], staging, desired, cancellationToken).ConfigureAwait(false);

            await using var input = new FileStream(result, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan | FileOptions.Asynchronous);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
        catch (SevenZipException ex) when (ex.Kind == SevenZipErrorKind.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            TryDelete(result);
            TryDelete(list);
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best effort: the staging directory is hidden and inside the target folder
            }
        }
    }

    private static void StageEntries(IArchiver archiver, List<string> ordered, string staging, Dictionary<string, Staged> staged, CancellationToken cancellationToken)
    {
        foreach (var name in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = System.IO.Path.Combine(staging, name.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            if (File.Exists(file))
            {
                throw new IOException($"Entry '{name}' collides with another entry on this file system (names differing only by case)");
            }

            using var input = OpenSource(archiver, name);
            using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920);
            staged[name] = CopyHashed(input, target, cancellationToken);
        }
    }

    private async Task<bool> VerifySevenZipAsync(string temp, List<string> ordered, Dictionary<string, Staged> staged, CancellationToken cancellationToken)
    {
        await SevenZip.RunAsync(["t", temp], null, temp, cancellationToken).ConfigureAwait(false);
        var listing = await SevenZip.ListAsync(temp, cancellationToken).ConfigureAwait(false);
        var files = listing.Entries.Where(e => !e.IsDirectory).ToList();
        if (files.Count != ordered.Count)
        {
            return false;
        }

        foreach (var entry in files)
        {
            var name = entry.Path.Replace('\\', '/');
            if (!staged.TryGetValue(name, out var expected) || entry.Size != expected.Length)
            {
                return false;
            }
        }

        return true;
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static bool IsImage(string name) => PageList.DefaultImageExtensions.Contains(System.IO.Path.GetExtension(name));

    private static Stream OpenSource(IArchiver archiver, string name)
    {
        try
        {
            return archiver.OpenEntry(name);
        }
        catch (ArchiveReadException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(archiver.Path, ex.Message, name, ex);
        }
    }

    private static Staged CopyHashed(Stream input, Stream output, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
            total += read;
        }

        return new Staged(total, hash.GetHashAndReset());
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
