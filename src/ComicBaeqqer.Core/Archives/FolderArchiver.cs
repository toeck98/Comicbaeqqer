using System.Text;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Folder archive: images + ComicInfo.xml in a directory (docs/spec/03-archives.md §5.4, §7.3). Entry names are resolved
/// below the folder with containment checks (B-27); writes are atomic per file and errors are propagated (B-28); comment file
/// "ComicTaggerFolderComment.txt" read UTF-8 with Latin1/cp1252 fallback (B-26); not hashable (B-12). Module core-archives.
/// </summary>
public sealed partial class FolderArchiver : IArchiver
{
    /// <summary>Comment file name inside the folder.</summary>
    public const string CommentFileName = "ComicTaggerFolderComment.txt";

    /// <summary>Maximum size of one entry read completely into memory (§7.5).</summary>
    public const long MaxEntryBytes = 256L * 1024 * 1024;

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private IReadOnlyList<string>? _names;

    /// <summary>Creates the archiver (no I/O).</summary>
    public FolderArchiver(string path)
    {
        Path = path;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveFormat Format => ArchiveFormat.Folder;

    /// <inheritdoc />
    public string Name => "Folder";

    /// <inheritdoc />
    public string PreferredExtension => "";

    /// <inheritdoc />
    public bool IsHashable => false;

    /// <inheritdoc />
    public bool SupportsComment => true;

    /// <inheritdoc />
    public bool SupportsFiles => true;

    /// <inheritdoc />
    public bool IsWritable => true;

    /// <inheritdoc />
    public string? ReadOnlyReason => null;

    /// <inheritdoc />
    public IReadOnlyList<string> GetEntryNames()
    {
        if (_names is not null)
        {
            return _names;
        }

        try
        {
            var root = System.IO.Path.GetFullPath(Path);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
                MatchType = MatchType.Simple,
            };
            var names = new List<string>();
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                var relative = System.IO.Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!TempNamePattern().IsMatch(System.IO.Path.GetFileName(file)))
                {
                    names.Add(relative);
                }
            }

            return _names = names;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, ex.Message, null, ex);
        }
    }

    /// <inheritdoc />
    public byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default)
    {
        var full = ResolveForRead(entryName);
        try
        {
            var info = new FileInfo(full);
            if (!info.Exists)
            {
                throw new ArchiveReadException(Path, "entry not found in folder", entryName);
            }

            if (info.Length > MaxEntryBytes)
            {
                throw new ArchiveReadException(Path, $"entry is too large ({info.Length} bytes, limit {MaxEntryBytes})", entryName);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return File.ReadAllBytes(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, ex.Message, entryName, ex);
        }
    }

    /// <inheritdoc />
    public Stream OpenEntry(string entryName)
    {
        var full = ResolveForRead(entryName);
        try
        {
            return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, ex.Message, entryName, ex);
        }
    }

    /// <inheritdoc />
    public string GetComment()
    {
        var file = System.IO.Path.Combine(Path, CommentFileName);
        byte[] bytes;
        try
        {
            if (!File.Exists(file))
            {
                return "";
            }

            bytes = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, ex.Message, CommentFileName, ex);
        }

        return DecodeComment(bytes);
    }

    /// <inheritdoc />
    public void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.IsEmpty)
        {
            return;
        }

        _names = null;
        try
        {
            foreach (var (key, content) in changes.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteOne(key, content);
            }

            if (changes.NewComment is not null)
            {
                WriteOne(CommentFileName, changes.NewComment.Length == 0 ? null : new UTF8Encoding(false).GetBytes(changes.NewComment));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveWriteException(Path, ex.Message, ex);
        }
        finally
        {
            _names = null;
        }

        if (changes.Verify is not null && !changes.Verify(this))
        {
            throw new ArchiveWriteException(Path, "verification of the written folder content failed");
        }
    }

    /// <inheritdoc />
    public IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default)
    {
        foreach (var name in GetEntryNames().ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = OpenEntry(name);
            yield return (name, stream);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    [GeneratedRegex(@"^\..+\.[0-9a-f]{32}\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TempNamePattern();

    private static string DecodeComment(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(span);
        }
        catch (DecoderFallbackException)
        {
            var legacy = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;
            return legacy.GetString(span);
        }
    }

    /// <summary>Returns null and the full path if <paramref name="entryName"/> is a safe relative name below the folder.</summary>
    private string? TryResolve(string entryName, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(entryName))
        {
            reason = "empty entry name";
            return null;
        }

        var normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Contains('\0'))
        {
            reason = "absolute paths, drive letters, alternate data streams and NUL are not allowed in entry names";
            return null;
        }

        foreach (var segment in normalized.Split('/'))
        {
            if (segment is "" or "." or "..")
            {
                reason = "entry name contains an empty, '.' or '..' segment";
                return null;
            }

            var stem = segment.TrimEnd(' ', '.');
            var dot = stem.IndexOf('.');
            if (DeviceNames.Contains(dot >= 0 ? stem[..dot] : stem))
            {
                reason = $"'{segment}' is a reserved device name";
                return null;
            }
        }

        var root = System.IO.Path.GetFullPath(Path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, normalized));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, comparison))
        {
            reason = "entry name resolves outside the folder";
            return null;
        }

        // A symlinked file pointing outside the folder must not be followed.
        try
        {
            var target = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null && !System.IO.Path.GetFullPath(target.FullName).StartsWith(root + System.IO.Path.DirectorySeparatorChar, comparison))
            {
                reason = "entry is a link pointing outside the folder";
                return null;
            }
        }
        catch (IOException)
        {
            // not a link or not resolvable: the normal file access reports the problem
        }

        return full;
    }

    private string ResolveForRead(string entryName) =>
        TryResolve(entryName, out var reason) ?? throw new ArchiveReadException(Path, reason, entryName);

    private void WriteOne(string entryName, byte[]? content)
    {
        var target = TryResolve(entryName, out var reason) ?? throw new ArchiveWriteException(Path, $"invalid entry name '{entryName}': {reason}");
        var normalized = entryName.Replace('\\', '/');
        var directory = System.IO.Path.GetDirectoryName(target)!;

        if (content is null)
        {
            // Delete every case variant (B-07/B-29 analog for folders).
            if (Directory.Exists(directory))
            {
                foreach (var existing in Directory.EnumerateFiles(directory))
                {
                    if (string.Equals(System.IO.Path.GetFileName(existing), System.IO.Path.GetFileName(normalized), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(existing);
                    }
                }
            }

            return;
        }

        Directory.CreateDirectory(directory);
        AtomicFile.Write(
            target,
            stream => stream.Write(content),
            temp => File.ReadAllBytes(temp).AsSpan().SequenceEqual(content),
            preserveLastWriteTime: false);

        // Remove other-case duplicates; on a case-insensitive file system only one spelling is listed, so nothing is deleted.
        var fileName = System.IO.Path.GetFileName(target);
        var listed = Directory.EnumerateFiles(directory).Select(System.IO.Path.GetFileName).ToList();
        if (listed.Contains(fileName, StringComparer.Ordinal))
        {
            foreach (var variant in listed.Where(n => n is not null && !string.Equals(n, fileName, StringComparison.Ordinal) && string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase)))
            {
                File.Delete(System.IO.Path.Combine(directory, variant!));
            }
        }
    }
}
