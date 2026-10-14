using System.Numerics;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>Perceptual hash kinds (spec 06 §1.1; JSON names lower-case "ahash"/"dhash"/"phash"). Declaration order = quick-tag sort order (phash, dhash, ahash).</summary>
public enum HashKind
{
    /// <summary>Perceptual (DCT) hash.</summary>
    PHash,

    /// <summary>Difference hash.</summary>
    DHash,

    /// <summary>Average hash.</summary>
    AHash,
}

/// <summary>Pixel layout of a <see cref="DecodedImage"/> (Pillow modes relevant for bit-exact hashing, spec 06 §1.7).</summary>
public enum PixelMode
{
    /// <summary>8-bit grayscale.</summary>
    L,

    /// <summary>8-bit RGB.</summary>
    Rgb,

    /// <summary>8-bit RGBA (premultiplied path during resize, spec 06 §1.7.6).</summary>
    Rgba,

    /// <summary>Grayscale + alpha.</summary>
    La,

    /// <summary>Palette image expanded with NEAREST semantics (spec 06 §1.7.7).</summary>
    Palette,
}

/// <summary>A decoded raw image buffer (row-major, no padding).</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Mode">Pixel mode.</param>
/// <param name="Pixels">Pixel bytes (Width * Height * channels).</param>
public sealed record DecodedImage(int Width, int Height, PixelMode Mode, byte[] Pixels);

/// <summary>All three hashes of one image.</summary>
/// <param name="AHash">Average hash.</param>
/// <param name="DHash">Difference hash.</param>
/// <param name="PHash">Perceptual hash.</param>
public sealed record ImageHashes(ulong AHash, ulong DHash, ulong PHash)
{
    /// <summary>Hash of the given kind.</summary>
    public ulong Get(HashKind kind) => kind switch
    {
        HashKind.AHash => AHash,
        HashKind.DHash => DHash,
        _ => PHash,
    };
}

/// <summary>
/// Pillow-compatible perceptual hashing (Python <c>ImageHasher</c>, docs/spec/06-identification.md §1). Decoding with
/// SkiaSharp into raw buffers, then OUR OWN Pillow-compatible Lanczos resize (horizontal first, 8-bit fixed point,
/// §1.7.2–§1.7.4) and "L" conversion (§1.7.5) so hashes match the original (deviation ≤ 3 bits for JPEG, §1.7.9).
/// Decode failures return null ("no hash") instead of the original's hash 0 (ID-B1). Thread-safe, stateless.
/// Vectors: identify-ahash-pixels.json, identify-dhash-pixels.json, identify-phash-pixels.json, identify-fixture-hashes.json,
/// identify-hamming.json. Module tagging-identify.
/// </summary>
public interface IImageHasher
{
    /// <summary>Decodes encoded image bytes (JPEG/PNG/GIF/WebP/BMP...) into a raw buffer; null when undecodable (KI-REQ-03, PR #855: decode completely here).</summary>
    DecodedImage? Decode(ReadOnlySpan<byte> encodedImage);

    /// <summary>Computes one hash of a decoded image.</summary>
    ulong ComputeHash(DecodedImage image, HashKind kind);

    /// <summary>Decodes and computes all three hashes; null when undecodable.</summary>
    ImageHashes? ComputeHashes(ReadOnlySpan<byte> encodedImage);
}

/// <summary>Default <see cref="IImageHasher"/> + the pure grayscale functions used by the vectors (module tagging-identify).</summary>
public sealed class ImageHasher : IImageHasher
{
    /// <summary>Hamming distance of two 64-bit hashes (popcount of XOR).</summary>
    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>Hamming distance of two hex strings (optional "0x", surrounding whitespace; spec 06 §1.6).</summary>
    public static int HammingDistanceHex(string a, string b) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1.6");

    /// <summary>aHash of an already 8x8 grayscale buffer (64 bytes): bit set where pixel &gt; average (spec 06 §1.3).</summary>
    public static ulong AverageHashFromGray(ReadOnlySpan<byte> gray8x8) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1.3");

    /// <summary>dHash of an already 9x8 grayscale buffer (72 bytes) (spec 06 §1.4).</summary>
    public static ulong DifferenceHashFromGray(ReadOnlySpan<byte> gray9x8) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1.4");

    /// <summary>pHash of an already 32x32 grayscale buffer (1024 bytes): DCT, top-left 8x8, median (spec 06 §1.5).</summary>
    public static ulong PerceptionHashFromGray(ReadOnlySpan<byte> gray32x32) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1.5");

    /// <inheritdoc />
    public DecodedImage? Decode(ReadOnlySpan<byte> encodedImage) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1.7.8, §1.8");

    /// <inheritdoc />
    public ulong ComputeHash(DecodedImage image, HashKind kind) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1.3-§1.7");

    /// <inheritdoc />
    public ImageHashes? ComputeHashes(ReadOnlySpan<byte> encodedImage) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §1, ID-B1");
}
