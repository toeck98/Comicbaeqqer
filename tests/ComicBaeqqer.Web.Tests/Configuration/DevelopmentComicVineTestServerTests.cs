using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Web.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ComicBaeqqer.Web.Tests.Configuration;

/// <summary>The Comic Vine test server redirect is Development-only and needs an explicit URL.</summary>
public sealed class DevelopmentComicVineTestServerTests
{
    private const string Url = "http://127.0.0.1:5190/api/";

    private static IConfiguration Config(string? url) =>
        new ConfigurationBuilder().AddInMemoryCollection(url is null ? [] : new Dictionary<string, string?> { [DevelopmentComicVineTestServer.UrlKey] = url }).Build();

    private static IHostEnvironment Env(string name) => new FakeEnvironment(name);

    private static ServiceCollection WithSettings(OnlineSettingsSnapshot? snapshot = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOnlineSettingsProvider>(new DefaultOnlineSettingsProvider(snapshot));
        return services;
    }

    [Theory]
    [InlineData("Production", Url)]
    [InlineData("Development", null)]
    [InlineData("Development", "")]
    [InlineData("Development", "not a url")]
    [InlineData("Development", "ftp://127.0.0.1/api/")]
    public void NotActive_OutsideDevelopmentOrWithoutAValidUrl(string environment, string? url)
    {
        var services = WithSettings();
        Assert.False(DevelopmentComicVineTestServer.TryRegister(services, Config(url), Env(environment)));
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetRequiredService<IOnlineSettingsProvider>().Current.ComicVine.ApiUrl);
    }

    [Fact]
    public void Active_InDevelopment_RedirectsUrlAndKey_AndAllowsTheImageHost_WithoutChangingStoredSettings()
    {
        var stored = new OnlineSettingsSnapshot(new ComicVineSettings { IsSharedKey = true }, new OnlineCacheSettings(), new ImageCacheSettings());
        var services = WithSettings(stored);
        Assert.True(DevelopmentComicVineTestServer.TryRegister(services, Config(Url), Env("Development")));
        using var provider = services.BuildServiceProvider();

        var current = provider.GetRequiredService<IOnlineSettingsProvider>().Current;
        Assert.Equal(Url, current.ComicVine.ApiUrl);
        Assert.Equal(DevelopmentComicVineTestServer.FallbackApiKey, current.ComicVine.ApiKey);
        Assert.True(current.ComicVine.DisableRateLimiting);
        Assert.False(current.ComicVine.IsSharedKey);
        Assert.Contains("127.0.0.1", current.Images.AllowedHosts);
        Assert.Contains("comicvine.gamespot.com", current.Images.AllowedHosts);
        Assert.Null(stored.ComicVine.ApiUrl);
        Assert.DoesNotContain("127.0.0.1", stored.Images.AllowedHosts);
    }

    [Fact]
    public void Active_KeepsAnExistingUserKey()
    {
        var stored = new OnlineSettingsSnapshot(new ComicVineSettings { ApiKey = "mine" }, new OnlineCacheSettings(), new ImageCacheSettings());
        var services = WithSettings(stored);
        Assert.True(DevelopmentComicVineTestServer.TryRegister(services, Config(Url), Env("Development")));
        using var provider = services.BuildServiceProvider();
        Assert.Equal("mine", provider.GetRequiredService<IOnlineSettingsProvider>().Current.ComicVine.ApiKey);
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = "";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
