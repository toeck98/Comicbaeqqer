namespace ComicBaeqqer.Tagging.Identification;

/// <summary>Pixel box (left/top inclusive, right/bottom exclusive) like Pillow's <c>getbbox()</c>.</summary>
/// <param name="Left">Left edge (inclusive).</param>
/// <param name="Top">Top edge (inclusive).</param>
/// <param name="Right">Right edge (exclusive).</param>
/// <param name="Bottom">Bottom edge (exclusive).</param>
public readonly record struct PixelBox(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Box width.</summary>
    public int Width => Right - Left;

    /// <summary>Box height.</summary>
    public int Height => Bottom - Top;
}

/// <summary>Result of the black-border analysis (spec 06 §3.6 <c>_crop_border</c>).</summary>
/// <param name="Box">Bounding box of all pixels with any channel &gt; 100; null when there is none.</param>
/// <param name="WidthPercent">Truncated percentage of the width that is border.</param>
/// <param name="HeightPercent">Truncated percentage of the height that is border.</param>
public sealed record BorderAnalysis(PixelBox? Box, int WidthPercent, int HeightPercent);

/// <summary>Cover image cropping helpers of the identifier (docs/spec/06 §3.6): double-page split and black-border crop.</summary>
public static class CoverCropping
{
    /// <summary>Content threshold: a pixel is content when max(R, G, B) is greater than this value.</summary>
    public const int ContentThreshold = 100;

    /// <summary>Right half of a double-page spread (<c>_crop_double_page</c>): x from <c>floor(w/2)</c> to w.</summary>
    public static DecodedImage CropDoublePage(DecodedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Crop(image, new PixelBox(image.Width / 2, 0, image.Width, image.Height));
    }

    /// <summary>Computes the content bounding box and border percentages (spec 06 §3.6).</summary>
    public static BorderAnalysis AnalyzeBorder(DecodedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var ch = PillowResampler.Channels(image.Mode);
        var gray = image.Mode is PixelMode.L or PixelMode.La;
        int w = image.Width, h = image.Height;
        var p = image.Pixels;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
        {
            var row = y * w * ch;
            for (var x = 0; x < w; x++)
            {
                var o = row + x * ch;
                var m = gray ? p[o] : Math.Max(p[o], Math.Max(p[o + 1], p[o + 2]));
                if (m > ContentThreshold)
                {
                    if (x < minX)
                    {
                        minX = x;
                    }

                    if (x > maxX)
                    {
                        maxX = x;
                    }

                    if (y < minY)
                    {
                        minY = y;
                    }

                    maxY = y;
                }
            }
        }

        if (maxX < 0)
        {
            return new BorderAnalysis(null, 0, 0);
        }

        var box = new PixelBox(minX, minY, maxX + 1, maxY + 1);
        var wp = (int)(100 - ((double)box.Width / w * 100));
        var hp = (int)(100 - ((double)box.Height / h * 100));
        return new BorderAnalysis(box, wp, hp);
    }

    /// <summary>
    /// <c>_crop_border</c>: crops to the content box when the border exceeds <paramref name="ratio"/> percent (strictly) in
    /// width or height; null when no crop is needed. The image must be fully decoded (corrupt pages are skipped upstream).
    /// </summary>
    public static DecodedImage? CropBorder(DecodedImage image, int ratio)
    {
        var a = AnalyzeBorder(image);
        if (a.Box is { } box && (a.WidthPercent > ratio || a.HeightPercent > ratio))
        {
            return Crop(image, box);
        }

        return null;
    }

    /// <summary>Crops a decoded image (mode preserved).</summary>
    public static DecodedImage Crop(DecodedImage image, PixelBox box)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (box.Left < 0 || box.Top < 0 || box.Right > image.Width || box.Bottom > image.Height
            || box.Width <= 0 || box.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(box), "Crop box is outside the image or empty.");
        }

        var ch = PillowResampler.Channels(image.Mode);
        var res = new byte[box.Width * box.Height * ch];
        for (var y = 0; y < box.Height; y++)
        {
            Buffer.BlockCopy(
                image.Pixels,
                ((box.Top + y) * image.Width + box.Left) * ch,
                res,
                y * box.Width * ch,
                box.Width * ch);
        }

        return new DecodedImage(box.Width, box.Height, image.Mode, res);
    }
}
