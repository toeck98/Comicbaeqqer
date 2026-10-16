using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Services.Covers;
using SkiaSharp;

namespace ComicBaeqqer.Web.Tests.Covers;

/// <summary>Plan 07 7.9: size/type/decodability checks and optional downscale of cover images.</summary>
public sealed class CoverImageProcessorTests
{
    [Fact]
    public void OriginalBytesStayUnchangedByDefault()
    {
        var png = CoverTestImages.Png(40, 60);

        var result = CoverImageProcessor.Prepare(png, new CoverImageOptions());

        Assert.True(result.Success);
        Assert.Same(png, result.Cover!.Data);
        Assert.False(result.Cover.Changed);
        Assert.Equal((40, 60, "cover.png", "image/png"), (result.Cover.Width, result.Cover.Height, result.Cover.FileName, result.Cover.ContentType));
    }

    [Fact]
    public void TheExtensionFollowsTheContentNotTheUploadName()
    {
        var result = CoverImageProcessor.Prepare(CoverTestImages.Jpeg(30, 30), new CoverImageOptions());

        Assert.Equal("cover.jpg", result.Cover!.FileName);
    }

    [Fact]
    public void LargeImagesAreScaledDownKeepingTheAspectRatio()
    {
        var result = CoverImageProcessor.Prepare(CoverTestImages.Png(400, 800), new CoverImageOptions { MaxEdge = 200 });

        Assert.True(result.Cover!.Changed);
        Assert.Equal((100, 200), (result.Cover.Width, result.Cover.Height));
        using var decoded = SKBitmap.Decode(result.Cover.Data);
        Assert.Equal((100, 200), (decoded.Width, decoded.Height));
    }

    [Fact]
    public void ImagesWithinTheLimitStayOriginalEvenWithAMaximumEdge()
    {
        var png = CoverTestImages.Png(100, 150);

        var result = CoverImageProcessor.Prepare(png, new CoverImageOptions { MaxEdge = 200 });

        Assert.Same(png, result.Cover!.Data);
        Assert.False(result.Cover.Changed);
    }

    [Fact]
    public void ReencodeConvertsEvenWithoutScalingAndKeepsPngAsPng()
    {
        var jpeg = CoverTestImages.Jpeg(60, 80);

        var asJpeg = CoverImageProcessor.Prepare(jpeg, new CoverImageOptions { Reencode = true, Quality = 70 });
        var asPng = CoverImageProcessor.Prepare(CoverTestImages.Png(60, 80), new CoverImageOptions { Reencode = true });

        Assert.True(asJpeg.Cover!.Changed);
        Assert.Equal("image/jpeg", asJpeg.Cover.ContentType);
        Assert.Equal((60, 80), (asJpeg.Cover.Width, asJpeg.Cover.Height));
        Assert.Equal("image/png", asPng.Cover!.ContentType);
    }

    [Fact]
    public void EmptyOversizedAndUndecodableInputIsRejected()
    {
        var png = CoverTestImages.Png(40, 60);

        Assert.False(CoverImageProcessor.Prepare([], new CoverImageOptions()).Success);
        Assert.Contains("too large", CoverImageProcessor.Prepare(png, new CoverImageOptions { MaxBytes = 10 }).Error);
        Assert.Contains("not a decodable image", CoverImageProcessor.Prepare("<html>404</html>"u8.ToArray(), new CoverImageOptions()).Error);
    }

    [Fact]
    public void ATruncatedImageIsRejected()
    {
        var png = CoverTestImages.Png(300, 300, SKColors.Orange);
        var cut = png[..(png.Length / 2)];

        var result = CoverImageProcessor.Prepare(cut, new CoverImageOptions());

        Assert.False(result.Success);
    }

    [Fact]
    public void UnsupportedImageTypesAreRejected()
    {
        using var bitmap = new SKBitmap(10, 10);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        var ico = image.Encode(SKEncodedImageFormat.Ico, 100)?.ToArray();
        if (ico is null)
        {
            return; // the platform cannot encode the format
        }

        Assert.False(CoverImageProcessor.Prepare(ico, new CoverImageOptions()).Success);
    }

    [Fact]
    public void TheOptionsComeFromTheSettings()
    {
        var settings = new AppSettings();
        settings.Archives.CoverMaxEdge = 1500;
        settings.Archives.CoverQuality = 150;
        settings.Archives.CoverMaxImageMb = 5;

        var options = CoverImageOptions.FromSettings(settings);

        Assert.Equal(1500, options.MaxEdge);
        Assert.Equal(100, options.Quality);
        Assert.Equal(5L * 1024 * 1024, options.MaxBytes);
        Assert.Equal(0, CoverImageOptions.FromSettings(new AppSettings()).MaxEdge);
        Assert.Equal(CoverImageOptions.DefaultMaxBytes, CoverImageOptions.FromSettings(new AppSettings()).MaxBytes);
    }
}
