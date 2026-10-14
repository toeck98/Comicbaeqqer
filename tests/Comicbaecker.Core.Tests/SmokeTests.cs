using Comicbaecker.Core.Metadata;

namespace Comicbaecker.Core.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void NewMetadataIsEmptyAndTestDataIsDeployed()
    {
        Assert.True(new GenericMetadata().IsEmpty);
        Assert.False(new GenericMetadata { Issue = "0" }.IsEmpty);
        Assert.True(File.Exists(TestData.PathOf("metadata-fixtures.json")));
        Assert.True(File.Exists(TestData.PathOf("fake_cbr.cbr")));
    }
}
