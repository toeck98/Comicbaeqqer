using System.Text.Json;
using ComicBaeqqer.Tagging.Updates;

namespace ComicBaeqqer.Tagging.Tests.Updates;

public sealed class GitHubReleaseParserTests
{
    [Fact]
    public void AnEmptyListIsFine() => Assert.Empty(GitHubReleaseParser.ParseReleases("[]"));

    [Theory]
    [InlineData("{}")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    public void ANonArrayThrowsJsonException(string json) => Assert.ThrowsAny<JsonException>(() => GitHubReleaseParser.ParseReleases(json));

    [Fact]
    public void EntriesThatAreNoObjectsOrLackFieldsAreSkipped()
    {
        var releases = GitHubReleaseParser.ParseReleases("""
            [1, "x", null, {}, {"tag_name": 5}, {"tag_name":"v1.0.0"}]
            """);

        var release = Assert.Single(releases);
        Assert.Equal("1.0.0", release.Version);
        Assert.Null(release.PublishedAt);
        Assert.False(release.IsPrerelease);
        Assert.Equal("", release.HtmlUrl);
        Assert.Empty(release.Assets);
    }

    [Fact]
    public void PublishedAtIsReadAsUtc()
    {
        var release = Assert.Single(GitHubReleaseParser.ParseReleases("""[{"tag_name":"v1.0.0","published_at":"2026-11-20T10:30:00Z"}]"""));

        Assert.Equal(new DateTimeOffset(2026, 11, 20, 10, 30, 0, TimeSpan.Zero), release.PublishedAt);
    }

    [Fact]
    public void ManifestIsParsedWithLowerCaseHashes()
    {
        var manifest = GitHubReleaseParser.ParseManifest(GitHubJson.Manifest("0.2.0", settings: 2, minSettings: 1, db: 3, minDb: 2));

        Assert.NotNull(manifest);
        Assert.Equal("0.2.0", manifest.Version);
        Assert.Equal(2, manifest.SettingsSchemaVersion);
        Assert.Equal(1, manifest.MinSettingsSchemaVersion);
        Assert.Equal(3, manifest.DbSchemaVersion);
        Assert.Equal(2, manifest.MinDbSchemaVersion);
        Assert.Equal(new ManifestAsset("ComicBaeqqer-v0.2.0-linux-x64.tar.gz", "abcdef0123"), Assert.Single(manifest.Assets));
        Assert.NotNull(manifest.PublishedAt);
    }

    [Fact]
    public void AManifestWithoutSchemaFieldsFallsBackToVersionOne()
    {
        var manifest = GitHubReleaseParser.ParseManifest("""{"version":"0.1.0"}""");

        Assert.NotNull(manifest);
        Assert.Equal(1, manifest.SettingsSchemaVersion);
        Assert.Equal(1, manifest.MinSettingsSchemaVersion);
        Assert.Equal(1, manifest.DbSchemaVersion);
        Assert.Equal(1, manifest.MinDbSchemaVersion);
        Assert.Empty(manifest.Assets);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"version":""}""")]
    public void ABrokenManifestIsNull(string json) => Assert.Null(GitHubReleaseParser.ParseManifest(json));

    [Fact]
    public void ManifestAssetsWithoutNameOrHashAreDropped()
    {
        var manifest = GitHubReleaseParser.ParseManifest("""{"version":"1.0.0","assets":[{"fileName":"a"},{"sha256":"b"},{"fileName":"c","sha256":"D"}]}""");

        Assert.Equal(new ManifestAsset("c", "d"), Assert.Single(manifest!.Assets));
    }
}
