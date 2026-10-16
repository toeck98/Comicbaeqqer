using ComicBaeqqer.Tagging.Settings;
using SkiaSharp;

namespace ComicBaeqqer.Web.Services.Covers;

/// <summary>How a new cover image is prepared before it is written (plan 07 7.9: original bytes by default, optional downscale/re-encode).</summary>
public sealed record CoverImageOptions
{
    /// <summary>Default size limit of an uploaded image (20 MB).</summary>
    public const long DefaultMaxBytes = 20L * 1024 * 1024;

    /// <summary>Largest accepted edge (decompression bomb guard).</summary>
    public const int MaxAcceptedEdge = 20000;

    /// <summary>Largest accepted pixel count (decompression bomb guard).</summary>
    public const long MaxAcceptedPixels = 120_000_000;

    /// <summary>Always decode and encode again (also without scaling).</summary>
    public bool Reencode { get; init; }

    /// <summary>Scale down so that the longer edge is at most this many pixels; 0 = never scale.</summary>
    public int MaxEdge { get; init; }

    /// <summary>Quality of re-encoded JPEG/WebP images (1..100).</summary>
    public int Quality { get; init; } = 90;

    /// <summary>Largest accepted input in bytes.</summary>
    public long MaxBytes { get; init; } = DefaultMaxBytes;

    /// <summary>Builds the options from the settings (<c>Archives.Cover*</c>).</summary>
    public static CoverImageOptions FromSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var archives = settings.Archives;
        return new CoverImageOptions
        {
            MaxEdge = Math.Max(0, archives.CoverMaxEdge),
            Quality = Math.Clamp(archives.CoverQuality, 1, 100),
            MaxBytes = archives.CoverMaxImageMb > 0 ? archives.CoverMaxImageMb * 1024L * 1024 : DefaultMaxBytes,
        };
    }
}

/// <summary>A validated image ready to become a page.</summary>
/// <param name="Data">Bytes to write (the original bytes unless <paramref name="Changed"/>).</param>
/// <param name="FileName">Suggested page file name (only the extension matters).</param>
/// <param name="Width">Pixel width of <paramref name="Data"/>.</param>
/// <param name="Height">Pixel height of <paramref name="Data"/>.</param>
/// <param name="ContentType">MIME type of <paramref name="Data"/>.</param>
/// <param name="Changed">True if the image was scaled or re-encoded.</param>
public sealed record PreparedCover(byte[] Data, string FileName, int Width, int Height, string ContentType, bool Changed);

/// <summary>Outcome of <see cref="CoverImageProcessor.Prepare"/>.</summary>
/// <param name="Cover">The image, null on failure.</param>
/// <param name="Error">English failure reason.</param>
public sealed record CoverPrepareResult(PreparedCover? Cover, string? Error)
{
    /// <summary>True if <see cref="Cover"/> is available.</summary>
    public bool Success => Cover is not null;
}

/// <summary>Validates (size, type, decodability) and optionally downsizes cover images (plan 07 7.9).</summary>
public static class CoverImageProcessor
{
    /// <summary>Validates <paramref name="data"/>; scales or re-encodes only if the options ask for it.</summary>
    public static CoverPrepareResult Prepare(byte[] data, CoverImageOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);
        if (data.Length == 0)
        {
            return Fail("The image is empty.");
        }

        if (data.Length > options.MaxBytes)
        {
            return Fail($"The image is too large ({data.Length / (1024 * 1024)} MB, the limit is {options.MaxBytes / (1024 * 1024)} MB).");
        }

        try
        {
            using var codec = SKCodec.Create(new SKMemoryStream(data));
            if (codec is null)
            {
                return Fail("The file is not a decodable image.");
            }

            var (extension, contentType) = codec.EncodedFormat switch
            {
                SKEncodedImageFormat.Jpeg => (".jpg", "image/jpeg"),
                SKEncodedImageFormat.Png => (".png", "image/png"),
                SKEncodedImageFormat.Webp => (".webp", "image/webp"),
                SKEncodedImageFormat.Gif => (".gif", "image/gif"),
                SKEncodedImageFormat.Bmp => (".bmp", "image/bmp"),
                _ => ((string?)null, (string?)null),
            };
            if (extension is null || contentType is null)
            {
                return Fail($"The image type {codec.EncodedFormat} is not supported (allowed: JPEG, PNG, WebP, GIF, BMP).");
            }

            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || info.Width > CoverImageOptions.MaxAcceptedEdge || info.Height > CoverImageOptions.MaxAcceptedEdge
                || (long)info.Width * info.Height > CoverImageOptions.MaxAcceptedPixels)
            {
                return Fail($"The image dimensions {info.Width}x{info.Height} are not accepted.");
            }

            // A full decode proves that the data is intact (a truncated file would otherwise only fail in the reader).
            using var bitmap = new SKBitmap(info);
            var decoded = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
            if (decoded != SKCodecResult.Success)
            {
                return Fail($"The image cannot be decoded completely ({decoded}).");
            }

            var longEdge = Math.Max(info.Width, info.Height);
            var scale = options.MaxEdge > 0 && longEdge > options.MaxEdge;
            if (!scale && !options.Reencode)
            {
                return new CoverPrepareResult(new PreparedCover(data, "cover" + extension, info.Width, info.Height, contentType, false), null);
            }

            var width = info.Width;
            var height = info.Height;
            var target = bitmap;
            SKBitmap? resized = null;
            try
            {
                if (scale)
                {
                    var factor = (double)options.MaxEdge / longEdge;
                    width = Math.Max(1, (int)Math.Round(info.Width * factor));
                    height = Math.Max(1, (int)Math.Round(info.Height * factor));
                    resized = bitmap.Resize(new SKImageInfo(width, height, bitmap.ColorType, bitmap.AlphaType), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                    if (resized is null)
                    {
                        return Fail("The image cannot be scaled.");
                    }

                    target = resized;
                }

                var quality = Math.Clamp(options.Quality, 1, 100);
                var (format, outExtension, outType) = codec.EncodedFormat switch
                {
                    SKEncodedImageFormat.Png => (SKEncodedImageFormat.Png, ".png", "image/png"),
                    SKEncodedImageFormat.Webp => (SKEncodedImageFormat.Webp, ".webp", "image/webp"),
                    _ => (SKEncodedImageFormat.Jpeg, ".jpg", "image/jpeg"),
                };
                using var image = SKImage.FromBitmap(target);
                using var encoded = image.Encode(format, quality);
                if (encoded is null)
                {
                    return Fail("The image cannot be encoded.");
                }

                return new CoverPrepareResult(new PreparedCover(encoded.ToArray(), "cover" + outExtension, width, height, outType, true), null);
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail("The image cannot be processed: " + ex.Message);
        }
    }

    private static CoverPrepareResult Fail(string error) => new(null, error);
}
