using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Web.Configuration;

/// <summary>
/// Development-only redirect of Comic Vine to a local fake server (tools/ComicBaeqqer.FakeComicVine). Active only in the
/// Development environment AND when <c>ComicBaeqqer:Development:ComicVineTestServer:Url</c> is set (environment variable
/// <c>ComicBaeqqer__Development__ComicVineTestServer__Url</c>); otherwise nothing is registered. The user's stored settings are
/// never modified: the override only applies to the snapshot handed to the online services.
/// </summary>
public static class DevelopmentComicVineTestServer
{
    /// <summary>Configuration key of the fake server's API base URL (e.g. http://127.0.0.1:5190/api/).</summary>
    public const string UrlKey = "ComicBaeqqer:Development:ComicVineTestServer:Url";

    /// <summary>API key used when the user stored none (the fake server accepts any non-empty key).</summary>
    public const string FallbackApiKey = "fake-test-key";

    /// <summary>Wraps <see cref="IOnlineSettingsProvider"/> when running in Development with a configured test server URL. Returns whether it is active.</summary>
    public static bool TryRegister(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var url = configuration[UrlKey];
        if (!environment.IsDevelopment() || string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var inner = services.LastOrDefault(d => d.ServiceType == typeof(IOnlineSettingsProvider));
        if (inner is null)
        {
            return false;
        }

        services.Remove(inner);
        services.AddSingleton<IOnlineSettingsProvider>(sp =>
        {
            var real = (IOnlineSettingsProvider)(inner.ImplementationInstance
                ?? (inner.ImplementationFactory is { } factory ? factory(sp) : ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)));
            return new RedirectingSettingsProvider(real, uri.ToString());
        });
        return true;
    }

    /// <summary>Applies the redirect to a snapshot (copy; the input is not modified).</summary>
    public static OnlineSettingsSnapshot Redirect(OnlineSettingsSnapshot snapshot, string apiUrl)
    {
        var cv = snapshot.ComicVine;
        var images = snapshot.Images;
        var host = new Uri(apiUrl).IdnHost;
        var hosts = new List<string>(images.AllowedHosts);
        if (!hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            hosts.Add(host);
        }

        return snapshot with
        {
            ComicVine = new ComicVineSettings
            {
                ApiKey = string.IsNullOrWhiteSpace(cv.ApiKey) ? FallbackApiKey : cv.ApiKey,
                ApiUrl = apiUrl,
                UseSeriesStartAsVolume = cv.UseSeriesStartAsVolume,
                CustomUrlParameters = cv.CustomUrlParameters,
                IsSharedKey = false,
                DisableRateLimiting = true,
                MaxRateLimitWaitSeconds = cv.MaxRateLimitWaitSeconds,
                UseSeriesStartYearAsFallbackYear = cv.UseSeriesStartYearAsFallbackYear,
                WriteIssueCount = cv.WriteIssueCount,
            },
            Images = new ImageCacheSettings
            {
                MaxSizeMb = images.MaxSizeMb,
                MaxAgeDays = images.MaxAgeDays,
                MaxImageSizeMb = images.MaxImageSizeMb,
                TimeoutSeconds = images.TimeoutSeconds,
                AllowedHosts = hosts,
            },
        };
    }

    private sealed class RedirectingSettingsProvider(IOnlineSettingsProvider inner, string apiUrl) : IOnlineSettingsProvider
    {
        public OnlineSettingsSnapshot Current => Redirect(inner.Current, apiUrl);
    }
}
