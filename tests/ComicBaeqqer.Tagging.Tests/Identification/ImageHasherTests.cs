using System.Globalization;
using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.Identification;
using SkiaSharp;

namespace ComicBaeqqer.Tagging.Tests.Identification;

// Module tagging-identify, part 1: ImageHasher, cropping, cover match score (docs/spec/06 §1, §3.6, §3.11).
public sealed class ImageHasherTests
{
    private static readonly ImageHasher Hasher = new();

    private static ulong U(JsonElement e) => ulong.Parse(e.GetString()!, CultureInfo.InvariantCulture);

    private static byte[] Pixels(JsonElement e) => e.EnumerateArray().Select(x => (byte)x.GetInt32()).ToArray();

    private static List<JsonElement> Cases(string file)
    {
        using var doc = TestData.ReadJson(file);
        return doc.RootElement.EnumerateArray().Select(x => x.Clone()).ToList();
    }

    public static IEnumerable<object[]> Indexes(string file) => Cases(file).Select((_, i) => new object[] { i });

    public static IEnumerable<object[]> AHashIdx() => Indexes("identify-ahash-pixels.json");

    public static IEnumerable<object[]> DHashIdx() => Indexes("identify-dhash-pixels.json");

    public static IEnumerable<object[]> PHashIdx() => Indexes("identify-phash-pixels.json");

    public static IEnumerable<object[]> HammingIdx() => Indexes("identify-hamming.json");

    public static IEnumerable<object[]> CropIdx() => Indexes("identify-crop-border.json");

    public static IEnumerable<object[]> ScoreIdx() => Indexes("identify-cover-match-score.json");

    [Theory]
    [MemberData(nameof(AHashIdx))]
    public void AverageHashVectors(int i)
    {
        var c = Cases("identify-ahash-pixels.json")[i];
        var px = Pixels(c.GetProperty("pixels"));
        var expected = U(c.GetProperty("expected"));
        Assert.Equal(expected, ImageHasher.AverageHashFromGray(px));
        // Same size => no resampling: the full pipeline must give the same result.
        var img = new DecodedImage(8, 8, PixelMode.L, px);
        Assert.Equal(expected, Hasher.ComputeHash(img, HashKind.AHash));
    }

    [Theory]
    [MemberData(nameof(DHashIdx))]
    public void DifferenceHashVectors(int i)
    {
        var c = Cases("identify-dhash-pixels.json")[i];
        var px = Pixels(c.GetProperty("pixels"));
        var expected = U(c.GetProperty("expected"));
        Assert.Equal(expected, ImageHasher.DifferenceHashFromGray(px));
        Assert.Equal(expected, Hasher.ComputeHash(new DecodedImage(9, 8, PixelMode.L, px), HashKind.DHash));
    }

    [Theory]
    [MemberData(nameof(PHashIdx))]
    public void PerceptionHashVectors(int i)
    {
        var c = Cases("identify-phash-pixels.json")[i];
        var px = Pixels(c.GetProperty("pixels"));
        var expected = U(c.GetProperty("expected"));
        Assert.Equal(expected, ImageHasher.PerceptionHashFromGray(px));
        Assert.Equal(expected, Hasher.ComputeHash(new DecodedImage(32, 32, PixelMode.L, px), HashKind.PHash));
    }

    [Theory]
    [MemberData(nameof(HammingIdx))]
    public void HammingVectors(int i)
    {
        var c = Cases("identify-hamming.json")[i];
        var expected = c.GetProperty("distance").GetInt32();
        string a = c.GetProperty("h1").GetString()!, b = c.GetProperty("h2").GetString()!;
        ulong Parse(string s, bool hex) =>
            hex ? ulong.Parse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : ulong.Parse(s, CultureInfo.InvariantCulture);
        var ha = Parse(a, c.GetProperty("h1IsHex").GetBoolean());
        var hb = Parse(b, c.GetProperty("h2IsHex").GetBoolean());
        Assert.Equal(expected, ImageHasher.HammingDistance(ha, hb));
        if (c.GetProperty("h1IsHex").GetBoolean() && c.GetProperty("h2IsHex").GetBoolean())
        {
            Assert.Equal(expected, ImageHasher.HammingDistanceHex(a, b));
        }
    }

