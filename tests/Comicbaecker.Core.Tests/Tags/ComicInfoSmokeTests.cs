using Comicbaecker.Core.Tags;

namespace Comicbaecker.Core.Tests.Tags;

// Module core-comicinfo (owns tests/Comicbaecker.Core.Tests/Tags/). Skeleton smoke test.
public sealed class ComicInfoSmokeTests
{
    [Fact]
    public void RegistryExposesComicInfo()
    {
        var registry = new MetadataFormatRegistry([new ComicInfoFormat()]);
        var format = registry.Get(ComicInfoFormat.FormatId);
        Assert.Equal("ComicInfo.xml", format.EntryName);
        Assert.Null(registry.Find("unknown"));
    }

    [Theory]
    [InlineData("metadata-comicinfo-roundtrip.json")]
    [InlineData("metadata-comicinfo-read-edge.json")]
    [InlineData("metadata-comicinfo-write-edge.json")]
    [InlineData("metadata-comicinfo-preserve.json")]
    [InlineData("metadata-comicinfo-page-order.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));
}
