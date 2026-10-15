using System.Text;

namespace ComicBaeqqer.Core.Archives;

/// <summary>One central directory record of a ZIP file (internal model used for listing, raw copy and verification).</summary>
internal sealed class ZipEntryInfo
{
    public string Name { get; init; } = "";
    public byte[] RawName { get; init; } = [];
    public ushort VersionMadeBy { get; init; }
    public ushort VersionNeeded { get; init; }
    public ushort Flags { get; init; }
    public ushort Method { get; init; }
    public ushort DosTime { get; init; }
    public ushort DosDate { get; init; }
    public uint Crc { get; init; }
    public long CompressedSize { get; init; }
    public long UncompressedSize { get; init; }
    public ushort InternalAttributes { get; init; }
    public uint ExternalAttributes { get; init; }

    /// <summary>Offset of the local header inside the file (prefix already added).</summary>
    public long LocalHeaderOffset { get; init; }

    public byte[] CentralExtra { get; init; } = [];
    public byte[] CentralComment { get; init; } = [];

    public bool IsDirectory => Name.EndsWith('/');

    /// <summary>Traditional or strong encryption, or AES (method 99).</summary>
    public bool IsEncrypted => (Flags & 0x0001) != 0 || (Flags & 0x0040) != 0 || (Flags & 0x2000) != 0 || Method == 99;
}

/// <summary>Parsed central directory of a ZIP file (ZIP64 aware, tolerant of prepended data).</summary>
internal sealed class ZipDirectory
{
    private const uint CentralSignature = 0x02014b50;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const uint Zip64EocdSignature = 0x06064b50;
    private const int MaxTail = 65535 + 22;

    private static readonly Lazy<Encoding> Cp437 = new(() => CodePagesEncodingProvider.Instance.GetEncoding(437) ?? Encoding.Latin1);

    public IReadOnlyList<ZipEntryInfo> Entries { get; private init; } = [];

    /// <summary>Raw archive comment bytes (exactly as stored).</summary>
    public byte[] CommentRaw { get; private init; } = [];

    /// <summary>Number of bytes in front of the ZIP data (self-extracting archives); 0 for regular zips.</summary>
    public long PrefixLength { get; private init; }

    /// <summary>Decodes a comment tolerantly: UTF-8 if valid, else CP437. Never throws.</summary>
    public static string DecodeComment(byte[] raw)
    {
        if (raw.Length == 0)
        {
            return "";
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Cp437.Value.GetString(raw);
        }
    }

    /// <summary>Decodes an entry name: UTF-8 flag, else strict UTF-8 if it is valid, else CP437.</summary>
    public static string DecodeName(byte[] raw, bool utf8Flag)
    {
        if (utf8Flag)
        {
            return Encoding.UTF8.GetString(raw);
        }

        var ascii = true;
        foreach (var b in raw)
        {
            if (b >= 0x80)
            {
                ascii = false;
                break;
            }
        }

        if (ascii)
        {
            return Encoding.ASCII.GetString(raw);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Cp437.Value.GetString(raw);
        }
    }