    [Fact]
    public void HammingHexAcceptsPrefixAndWhitespace()
    {
        Assert.Equal(64, ImageHasher.HammingDistanceHex(" 0xFFFFFFFFFFFFFFFF ", "0X0"));
        Assert.Equal(0, ImageHasher.HammingDistanceHex("D4702B870DD8337B", "d4702b870dd8337b"));
        Assert.Throws<FormatException>(() => ImageHasher.HammingDistanceHex("xyz", "0"));
    }

    [Fact]
    public void PixelBufferHelpersRejectWrongLength()
    {
        Assert.Throws<ArgumentException>(() => ImageHasher.AverageHashFromGray(new byte[63]));
        Assert.Throws<ArgumentException>(() => ImageHasher.DifferenceHashFromGray(new byte[64]));
        Assert.Throws<ArgumentException>(() => ImageHasher.PerceptionHashFromGray(new byte[1023]));
        Assert.Throws<ArgumentException>(() => Hasher.ComputeHash(new DecodedImage(2, 2, PixelMode.Rgb, new byte[5]), HashKind.AHash));
    }

    [Fact]
    public void AHashBitLayoutFirstPixelIsMostSignificant()
    {
        var gray = new byte[64];
        gray[0] = 255;
        Assert.Equal(1UL << 63, ImageHasher.AverageHashFromGray(gray));
        gray[0] = 0;
        gray[63] = 255;
        Assert.Equal(1UL, ImageHasher.AverageHashFromGray(gray));
        Assert.Equal(0UL, ImageHasher.AverageHashFromGray(new byte[64]));
        Assert.Equal(0UL, ImageHasher.AverageHashFromGray(Enumerable.Repeat((byte)77, 64).ToArray()));
    }

    [Fact]
    public void FlatImagesResizeToTheSameValueAndHashToZero()
    {
        foreach (var v in new byte[] { 0, 255 })
        {
            var img = new DecodedImage(300, 200, PixelMode.Rgb, Enumerable.Repeat(v, 300 * 200 * 3).ToArray());
            Assert.Equal(0UL, Hasher.ComputeHash(img, HashKind.AHash));
            Assert.Equal(0UL, Hasher.ComputeHash(img, HashKind.DHash));
            if (v == 0)
            {
                // A white image has float-noise AC coefficients, so only black is guaranteed to give pHash 0.
                Assert.Equal(0UL, Hasher.ComputeHash(img, HashKind.PHash));
            }
        }
    }

    [Fact]
    public void GreyRgbAndLGiveIdenticalHashes()
    {
        var rnd = new Random(7);
        const int w = 123, h = 97;
        var l = new byte[w * h];
        rnd.NextBytes(l);
        var rgb = new byte[w * h * 3];
        for (var i = 0; i < l.Length; i++)
        {
            rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = l[i];
        }

        var a = new DecodedImage(w, h, PixelMode.L, l);
        var b = new DecodedImage(w, h, PixelMode.Rgb, rgb);
        foreach (var k in new[] { HashKind.AHash, HashKind.DHash, HashKind.PHash })
        {
            Assert.Equal(Hasher.ComputeHash(a, k), Hasher.ComputeHash(b, k));
        }
    }

    [Fact]
    public void HalfBlackHalfWhiteImageHasExpectedAHashAndDHash()
    {
        // left half black, right half white, 80x40 RGB
        const int w = 80, h = 40;
        var px = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            for (var x = w / 2; x < w; x++)
            {
                px[(y * w + x) * 3] = px[(y * w + x) * 3 + 1] = px[(y * w + x) * 3 + 2] = 255;
            }
        }

        var img = new DecodedImage(w, h, PixelMode.Rgb, px);
        // aHash: right 4 columns of each row set.
        Assert.Equal(0x0F0F0F0F0F0F0F0FUL, Hasher.ComputeHash(img, HashKind.AHash));
        // dHash of a horizontal ramp: strictly brighter to the right everywhere -> all bits set.
        var ramp = new byte[90 * 40 * 3];
        for (var y = 0; y < 40; y++)
        {
            for (var x = 0; x < 90; x++)
            {
                var v = (byte)(x * 255 / 89);
                ramp[(y * 90 + x) * 3] = ramp[(y * 90 + x) * 3 + 1] = ramp[(y * 90 + x) * 3 + 2] = v;
            }
        }

