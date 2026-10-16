using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// ZIP/CBZ archiver: reads the central directory itself (ZIP64, prepended data, raw comment bytes), reads Stored/Deflate entries
/// directly (other methods that <c>System.IO.Compression</c> understands, e.g. Deflate64, through it) and writes by atomic full
/// rewrite with RAW entry copy (compressed bytes, names, flags, timestamps, attributes and extra fields are preserved exactly;
/// docs/spec/03-archives.md §5.1, §7.1, §7.2; KI-REQ-02, SRC-08, SRC-09, #710). Encrypted, multi-volume and prefixed
/// (self-extracting) zips are read-only. Entries with LZMA/BZip2/PPMd/Zstd compression are reported as ArchiveReadException
/// (the 7-Zip fallback belongs to the 7-Zip module). Module core-archives.
/// </summary>
public sealed class ZipArchiver : IArchiver
{
    /// <summary>Maximum size of one entry read completely into memory (zip-bomb protection, §7.5).</summary>
    public const long MaxEntryBytes = 256L * 1024 * 1024;

    private readonly ISafeFileOperations? _fileOperations;
    private ZipDirectory? _directory;
    private IReadOnlyList<string>? _names;

    /// <summary>Creates the archiver (no I/O).</summary>
    public ZipArchiver(string path, ISafeFileOperations? fileOperations = null)
    {
        Path = path;
        _fileOperations = fileOperations;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public ArchiveFormat Format => ArchiveFormat.Zip;

    /// <inheritdoc />
    public string Name => "ZIP";

    /// <inheritdoc />
    public string PreferredExtension => ".cbz";

    /// <inheritdoc />
    public bool IsHashable => true;

    /// <inheritdoc />
    public bool SupportsComment => true;

    /// <inheritdoc />
    public bool SupportsFiles => true;

    /// <inheritdoc />
    public bool IsWritable => ReadOnlyReason is null;

    /// <inheritdoc />
    public string? ReadOnlyReason
    {
        get
        {
            try
            {
                var dir = LoadDirectory();
                if (dir.PrefixLength != 0)
                {
                    return "self-extracting/prefixed zip is read-only";
                }

                if (dir.Entries.Any(e => e.IsEncrypted))
                {
                    return "encrypted zip is read-only";
                }

                return null;
            }
            catch (ArchiveReadException ex)
            {
                return ex.Reason;
            }
        }
    }

    /// <summary>True if any entry is encrypted (pages cannot be read without a password).</summary>
    public bool HasEncryptedEntries => LoadDirectory().Entries.Any(e => e.IsEncrypted && !e.IsDirectory);

    /// <inheritdoc />
    public IReadOnlyList<string> GetEntryNames() =>
        _names ??= [.. LoadDirectory().Entries.Where(e => !e.IsDirectory).Select(e => e.Name)];

    /// <inheritdoc />
    public byte[] ReadEntry(string entryName, CancellationToken cancellationToken = default)
    {
        // The cached directory belongs to one file version. Another session may replace the archive (atomic tag write) between the
        // directory lookup and the data read, so entry offsets of the old file would be applied to the new one ("size mismatch",
        // "entry not found"). A failure that coincides with a changed file is therefore not a damaged entry: reload and read again
        // (always twice, because the file may have been swapped back to the version of the cached stamp meanwhile).
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return ReadEntryOnce(entryName, cancellationToken);
            }
            catch (ArchiveReadException) when (attempt < 2 || (attempt < 10 && DirectoryIsStale()))
            {
                _directory = null;
                _names = null;
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private bool DirectoryIsStale() => _directory is not null && _directoryStamp is not null && _directoryStamp != CurrentStamp();

    private byte[] ReadEntryOnce(string entryName, CancellationToken cancellationToken)
    {
        var entry = Find(entryName);
        if (entry.UncompressedSize > MaxEntryBytes)
        {
            throw new ArchiveReadException(Path, $"entry is too large ({entry.UncompressedSize} bytes, limit {MaxEntryBytes})", entryName);
        }

        try
        {
            using var stream = OpenCore(entry);
            using var buffer = new MemoryStream((int)Math.Min(entry.UncompressedSize, int.MaxValue));
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (buffer.Length + read > MaxEntryBytes)
                {
                    throw new ArchiveReadException(Path, $"entry exceeds the size limit of {MaxEntryBytes} bytes", entryName);
                }

                buffer.Write(chunk, 0, read);
            }

            var data = buffer.ToArray();
            if (entry.Method is 0 or 8 && (data.Length != entry.UncompressedSize || Crc32.Compute(data) != entry.Crc))
            {
                throw new ArchiveReadException(Path, data.Length != entry.UncompressedSize ? "size mismatch (entry is damaged)" : "CRC mismatch (entry is damaged)", entryName);
            }

            return data;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, ex.Message, entryName, ex);
        }
    }

