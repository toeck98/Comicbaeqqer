using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>
/// Default <see cref="IImageHasher"/> + the pure grayscale functions used by the vectors (module tagging-identify).
/// Hashes are bit-exact with Pillow for PNG/GIF/BMP and (SkiaSharp = libjpeg-turbo) JPEG inputs; deviations of a few bits
/// are possible for exotic formats (16-bit PNG rounding, CMYK) — see docs/spec/06 §1.7.9. Palette images (GIF, indexed PNG)
/// are delivered as <see cref="PixelMode.Palette"/> with pixels expanded to RGB, so aHash/dHash use nearest-neighbour sampling
/// like Pillow (§1.7.7).
/// </summary>
public sealed class ImageHasher : IImageHasher
{
    private const int DctSize = 32;
    private const long MaxPixels = 200_000_000;

    private static readonly double[] CosTable = BuildCosTable();

    /// <summary>Hamming distance of two 64-bit hashes (popcount of XOR).</summary>
    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>Hamming distance of two hex strings (optional "0x", surrounding whitespace; spec 06 §1.6).</summary>
    public static int HammingDistanceHex(string a, string b) => HammingDistance(ParseHex(a), ParseHex(b));

    /// <summary>aHash of an already 8x8 grayscale buffer (64 bytes): bit set where pixel &gt; average (spec 06 §1.3).</summary>
    public static ulong AverageHashFromGray(ReadOnlySpan<byte> gray8x8)
    {
        if (gray8x8.Length != 64)
        {
            throw new ArgumentException("Expected 64 grayscale bytes (8x8).", nameof(gray8x8));
        }

        long sum = 0;
        foreach (var p in gray8x8)
        {
            sum += p;
        }

        ulong h = 0;
        for (var i = 0; i < 64; i++)
        {
            // p > sum / n  <=>  p * n > sum (exact, no floating point)
            if ((long)gray8x8[i] * 64 > sum)
            {
                h |= 1UL << (63 - i);
            }
        }

        return h;
    }