    /// <summary>Reads the directory. Throws <see cref="InvalidDataException"/> for damaged or unsupported files.</summary>
    public static ZipDirectory Read(Stream stream)
    {
        var length = stream.Length;
        if (length < 22)
        {
            throw new InvalidDataException("file is too small to be a ZIP archive");
        }

        var tailSize = (int)Math.Min(length, MaxTail);
        var tailStart = length - tailSize;
        var tail = new byte[tailSize];
        stream.Seek(tailStart, SeekOrigin.Begin);
        stream.ReadExactly(tail);

        var eocd = FindEocd(tail);
        if (eocd < 0)
        {
            throw new InvalidDataException("end of central directory record not found (damaged or not a ZIP archive)");
        }

        var eocdPos = tailStart + eocd;
        var span = tail.AsSpan(eocd);
        int diskNumber = BitConverter.ToUInt16(span[4..]);
        int cdDisk = BitConverter.ToUInt16(span[6..]);
        long total = BitConverter.ToUInt16(span[10..]);
        long cdSize = BitConverter.ToUInt32(span[12..]);
        long cdOffset = BitConverter.ToUInt32(span[16..]);
        int commentLength = BitConverter.ToUInt16(span[20..]);
        var comment = span.Slice(22, Math.Min(commentLength, span.Length - 22)).ToArray();

        long endOfCdRecords = eocdPos;
        if (total == 0xFFFF || cdSize == 0xFFFFFFFFL || cdOffset == 0xFFFFFFFFL || diskNumber == 0xFFFF)
        {
            var locatorPos = eocdPos - 20;
            if (locatorPos >= 0)
            {
                var locator = new byte[20];
                stream.Seek(locatorPos, SeekOrigin.Begin);
                stream.ReadExactly(locator);
                if (BitConverter.ToUInt32(locator) == Zip64LocatorSignature)
                {
                    var declared = BitConverter.ToInt64(locator, 8);
                    var rec = new byte[56];

                    // The zip64 record normally sits directly in front of the locator (size 56 without extensible data).
                    var guess = locatorPos - 56;
                    var recPos = guess >= 0 && ReadAt(stream, guess, rec) && BitConverter.ToUInt32(rec) == Zip64EocdSignature
                        ? guess
                        : declared;
                    if (recPos < 0 || !ReadAt(stream, recPos, rec) || BitConverter.ToUInt32(rec) != Zip64EocdSignature)
                    {
                        throw new InvalidDataException("ZIP64 end of central directory record is damaged");
                    }

                    diskNumber = (int)BitConverter.ToUInt32(rec, 16);
                    cdDisk = (int)BitConverter.ToUInt32(rec, 20);
                    total = BitConverter.ToInt64(rec, 32);
                    cdSize = BitConverter.ToInt64(rec, 40);
                    cdOffset = BitConverter.ToInt64(rec, 48);
                    endOfCdRecords = recPos;
                }
            }
        }

        if (diskNumber != 0 || cdDisk != 0)
        {
            throw new InvalidDataException("multi-volume ZIP archives are not supported");
        }

        if (cdSize < 0 || cdOffset < 0 || total < 0 || cdSize > length)
        {
            throw new InvalidDataException("central directory has invalid size or offset");
        }

        var cdStart = endOfCdRecords - cdSize;
        var prefix = cdStart - cdOffset;
        if (cdStart < 0 || prefix < 0)
        {
            throw new InvalidDataException("central directory offset is outside the file");
        }

        if (total > (cdSize / 46) + 1)
        {
            throw new InvalidDataException("central directory entry count is inconsistent with its size");
        }

        var cd = new byte[cdSize];
        stream.Seek(cdStart, SeekOrigin.Begin);
        stream.ReadExactly(cd);

        var entries = new List<ZipEntryInfo>((int)total);
        var pos = 0;
        for (long i = 0; i < total; i++)
        {
            if (pos + 46 > cd.Length || BitConverter.ToUInt32(cd, pos) != CentralSignature)
            {
                throw new InvalidDataException($"central directory entry {i} is damaged");
            }

            var versionMadeBy = BitConverter.ToUInt16(cd, pos + 4);
            var versionNeeded = BitConverter.ToUInt16(cd, pos + 6);
            var flags = BitConverter.ToUInt16(cd, pos + 8);
            var method = BitConverter.ToUInt16(cd, pos + 10);
            var time = BitConverter.ToUInt16(cd, pos + 12);
            var date = BitConverter.ToUInt16(cd, pos + 14);
            var crc = BitConverter.ToUInt32(cd, pos + 16);
            long csize = BitConverter.ToUInt32(cd, pos + 20);
            long usize = BitConverter.ToUInt32(cd, pos + 24);
            int nameLen = BitConverter.ToUInt16(cd, pos + 28);
            int extraLen = BitConverter.ToUInt16(cd, pos + 30);
            int commentLen = BitConverter.ToUInt16(cd, pos + 32);
            var intAttr = BitConverter.ToUInt16(cd, pos + 36);
            var extAttr = BitConverter.ToUInt32(cd, pos + 38);
            long localOffset = BitConverter.ToUInt32(cd, pos + 42);
            var end = pos + 46 + nameLen + extraLen + commentLen;
            if (end > cd.Length)
            {
                throw new InvalidDataException($"central directory entry {i} exceeds the directory");
            }

            var rawName = cd.AsSpan(pos + 46, nameLen).ToArray();
            var extra = cd.AsSpan(pos + 46 + nameLen, extraLen).ToArray();
            var entryComment = cd.AsSpan(pos + 46 + nameLen + extraLen, commentLen).ToArray();
            if (usize == 0xFFFFFFFFL || csize == 0xFFFFFFFFL || localOffset == 0xFFFFFFFFL)
            {
                ApplyZip64Extra(extra, ref usize, ref csize, ref localOffset);
            }

            entries.Add(new ZipEntryInfo
            {
                Name = DecodeName(rawName, (flags & 0x0800) != 0).Replace('\\', '/'),
                RawName = rawName,
                VersionMadeBy = versionMadeBy,
                VersionNeeded = versionNeeded,
                Flags = flags,
                Method = method,
                DosTime = time,
                DosDate = date,
                Crc = crc,
                CompressedSize = csize,
                UncompressedSize = usize,
                InternalAttributes = intAttr,
                ExternalAttributes = extAttr,
                LocalHeaderOffset = localOffset + prefix,
                CentralExtra = extra,
                CentralComment = entryComment,
            });
            pos = end;
        }

        return new ZipDirectory { Entries = entries, CommentRaw = comment, PrefixLength = prefix };
    }

