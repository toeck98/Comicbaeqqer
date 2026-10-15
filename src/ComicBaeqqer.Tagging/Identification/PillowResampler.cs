namespace ComicBaeqqer.Tagging.Identification;

/// <summary>
/// Pillow-compatible resampling and grayscale conversion on raw 8-bit buffers (docs/spec/06 §1.7). Internal helper of
/// <see cref="ImageHasher"/>; bit-exact with Pillow's <c>Resample.c</c> (8 bpc path) and <c>Convert.c</c>.
/// </summary>
internal static class PillowResampler
{
    private const int PrecisionBits = 32 - 8 - 2;

    /// <summary>Number of interleaved 8-bit channels of a pixel mode.</summary>
    public static int Channels(PixelMode mode) => mode switch
    {
        PixelMode.L => 1,
        PixelMode.La => 2,
        PixelMode.Rgba => 4,
        _ => 3, // Rgb and Palette (palette images arrive expanded to RGB)
    };

    /// <summary>Pillow <c>Image.resize((w, h), LANCZOS)</c> dispatch (§1.7.1) returning a new buffer in the same mode.</summary>
    public static byte[] Resize(DecodedImage src, int dstW, int dstH)
    {
        if (src.Width == dstW && src.Height == dstH)
        {
            return (byte[])src.Pixels.Clone();
        }

        var ch = Channels(src.Mode);
        if (src.Mode == PixelMode.Palette)
        {
            return ResizeNearest(src.Pixels, src.Width, src.Height, ch, dstW, dstH);
        }

        if (src.Mode is PixelMode.Rgba or PixelMode.La)
        {
            var alphaIdx = ch - 1;
            var pre = (byte[])src.Pixels.Clone();
            for (var i = 0; i < pre.Length; i += ch)
            {
                var a = pre[i + alphaIdx];
                for (var c = 0; c < alphaIdx; c++)
                {
                    pre[i + c] = MulDiv255(pre[i + c], a);
                }
            }

            var res = ResizeLanczos(pre, src.Width, src.Height, ch, dstW, dstH);
            for (var i = 0; i < res.Length; i += ch)
            {
                var a = res[i + alphaIdx];
                if (a == 0 || a == 255)
                {
                    continue;
                }

                for (var c = 0; c < alphaIdx; c++)
                {
                    res[i + c] = Clip8(255 * res[i + c] / a);
                }
            }

            return res;
        }

        return ResizeLanczos(src.Pixels, src.Width, src.Height, ch, dstW, dstH);
    }

    /// <summary>Pillow <c>convert("L")</c> (§1.7.5) returning one byte per pixel.</summary>
    public static byte[] ToGray(DecodedImage src) => ToGray(src.Pixels, src.Width * src.Height, src.Mode);