    /// <summary>dHash of an already 9x8 grayscale buffer (72 bytes) (spec 06 §1.4).</summary>
    public static ulong DifferenceHashFromGray(ReadOnlySpan<byte> gray9x8)
    {
        if (gray9x8.Length != 72)
        {
            throw new ArgumentException("Expected 72 grayscale bytes (9x8).", nameof(gray9x8));
        }

        ulong h = 0;
        var z = 63;
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var idx = x + 9 * y;
                if (gray9x8[idx] < gray9x8[idx + 1])
                {
                    h |= 1UL << z;
                }

                z--;
            }
        }

        return h;
    }

    /// <summary>pHash of an already 32x32 grayscale buffer (1024 bytes): DCT, top-left 8x8, median (spec 06 §1.5).</summary>
    public static ulong PerceptionHashFromGray(ReadOnlySpan<byte> gray32x32)
    {
        if (gray32x32.Length != DctSize * DctSize)
        {
            throw new ArgumentException("Expected 1024 grayscale bytes (32x32).", nameof(gray32x32));
        }

        var rows = new double[DctSize, DctSize];
        var input = new double[DctSize];
        for (var r = 0; r < DctSize; r++)
        {
            for (var c = 0; c < DctSize; c++)
            {
                input[c] = gray32x32[r * DctSize + c];
            }

            for (var k = 0; k < DctSize; k++)
            {
                rows[r, k] = Dct1(input, k);
            }
        }

        var dct = new double[DctSize, DctSize];
        for (var c = 0; c < DctSize; c++)
        {
            for (var r = 0; r < DctSize; r++)
            {
                input[r] = rows[r, c];
            }

            for (var k = 0; k < DctSize; k++)
            {
                dct[k, c] = Dct1(input, k);
            }
        }

        var low = new double[64];
        for (var r = 0; r < 8; r++)
        {
            for (var c = 0; c < 8; c++)
            {
                low[r * 8 + c] = dct[r, c];
            }
        }

        var sorted = (double[])low.Clone();
        Array.Sort(sorted);
        var med = (sorted[31] + sorted[32]) / 2.0;
        ulong h = 0;
        for (var i = 0; i < 64; i++)
        {
            if (low[i] > med)
            {
                h |= 1UL << (63 - i);
            }
        }

        return h;
    }

    /// <inheritdoc />
    public DecodedImage? Decode(ReadOnlySpan<byte> encodedImage)
    {
        if (encodedImage.IsEmpty)
        {
            return null;
        }

        try
        {
            var bytes = encodedImage.ToArray();
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null)
            {
                return null;
            }

            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxPixels)
            {
                return null;
            }

            // Unpremultiplied RGBA without any colour-space conversion (spec 06 §1.7.8); frame 0, no EXIF rotation.
            var target = new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var rgba = new byte[checked(info.Width * info.Height * 4)];
            var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                var result = codec.GetPixels(target, handle.AddrOfPinnedObject());
                if (result != SKCodecResult.Success)
                {
                    return null; // truncated / corrupt data: skip the page instead of hashing garbage (ID-B1, PR #855)
                }
            }
            finally
            {
                handle.Free();
            }

            return Pack(rgba, info, bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public ulong ComputeHash(DecodedImage image, HashKind kind)
    {
        ArgumentNullException.ThrowIfNull(image);
        Validate(image);
        switch (kind)
        {
            case HashKind.AHash:
                return AverageHashFromGray(ResizeToGray(image, 8, 8));
            case HashKind.DHash:
                return DifferenceHashFromGray(ResizeToGray(image, 9, 8));
            default:
                // pHash: grayscale FIRST, then resize (opposite order of aHash/dHash).
                var gray = new DecodedImage(
                    image.Width, image.Height, PixelMode.L, PillowResampler.ToGray(image));
                return PerceptionHashFromGray(PillowResampler.Resize(gray, DctSize, DctSize));
        }
    }

    /// <inheritdoc />
    public ImageHashes? ComputeHashes(ReadOnlySpan<byte> encodedImage)
    {
        var image = Decode(encodedImage);
        if (image is null)
        {
            return null;
        }

        try
        {
            return new ImageHashes(
                ComputeHash(image, HashKind.AHash),
                ComputeHash(image, HashKind.DHash),
                ComputeHash(image, HashKind.PHash));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static byte[] ResizeToGray(DecodedImage image, int w, int h)
    {
        // aHash/dHash: resize in the source colour mode first, then convert to grayscale.
        var resized = PillowResampler.Resize(image, w, h);
        return PillowResampler.ToGray(resized, w * h, image.Mode);
    }

    private static void Validate(DecodedImage image)
    {
        if (image.Width <= 0 || image.Height <= 0)
        {
            throw new ArgumentException("Image dimensions must be positive.", nameof(image));
        }

        var expected = (long)image.Width * image.Height * PillowResampler.Channels(image.Mode);
        if (image.Pixels is null || image.Pixels.Length != expected)
        {
            throw new ArgumentException("Pixel buffer length does not match dimensions and mode.", nameof(image));
        }
    }

    private static DecodedImage Pack(byte[] rgba, SKImageInfo info, byte[] encoded)
    {
        var n = info.Width * info.Height;
        var palette = IsPaletteFormat(encoded);
        if (info.AlphaType == SKAlphaType.Opaque || palette)
        {
            // Opaque (or palette: transparency is dropped by convert("L")) -> 3 bytes per pixel.
            var rgb = new byte[n * 3];
            for (var i = 0; i < n; i++)
            {
                rgb[i * 3] = rgba[i * 4];
                rgb[i * 3 + 1] = rgba[i * 4 + 1];
                rgb[i * 3 + 2] = rgba[i * 4 + 2];
            }

            return new DecodedImage(info.Width, info.Height, palette ? PixelMode.Palette : PixelMode.Rgb, rgb);
        }

        return new DecodedImage(info.Width, info.Height, PixelMode.Rgba, rgba);
    }

    private static bool IsPaletteFormat(byte[] d)
    {
        // GIF is always palette based; PNG colour type 3 (IHDR byte 25) is indexed.
        if (d.Length >= 6 && d[0] == (byte)'G' && d[1] == (byte)'I' && d[2] == (byte)'F')
        {
            return true;
        }

        return d.Length > 25 && d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G' && d[25] == 3;
    }

    private static ulong ParseHex(string s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var t = s.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            t = t[2..];
        }

        return ulong.Parse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }

    private static double[] BuildCosTable()
    {
        var t = new double[DctSize * DctSize];
        for (var k = 0; k < DctSize; k++)
        {
            for (var n = 0; n < DctSize; n++)
            {
                // Same expression order as the Python original: ((pi * k) * (2n + 1)) / (2N)
                t[k * DctSize + n] = Math.Cos(Math.PI * k * (2 * n + 1) / (2 * DctSize));
            }
        }

        return t;
    }

    private static double Dct1(double[] x, int k)
    {
        var sum = 0.0;
        for (var n = 0; n < DctSize; n++)
        {
            sum += x[n] * CosTable[k * DctSize + n];
        }

        return sum;
    }
}