        Assert.Equal(ulong.MaxValue, Hasher.ComputeHash(new DecodedImage(90, 40, PixelMode.Rgb, ramp), HashKind.DHash));
    }

    [Fact]
    public void RgbaOpaqueEqualsRgbAndTransparentPixelsAreHandled()
    {
        var rnd = new Random(3);
        const int w = 64, h = 48;
        var rgb = new byte[w * h * 3];
        rnd.NextBytes(rgb);
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            rgba[i * 4] = rgb[i * 3];
            rgba[i * 4 + 1] = rgb[i * 3 + 1];
            rgba[i * 4 + 2] = rgb[i * 3 + 2];
            rgba[i * 4 + 3] = 255;
        }

        var a = new DecodedImage(w, h, PixelMode.Rgb, rgb);
        var b = new DecodedImage(w, h, PixelMode.Rgba, rgba);
        foreach (var k in new[] { HashKind.AHash, HashKind.DHash, HashKind.PHash })
        {
            Assert.Equal(Hasher.ComputeHash(a, k), Hasher.ComputeHash(b, k));
        }

        // Fully transparent image: premultiplied colours are 0 -> must not throw / divide by zero.
        var t = new DecodedImage(w, h, PixelMode.Rgba, new byte[w * h * 4]);
        Assert.Equal(0UL, Hasher.ComputeHash(t, HashKind.AHash));
        var la = new DecodedImage(w, h, PixelMode.La, new byte[w * h * 2]);
        Assert.Equal(0UL, Hasher.ComputeHash(la, HashKind.DHash));
    }
    [Fact]
    public void PaletteUsesNearestSamplingAndRgbUsesLanczos()
    {
        // 16x16: in the top 8 rows only the (odd, odd) pixels are bright, the bottom 8 rows are flat 128.
        // Nearest sampling (palette) only sees the bright pixels -> top half above average.
        // Lanczos averages the top half to ~64 -> bottom half above average.
        const int w = 16, h = 16;
        var px = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                byte v = y >= 8 ? (byte)128 : (x % 2 == 1 && y % 2 == 1) ? (byte)255 : (byte)0;
                px[(y * w + x) * 3] = px[(y * w + x) * 3 + 1] = px[(y * w + x) * 3 + 2] = v;
            }
        }

        var pal = Hasher.ComputeHash(new DecodedImage(w, h, PixelMode.Palette, px), HashKind.AHash);
        var rgb = Hasher.ComputeHash(new DecodedImage(w, h, PixelMode.Rgb, px), HashKind.AHash);
        Assert.Equal(0xFFFFFFFF00000000UL, pal);
        Assert.Equal(0x00000000FFFFFFFFUL, rgb);
        // pHash converts to L first and therefore resamples with Lanczos even for palette images.
        Assert.Equal(
            Hasher.ComputeHash(new DecodedImage(w, h, PixelMode.Rgb, px), HashKind.PHash),
            Hasher.ComputeHash(new DecodedImage(w, h, PixelMode.Palette, px), HashKind.PHash));
    }

    [Fact]
    public void FixtureCoverHashesMatchPillow()
    {
        var bytes = File.ReadAllBytes(TestData.PathOf("tagging-identify/cover.jpg"));
        using var doc = TestData.ReadJson("identify-fixture-hashes.json");
        var expected = doc.RootElement[0];
        var hashes = Hasher.ComputeHashes(bytes);
        Assert.NotNull(hashes);
        // Spec: exact only for libjpeg-turbo compatible decoders; SkiaSharp is one, but tolerate <= 2 bits.
        Assert.Equal(U(expected.GetProperty("ahash")), hashes.AHash);
        Assert.Equal(U(expected.GetProperty("dhash")), hashes.DHash);
        Assert.Equal(U(expected.GetProperty("phash")), hashes.PHash);
        Assert.Equal(hashes.AHash, hashes.Get(HashKind.AHash));
        Assert.Equal(hashes.DHash, hashes.Get(HashKind.DHash));
        Assert.Equal(hashes.PHash, hashes.Get(HashKind.PHash));
    }

    [Fact]
    public void DecodeReportsDimensionsOfTheFixtureCover()
    {
        var img = Hasher.Decode(File.ReadAllBytes(TestData.PathOf("tagging-identify/cover.jpg")));
        Assert.NotNull(img);
        Assert.Equal(800, img.Width);
        Assert.Equal(1280, img.Height);
        Assert.Equal(PixelMode.Rgb, img.Mode);
        Assert.Equal(800 * 1280 * 3, img.Pixels.Length);
    }

    [Fact]
    public void DoublePageRightHalfHashesLikeTheCover()
    {
        // test_crop: spread (2w x h) = [last page | cover]; right half must hash like the cover (lossless PNG here).
        var cover = Hasher.Decode(File.ReadAllBytes(TestData.PathOf("tagging-identify/cover.jpg")))!;
        var other = new DecodedImage(cover.Width, cover.Height, PixelMode.Rgb, Enumerable.Repeat((byte)40, cover.Pixels.Length).ToArray());
        var spread = new byte[cover.Width * 2 * cover.Height * 3];
        for (var y = 0; y < cover.Height; y++)
        {
            Buffer.BlockCopy(other.Pixels, y * cover.Width * 3, spread, y * cover.Width * 6, cover.Width * 3);
            Buffer.BlockCopy(cover.Pixels, y * cover.Width * 3, spread, y * cover.Width * 6 + cover.Width * 3, cover.Width * 3);
        }

        var right = CoverCropping.CropDoublePage(new DecodedImage(cover.Width * 2, cover.Height, PixelMode.Rgb, spread));
        Assert.Equal(cover.Width, right.Width);
        Assert.Equal(Hasher.ComputeHash(cover, HashKind.AHash), Hasher.ComputeHash(right, HashKind.AHash));
    }

    [Fact]
    public void DoublePageOddWidthUsesFloorOfHalf()
    {
        var img = new DecodedImage(5, 2, PixelMode.L, new byte[10]);
        Assert.Equal(3, CoverCropping.CropDoublePage(img).Width);
    }

    // ---- decoding guards (KI-REQ-03, PR #855 / ID-B1) ----

    [Fact]
    public void UndecodableDataYieldsNullInsteadOfHashZero()
    {
        Assert.Null(Hasher.Decode(ReadOnlySpan<byte>.Empty));
        Assert.Null(Hasher.Decode("this is not an image"u8));
        Assert.Null(Hasher.ComputeHashes("this is not an image"u8));
        Assert.Null(Hasher.ComputeHashes(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void TruncatedJpegIsSkippedNotHashed()
    {
        var bytes = File.ReadAllBytes(TestData.PathOf("tagging-identify/cover.jpg"));
        var truncated = bytes.AsSpan(0, bytes.Length / 3);
        Assert.Null(Hasher.Decode(truncated));
        Assert.Null(Hasher.ComputeHashes(truncated));
        Assert.Null(Hasher.ComputeHashes(bytes.AsSpan(0, 100)));
    }

    [Fact]
    public void RandomGarbageNeverThrows()
    {
        var rnd = new Random(11);
        for (var i = 0; i < 20; i++)
        {
            var junk = new byte[rnd.Next(1, 5000)];
            rnd.NextBytes(junk);
            Assert.Null(Hasher.ComputeHashes(junk));
        }
    }

    [Fact]
    public void PngRoundTripIsLosslessAndHashable()
    {
        const int w = 70, h = 50;
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var rnd = new Random(5);
        var expected = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var r = (byte)rnd.Next(256);
                var g = (byte)rnd.Next(256);
                var b = (byte)rnd.Next(256);
                bmp.SetPixel(x, y, new SKColor(r, g, b));
                expected[(y * w + x) * 3] = r;
                expected[(y * w + x) * 3 + 1] = g;
                expected[(y * w + x) * 3 + 2] = b;
            }
        }

        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var img = Hasher.Decode(data.ToArray());
        Assert.NotNull(img);
        Assert.Equal(PixelMode.Rgb, img.Mode);
        Assert.Equal(expected, img.Pixels);
        var viaBytes = Hasher.ComputeHashes(data.ToArray());
        Assert.Equal(Hasher.ComputeHash(new DecodedImage(w, h, PixelMode.Rgb, expected), HashKind.PHash), viaBytes!.PHash);
    }

    [Fact]
    public void PngWithAlphaDecodesAsRgbaUnpremultiplied()
    {
        using var bmp = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bmp.Erase(new SKColor(200, 100, 50, 128));
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var img = Hasher.Decode(data.ToArray());
        Assert.NotNull(img);
        Assert.Equal(PixelMode.Rgba, img.Mode);
        Assert.Equal(200, img.Pixels[0]);
        Assert.Equal(128, img.Pixels[3]);
    }

    // ---- crop border (identify-crop-border.json) ----

    private static DecodedImage BuildCropImage(JsonElement c)
    {
        int w = c.GetProperty("width").GetInt32(), h = c.GetProperty("height").GetInt32();
        var bg = c.GetProperty("background").EnumerateArray().Select(x => (byte)x.GetInt32()).ToArray();
        var px = new byte[w * h * 3];
        for (var i = 0; i < w * h; i++)
        {
            px[i * 3] = bg[0];
            px[i * 3 + 1] = bg[1];
            px[i * 3 + 2] = bg[2];
        }

        foreach (var r in c.GetProperty("rects").EnumerateArray())
        {
            var a = r.EnumerateArray().ToArray();
            var col = a[4].EnumerateArray().Select(x => (byte)x.GetInt32()).ToArray();
            for (var y = a[1].GetInt32(); y < a[3].GetInt32(); y++)
            {
                for (var x = a[0].GetInt32(); x < a[2].GetInt32(); x++)
                {
                    px[(y * w + x) * 3] = col[0];
                    px[(y * w + x) * 3 + 1] = col[1];
                    px[(y * w + x) * 3 + 2] = col[2];
                }
            }
        }

        return new DecodedImage(w, h, PixelMode.Rgb, px);
    }

    [Theory]
    [MemberData(nameof(CropIdx))]
    public void CropBorderVectors(int i)
    {
        var c = Cases("identify-crop-border.json")[i];
        var img = BuildCropImage(c);
        var a = CoverCropping.AnalyzeBorder(img);
        var bbox = c.GetProperty("expectedBBox");
        if (bbox.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(a.Box);
        }
        else
        {
            var e = bbox.EnumerateArray().Select(x => x.GetInt32()).ToArray();
            Assert.Equal(new PixelBox(e[0], e[1], e[2], e[3]), a.Box);
        }

        Assert.Equal(c.GetProperty("widthPercent").GetInt32(), a.WidthPercent);
        Assert.Equal(c.GetProperty("heightPercent").GetInt32(), a.HeightPercent);

        var cropped = CoverCropping.CropBorder(img, c.GetProperty("ratio").GetInt32());
        var expectedCrop = c.GetProperty("expectedCrop");
        if (expectedCrop.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(cropped);
        }
        else
        {
            var e = expectedCrop.EnumerateArray().Select(x => x.GetInt32()).ToArray();
            Assert.NotNull(cropped);
            Assert.Equal(e[2] - e[0], cropped.Width);
            Assert.Equal(e[3] - e[1], cropped.Height);
        }
    }

    [Fact]
    public void CropKeepsModeAndPixelsOfTheOriginal()
    {
        var px = new byte[10 * 10 * 4];
        for (var y = 3; y < 7; y++)
        {
            for (var x = 2; x < 8; x++)
            {
                var o = (y * 10 + x) * 4;
                px[o] = 250;
                px[o + 3] = 255;
            }
        }

        var cropped = CoverCropping.CropBorder(new DecodedImage(10, 10, PixelMode.Rgba, px), 10);
        Assert.NotNull(cropped);
        Assert.Equal(PixelMode.Rgba, cropped.Mode);
        Assert.Equal((6, 4), (cropped.Width, cropped.Height));
        Assert.All(Enumerable.Range(0, 24), i => Assert.Equal(250, cropped.Pixels[i * 4]));
    }

    [Fact]
    public void CropBorderGrayscaleImagesUseTheLevelAsAllChannels()
    {
        var px = new byte[20 * 20];
        for (var y = 5; y < 15; y++)
        {
            for (var x = 5; x < 15; x++)
            {
                px[y * 20 + x] = 101;
            }
        }

        var a = CoverCropping.AnalyzeBorder(new DecodedImage(20, 20, PixelMode.L, px));
        Assert.Equal(new PixelBox(5, 5, 15, 15), a.Box);
        Assert.Equal(50, a.WidthPercent);
        // value exactly 100 is not content
        Assert.Null(CoverCropping.AnalyzeBorder(new DecodedImage(2, 2, PixelMode.L, [100, 100, 100, 100])).Box);
    }

    [Fact]
    public void CropRejectsOutOfRangeBox()
    {
        var img = new DecodedImage(4, 4, PixelMode.L, new byte[16]);
        Assert.Throws<ArgumentOutOfRangeException>(() => CoverCropping.Crop(img, new PixelBox(0, 0, 5, 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => CoverCropping.Crop(img, new PixelBox(2, 2, 2, 4)));
    }

    // ---- cover match score (identify-cover-match-score.json) ----

    [Theory]
    [MemberData(nameof(ScoreIdx))]
    public async Task CoverMatchScoreVectors(int i)
    {
        var c = Cases("identify-cover-match-score.json")[i];
        ImageHash? ToHash(JsonElement e) => e.ValueKind == JsonValueKind.Null
            ? null
            : new ImageHash(e.GetProperty("Hash").GetUInt64(), e.GetProperty("Kind").GetString()!, e.GetProperty("URL").GetString()!);

        var primary = ToHash(c.GetProperty("primary"));
        var alts = c.GetProperty("alternates").EnumerateArray().Select(a => ToHash(a)!).ToList();
        var local = c.GetProperty("localHashes").EnumerateArray()
            .Select(l => new LocalImageHash(l.GetProperty("name").GetString()!, U(l.GetProperty("hash")))).ToList();
        var downloaded = c.GetProperty("downloadedUrlHashes").EnumerateObject()
            .ToDictionary(p => p.Name, p => ulong.Parse(p.Value.GetString()!, CultureInfo.InvariantCulture));

        Task<IReadOnlyList<RemoteImageHash>> Resolve(IReadOnlyList<string> urls, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RemoteImageHash>>(
                urls.Where(downloaded.ContainsKey).Select(u => new RemoteImageHash(u, downloaded[u])).ToList());

        var score = await CoverMatchScorer.GetScoreAsync(primary, alts, local, Resolve, TestContext.Current.CancellationToken);
        var e = c.GetProperty("expected");
        Assert.Equal(e.GetProperty("score").GetInt32(), score.Value);
        Assert.Equal(e.GetProperty("url").GetString(), score.Url);
        Assert.Equal(U(e.GetProperty("remote_hash")), score.RemoteHash);
        Assert.Equal(U(e.GetProperty("local_hash")), score.LocalHash);
        Assert.Equal(e.GetProperty("local_hash_name").GetString(), score.LocalHashName);
    }

    [Fact]
    public async Task ResolverIsNotCalledForTypedHashesAndHonoursCancellation()
    {
        var calls = 0;
        Task<IReadOnlyList<RemoteImageHash>> Resolve(IReadOnlyList<string> urls, CancellationToken ct)
        {
            calls++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<RemoteImageHash>>([]);
        }

        var s = await CoverMatchScorer.GetScoreAsync(
            new ImageHash(5, "ahash", "x"), [new ImageHash(6, "phash", "y")], [new LocalImageHash("0", 5)], Resolve, TestContext.Current.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(0, s.Value);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => CoverMatchScorer.GetScoreAsync(
            new ImageHash(0, "", "u"), [], [new LocalImageHash("0", 1)], Resolve, cts.Token));
    }

    [Fact]
    public async Task UnresolvableUrlsFallBackToNoMatch()
    {
        var s = await CoverMatchScorer.GetScoreAsync(
            new ImageHash(0, "", "u"), [], [new LocalImageHash("0", 1)], (_, _) => Task.FromResult<IReadOnlyList<RemoteImageHash>>([]), TestContext.Current.CancellationToken);
        Assert.Equal(CoverMatchScorer.NoMatch, s);
    }
}
