using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Online.Models;

/// <summary>
/// A rate-limit wait reported to the UI/job log (Python <c>RLCallBack</c>, spec 05 §3.1, §6.3). Rendered in German by the
/// UI, logged as "Rate limit reached: {Until:0}s until next request. Waiting {SleepingFor:0}s for ratelimit".
/// </summary>
/// <param name="UntilNextRequest">Time until the next request is allowed.</param>
/// <param name="SleepingFor">Length of the wait chunk that starts now (≤ report interval).</param>
/// <param name="SourceId">Metadata source id.</param>
public readonly record struct RateLimitWait(TimeSpan UntilNextRequest, TimeSpan SleepingFor, string SourceId);

/// <summary>Search progress <c>callback(current, total)</c> (spec 05 §7.7).</summary>
/// <param name="Current">Results received so far.</param>
/// <param name="Total">Expected total (capped at 500).</param>
public readonly record struct SearchProgress(int Current, int Total);

/// <summary>Per-call options of every metadata source request.</summary>
public sealed record MetadataRequestOptions
{
    /// <summary>Bypass the cache and refresh it from the source ("Neu suchen" / "Refresh from source", KI-REQ-05).</summary>
    public bool RefreshCache { get; init; }

    /// <summary>
    /// Answer from the cache only (plan 15 15.5): a cache miss returns null (single series / issue lookups) instead of calling the
    /// source. Used by the format detection of the library filing, which must never wait for the network.
    /// </summary>
    public bool CacheOnly { get; init; }

    /// <summary>Receives rate-limit waits (must be marshalled to the UI with InvokeAsync by the consumer).</summary>
    public IProgress<RateLimitWait>? RateLimitProgress { get; init; }

    /// <summary>Maximum time to wait for the rate limiter; null = settings default. Exceeded -> MetadataSourceException(RateLimit) => status RateLimited.</summary>
    public TimeSpan? MaxRateLimitWait { get; init; }

    /// <summary>Default options.</summary>
    public static MetadataRequestOptions Default { get; } = new();
}

/// <summary>Series search request (spec 05 §7.7).</summary>
public sealed record SeriesSearchRequest
{
    /// <summary>Series name as entered/derived. Never sent empty (KI-REQ-09: falls back to the raw title).</summary>
    public required string SeriesName { get; init; }

    /// <summary>Literal search: query = raw name, no paging stop criterion (cache key "L:" + name, T13).</summary>
    public bool Literal { get; init; }

    /// <summary>Series match threshold for the paging stop criterion (Issue_Identifier.series_match_search_thresh, default 90).</summary>
    public int SeriesMatchThreshold { get; init; } = 90;
}

/// <summary>Candidate credentials for "API testen" (not persisted).</summary>
/// <param name="ApiKey">Key to test (trimmed by the source).</param>
/// <param name="ApiUrl">Base URL to test (null = default).</param>
public sealed record SourceCredentials(string? ApiKey, string? ApiUrl);

/// <summary>Result of an API key test (spec 05 §7.3 Port).</summary>
/// <param name="Ok">Valid key (CV status_code == 1).</param>
/// <param name="Message">English message, e.g. "The API key is valid", "The API key is INVALID!", "Rate limit exceeded, the key could not be verified", "Failed to connect to the URL!: ...".</param>
/// <param name="ErrorKind">Error category when not ok.</param>
public sealed record SourceStatus(bool Ok, string Message, MetadataSourceErrorKind? ErrorKind = null);

/// <summary>What a pasted source URL refers to (#233, #612).</summary>
public enum SourceUrlKind
{
    /// <summary>An issue page/API URL (e.g. .../4000-140529/).</summary>
    Issue,

    /// <summary>A series (CV volume) page/API URL (e.g. .../4050-23437/).</summary>
    Series,
}

/// <summary>Parsed source URL.</summary>
/// <param name="Kind">Issue or series.</param>
/// <param name="Id">Source id.</param>
public sealed record SourceUrlReference(SourceUrlKind Kind, string Id);

/// <summary>
/// Cover hash comparison result for one candidate (Python <c>Score</c>, spec 05 §9 / spec 06 §2).
/// </summary>
/// <param name="Value">Hamming distance (lower is better); null/100 = no usable image.</param>
/// <param name="Url">Remote image URL that produced the best score ("" for the placeholder).</param>
/// <param name="RemoteHash">Remote image hash.</param>
/// <param name="LocalHashName">Local image variant ("0", "double page", "cropped", ...).</param>
/// <param name="LocalHash">Local image hash.</param>
public sealed record Score(int? Value, string Url, ulong RemoteHash, string LocalHashName, ulong LocalHash);

/// <summary>One identification candidate (Python <c>IssueResult</c>, spec 05 §9 / spec 06 §2).</summary>
/// <param name="Score">Cover score.</param>
/// <param name="Series">Series of the candidate.</param>
/// <param name="Metadata">Candidate issue metadata (from the list endpoint, usually without credits).</param>
public sealed record IssueResult(Score Score, ComicSeries Series, GenericMetadata Metadata)
{
    /// <summary><c>Score.Value ?? 100</c>.</summary>
    public int Distance => Score.Value ?? 100;

    /// <summary>One readable line: "Series #issue [publisher] (month/year) - title (distance n)" (T41).</summary>
    public override string ToString() =>
        $"{Series.Name} #{Metadata.Issue} [{Series.Publisher}] ({Metadata.Month}/{Metadata.Year}) - {Metadata.Title} (distance {Distance})";
}
