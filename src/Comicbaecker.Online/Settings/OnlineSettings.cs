namespace Comicbaecker.Online.Settings;

/// <summary>
/// Comic Vine user settings (settings group "Source comicvine", spec 07 §7.3.13, spec 05 §7.2 + port additions). Part of
/// <c>AppSettings.Sources</c> (Comicbaecker.Tagging) and handed to Online through <see cref="IOnlineSettingsProvider"/>.
/// The port ships NO default API key (spec 05 §7.1): <see cref="ApiKey"/> null = source not configured.
/// </summary>
public sealed class ComicVineSettings
{
    /// <summary>Default API base URL.</summary>
    public const string DefaultApiUrl = "https://comicvine.gamespot.com/api/";

    /// <summary>Personal API key (stored encrypted by the settings store; trimmed before use, T29). Null/empty = not configured.</summary>
    public string? ApiKey { get; set; }

    /// <summary>API base URL; null/empty = <see cref="DefaultApiUrl"/>. Normalised with TalkerUrls.FixUrl (always ends with '/').</summary>
    public string? ApiUrl { get; set; }

    /// <summary>Use the series start year as volume number (cv_use_series_start_as_volume).</summary>
    public bool UseSeriesStartAsVolume { get; set; }

    /// <summary>Custom URL parameters (already url encoded, e.g. "refresh_cache=true"); request params win (spec 05 §7.2).</summary>
    public string? CustomUrlParameters { get; set; }

    /// <summary>The key is a shared/low-quota key: use the slow limiter (1 per 10 s, 100 per hour) instead of 10/10 s + 200/h per resource.</summary>
    public bool IsSharedKey { get; set; }

    /// <summary>Disable the client-side rate limiter (only for a local mirror, #839, KI-REQ-06).</summary>
    public bool DisableRateLimiting { get; set; }

    /// <summary>Maximum time to wait for the rate limiter per request before the item ends as RateLimited (KI-REQ-06). Default 300 s.</summary>
    public int MaxRateLimitWaitSeconds { get; set; } = 300;

    /// <summary>Fill Year from the series start year when an issue has no cover date (original behaviour, T21). Default false.</summary>
    public bool UseSeriesStartYearAsFallbackYear { get; set; }

    /// <summary>Write the series' current issue count as ComicInfo Count (SRC-21: readers treat Count as "series complete"). Default false.</summary>
    public bool WriteIssueCount { get; set; }
}

/// <summary>Online cache TTLs (KI-REQ-05, T1, T2, #846, #826). Hours/days as integers for a simple settings UI.</summary>
public sealed class OnlineCacheSettings
{
    /// <summary>Series search results TTL in hours (default 24).</summary>
    public int SearchResultsTtlHours { get; set; } = 24;

    /// <summary>Series detail TTL in hours (default 24, T1).</summary>
    public int SeriesTtlHours { get; set; } = 24;

    /// <summary>"Issue list of a series is complete" decisions TTL in hours (default 24, T1).</summary>
    public int IssueListTtlHours { get; set; } = 24;

    /// <summary>Issue detail TTL in days for issues whose cover date / last update is younger than 30 days (default 7, T2).</summary>
    public int RecentIssueTtlDays { get; set; } = 7;

    /// <summary>Issue detail TTL in days for older issues (default 180).</summary>
    public int IssueTtlDays { get; set; } = 180;

    /// <summary>Negative cache ("issue number not found") TTL in hours (default 24).</summary>
    public int NegativeTtlHours { get; set; } = 24;
}

/// <summary>Image cache limits (spec 05 §8.4, KI-REQ-14, T35-T39).</summary>
public sealed class ImageCacheSettings
{
    /// <summary>Max total size in MB (LRU eviction), default 500.</summary>
    public int MaxSizeMb { get; set; } = 500;

    /// <summary>Evict entries not accessed for N days, default 90.</summary>
    public int MaxAgeDays { get; set; } = 90;

    /// <summary>Max image size in MB, default 25.</summary>
    public int MaxImageSizeMb { get; set; } = 25;

    /// <summary>Download timeout in seconds, default 30.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Allowed image hosts (SSRF protection); "*.example.com" matches sub domains.</summary>
    public List<string> AllowedHosts { get; set; } = ["comicvine.gamespot.com", "*.comicvine.gamespot.com", "*.cbsistatic.com"];
}

/// <summary>Immutable snapshot of all online settings handed to Online services per call.</summary>
/// <param name="ComicVine">Comic Vine settings.</param>
/// <param name="Cache">Cache TTLs.</param>
/// <param name="Images">Image cache limits.</param>
public sealed record OnlineSettingsSnapshot(ComicVineSettings ComicVine, OnlineCacheSettings Cache, ImageCacheSettings Images)
{
    /// <summary>Defaults (Comic Vine not configured).</summary>
    public static OnlineSettingsSnapshot Default { get; } = new(new ComicVineSettings(), new OnlineCacheSettings(), new ImageCacheSettings());
}

/// <summary>
/// Supplies the current online settings. Implemented in Comicbaecker.Tagging over the settings store (settings changes
/// apply to new requests; running jobs keep their snapshot, KI-REQ-12). Online registers a default returning
/// <see cref="OnlineSettingsSnapshot.Default"/> that Tagging replaces.
/// </summary>
public interface IOnlineSettingsProvider
{
    /// <summary>Current snapshot (never null).</summary>
    OnlineSettingsSnapshot Current { get; }
}

/// <summary>Fallback provider returning defaults (complete; used by tests and when Tagging is not registered).</summary>
public sealed class DefaultOnlineSettingsProvider : IOnlineSettingsProvider
{
    /// <summary>Creates the provider with an optional snapshot.</summary>
    public DefaultOnlineSettingsProvider(OnlineSettingsSnapshot? snapshot = null)
    {
        Current = snapshot ?? OnlineSettingsSnapshot.Default;
    }

    /// <inheritdoc />
    public OnlineSettingsSnapshot Current { get; }
}
