using Comicbaecker.Online.Models;

namespace Comicbaecker.Online.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void SourceExceptionUsesOriginalMessageFormat()
    {
        var ex = new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Timeout, "The connection timed out.");
        Assert.Equal("Comic Vine encountered a Network error. The connection timed out.", ex.Message);
        Assert.True(File.Exists(TestData.PathOf("talker-comicvine-fixtures.json")));
    }
}
