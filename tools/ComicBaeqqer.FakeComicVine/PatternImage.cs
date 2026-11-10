using System.IO.Compression;

namespace ComicBaeqqer.FakeComicVine;

/// <summary>
/// Deterministic synthetic cover images (PNG, no image library needed). A seed yields a coarse random block pattern, so two
/// different seeds hash far apart (cover mismatch) while the same seed always yields byte-identical images (cover match).
/// </summary>
public static class PatternImage
{
    private const int Columns = 6;
    private const int Rows = 9;
    private const int Cell = 24;

    /// <summary>Image width in pixels.</summary>
    public const int Width = Columns * Cell;

    /// <summary>Image height in pixels.</summary>
    public const int Height = Rows * Cell;

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Renders the cover for <paramref name="seed"/> as PNG bytes.</summary>
    public static byte[] Render(int seed)
    {
        var state = (uint)(seed * 2654435761u) | 1u;
        uint Next()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        for (var i = 0; i < 8; i++)
        {
            Next();
        }

        // Half of the cells are dark, half bright (balanced), so mean-based hashes spread evenly; a tint keeps covers recognisable.
        var cells = new bool[Columns * Rows];
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] = i % 2 == 0;
        }

        for (var i = cells.Length - 1; i > 0; i--)
        {
            var j = (int)(Next() % (uint)(i + 1));
            (cells[i], cells[j]) = (cells[j], cells[i]);
        }

        var tint = (byte)(Next() % 60);
        var raw = new byte[(Width * 3 + 1) * Height];
        var p = 0;
        for (var y = 0; y < Height; y++)
        {
            raw[p++] = 0; // filter type: none
            for (var x = 0; x < Width; x++)
            {
                var bright = cells[(y / Cell) * Columns + (x / Cell)];
                raw[p++] = bright ? (byte)(200 + tint / 2) : (byte)(20 + tint / 4);
                raw[p++] = bright ? (byte)230 : (byte)(30 + tint);
                raw[p++] = bright ? (byte)(255 - tint) : (byte)40;
            }
        }

        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        WriteInt(header, 0, Width);
        WriteInt(header, 4, Height);
        header[8] = 8; // bit depth
        header[9] = 2; // colour type: RGB
        WriteChunk(output, "IHDR", header);
        using (var compressed = new MemoryStream())
        {
            using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                z.Write(raw);
            }

            WriteChunk(output, "IDAT", compressed.ToArray());
        }

        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static void WriteInt(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        output.Write(length);
        var body = new byte[4 + data.Length];
        for (var i = 0; i < 4; i++)
        {
            body[i] = (byte)type[i];
        }

        data.CopyTo(body, 4);
        output.Write(body);
        var crc = new byte[4];
        WriteInt(crc, 0, unchecked((int)Crc32(body)));
        output.Write(crc);
    }
}