    /// <summary>Splits an extra field block into (id, data) pairs; malformed tails are ignored.</summary>
    public static List<(ushort Id, byte[] Data)> ParseExtra(byte[] extra)
    {
        var result = new List<(ushort, byte[])>();
        var pos = 0;
        while (pos + 4 <= extra.Length)
        {
            var id = BitConverter.ToUInt16(extra, pos);
            int size = BitConverter.ToUInt16(extra, pos + 2);
            if (pos + 4 + size > extra.Length)
            {
                break;
            }

            result.Add((id, extra.AsSpan(pos + 4, size).ToArray()));
            pos += 4 + size;
        }

        return result;
    }

    private static void ApplyZip64Extra(byte[] extra, ref long usize, ref long csize, ref long offset)
    {
        foreach (var (id, data) in ParseExtra(extra))
        {
            if (id != 1)
            {
                continue;
            }

            var p = 0;
            if (usize == 0xFFFFFFFFL && p + 8 <= data.Length)
            {
                usize = BitConverter.ToInt64(data, p);
                p += 8;
            }

            if (csize == 0xFFFFFFFFL && p + 8 <= data.Length)
            {
                csize = BitConverter.ToInt64(data, p);
                p += 8;
            }

            if (offset == 0xFFFFFFFFL && p + 8 <= data.Length)
            {
                offset = BitConverter.ToInt64(data, p);
            }

            return;
        }

        throw new InvalidDataException("ZIP64 entry without ZIP64 extra field");
    }

    private static bool ReadAt(Stream stream, long position, byte[] buffer)
    {
        if (position < 0 || position + buffer.Length > stream.Length)
        {
            return false;
        }

        stream.Seek(position, SeekOrigin.Begin);
        return stream.Read(buffer, 0, buffer.Length) == buffer.Length;
    }

    private static int FindEocd(byte[] tail)
    {
        var fallback = -1;
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
            {
                var commentLen = BitConverter.ToUInt16(tail, i + 20);
                if (i + 22 + commentLen == tail.Length)
                {
                    return i;
                }

                if (i + 22 + commentLen < tail.Length && fallback < 0)
                {
                    // Trailing garbage after the record: remember the last plausible candidate.
                    fallback = i;
                }
            }
        }

        return fallback;
    }
}
