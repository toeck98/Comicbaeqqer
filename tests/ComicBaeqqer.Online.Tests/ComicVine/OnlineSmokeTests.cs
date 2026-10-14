using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;

namespace ComicBaeqqer.Online.Tests.ComicVine;

// Module online-comicvine (owns every folder of tests/ComicBaeqqer.Online.Tests except the root SmokeTests.cs/TestData.cs).
// Skeleton smoke tests.
public sealed class OnlineSmokeTests
{
    [Fact]
    public void DefaultsMeanNotConfigured()
    {
        var snapshot = OnlineSettingsSnapshot.Default;
        Assert.Null(snapshot.ComicVine.ApiKey);
        Assert.Equal(300, snapshot.ComicVine.MaxRateLimitWaitSeconds);
        Assert.Equal(new DefaultOnlineSettingsProvider().Current, snapshot);
        Assert.Equal(Core.Results.OperationStatus.RateLimited, OperationStatusFor(MetadataSourceErrorKind.RateLimit));
        Assert.Equal(Core.Results.OperationStatus.FetchFailed, OperationStatusFor(MetadataSourceErrorKind.NotFound));
        Assert.Empty(new MetadataSourceRegistry([]).All);
        Assert.Equal("4050", ComicVineConstants.VolumeTypeId);
    }

    [Theory]
    [InlineData("talker-comicvine-fixtures.json")]
    [InlineData("talker-cache-cases.json")]
    [InlineData("talker-fix_url.json")]
    [InlineData("talker-urljoin.json")]
    [InlineData("talker-ratelimit-keys.json")]
    public void VectorsAreDeployed(string fileName) => Assert.True(File.Exists(TestData.PathOf(fileName)));

    private static Core.Results.OperationStatus OperationStatusFor(MetadataSourceErrorKind kind) =>
        new MetadataSourceException("Comic Vine", kind, "x").Status;
}