    /// <summary>Pillow <c>convert("L")</c> on a raw buffer of <paramref name="pixelCount"/> pixels.</summary>
    public static byte[] ToGray(byte[] p, int pixelCount, PixelMode mode)
    {
        var res = new byte[pixelCount];
        var ch = Channels(mode);
        if (mode is PixelMode.L or PixelMode.La)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                res[i] = p[i * ch];
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                res[i] = RgbToL(p[i * ch], p[i * ch + 1], p[i * ch + 2]);
            }
        }

        return res;
    }

    /// <summary>ITU-R 601-2 luma as in Pillow's <c>L24</c> macro.</summary>
    public static byte RgbToL(int r, int g, int b) => (byte)((r * 19595 + g * 38470 + b * 7471 + 0x8000) >> 16);

    private static byte MulDiv255(int a, int b)
    {
        var t = a * b + 128;
        return (byte)(((t >> 8) + t) >> 8);
    }

    private static byte Clip8(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    private static byte[] ResizeNearest(byte[] src, int sw, int sh, int ch, int dw, int dh)
    {
        var res = new byte[dw * dh * ch];
        double a0 = (double)sw / dw, a4 = (double)sh / dh;
        var xin = new int[dw];
        var xo = a0 * 0.5;
        for (var x = 0; x < dw; x++)
        {
            xin[x] = xo < 0 ? -1 : (int)xo;
            xo += a0;
        }

        var yo = a4 * 0.5;
        for (var y = 0; y < dh; y++)
        {
            var yi = Math.Clamp((int)yo, 0, sh - 1);
            yo += a4;
            for (var x = 0; x < dw; x++)
            {
                var xi = Math.Clamp(xin[x], 0, sw - 1);
                Buffer.BlockCopy(src, (yi * sw + xi) * ch, res, (y * dw + x) * ch, ch);
            }
        }

        return res;
    }

    private static byte[] ResizeLanczos(byte[] src, int sw, int sh, int ch, int dw, int dh)
    {
        var cur = src;
        var curW = sw;
        if (dw != sw)
        {
            var (bounds, kk, ksize) = Coefficients(sw, dw);
            var tmp = new byte[dw * sh * ch];
            for (var y = 0; y < sh; y++)
            {
                for (var xx = 0; xx < dw; xx++)
                {
                    var (xmin, xmax) = bounds[xx];
                    for (var c = 0; c < ch; c++)
                    {
                        var ss = 1 << (PrecisionBits - 1);
                        for (var x = 0; x < xmax; x++)
                        {
                            ss += src[(y * sw + xmin + x) * ch + c] * kk[xx * ksize + x];
                        }

                        tmp[(y * dw + xx) * ch + c] = Clip8(ss >> PrecisionBits);
                    }
                }
            }

            cur = tmp;
            curW = dw;
        }

        if (dh == sh)
        {
            return cur;
        }

        var (vb, vk, vks) = Coefficients(sh, dh);
        var res = new byte[curW * dh * ch];
        for (var yy = 0; yy < dh; yy++)
        {
            var (ymin, ymax) = vb[yy];
            for (var x = 0; x < curW; x++)
            {
                for (var c = 0; c < ch; c++)
                {
                    var ss = 1 << (PrecisionBits - 1);
                    for (var y = 0; y < ymax; y++)
                    {
                        ss += cur[((ymin + y) * curW + x) * ch + c] * vk[yy * vks + y];
                    }

                    res[(yy * curW + x) * ch + c] = Clip8(ss >> PrecisionBits);
                }
            }
        }

        return res;
    }

    private static double Sinc(double x)
    {
        if (x == 0.0)
        {
            return 1.0;
        }

        x *= Math.PI;
        return Math.Sin(x) / x;
    }

    private static double Lanczos(double x) => x is >= -3.0 and < 3.0 ? Sinc(x) * Sinc(x / 3.0) : 0.0;

    private static ((int Min, int Count)[] Bounds, int[] Kernel, int KSize) Coefficients(int inSize, int outSize)
    {
        var scale = (double)inSize / outSize;
        var filterScale = scale < 1.0 ? 1.0 : scale;
        var support = 3.0 * filterScale;
        var ksize = (int)Math.Ceiling(support) * 2 + 1;
        var bounds = new (int, int)[outSize];
        var kk = new int[outSize * ksize];
        var pre = new double[ksize];
        var ss = 1.0 / filterScale;
        for (var xx = 0; xx < outSize; xx++)
        {
            var center = (xx + 0.5) * scale;
            var xmin = (int)(center - support + 0.5);
            if (xmin < 0)
            {
                xmin = 0;
            }

            var xmax = (int)(center + support + 0.5);
            if (xmax > inSize)
            {
                xmax = inSize;
            }

            xmax -= xmin;
            double ww = 0;
            for (var x = 0; x < xmax; x++)
            {
                var w = Lanczos((x + xmin - center + 0.5) * ss);
                pre[x] = w;
                ww += w;
            }

            for (var x = 0; x < xmax; x++)
            {
                if (ww != 0.0)
                {
                    pre[x] /= ww;
                }

                kk[xx * ksize + x] = pre[x] < 0
                    ? (int)(-0.5 + pre[x] * (1 << PrecisionBits))
                    : (int)(0.5 + pre[x] * (1 << PrecisionBits));
            }

            bounds[xx] = (xmin, xmax);
        }

        return (bounds, kk, ksize);
    }
}
