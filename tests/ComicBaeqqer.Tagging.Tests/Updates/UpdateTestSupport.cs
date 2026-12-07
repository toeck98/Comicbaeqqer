using System.Net;
using System.Text;
using System.Text.Json;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>Fake GitHub: answers every request with the configured handler and remembers the requests.</summary>
internal sealed class FakeGitHubHandler : HttpMessageHandler
{
    public const string ReleasesPath = "/repos/toeck98/Comicbaeqqer/releases";

    private readonly object _lock = new();
    private readonly List<HttpRequestMessage> _requests = [];

    /// <summary>Answer for the release list.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Releases { get; set; } = _ => Json("[]");

    /// <summary>Answers by absolute URL for the manifest assets; unknown URLs give 404.</summary>
    public Dictionary<string, Func<HttpResponseMessage>> Manifests { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<HttpRequestMessage> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    public int ReleaseRequests => Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal));

    public int TotalRequests => Requests.Count;

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _requests.Add(request);
        }

        if (request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
        {
            return Task.FromResult(Releases(request));
        }

        return Task.FromResult(Manifests.TryGetValue(request.RequestUri.AbsoluteUri, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

/// <summary><see cref="IHttpClientFactory"/> that always hands out a client on the fake handler.</summary>
internal sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

/// <summary>Builds releases in the format of the GitHub API.</summary>
internal static class GitHubJson
{
    public const string ManifestHost = "https://github.com/toeck98/Comicbaeqqer/releases/download/";

    public static string ManifestUrl(string tag) => ManifestHost + tag + "/release-manifest.json";

    public static object Release(string tag, bool prerelease = false, bool draft = false, string body = "Notes", bool withManifest = false, string? publishedAt = "2026-11-20T10:00:00Z")
    {
        var assets = new List<object>
        {
            new { name = $"ComicBaeqqer-{tag}-linux-x64.tar.gz", size = 1234, browser_download_url = ManifestHost + tag + $"/ComicBaeqqer-{tag}-linux-x64.tar.gz" },
        };
        if (withManifest)
        {
            assets.Add(new { name = "release-manifest.json", size = 300, browser_download_url = ManifestUrl(tag) });
        }

        return new
        {
            tag_name = tag,
            name = "ComicBäqqer " + tag,
            draft,
            prerelease,
            published_at = publishedAt,
            body,
            html_url = "https://github.com/toeck98/Comicbaeqqer/releases/tag/" + tag,
            assets,
        };
    }

    public static string List(params object[] releases) => JsonSerializer.Serialize(releases);

    public static string Manifest(string version, int settings = 1, int minSettings = 1, int db = 1, int minDb = 1) =>
        $$"""
        {"version":"{{version}}","publishedAt":"2026-11-20T10:00:00Z","settingsSchemaVersion":{{settings}},"minSettingsSchemaVersion":{{minSettings}},"dbSchemaVersion":{{db}},"minDbSchemaVersion":{{minDb}},"assets":[{"fileName":"ComicBaeqqer-v{{version}}-linux-x64.tar.gz","sha256":"ABCDEF0123"}]}
        """;
}

/// <summary>Service under test with fake network, clock and settings.</summary>
internal sealed class UpdateServiceFixture
{
    public UpdateServiceFixture(string installedVersion = "0.1.0", bool checkForNewVersion = true, HostingKind hosting = HostingKind.Native)
    {
        Settings.General.CheckForNewVersion = checkForNewVersion;
        Store.Current.Returns(_ => Settings);
        Installed = new InstalledVersionInfo(installedVersion, null, AppSettings.CurrentSchemaVersion, ComicBaeqqer.Tagging.Data.AppDatabaseSchema.CurrentVersion, hosting);
        Service = new UpdateService(new FakeHttpClientFactory(Handler), Store, Clock, NullLogger<UpdateService>.Instance, installed: Installed);
    }

    public FakeGitHubHandler Handler { get; } = new();

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));

    public AppSettings Settings { get; } = new();

    public ISettingsStore Store { get; } = Substitute.For<ISettingsStore>();

    public InstalledVersionInfo Installed { get; }

    public UpdateService Service { get; }

    public void Serve(params object[] releases) => Handler.Releases = _ => FakeGitHubHandler.Json(GitHubJson.List(releases));
}