    /// <inheritdoc />
    public Stream OpenEntry(string entryName)
    {
        var entry = Find(entryName);
        try
        {
            var stream = OpenCore(entry);
            // R3: streaming readers (the converter) must not accept damaged data silently; ReadEntry verifies the same way.
            return entry.Method is 0 or 8 ? new CrcCheckingStream(stream, entry.UncompressedSize, entry.Crc, Path, entryName) : stream;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            throw new ArchiveReadException(Path, ex.Message, entryName, ex);
        }
    }

    /// <inheritdoc />
    public string GetComment() => ZipDirectory.DecodeComment(LoadDirectory().CommentRaw);

    /// <inheritdoc />
    public IEnumerable<(string Name, Stream Content)> ReadAllEntries(CancellationToken cancellationToken = default)
    {
        foreach (var entry in LoadDirectory().Entries.Where(e => !e.IsDirectory).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            Stream stream;
            try
            {
                stream = OpenCore(entry);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
            {
                throw new ArchiveReadException(Path, ex.Message, entry.Name, ex);
            }

            using (stream)
            {
                yield return (entry.Name, stream);
            }
        }
    }

    /// <inheritdoc />
    public void WriteChanges(ArchiveChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        cancellationToken.ThrowIfCancellationRequested();
        if (changes.IsEmpty)
        {
            return;
        }

        // Always start from a fresh directory: a stale cached listing would produce a corrupt raw copy.
        _directory = null;
        _names = null;
        var reason = ReadOnlyReason;
        if (reason is not null)
        {
            throw new ArchiveWriteException(Path, reason);
        }

        var plan = new RewritePlan(changes);
        string? verifyFailure = null;

        Func<string, bool> verify = temp =>
        {
            try
            {
                verifyFailure = VerifyTemp(temp, plan, changes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                verifyFailure = ex.Message;
            }

            return verifyFailure is null;
        };

        try
        {
            if (_fileOperations is not null)
            {
                _fileOperations.ReplaceFileAtomicAsync(
                    Path,
                    (stream, ct) =>
                    {
                        Rewrite(stream, plan, ct);
                        return Task.CompletedTask;
                    },
                    (temp, _) => Task.FromResult(verify(temp)),
                    changes.PreserveLastWriteTime,
                    cancellationToken).GetAwaiter().GetResult();
            }
            else
            {
                AtomicFile.Write(Path, stream => Rewrite(stream, plan, cancellationToken), verify, changes.PreserveLastWriteTime);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ArchiveWriteException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FileAccessDeniedException or NotSupportedException)
        {
            throw new ArchiveWriteException(Path, verifyFailure is not null ? $"verification failed: {verifyFailure}" : ex.Message, ex);
        }
        finally
        {
            _directory = null;
            _names = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private static ushort DosTime(DateTime t) => (ushort)((t.Hour << 11) | (t.Minute << 5) | (t.Second / 2));

    private static ushort DosDate(DateTime t) => (ushort)((Math.Max(t.Year - 1980, 0) << 9) | (t.Month << 5) | t.Day);

    private static byte[] Zip64Extra(params long[] values)
    {
        var result = new byte[4 + (values.Length * 8)];
        BitConverter.TryWriteBytes(result.AsSpan(0), (ushort)1);
        BitConverter.TryWriteBytes(result.AsSpan(2), (ushort)(values.Length * 8));
        for (var i = 0; i < values.Length; i++)
        {
            BitConverter.TryWriteBytes(result.AsSpan(4 + (i * 8)), values[i]);
        }

        return result;
    }

    private static byte[] WithoutZip64(byte[] extra)
    {
        var parts = ZipDirectory.ParseExtra(extra).Where(p => p.Id != 1).ToList();
        using var ms = new MemoryStream();
        foreach (var (id, data) in parts)
        {
            ms.Write(BitConverter.GetBytes(id));
            ms.Write(BitConverter.GetBytes((ushort)data.Length));
            ms.Write(data);
        }

        return ms.ToArray();
    }

    private static byte[] EncodeComment(string comment)
    {
        var bytes = Encoding.UTF8.GetBytes(comment);
        if (bytes.Length <= ushort.MaxValue)
        {
            return bytes;
        }

        var cut = ushort.MaxValue;
        while (cut > 0 && (bytes[cut] & 0xC0) == 0x80)
        {
            cut--;
        }

        return bytes[..cut];
    }

    private (long Length, long LastWriteTicks)? _directoryStamp;

    private (long Length, long LastWriteTicks)? CurrentStamp()
    {
        try
        {
            var info = new FileInfo(Path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private ZipDirectory LoadDirectory()
    {
        // A cached listing is only valid for the file version it was read from: another operation may have replaced the
        // archive since (atomic tag write), which makes the cached entry offsets wrong (CRC errors, unreadable entries).
        if (_directory is not null && (_directoryStamp is null || _directoryStamp == CurrentStamp()))
        {
            return _directory;
        }

        _directory = null;
        _names = null;
        try
        {
            using var stream = OpenFile();
            var stamp = (stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks);
            var dir = ZipDirectory.Read(stream);
            _directoryStamp = stamp;
            return _directory = dir;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            throw new ArchiveReadException(Path, ex.Message, null, ex);
        }
    }

    /// <summary>
    /// Opens the archive for reading. File.Replace (atomic tag writes of another operation) leaves a window of a few
    /// milliseconds in which the name does not resolve or is still locked, so a short retry is made before failing.
    /// </summary>
    private FileStream OpenFile()
    {
        const int attempts = 6;
        for (var i = 0; ; i++)
        {
            try
            {
                return new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None);
            }
            catch (Exception ex) when (i < attempts - 1 && ex is FileNotFoundException or DirectoryNotFoundException or IOException and not PathTooLongException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private ZipEntryInfo Find(string entryName)
    {
        var normalized = entryName.Replace('\\', '/');
        var entries = LoadDirectory().Entries;

        // With duplicate names the LAST entry wins (Python zipfile NameToInfo semantics).
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (!entries[i].IsDirectory && string.Equals(entries[i].Name, normalized, StringComparison.Ordinal))
            {
                return entries[i];
            }
        }

        throw new ArchiveReadException(Path, "entry not found in archive", entryName);
    }

    private Stream OpenCore(ZipEntryInfo entry)
    {
        if (entry.IsEncrypted)
        {
            throw new ArchiveReadException(Path, "entry is encrypted (password protected archives are not supported)", entry.Name);
        }

        if (entry.Method is not (0 or 8))
        {
            return OpenViaFramework(entry);
        }

        var file = OpenFile();
        try
        {
            var dataStart = DataStart(file, entry);
            if (dataStart + entry.CompressedSize > file.Length)
            {
                throw new InvalidDataException("entry data exceeds the file (truncated archive)");
            }

            file.Seek(dataStart, SeekOrigin.Begin);
            Stream bounded = new BoundedReadStream(file, entry.CompressedSize);
            return entry.Method == 0 ? bounded : new DeflateStream(bounded, CompressionMode.Decompress);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private Stream OpenViaFramework(ZipEntryInfo entry)
    {
        var dir = LoadDirectory();
        if (dir.PrefixLength != 0)
        {
            throw new ArchiveReadException(Path, $"compression method {entry.Method} is not supported", entry.Name);
        }

        using var file = OpenFile();
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var index = dir.Entries.ToList().IndexOf(entry);
        if (zip.Entries.Count != dir.Entries.Count)
        {
            throw new ArchiveReadException(Path, $"compression method {entry.Method} is not supported", entry.Name);
        }

        try
        {
            using var source = zip.Entries[index].Open();
            var copy = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (copy.Length + read > MaxEntryBytes)
                {
                    throw new ArchiveReadException(Path, $"entry exceeds the size limit of {MaxEntryBytes} bytes", entry.Name);
                }

                copy.Write(chunk, 0, read);
            }

            copy.Position = 0;
            return copy;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new ArchiveReadException(Path, $"compression method {entry.Method} is not supported ({ex.Message})", entry.Name, ex);
        }
    }

    private static long DataStart(Stream file, ZipEntryInfo entry)
    {
        var header = new byte[30];
        file.Seek(entry.LocalHeaderOffset, SeekOrigin.Begin);
        if (entry.LocalHeaderOffset < 0 || file.Read(header, 0, 30) != 30 || BitConverter.ToUInt32(header) != 0x04034b50)
        {
            throw new InvalidDataException("local file header is damaged");
        }

        return entry.LocalHeaderOffset + 30 + BitConverter.ToUInt16(header, 26) + BitConverter.ToUInt16(header, 28);
    }

    private void Rewrite(Stream output, RewritePlan plan, CancellationToken ct)
    {
        var dir = LoadDirectory();
        using var source = OpenFile();
        long position = 0;
        var written = plan.Written;
        written.Clear();

        foreach (var entry in dir.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (plan.Map.ContainsKey(entry.Name))
            {
                continue;
            }

            var header = new byte[30];
            source.Seek(entry.LocalHeaderOffset, SeekOrigin.Begin);
            if (source.Read(header, 0, 30) != 30 || BitConverter.ToUInt32(header) != 0x04034b50)
            {
                throw new InvalidDataException($"local header of '{entry.Name}' is damaged");
            }

            int nameLen = BitConverter.ToUInt16(header, 26);
            int extraLen = BitConverter.ToUInt16(header, 28);
            var localExtra = new byte[extraLen];
            source.Seek(entry.LocalHeaderOffset + 30 + nameLen, SeekOrigin.Begin);
            source.ReadExactly(localExtra);
            var dataStart = entry.LocalHeaderOffset + 30 + nameLen + extraLen;

            var record = new ZipEntryInfo
            {
                Name = entry.Name,
                RawName = entry.RawName,
                VersionMadeBy = entry.VersionMadeBy,
                VersionNeeded = entry.VersionNeeded,
                Flags = (ushort)(entry.Flags & ~0x0008),
                Method = entry.Method,
                DosTime = entry.DosTime,
                DosDate = entry.DosDate,
                Crc = entry.Crc,
                CompressedSize = entry.CompressedSize,
                UncompressedSize = entry.UncompressedSize,
                InternalAttributes = entry.InternalAttributes,
                ExternalAttributes = entry.ExternalAttributes,
                LocalHeaderOffset = position,
                CentralExtra = WithoutZip64(entry.CentralExtra),
                CentralComment = entry.CentralComment,
            };

            position += WriteLocalHeader(output, record, WithoutZip64(localExtra));
            source.Seek(dataStart, SeekOrigin.Begin);
            CopyExactly(source, output, entry.CompressedSize, ct, entry.Name);
            position += entry.CompressedSize;
            written.Add(record);
        }

        var now = DateTime.Now;
        foreach (var (name, content) in plan.Map)
        {
            ct.ThrowIfCancellationRequested();
            if (content is null)
            {
                continue;
            }

            var ascii = name.All(c => c < 0x80);
            var data = content.Length == 0 ? content : Deflate(content);
            var stored = content.Length == 0;
            var record = new ZipEntryInfo
            {
                Name = name,
                RawName = Encoding.UTF8.GetBytes(name),
                VersionMadeBy = (3 << 8) | 20,
                VersionNeeded = (ushort)(stored ? 10 : 20),
                Flags = (ushort)(ascii ? 0 : 0x0800),
                Method = (ushort)(stored ? 0 : 8),
                DosTime = DosTime(now),
                DosDate = DosDate(now),
                Crc = Crc32.Compute(content),
                CompressedSize = data.Length,
                UncompressedSize = content.Length,
                ExternalAttributes = 0x81A40000,
                LocalHeaderOffset = position,
            };

            position += WriteLocalHeader(output, record, []);
            output.Write(data);
            position += data.Length;
            written.Add(record);
        }

        var cdStart = position;
        foreach (var record in written)
        {
            position += WriteCentralHeader(output, record);
        }

        var cdSize = position - cdStart;
        plan.ExpectedComment = changesComment(plan.Changes, dir);
        WriteEnd(output, written.Count, cdStart, cdSize, plan.ExpectedComment, position);

        static byte[] changesComment(ArchiveChangeSet changes, ZipDirectory dir) =>
            changes.NewComment is null ? dir.CommentRaw : EncodeComment(changes.NewComment);
    }

    private static byte[] Deflate(byte[] content)
    {
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(content);
        }

        return ms.ToArray();
    }

    private static void CopyExactly(Stream source, Stream target, long count, CancellationToken ct, string entryName)
    {
        var buffer = new byte[81920];
        var remaining = count;
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            var read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0)
            {
                throw new InvalidDataException($"data of '{entryName}' ends prematurely (truncated archive)");
            }

            target.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static long WriteLocalHeader(Stream output, ZipEntryInfo e, byte[] localExtra)
    {
        var needs64 = e.CompressedSize >= 0xFFFFFFFFL || e.UncompressedSize >= 0xFFFFFFFFL;
        var extra = needs64 ? [.. localExtra, .. Zip64Extra(e.UncompressedSize, e.CompressedSize)] : localExtra;
        if (extra.Length > ushort.MaxValue)
        {
            throw new InvalidDataException($"extra field of '{e.Name}' is too large");
        }

        var header = new byte[30];
        BitConverter.TryWriteBytes(header.AsSpan(0), 0x04034b50u);
        BitConverter.TryWriteBytes(header.AsSpan(4), (ushort)(needs64 ? Math.Max(e.VersionNeeded, (ushort)45) : e.VersionNeeded));
        BitConverter.TryWriteBytes(header.AsSpan(6), e.Flags);
        BitConverter.TryWriteBytes(header.AsSpan(8), e.Method);
        BitConverter.TryWriteBytes(header.AsSpan(10), e.DosTime);
        BitConverter.TryWriteBytes(header.AsSpan(12), e.DosDate);
        BitConverter.TryWriteBytes(header.AsSpan(14), e.Crc);
        BitConverter.TryWriteBytes(header.AsSpan(18), needs64 ? 0xFFFFFFFFu : (uint)e.CompressedSize);
        BitConverter.TryWriteBytes(header.AsSpan(22), needs64 ? 0xFFFFFFFFu : (uint)e.UncompressedSize);
        BitConverter.TryWriteBytes(header.AsSpan(26), (ushort)e.RawName.Length);
        BitConverter.TryWriteBytes(header.AsSpan(28), (ushort)extra.Length);
        output.Write(header);
        output.Write(e.RawName);
        output.Write(extra);
        return 30 + e.RawName.Length + extra.Length;
    }

    private static long WriteCentralHeader(Stream output, ZipEntryInfo e)
    {
        var big = new List<long>();
        var usize32 = (uint)e.UncompressedSize;
        var csize32 = (uint)e.CompressedSize;
        var offset32 = (uint)e.LocalHeaderOffset;
        if (e.UncompressedSize >= 0xFFFFFFFFL)
        {
            usize32 = 0xFFFFFFFF;
            big.Add(e.UncompressedSize);
        }

        if (e.CompressedSize >= 0xFFFFFFFFL)
        {
            csize32 = 0xFFFFFFFF;
            big.Add(e.CompressedSize);
        }

        if (e.LocalHeaderOffset >= 0xFFFFFFFFL)
        {
            offset32 = 0xFFFFFFFF;
            big.Add(e.LocalHeaderOffset);
        }

        var extra = big.Count > 0 ? [.. e.CentralExtra, .. Zip64Extra([.. big])] : e.CentralExtra;
        var header = new byte[46];
        BitConverter.TryWriteBytes(header.AsSpan(0), 0x02014b50u);
        BitConverter.TryWriteBytes(header.AsSpan(4), e.VersionMadeBy);
        BitConverter.TryWriteBytes(header.AsSpan(6), (ushort)(big.Count > 0 ? Math.Max(e.VersionNeeded, (ushort)45) : e.VersionNeeded));
        BitConverter.TryWriteBytes(header.AsSpan(8), e.Flags);
        BitConverter.TryWriteBytes(header.AsSpan(10), e.Method);
        BitConverter.TryWriteBytes(header.AsSpan(12), e.DosTime);
        BitConverter.TryWriteBytes(header.AsSpan(14), e.DosDate);
        BitConverter.TryWriteBytes(header.AsSpan(16), e.Crc);
        BitConverter.TryWriteBytes(header.AsSpan(20), csize32);
        BitConverter.TryWriteBytes(header.AsSpan(24), usize32);
        BitConverter.TryWriteBytes(header.AsSpan(28), (ushort)e.RawName.Length);
        BitConverter.TryWriteBytes(header.AsSpan(30), (ushort)extra.Length);
        BitConverter.TryWriteBytes(header.AsSpan(32), (ushort)e.CentralComment.Length);
        BitConverter.TryWriteBytes(header.AsSpan(34), (ushort)0);
        BitConverter.TryWriteBytes(header.AsSpan(36), e.InternalAttributes);
        BitConverter.TryWriteBytes(header.AsSpan(38), e.ExternalAttributes);
        BitConverter.TryWriteBytes(header.AsSpan(42), offset32);
        output.Write(header);
        output.Write(e.RawName);
        output.Write(extra);
        output.Write(e.CentralComment);
        return 46 + e.RawName.Length + extra.Length + e.CentralComment.Length;
    }

    private static void WriteEnd(Stream output, int count, long cdStart, long cdSize, byte[] comment, long position)
    {
        var needs64 = count >= 0xFFFF || cdStart >= 0xFFFFFFFFL || cdSize >= 0xFFFFFFFFL;
        if (needs64)
        {
            var rec = new byte[56];
            BitConverter.TryWriteBytes(rec.AsSpan(0), 0x06064b50u);
            BitConverter.TryWriteBytes(rec.AsSpan(4), 44L);
            BitConverter.TryWriteBytes(rec.AsSpan(12), (ushort)45);
            BitConverter.TryWriteBytes(rec.AsSpan(14), (ushort)45);
            BitConverter.TryWriteBytes(rec.AsSpan(24), (long)count);
            BitConverter.TryWriteBytes(rec.AsSpan(32), (long)count);
            BitConverter.TryWriteBytes(rec.AsSpan(40), cdSize);
            BitConverter.TryWriteBytes(rec.AsSpan(48), cdStart);
            output.Write(rec);
            var locator = new byte[20];
            BitConverter.TryWriteBytes(locator.AsSpan(0), 0x07064b50u);
            BitConverter.TryWriteBytes(locator.AsSpan(8), position);
            BitConverter.TryWriteBytes(locator.AsSpan(16), 1u);
            output.Write(locator);
        }

        var eocd = new byte[22];
        BitConverter.TryWriteBytes(eocd.AsSpan(0), 0x06054b50u);
        BitConverter.TryWriteBytes(eocd.AsSpan(8), count >= 0xFFFF ? (ushort)0xFFFF : (ushort)count);
        BitConverter.TryWriteBytes(eocd.AsSpan(10), count >= 0xFFFF ? (ushort)0xFFFF : (ushort)count);
        BitConverter.TryWriteBytes(eocd.AsSpan(12), cdSize >= 0xFFFFFFFFL ? 0xFFFFFFFFu : (uint)cdSize);
        BitConverter.TryWriteBytes(eocd.AsSpan(16), cdStart >= 0xFFFFFFFFL ? 0xFFFFFFFFu : (uint)cdStart);
        BitConverter.TryWriteBytes(eocd.AsSpan(20), (ushort)comment.Length);
        output.Write(eocd);
        output.Write(comment);
    }

    /// <summary>Re-reads the temp file and compares it with what was meant to be written. Returns null if all is fine.</summary>
    private static string? VerifyTemp(string temp, RewritePlan plan, ArchiveChangeSet changes)
    {
        using var check = new ZipArchiver(temp);
        var dir = check.LoadDirectory();
        if (dir.Entries.Count != plan.Written.Count)
        {
            return $"entry count is {dir.Entries.Count}, expected {plan.Written.Count}";
        }

        for (var i = 0; i < dir.Entries.Count; i++)
        {
            var got = dir.Entries[i];
            var want = plan.Written[i];
            if (!got.RawName.AsSpan().SequenceEqual(want.RawName) || got.Crc != want.Crc || got.CompressedSize != want.CompressedSize
                || got.UncompressedSize != want.UncompressedSize || got.Method != want.Method)
            {
                return $"entry '{want.Name}' differs from the expected record";
            }
        }

        if (!dir.CommentRaw.AsSpan().SequenceEqual(plan.ExpectedComment))
        {
            return "archive comment differs from the expected value";
        }

        foreach (var (name, content) in plan.Map)
        {
            if (content is null)
            {
                continue;
            }

            if (!check.ReadEntry(name).AsSpan().SequenceEqual(content))
            {
                return $"entry '{name}' could not be read back identically";
            }
        }

        if (changes.Verify is not null && !changes.Verify(check))
        {
            return "content verification rejected the new archive";
        }

        return null;
    }

    private sealed class RewritePlan
    {
        public RewritePlan(ArchiveChangeSet changes)
        {
            Changes = changes;
            foreach (var (key, value) in changes.Entries)
            {
                Map[key.Replace('\\', '/')] = value;
            }
        }

        public ArchiveChangeSet Changes { get; }

        public Dictionary<string, byte[]?> Map { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<ZipEntryInfo> Written { get; } = [];

        public byte[] ExpectedComment { get; set; } = [];
    }

    /// <summary>Read-only window of <c>length</c> bytes at the current position of the inner stream; disposes the inner stream.</summary>
    /// <summary>Forward-only wrapper that checks length and CRC-32 when the end of the entry is reached.</summary>
    private sealed class CrcCheckingStream(Stream inner, long expectedLength, uint expectedCrc, string archivePath, string entryName) : Stream
    {
        private uint _crc;
        private long _length;
        private bool _verified;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            if (read > 0)
            {
                _crc = Crc32.Update(_crc, buffer[..read]);
                _length += read;
            }
            else if (buffer.Length > 0 && !_verified)
            {
                _verified = true;
                if (_length != expectedLength)
                {
                    throw new ArchiveReadException(archivePath, "size mismatch (entry is damaged)", entryName);
                }

                if (_crc != expectedCrc)
                {
                    throw new ArchiveReadException(archivePath, "CRC mismatch (entry is damaged)", entryName);
                }
            }

            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class BoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _length;
        private long _remaining;

        public BoundedReadStream(Stream inner, long length)
        {
            _inner = inner;
            _length = length;
            _remaining = length;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _length - _remaining;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var read = _inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
            if (read == 0)
            {
                throw new InvalidDataException("unexpected end of file (truncated archive)");
            }

            _remaining -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
