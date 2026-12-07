using System.Net;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>Release list, buffer, check logic and error handling of <see cref="UpdateService"/> against a fake GitHub (plan 16 16.2, U2).</summary>
public sealed class UpdateServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- parsing -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReleasesAreParsedAndSortedNewestFirst()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"), GitHubJson.Release("v0.10.0", body: "## Neu\n- etwas"), GitHubJson.Release("v0.9.1"));

        var releases = await f.Service.GetReleasesAsync(false, Ct);

        Assert.Equal(["0.10.0", "0.9.1", "0.2.0"], releases.Select(r => r.Version));
        var newest = releases[0];
        Assert.Equal("v0.10.0", newest.Tag);
        Assert.Equal("ComicBäqqer v0.10.0", newest.Name);
        Assert.Equal("## Neu\n- etwas", newest.BodyMarkdown);
        Assert.Equal("https://github.com/toeck98/Comicbaeqqer/releases/tag/v0.10.0", newest.HtmlUrl);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), newest.PublishedAt);
        Assert.False(newest.IsPrerelease);
        var asset = Assert.Single(newest.Assets);
        Assert.Equal("ComicBaeqqer-v0.10.0-linux-x64.tar.gz", asset.Name);
        Assert.Equal(1234, asset.Size);
        Assert.StartsWith("https://", asset.DownloadUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DraftsAndTagsThatAreNoVersionsAreSkipped()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0", draft: true), GitHubJson.Release("nightly"), GitHubJson.Release("v0.2.0"));

        var releases = await f.Service.GetReleasesAsync(false, Ct);

        Assert.Equal("0.2.0", Assert.Single(releases).Version);
    }

    [Fact]
    public async Task AssetsWithoutHttpsAddressAreIgnored()
    {
        var f = new UpdateServiceFixture();
        f.Handler.Releases = _ => FakeGitHubHandler.Json("""
            [{"tag_name":"v0.2.0","draft":false,"prerelease":false,"assets":[
              {"name":"a.zip","size":1,"browser_download_url":"http://example.org/a.zip"},
              {"name":"b.zip","size":2,"browser_download_url":"file:///etc/passwd"},
              {"name":"c.zip","size":3,"browser_download_url":"https://example.org/c.zip"}]}]
            """);

        var release = Assert.Single(await f.Service.GetReleasesAsync(false, Ct));

        Assert.Equal("c.zip", Assert.Single(release.Assets).Name);
        Assert.Equal("v0.2.0", release.Name); // no title: the tag is used
        Assert.Equal("", release.BodyMarkdown);
    }

    [Fact]
    public async Task RequestUsesTheRepositoryUserAgentAndGitHubHeaders()
    {
        var f = new UpdateServiceFixture(installedVersion: "0.1.0");
        f.Settings.General.UpdateRepository = "toeck98/Comicbaeqqer";
        f.Serve(GitHubJson.Release("v0.2.0"));

        await f.Service.GetReleasesAsync(false, Ct);

        var request = Assert.Single(f.Handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("api.github.com", request.RequestUri!.Host);
        Assert.Equal(FakeGitHubHandler.ReleasesPath, request.RequestUri.AbsolutePath);
        Assert.Contains("ComicBaeqqer/0.1.0", request.Headers.UserAgent.ToString(), StringComparison.Ordinal);
        Assert.Contains("application/vnd.github+json", request.Headers.Accept.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARepositoryOtherThanTheDefaultIsQueried()
    {
        var f = new UpdateServiceFixture();
        f.Settings.General.UpdateRepository = "someone/fork";
        f.Serve();

        await f.Service.GetReleasesAsync(false, Ct);

        Assert.Equal("/repos/someone/fork/releases", Assert.Single(f.Handler.Requests).RequestUri!.AbsolutePath);
    }

    // ---- manifest ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheManifestAssetIsReadAndAttached()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0", withManifest: true), GitHubJson.Release("v0.2.0"));
        f.Handler.Manifests[GitHubJson.ManifestUrl("v0.3.0")] = () => FakeGitHubHandler.Json(GitHubJson.Manifest("0.3.0", settings: 2, minSettings: 1, db: 3, minDb: 2));

        var releases = await f.Service.GetReleasesAsync(false, Ct);

        var manifest = releases[0].Manifest;
        Assert.NotNull(manifest);
        Assert.Equal(2, manifest.SettingsSchemaVersion);
        Assert.Equal(1, manifest.MinSettingsSchemaVersion);
        Assert.Equal(3, manifest.DbSchemaVersion);
        Assert.Equal(2, manifest.MinDbSchemaVersion);
        var file = Assert.Single(manifest.Assets);
        Assert.Equal("abcdef0123", file.Sha256); // lower case
        Assert.Null(releases[1].Manifest);
        Assert.Equal(1, f.Handler.TotalRequests - f.Handler.ReleaseRequests); // only the release with a manifest asset costs a request
    }

    [Fact]
    public async Task ABrokenOrMissingManifestKeepsTheReleaseInTheList()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0", withManifest: true), GitHubJson.Release("v0.2.0", withManifest: true), GitHubJson.Release("v0.1.5", withManifest: true));
        f.Handler.Manifests[GitHubJson.ManifestUrl("v0.3.0")] = () => FakeGitHubHandler.Json("this is not json");
        f.Handler.Manifests[GitHubJson.ManifestUrl("v0.2.0")] = () => throw new HttpRequestException("boom");
        // v0.1.5: 404

        var releases = await f.Service.GetReleasesAsync(false, Ct);

        Assert.Equal(3, releases.Count);
        Assert.All(releases, r => Assert.Null(r.Manifest));
    }

    [Fact]
    public async Task SchemaUpgradeIsDetectedFromTheManifest()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0", withManifest: true), GitHubJson.Release("v0.2.0", withManifest: true));
        f.Handler.Manifests[GitHubJson.ManifestUrl("v0.3.0")] = () => FakeGitHubHandler.Json(GitHubJson.Manifest("0.3.0", settings: 1, db: 2));
        f.Handler.Manifests[GitHubJson.ManifestUrl("v0.2.0")] = () => FakeGitHubHandler.Json(GitHubJson.Manifest("0.2.0", settings: 1, db: 1));

        var releases = await f.Service.GetReleasesAsync(false, Ct);

        Assert.True(releases[0].HasSchemaUpgrade(f.Installed));
        Assert.False(releases[1].HasSchemaUpgrade(f.Installed));
    }

    // ---- pre-releases ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PreReleasesAreHiddenByDefaultAndShownOnRequest()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0-beta.1", prerelease: true), GitHubJson.Release("v0.2.0"));

        Assert.Equal(["0.2.0"], (await f.Service.GetReleasesAsync(false, Ct)).Select(r => r.Version));

        f.Settings.General.IncludePrereleases = true;
        var all = await f.Service.GetReleasesAsync(false, Ct);

        Assert.Equal(["0.3.0-beta.1", "0.2.0"], all.Select(r => r.Version));
        Assert.True(all[0].IsPrerelease);
        Assert.Equal(1, f.Handler.ReleaseRequests); // toggling the switch needs no new request
    }

    [Fact]
    public async Task APreReleaseIsNotAnUpdateUnlessEnabled()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0-beta.1", prerelease: true), GitHubJson.Release("v0.1.0"));

        var result = await f.Service.CheckAsync(Ct);
        Assert.False(result.HasUpdate);
        Assert.Equal("0.1.0", result.LatestRelease?.Version);

        f.Settings.General.IncludePrereleases = true;
        result = await f.Service.CheckAsync(Ct);
        Assert.True(result.HasUpdate);
        Assert.Equal("0.3.0-beta.1", result.LatestRelease?.Version);
    }

    [Fact]
    public async Task ATagWithPreReleaseTextCountsAsPreReleaseEvenWhenGitHubForgotTheFlag()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.3.0-rc.1", prerelease: false));

        Assert.Empty(await f.Service.GetReleasesAsync(false, Ct));
    }

    // ---- buffer ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheAnswerIsBufferedForSixHours()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));

        await f.Service.GetReleasesAsync(false, Ct);
        await f.Service.GetReleasesAsync(false, Ct);
        await f.Service.CheckAsync(Ct);
        Assert.Equal(1, f.Handler.ReleaseRequests);

        f.Clock.Advance(UpdateService.CacheDuration - TimeSpan.FromSeconds(1));
        await f.Service.GetReleasesAsync(false, Ct);
        Assert.Equal(1, f.Handler.ReleaseRequests);

        f.Clock.Advance(TimeSpan.FromSeconds(2));
        await f.Service.GetReleasesAsync(false, Ct);
        Assert.Equal(2, f.Handler.ReleaseRequests);
    }

    [Fact]
    public async Task ForceRefreshBypassesTheBuffer()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        await f.Service.GetReleasesAsync(false, Ct);

        f.Serve(GitHubJson.Release("v0.3.0"), GitHubJson.Release("v0.2.0"));
        var releases = await f.Service.GetReleasesAsync(true, Ct);

        Assert.Equal(2, f.Handler.ReleaseRequests);
        Assert.Equal("0.3.0", releases[0].Version);
        Assert.Equal("0.3.0", (await f.Service.GetReleasesAsync(false, Ct))[0].Version); // the new answer is buffered
    }

    [Fact]
    public async Task ChangingTheRepositoryDropsTheBuffer()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        await f.Service.GetReleasesAsync(false, Ct);

        f.Settings.General.UpdateRepository = "someone/fork";
        await f.Service.GetReleasesAsync(false, Ct);

        Assert.Equal(2, f.Handler.ReleaseRequests);
    }

    // ---- check -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("0.1.0", "v0.2.0", true)]
    [InlineData("0.2.0", "v0.2.0", false)]
    [InlineData("0.3.0", "v0.2.0", false)]
    [InlineData("0.2.0-beta.1", "v0.2.0", true)]
    [InlineData("0.9.0", "v0.10.0", true)]
    [InlineData("1.0.0", "v0.10.0", false)]
    public async Task CheckComparesWithTheInstalledVersion(string installed, string latestTag, bool expected)
    {
        var f = new UpdateServiceFixture(installed);
        f.Serve(GitHubJson.Release(latestTag), GitHubJson.Release("v0.0.1"));

        var result = await f.Service.CheckAsync(Ct);

        Assert.Equal(expected, result.HasUpdate);
        Assert.Equal(expected, result.ShowNotice);
        Assert.False(result.IsSkipped);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(f.Clock.GetUtcNow(), result.CheckedAt);
        Assert.Equal(SemanticVersion.TryParse(latestTag)!.ToString(), result.LatestRelease?.Version);
    }

    [Fact]
    public async Task AnInstalledVersionThatIsNoSemanticVersionNeverReportsAnUpdate()
    {
        var f = new UpdateServiceFixture("unknown");
        f.Serve(GitHubJson.Release("v9.0.0"));

        Assert.False((await f.Service.CheckAsync(Ct)).HasUpdate);
    }

    [Fact]
    public async Task SwitchedOffCheckNeverTouchesTheNetwork()
    {
        var f = new UpdateServiceFixture(checkForNewVersion: false);
        f.Serve(GitHubJson.Release("v9.0.0"));

        var result = await f.Service.CheckAsync(Ct);

        Assert.Same(UpdateCheckResult.Disabled, result);
        Assert.False(result.HasUpdate);
        Assert.False(result.ShowNotice);
        Assert.Equal(0, f.Handler.TotalRequests);
    }

    [Fact]
    public async Task TheManualCheckWorksWithTheSwitchOffAndBypassesTheBuffer()
    {
        var f = new UpdateServiceFixture(checkForNewVersion: false);
        f.Serve(GitHubJson.Release("v0.2.0"));
        await f.Service.GetReleasesAsync(false, Ct);

        var result = await f.Service.CheckNowAsync(Ct);

        Assert.True(result.HasUpdate);
        Assert.Equal(2, f.Handler.ReleaseRequests);
        Assert.False((await f.Service.CheckAsync(Ct)).HasUpdate); // the automatic check stays off
    }

    // ---- skip --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("v0.2.0")]
    [InlineData(" 0.2.0 ")]
    [InlineData("0.2.0+abc")]
    public async Task ASkippedVersionIsNotAnnounced(string skipped)
    {
        var f = new UpdateServiceFixture();
        f.Settings.Ui.DontNotifyAboutThisVersion = skipped;
        f.Serve(GitHubJson.Release("v0.2.0"));

        var result = await f.Service.CheckAsync(Ct);

        Assert.True(result.HasUpdate);
        Assert.True(result.IsSkipped);
        Assert.False(result.ShowNotice);
        Assert.Equal("0.2.0", result.LatestRelease?.Version);
    }

    [Fact]
    public async Task ANewerVersionThanTheSkippedOneIsAnnouncedAgain()
    {
        var f = new UpdateServiceFixture();
        f.Settings.Ui.DontNotifyAboutThisVersion = "0.2.0";
        f.Serve(GitHubJson.Release("v0.3.0"), GitHubJson.Release("v0.2.0"));

        var result = await f.Service.CheckAsync(Ct);

        Assert.True(result.ShowNotice);
        Assert.False(result.IsSkipped);
    }

    [Fact]
    public async Task SkippingIsEvaluatedWithoutANewRequest()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        Assert.True((await f.Service.CheckAsync(Ct)).ShowNotice);

        f.Settings.Ui.DontNotifyAboutThisVersion = "0.2.0";

        Assert.False((await f.Service.CheckAsync(Ct)).ShowNotice);
        Assert.Equal(1, f.Handler.ReleaseRequests);
    }

    // ---- errors ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OfflineGivesAMessageInsteadOfAnException()
    {
        var f = new UpdateServiceFixture();
        f.Handler.Releases = _ => throw new HttpRequestException("Name or service not known");

        var result = await f.Service.CheckAsync(Ct);

        Assert.False(result.HasUpdate);
        Assert.Null(result.LatestRelease);
        Assert.Null(result.CheckedAt);
        Assert.Contains("nicht erreichbar", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Name or service", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(await f.Service.GetReleasesAsync(true, Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "0", "Anfragelimit")]
    [InlineData(HttpStatusCode.TooManyRequests, null, "Anfragelimit")]
    [InlineData(HttpStatusCode.NotFound, null, "toeck98/Comicbaeqqer")]
    [InlineData(HttpStatusCode.InternalServerError, null, "500")]
    [InlineData(HttpStatusCode.Forbidden, "42", "403")]
    public async Task HttpErrorsGiveFriendlyMessages(HttpStatusCode status, string? remaining, string expectedText)
    {
        var f = new UpdateServiceFixture();
        f.Handler.Releases = _ =>
        {
            var response = new HttpResponseMessage(status);
            if (remaining is not null)
            {
                response.Headers.Add("X-RateLimit-Remaining", remaining);
            }

            return response;
        };

        var result = await f.Service.CheckNowAsync(Ct);

        Assert.False(result.HasUpdate);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains(expectedText, result.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"message\":\"Not an array\"}")]
    [InlineData("")]
    public async Task ABrokenAnswerGivesAMessage(string body)
    {
        var f = new UpdateServiceFixture();
        f.Handler.Releases = _ => FakeGitHubHandler.Json(body);

        var result = await f.Service.CheckNowAsync(Ct);

        Assert.Contains("nicht gelesen", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(await f.Service.GetReleasesAsync(false, Ct));
    }

    [Fact]
    public async Task ATimeoutOfGitHubGivesAMessage()
    {
        var f = new UpdateServiceFixture();
        f.Handler.Releases = _ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout");

        var result = await f.Service.CheckNowAsync(Ct);

        Assert.Contains("nicht rechtzeitig", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellationByTheCallerIsStillCancellation()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.CheckNowAsync(cts.Token));
    }

    [Fact]
    public async Task AFailedQueryKeepsTheLastKnownListAndReportsTheError()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        await f.Service.GetReleasesAsync(false, Ct);
        var fetchedAt = f.Clock.GetUtcNow();
        f.Clock.Advance(TimeSpan.FromHours(7));
        f.Handler.Releases = _ => throw new HttpRequestException("offline");

        var result = await f.Service.CheckAsync(Ct);

        Assert.True(result.HasUpdate); // still based on the old list
        Assert.Equal(fetchedAt, result.CheckedAt);
        Assert.NotNull(result.ErrorMessage);
        Assert.Single(await f.Service.GetReleasesAsync(false, Ct));
    }

    [Fact]
    public async Task AfterAFailureBufferedCallsStayQuietForFiveMinutesButForceAsksAgain()
    {
        var f = new UpdateServiceFixture();
        f.Handler.Releases = _ => throw new HttpRequestException("offline");

        await f.Service.CheckAsync(Ct);
        var second = await f.Service.CheckAsync(Ct);
        Assert.Equal(1, f.Handler.ReleaseRequests);
        Assert.NotNull(second.ErrorMessage); // the message is still reported

        await f.Service.CheckNowAsync(Ct);
        Assert.Equal(2, f.Handler.ReleaseRequests);

        f.Clock.Advance(UpdateService.FailureBackoff + TimeSpan.FromSeconds(1));
        await f.Service.CheckAsync(Ct);
        Assert.Equal(3, f.Handler.ReleaseRequests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nur-ein-name")]
    [InlineData("a/b/c")]
    [InlineData("../etc/passwd")]
    [InlineData("owner/na me")]
    public async Task AnInvalidRepositoryGivesAMessageWithoutARequest(string repository)
    {
        var f = new UpdateServiceFixture();
        f.Settings.General.UpdateRepository = repository;

        var result = await f.Service.CheckNowAsync(Ct);

        Assert.Contains("Repository", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, f.Handler.TotalRequests);
    }

    // ---- event -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CheckedIsRaisedOnlyWhenGitHubWasQueried()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        var results = new List<UpdateCheckResult>();
        f.Service.Checked += (_, r) => results.Add(r);

        await f.Service.CheckAsync(Ct);
        await f.Service.CheckAsync(Ct); // buffered
        await f.Service.CheckNowAsync(Ct);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.HasUpdate));
    }

    [Fact]
    public async Task AFailingHandlerOfCheckedDoesNotBreakTheCheck()
    {
        var f = new UpdateServiceFixture();
        f.Serve(GitHubJson.Release("v0.2.0"));
        f.Service.Checked += (_, _) => throw new InvalidOperationException("handler bug");

        Assert.True((await f.Service.CheckNowAsync(Ct)).HasUpdate);
    }

    // ---- installed version -------------------------------------------------------------------------------------------

    [Fact]
    public void InstalledVersionComesFromTheAssemblyAndKnowsTheSchemaVersions()
    {
        var info = UpdateService.ReadInstalled(typeof(UpdateService).Assembly, isDevelopment: false, _ => null);

        Assert.NotNull(info.Semantic);
        Assert.DoesNotContain('+', info.Version);
        Assert.Equal(AppSettings.CurrentSchemaVersion, info.SettingsSchemaVersion);
        Assert.Equal(ComicBaeqqer.Tagging.Data.AppDatabaseSchema.CurrentVersion, info.DatabaseSchemaVersion);
        Assert.Equal(HostingKind.Native, info.Hosting);
        Assert.Null(info.BuildDate); // the build does not record one
    }

    [Theory]
    [InlineData("true", false, HostingKind.Docker)]
    [InlineData("TRUE", true, HostingKind.Docker)]
    [InlineData("false", false, HostingKind.Native)]
    [InlineData(null, false, HostingKind.Native)]
    [InlineData(null, true, HostingKind.Development)]
    public void HostingKindIsDetected(string? containerVariable, bool development, HostingKind expected)
    {
        var info = UpdateService.ReadInstalled(typeof(UpdateService).Assembly, development, name => name == "DOTNET_RUNNING_IN_CONTAINER" ? containerVariable : null);

        Assert.Equal(expected, info.Hosting);
    }

    [Theory]
    [InlineData("0.2.0+4f3a9c1", "0.2.0")]
    [InlineData("0.3.0-beta.1+abc", "0.3.0-beta.1")]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData(" 1.0.0 ", "1.0.0")]
    public void BuildMetadataIsStripped(string informational, string expected) => Assert.Equal(expected, UpdateService.StripBuildMetadata(informational));

    [Fact]
    public void GetInstalledReturnsTheSameInfoWithoutIo()
    {
        var f = new UpdateServiceFixture("0.5.0", hosting: HostingKind.Docker);

        Assert.Equal("0.5.0", f.Service.GetInstalled().Version);
        Assert.Equal(HostingKind.Docker, f.Service.GetInstalled().Hosting);
        Assert.Equal(0, f.Handler.TotalRequests);
    }

    [Fact]
    public void TheDefaultsOfTheNewSettingsAreSafe()
    {
        var general = new AppSettings().General;

        Assert.False(general.CheckForNewVersion);
        Assert.False(general.IncludePrereleases);
        Assert.Equal("toeck98/Comicbaeqqer", general.UpdateRepository);
        Assert.Equal("", new AppSettings().Ui.DontNotifyAboutThisVersion);
    }

    [Fact]
    public void ServiceWorksWithRealisticDependencies()
    {
        var store = Substitute.For<ISettingsStore>();
        store.Current.Returns(new AppSettings());
        var service = new UpdateService(new FakeHttpClientFactory(new FakeGitHubHandler()), store, TimeProvider.System, NullLogger<UpdateService>.Instance);

        Assert.NotNull(service.GetInstalled().Version);
    }
}
