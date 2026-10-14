using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Tests.Explorer;

// Module web-explorer-editor (owns tests/ComicBaeqqer.Web.Tests/Explorer/: shell, explorer, file list, editor, jobs, endpoints).
// Skeleton smoke tests.
public sealed class ExplorerSmokeTests
{
    [Fact]
    public void ImageUrlsEscapeRootAndPath()
    {
        var urls = new ImageUrlBuilder();
        var file = new FileLocation("Comics", "Marvel/X-Men #1 (1991).cbz");
        Assert.Equal("/api/thumb?root=Comics&path=Marvel%2FX-Men%20%231%20%281991%29.cbz&w=200", urls.ThumbUrl(file, 200));
        Assert.Equal("/api/page?root=Comics&path=Marvel%2FX-Men%20%231%20%281991%29.cbz&index=3", urls.PageUrl(file, 3));
    }

    [Fact]
    public void FileEntryKeyPrefersLocation()
    {
        var entry = new FileEntry { Name = "a.cbz", Location = new FileLocation("Comics", "a.cbz") };
        Assert.Equal("Comics:/a.cbz", entry.Key);
    }

    [Theory]
    [InlineData("gui-main-gtin.json")]
    [InlineData("gui-main-page-entry-text.json")]
    [InlineData("gui-main-page-move.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
