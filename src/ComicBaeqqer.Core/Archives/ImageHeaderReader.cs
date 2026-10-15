using System.Buffers.Binary;

namespace ComicBaeqqer.Core.Archives;

/// <summary>
/// Header-only pixel size detection (no decoder dependency, spec 03 §4.9 Port): JPEG, PNG, GIF, BMP, WebP and TIFF.
/// Other formats (AVIF/HEIC/JXL) return false and keep unknown dimensions; never a placeholder (B-20).
/// </summary>
internal static class ImageHeaderReader
{
    /// <summary>Number of leading bytes that normally suffice (JPEG SOF can follow large EXIF blocks).</summary>
    public const int HeaderWindow = 512 * 1024;

    /// <summary>Tries to read the pixel size from the first bytes of an image file.</summary>
    public static bool TryGetSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        try
        {
            var ok = ImageFormatSniffer.DetectContentType(data) switch
            {
                "image/png" => Png(data, out width, out height),
                "image/jpeg" => Jpeg(data, out width, out height),
                "image/gif" => Gif(data, out width, out height),
                "image/bmp" => Bmp(data, out width, out height),
                "image/webp" => WebP(data, out width, out height),
                "image/tiff" => Tiff(data, out width, out height),
                _ => false,
            };
            return ok && width > 0 && height > 0;
        }
        catch (ArgumentOutOfRangeException)
        {
            width = height = 0;
            return false;
        }
    }

    private static bool Png(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length < 24 || !d.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return false;
        }

        w = (int)BinaryPrimitives.ReadUInt32BigEndian(d[16..]);
        h = (int)BinaryPrimitives.ReadUInt32BigEndian(d[20..]);
        return true;
    }

    private static bool Gif(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length < 10)
        {
            return false;
        }

        w = BinaryPrimitives.ReadUInt16LittleEndian(d[6..]);
        h = BinaryPrimitives.ReadUInt16LittleEndian(d[8..]);
        return true;
    }

    private static bool Bmp(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length < 26)
        {
            return false;
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(d[14..]);
        if (headerSize == 12)
        {
            w = BinaryPrimitives.ReadUInt16LittleEndian(d[18..]);
            h = BinaryPrimitives.ReadUInt16LittleEndian(d[20..]);
            return true;
        }

        if (d.Length < 26)
        {
            return false;
        }

        w = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(d[18..]));
        h = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(d[22..]));
        return true;
    }

    private static bool Jpeg(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        var pos = 2;
        while (pos + 4 <= d.Length)
        {
            if (d[pos] != 0xFF)
            {
                pos++;
                continue;
            }

            var marker = d[pos + 1];
            if (marker is 0xFF)
            {
                pos++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                pos += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(d[(pos + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (pos + 9 > d.Length)
                {
                    return false;
                }

                h = BinaryPrimitives.ReadUInt16BigEndian(d[(pos + 5)..]);
                w = BinaryPrimitives.ReadUInt16BigEndian(d[(pos + 7)..]);
                return true;
            }

            if (marker == 0xDA)
            {
                return false;
            }

            pos += 2 + length;
        }

        return false;
    }

    private static bool WebP(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length < 30)
        {
            return false;
        }

        var kind = d.Slice(12, 4);
        if (kind.SequenceEqual("VP8 "u8))
        {
            if (d[23] != 0x9D || d[24] != 0x01 || d[25] != 0x2A)
            {
                return false;
            }

            w = BinaryPrimitives.ReadUInt16LittleEndian(d[26..]) & 0x3FFF;
            h = BinaryPrimitives.ReadUInt16LittleEndian(d[28..]) & 0x3FFF;
            return true;
        }

        if (kind.SequenceEqual("VP8L"u8))
        {
            if (d[20] != 0x2F)
            {
                return false;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(d[21..]);
            w = (int)(bits & 0x3FFF) + 1;
            h = (int)((bits >> 14) & 0x3FFF) + 1;
            return true;
        }

        if (kind.SequenceEqual("VP8X"u8))
        {
            w = (d[24] | (d[25] << 8) | (d[26] << 16)) + 1;
            h = (d[27] | (d[28] << 8) | (d[29] << 16)) + 1;
            return true;
        }

        return false;
    }

    private static bool Tiff(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        var little = d[0] == 'I';

        var ifd = (long)U32(d, little, 4);
        if (ifd + 2 > d.Length)
        {
            return false;
        }

        var count = U16(d, little, (int)ifd);
        for (var i = 0; i < count; i++)
        {
            var o = (int)ifd + 2 + (i * 12);
            if (o + 12 > d.Length)
            {
                return false;
            }

            var tag = U16(d, little, o);
            if (tag is not (256 or 257))
            {
                continue;
            }

            var type = U16(d, little, o + 2);
            var value = type == 3 ? U16(d, little, o + 8) : (int)U32(d, little, o + 8);
            if (tag == 256)
            {
                w = value;
            }
            else
            {
                h = value;
            }
        }

        return w > 0 && h > 0;
    }

    private static ushort U16(ReadOnlySpan<byte> d, bool little, int o) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(d[o..]) : BinaryPrimitives.ReadUInt16BigEndian(d[o..]);

    private static uint U32(ReadOnlySpan<byte> d, bool little, int o) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(d[o..]) : BinaryPrimitives.ReadUInt32BigEndian(d[o..]);
}
