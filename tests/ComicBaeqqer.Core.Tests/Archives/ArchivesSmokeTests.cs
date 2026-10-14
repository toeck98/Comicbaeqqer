using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;

namespace ComicBaeqqer.Core.Tests.Archives;

// Module core-archives (owns tests/ComicBaeqqer.Core.Tests/Archives/ incl. SevenZip/). Skeleton smoke tests.
// 7-Zip integration tests must be skipped when 7-Zip is not installed (plan 01 "Tests"); `7z l -slt` fixtures go to
// TestData/core-archives/.
public sealed class ArchivesSmokeTests
{
    [Fact]
    public void ImageSnifferDetectsMagicBytes()
    {
        Assert.Equal("image/jpeg", ImageFormatSniffer.DetectContentType([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal("image/png", ImageFormatSniffer.DetectContentType([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
        Assert.Null(ImageFormatSniffer.DetectContentType("PK"u8));
    }

    [Fact]
    public void ModelsAreComplete()
    {
        var unsupported = ArchiveCapabilities.Unsupported("7-Zip not configured");
        Assert.False(unsupported.CanRead);
        Assert.False(unsupported.CanWriteTags);
        Assert.Equal(ConversionTargetFormat.Cbz, new ArchiveConversionOptions().TargetFormat);
        Assert.Equal(120, new SevenZipOptions().TimeoutSeconds);
        var listing = new SevenZipListing("x.cbr", "Rar5", true, [new("a.jpg", 10, false, false, null, null), new("b.jpg", 5, false, true, null, null)]);
        Assert.True(listing.IsEncrypted);
        Assert.Equal(15, listing.TotalSize);
    }

    [Theory]
    [InlineData("fake_cbr.cbr")]
    [InlineData("Cory Doctorow's Futuristic Tales of the Here and Now #001 - Anda's Game (2007).cbz")]
    [InlineData("archives-page-list.json")]
    [InlineData("archives-natural-sort-pairs.json")]
    [InlineData("archives-scanner-page.json")]
    [InlineData("utils-page-name-list.json")]
    public void TestFilesAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
