using System.Text.Json;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.ComicVine;

/// <summary>Comic Vine constants (spec 05 §7.1, §6.1).</summary>
public static class ComicVineConstants
{
    /// <summary>Source id.</summary>
    public const string SourceId = "comicvine";

    /// <summary>Display name.</summary>
    public const string Name = "Comic Vine";

    /// <summary>Website.</summary>
    public const string Website = "https://comicvine.gamespot.com";

    /// <summary>HttpClient name registered by AddComicBaeqqerOnline (BaseAddress set per request from settings).</summary>
    public const string HttpClientName = "comicvine";

    /// <summary>CV type id of volumes (series).</summary>
    public const string VolumeTypeId = "4050";

    /// <summary>CV type id of issues.</summary>
    public const string IssueTypeId = "4000";

    /// <summary>Personal key: 10 requests / 10 s and 200 / hour per rate-limit key (= CV resource, spec 05 §7.5).</summary>
    public static readonly IReadOnlyList<RateLimitRule> PersonalKeyRules = [new(10, TimeSpan.FromSeconds(10)), new(200, TimeSpan.FromHours(1))];

    /// <summary>Shared key: 1 request / 10 s and 100 / hour for all requests (single key "cv").</summary>
    public static readonly IReadOnlyList<RateLimitRule> SharedKeyRules = [new(1, TimeSpan.FromSeconds(10)), new(100, TimeSpan.FromHours(1))];
}

/// <summary>
/// Comic Vine metadata source (Python <c>ComicVineTalker</c>, docs/spec/05-talkers-cache-images.md §7; test plan §12).
/// HTTP: IHttpClientFactory client <see cref="ComicVineConstants.HttpClientName"/>, User-Agent "ComicBaeqqer/&lt;version&gt;",
/// error mapping and retries per §7.4 "Port HTTP client" (T14, T15, T17, T18), limiter inside each attempt, null-safe DTOs
/// (T19, #688), mapping per §7.13/§7.14 with fixes T20-T24 (roles via UnicodeText.PyTitle). Cache per §5 with TTLs from
/// OnlineCacheSettings (T1-T3, T7, T13). Bulk fetch fixes T4/T25/T26. Rate-limit keys per §7.5 (vectors talker-ratelimit-keys.json).
/// Expected mappings: talker-comicvine-fixtures.json. Descriptions stay RAW CV HTML (the consumer cleans them once). Cache and
/// limiter failures never fail a request that the source itself can answer (cache errors are logged and treated as misses).
/// Module online-comicvine.
/// </summary>
public sealed partial class ComicVineSource : IMetadataSource
{
    private const int MaxSearchPages = 5;
    private const int MaxSearchResults = 500;
    private const int MaxOffsetPages = 1000;
    private const int MaxIdsPerRequest = 100;
    private const string SearchFieldList = "volume,name,id,start_year,publisher,image,description,count_of_issues,aliases,site_detail_url";
    private const string IssueFieldList = "id,volume,issue_number,name,image,cover_date,site_detail_url,description,aliases,associated_images";

    private readonly ILogger<ComicVineSource> _logger;
    private readonly CvHttpClient _http;

    /// <summary>Creates the source (no I/O).</summary>
    public ComicVineSource(
        IHttpClientFactory httpClientFactory,
        IOnlineCache cache,
        IRateLimiterRegistry rateLimiters,
        IOnlineSettingsProvider settings,
        TimeProvider timeProvider,
        ILogger<ComicVineSource> logger)
    {
        HttpClientFactory = httpClientFactory;
        Cache = cache;
        RateLimiters = rateLimiters;
        Settings = settings;
        TimeProvider = timeProvider;
        _logger = logger;
        _http = new CvHttpClient(httpClientFactory, rateLimiters, timeProvider, logger);
    }

    /// <summary>HTTP client factory.</summary>
    public IHttpClientFactory HttpClientFactory { get; }

    /// <summary>Metadata cache.</summary>
    public IOnlineCache Cache { get; }

    /// <summary>Shared rate limiters.</summary>
    public IRateLimiterRegistry RateLimiters { get; }

    /// <summary>Settings provider.</summary>
    public IOnlineSettingsProvider Settings { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public string Id => ComicVineConstants.SourceId;

    /// <inheritdoc />
    public string Name => ComicVineConstants.Name;

    /// <inheritdoc />
    public string Website => ComicVineConstants.Website;

    /// <inheritdoc />
    public string LogoUrl => Website + "/a/bundles/comicvinesite/images/logo.png";

    /// <inheritdoc />
    public string AttributionHtml => $"Metadata provided by <a href='{Website}'>{Name}</a>";

    /// <inheritdoc />
    public string AboutHtml =>
        $"<a href='{Website}'>{Name}</a> has the largest collection of comic book data available through its public facing API. " +
        "<p>A personal API key is required (see <a href='https://comicvine.gamespot.com/api/'>https://comicvine.gamespot.com/api/</a>).</p>";

    /// <inheritdoc />
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Settings.Current.ComicVine.ApiKey);

    /// <summary>Settings snapshot, options and the lazily resolved call context of ONE public call (no key needed while the cache answers).</summary>
    private sealed class Ctx
    {
        private CvCall? _call;

        public Ctx(OnlineSettingsSnapshot snapshot, MetadataRequestOptions options)
        {
            Snapshot = snapshot;
            Options = options ?? MetadataRequestOptions.Default;
        }

        public OnlineSettingsSnapshot Snapshot { get; }

        public MetadataRequestOptions Options { get; }

        public bool Refresh => Options.RefreshCache;

        public ComicVineSettings Cv => Snapshot.ComicVine;

        public OnlineCacheSettings CacheSettings => Snapshot.Cache;

        public CvCall Call => _call ??= BuildCall();

        private CvCall BuildCall()
        {
            var key = Cv.ApiKey?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                throw new MetadataSourceException(ComicVineConstants.Name, MetadataSourceErrorKind.NotConfigured, "No Comic Vine API key is configured.");
            }

            var apiUrl = SourceUrls.FixUrl(Cv.ApiUrl);
            if (apiUrl.Length == 0)
            {
                apiUrl = ComicVineSettings.DefaultApiUrl;
            }

            if (!SourceUrls.IsAbsoluteHttpUrl(apiUrl))
            {
                throw new MetadataSourceException(ComicVineConstants.Name, MetadataSourceErrorKind.General, "The configured API URL is not an absolute http(s) URL.");
            }

            return new CvCall(apiUrl, key, Cv, Options);
        }
    }

    private Ctx NewCtx(MetadataRequestOptions options) => new(Settings.Current, options);

    // ------------------------------------------------------------------------------------------------------------------
    // API key test (spec 05 §7.3, T18)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<SourceStatus> TestApiKeyAsync(SourceCredentials candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        _logger.LogDebug("Testing Comic Vine API key");
        var key = candidate.ApiKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return new SourceStatus(false, "No API key was given", MetadataSourceErrorKind.ApiKey);
        }

        var apiUrl = SourceUrls.FixUrl(candidate.ApiUrl);
        if (apiUrl.Length == 0)
        {
            apiUrl = ComicVineSettings.DefaultApiUrl;
        }

        if (!SourceUrls.IsAbsoluteHttpUrl(apiUrl))
        {
            return new SourceStatus(false, "Failed to connect to the URL!: the API URL must be an absolute http(s) URL", MetadataSourceErrorKind.General);
        }

        var settings = Settings.Current.ComicVine;
        var testWait = TimeSpan.FromSeconds(10);
        var call = new CvCall(apiUrl, key, settings, new MetadataRequestOptions { MaxRateLimitWait = testWait });
        var baseUrl = SourceUrls.Join(apiUrl, "team/1/");
        var url = baseUrl + "?" + CvHttpClient.BuildQuery(call, [], includeCustom: false);
        try
        {
            await _http.AcquireAsync(call, CvHttpClient.RateLimitKey(baseUrl, apiUrl, settings.IsSharedKey), testWait, cancellationToken).ConfigureAwait(false);
            var response = await _http.SendAsync(url, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            using var doc = CvHttpClient.TryParse(response.Body);
            var cvStatus = doc?.RootElement.Int("status_code");
            var http = (int)response.Status;
            if (cvStatus == 1 && http == 200)
            {
                return new SourceStatus(true, "The API key is valid");
            }

            if (cvStatus == 100 || http == 401)
            {
                return new SourceStatus(false, "The API key is INVALID!", MetadataSourceErrorKind.ApiKey);
            }

            if (cvStatus == 107 || http is 429 or 420)
            {
                return new SourceStatus(false, "Rate limit exceeded, the key could not be verified", MetadataSourceErrorKind.RateLimit);
            }

            if (http == 403)
            {
                return new SourceStatus(false, "Access was blocked (HTTP 403); the key could not be verified", MetadataSourceErrorKind.Blocked);
            }

            if (doc is null)
            {
                return new SourceStatus(false, $"Failed to connect to the URL!: the answer (HTTP {http}) was not JSON", MetadataSourceErrorKind.DataMalformed);
            }

            return new SourceStatus(false, $"Failed to connect to the URL!: unexpected answer (HTTP {http}, status {cvStatus?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"})", MetadataSourceErrorKind.DataUnexpected);
        }
        catch (MetadataSourceException ex) when (ex.Kind == MetadataSourceErrorKind.RateLimit)
        {
            return new SourceStatus(false, "Rate limit exceeded, the key could not be verified", MetadataSourceErrorKind.RateLimit);
        }
        catch (TimeoutException)
        {
            return new SourceStatus(false, "Failed to connect to the URL!: the connection timed out", MetadataSourceErrorKind.Timeout);
        }
        catch (HttpRequestException ex)
        {
            return new SourceStatus(false, "Failed to connect to the URL!: " + SourceUrls.RedactApiKey(ex.Message), MetadataSourceErrorKind.Network);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Series search (spec 05 §7.7)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<IReadOnlyList<ComicSeries>> SearchSeriesAsync(SeriesSearchRequest request, IProgress<SearchProgress>? progress, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = NewCtx(options);
        var name = (request.SeriesName ?? "").Trim();
        if (name.Length == 0)
        {
            return [];
        }

        // KI-REQ-09: never send an empty query - fall back to the raw name when sanitising removes everything.
        var query = name;
        if (!request.Literal)
        {
            var sanitized = TitleText.SanitizeTitle(name, basic: false);
            if (!string.IsNullOrWhiteSpace(sanitized))
            {
                query = sanitized;
            }
        }

        var cacheKey = (request.Literal ? "L:" : "S:") + name;
        if (!ctx.Refresh)
        {
            var cached = await CacheCallAsync(() => Cache.GetSearchResultsAsync(Id, cacheKey, TimeSpan.FromHours(ctx.CacheSettings.SearchResultsTtlHours), cancellationToken), null).ConfigureAwait(false);
            if (cached is not null)
            {
                var mapped = MapCachedSeries(cached);
                if (mapped is not null)
                {
                    progress?.Report(new SearchProgress(mapped.Count, mapped.Count));
                    return mapped;
                }
            }
        }

        var results = new List<JsonElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = 0;
        var total = 0;
        for (var page = 1; page <= MaxSearchPages; page++)
        {
            var parameters = new List<KeyValuePair<string, string>>
            {
                new("resources", "volume"),
                new("query", query),
                new("field_list", SearchFieldList),
                new("page", page.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("limit", "100"),
            };
            using var doc = await _http.GetAsync(ctx.Call, "search/", parameters, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var pageResults = root.Arr("results");
            if (page == 1)
            {
                total = Math.Min(root.Int("number_of_total_results") ?? pageResults.Count, MaxSearchResults);
            }

            // T5: an empty page ends paging even if CV announced more results.
            if (pageResults.Count == 0)
            {
                break;
            }

            foreach (var record in pageResults)
            {
                var id = record.Str("id");
                if (id is null || !seen.Add(id))
                {
                    continue; // T6: de-duplicate ids, keep the first; records without id are unusable
                }

                if (results.Count < MaxSearchResults)
                {
                    results.Add(record.Clone());
                }
            }

            current += pageResults.Count;
            progress?.Report(new SearchProgress(Math.Min(current, Math.Max(total, 1)), total));
            if (current >= total)
            {
                break;
            }

            // Relevance order: stop as soon as the last page contains a record that does not match the title anymore (non-literal).
            if (!request.Literal && pageResults.Any(r => !TitleText.TitlesMatch(query, r.Str("name") ?? "", request.SeriesMatchThreshold)))
            {
                break;
            }
        }

        var series = results.Select(CvMapper.MapSeries).ToList();
        var now = TimeProvider.GetUtcNow();
        var records = results.Select(r => new CacheRecord(r.Str("id")!, null, r.GetRawText(), false, now)).ToList();
        await CacheCallAsync(async () =>
        {
            await Cache.AddSearchResultsAsync(Id, cacheKey, records, cancellationToken).ConfigureAwait(false);
            return true;
        }, false).ConfigureAwait(false);
        return series;
    }

    private IReadOnlyList<ComicSeries>? MapCachedSeries(IReadOnlyList<CacheRecord> records)
    {
        var list = new List<ComicSeries>(records.Count);
        foreach (var rec in records)
        {
            var el = ParseClone(rec.Json);
            if (el is null)
            {
                _logger.LogWarning("Ignoring corrupt cached series record {Id}", rec.Id);
                return null; // treat as cache miss
            }

            list.Add(CvMapper.MapSeries(el.Value));
        }

        return list;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Series (spec 05 §7.9)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<ComicSeries?> FetchSeriesAsync(string seriesId, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        var id = ValidateId(seriesId, "series");
        return await GetSeriesAsync(NewCtx(options), id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ComicSeries?> GetSeriesAsync(Ctx ctx, string id, CancellationToken cancellationToken)
    {
        if (!ctx.Refresh)
        {
            var rec = await CacheCallAsync(() => Cache.GetSeriesAsync(Id, id, TimeSpan.FromHours(ctx.CacheSettings.SeriesTtlHours), cancellationToken), null).ConfigureAwait(false);
            if (rec is { Complete: true } && ParseClone(rec.Json) is { } cachedJson)
            {
                return CvMapper.MapSeries(cachedJson);
            }
        }

        if (ctx.Options.CacheOnly)
        {
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = await _http.GetAsync(ctx.Call, $"volume/{ComicVineConstants.VolumeTypeId}-{id}/", [], cancellationToken).ConfigureAwait(false);
        }
        catch (MetadataSourceException ex) when (ex.Kind == MetadataSourceErrorKind.NotFound)
        {
            return null;
        }

        using (doc)
        {
            var results = doc.RootElement.Obj("results");
            if (!results.IsObject())
            {
                return null;
            }

            var json = results.Clone();
            await StoreSeriesAsync(json, true, cancellationToken).ConfigureAwait(false);
            return CvMapper.MapSeries(json);
        }
    }

    private Task StoreSeriesAsync(JsonElement series, bool complete, CancellationToken cancellationToken)
    {
        var id = series.Str("id");
        if (id is null)
        {
            return Task.CompletedTask;
        }

        var rec = new CacheRecord(id, null, series.GetRawText(), complete, TimeProvider.GetUtcNow());
        return CacheCallAsync(async () =>
        {
            await Cache.AddSeriesAsync(Id, rec, cancellationToken).ConfigureAwait(false);
            return true;
        }, false);
    }

    /// <summary>Bulk series lookup (cache first, then <c>volumes/?filter=id:a|b</c> in chunks of 100); missing/deleted ids are absent (T25).</summary>
    private async Task<Dictionary<string, ComicSeries>> GetSeriesBulkAsync(Ctx ctx, IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ComicSeries>(StringComparer.Ordinal);
        var needed = new List<string>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            if (!ctx.Refresh)
            {
                var rec = await CacheCallAsync(() => Cache.GetSeriesAsync(Id, id, TimeSpan.FromHours(ctx.CacheSettings.SeriesTtlHours), cancellationToken), null).ConfigureAwait(false);
                if (rec is { Complete: true } && ParseClone(rec.Json) is { } cachedJson)
                {
                    result[id] = CvMapper.MapSeries(cachedJson);
                    continue;
                }
            }

            needed.Add(id);
        }

        foreach (var chunk in needed.Chunk(MaxIdsPerRequest))
        {
            var parameters = new List<KeyValuePair<string, string>> { new("filter", "id:" + string.Join('|', chunk)) };
            using var doc = await _http.GetAsync(ctx.Call, "volumes/", parameters, cancellationToken).ConfigureAwait(false);
            foreach (var record in doc.RootElement.Arr("results"))
            {
                var clone = record.Clone();
                if (clone.Str("id") is { } id)
                {
                    result[id] = CvMapper.MapSeries(clone);
                    await StoreSeriesAsync(clone, true, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var missing in chunk.Where(c => !result.ContainsKey(c)))
            {
                _logger.LogWarning("Comic Vine series id {SeriesId} does not exist (anymore)", missing);
            }
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Issues of a series (spec 05 §7.10)
    // ------------------------------------------------------------------------------------------------------------------

    private sealed record IssueItem(GenericMetadata Metadata, bool Complete);

    /// <inheritdoc />
    public async Task<IReadOnlyList<GenericMetadata>> FetchIssuesInSeriesAsync(string seriesId, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        var id = ValidateId(seriesId, "series");
        var (items, _) = await GetIssueListAsync(NewCtx(options), id, cancellationToken).ConfigureAwait(false);
        return [.. items.Select(i => i.Metadata)];
    }

    private async Task<(IReadOnlyList<IssueItem> Items, bool FromCache)> GetIssueListAsync(Ctx ctx, string seriesId, CancellationToken cancellationToken)
    {
        var series = await GetSeriesAsync(ctx, seriesId, cancellationToken).ConfigureAwait(false);
        if (series is null)
        {
            return ([], false);
        }

        if (!ctx.Refresh)
        {
            var cached = await CacheCallAsync(() => Cache.GetSeriesIssuesAsync(Id, seriesId, TimeSpan.FromHours(ctx.CacheSettings.IssueListTtlHours), cancellationToken), []).ConfigureAwait(false);

            // T1/T26: the cached list counts as complete only if the (short-lived) series row tells how many issues exist.
            if (cached.Count > 0 && series.CountOfIssues is { } expected && cached.Count == expected)
            {
                var items = new List<IssueItem>(cached.Count);
                foreach (var rec in cached.OrderBy(r => long.TryParse(r.Id, out var n) ? n : long.MaxValue))
                {
                    if (ParseClone(rec.Json) is { } el)
                    {
                        items.Add(new IssueItem(CvMapper.MapIssue(el, series, ctx.Cv), rec.Complete));
                    }
                }

                return ([.. items.OrderBy(i => i.Metadata.Issue, IssueNumberComparer.Instance)], true);
            }
        }

        var raw = await FetchSeriesIssuesRawAsync(ctx, seriesId, cancellationToken).ConfigureAwait(false);
        return ([.. raw.Select(r => new IssueItem(CvMapper.MapIssue(r, series, ctx.Cv), false))], false);
    }

    /// <summary>Pages through <c>issues/?filter=volume:id</c> and caches the (incomplete) records.</summary>
    private async Task<List<JsonElement>> FetchSeriesIssuesRawAsync(Ctx ctx, string seriesId, CancellationToken cancellationToken)
    {
        var parameters = new List<KeyValuePair<string, string>> { new("filter", "volume:" + seriesId) };
        var raw = await GetOffsetPagedAsync(ctx, "issues/", parameters, cancellationToken).ConfigureAwait(false);
        await StoreIssuesAsync(raw, seriesId, false, cancellationToken).ConfigureAwait(false);
        return raw;
    }

    private Task StoreIssuesAsync(IEnumerable<JsonElement> issues, string? fallbackSeriesId, bool complete, CancellationToken cancellationToken)
    {
        var now = TimeProvider.GetUtcNow();
        var records = new List<CacheRecord>();
        foreach (var issue in issues)
        {
            if (issue.Str("id") is { } id)
            {
                records.Add(new CacheRecord(id, CvMapper.VolumeId(issue) ?? fallbackSeriesId, issue.GetRawText(), complete, now));
            }
        }

        if (records.Count == 0)
        {
            return Task.CompletedTask;
        }

        return CacheCallAsync(async () =>
        {
            await Cache.AddIssuesAsync(Id, records, cancellationToken).ConfigureAwait(false);
            return true;
        }, false);
    }

    /// <summary>
    /// Offset paging (spec 05 §7.6; T5): <c>offset += rows received</c>; stops on an empty page, when <c>offset &gt;= total</c> and at a hard page cap;
    /// ids de-duplicated (first wins). The first request carries no offset.
    /// </summary>
    private async Task<List<JsonElement>> GetOffsetPagedAsync(Ctx ctx, string relative, List<KeyValuePair<string, string>> baseParameters, CancellationToken cancellationToken)
    {
        var all = new List<JsonElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        for (var page = 0; page < MaxOffsetPages; page++)
        {
            var parameters = new List<KeyValuePair<string, string>>(baseParameters);
            if (offset > 0)
            {
                parameters.Add(new("offset", offset.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            using var doc = await _http.GetAsync(ctx.Call, relative, parameters, cancellationToken).ConfigureAwait(false);
            var results = doc.RootElement.Arr("results");
            if (results.Count == 0)
            {
                return all;
            }

            foreach (var r in results)
            {
                if (r.Str("id") is not { } id || seen.Add(id))
                {
                    all.Add(r.Clone());
                }
            }

            offset += results.Count;
            var total = doc.RootElement.Int("number_of_total_results") ?? 0;
            if (offset >= total)
            {
                return all;
            }
        }

        _logger.LogWarning("Stopped paging {Endpoint} after {Pages} pages", relative, MaxOffsetPages);
        return all;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Single issue (spec 05 §7.8)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<GenericMetadata?> FetchIssueAsync(string issueId, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        var id = ValidateId(issueId, "issue");
        return await GetIssueDetailAsync(NewCtx(options), id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GenericMetadata?> GetIssueDetailAsync(Ctx ctx, string id, CancellationToken cancellationToken)
    {
        if (!ctx.Refresh)
        {
            var maxAge = TimeSpan.FromDays(Math.Max(ctx.CacheSettings.IssueTtlDays, ctx.CacheSettings.RecentIssueTtlDays));
            var rec = await CacheCallAsync(() => Cache.GetIssueAsync(Id, id, maxAge, cancellationToken), null).ConfigureAwait(false);
            if (rec is { Complete: true } && ParseClone(rec.Json) is { } cachedIssue && !IsStale(cachedIssue, rec, ctx))
            {
                var series = await GetSeriesForIssueAsync(ctx, cachedIssue, rec.SeriesId, cancellationToken).ConfigureAwait(false);
                return CvMapper.MapIssue(cachedIssue, series, ctx.Cv);
            }
        }

        if (ctx.Options.CacheOnly)
        {
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = await _http.GetAsync(ctx.Call, $"issue/{ComicVineConstants.IssueTypeId}-{id}/", [], cancellationToken).ConfigureAwait(false);
        }
        catch (MetadataSourceException ex) when (ex.Kind == MetadataSourceErrorKind.NotFound)
        {
            return null;
        }

        JsonElement issue;
        using (doc)
        {
            var results = doc.RootElement.Obj("results");
            if (!results.IsObject())
            {
                return null;
            }

            issue = results.Clone();
        }

        await StoreIssuesAsync([issue], null, true, cancellationToken).ConfigureAwait(false);
        var issueSeries = await GetSeriesForIssueAsync(ctx, issue, null, cancellationToken).ConfigureAwait(false);
        return CvMapper.MapIssue(issue, issueSeries, ctx.Cv);
    }

    /// <summary>T2: issues that are (or recently were) changing expire after RecentIssueTtlDays, old ones after IssueTtlDays.</summary>
    private bool IsStale(JsonElement issue, CacheRecord record, Ctx ctx)
    {
        var now = TimeProvider.GetUtcNow();
        if (now - record.TimestampUtc > TimeSpan.FromDays(ctx.CacheSettings.IssueTtlDays))
        {
            return true;
        }

        return IsRecentIssue(issue, now) && now - record.TimestampUtc > TimeSpan.FromDays(ctx.CacheSettings.RecentIssueTtlDays);
    }

    private static bool IsRecentIssue(JsonElement issue, DateTimeOffset now)
    {
        var window = TimeSpan.FromDays(30);
        if (issue.Str("date_last_updated") is { } updated &&
            DateTimeOffset.TryParse(updated, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var u) && now - u < window)
        {
            return true;
        }

        var (year, month, day) = CvJson.ParseCoverDate(issue.Str("cover_date"));
        if (year is { } y)
        {
            try
            {
                var cover = new DateTimeOffset(y, month ?? 12, day ?? 1, 0, 0, 0, TimeSpan.Zero);
                return now - cover < window;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        return false;
    }

    private async Task<ComicSeries> GetSeriesForIssueAsync(Ctx ctx, JsonElement issue, string? fallbackSeriesId, CancellationToken cancellationToken)
    {
        var volumeId = CvMapper.VolumeId(issue) ?? fallbackSeriesId;
        if (volumeId is not null && IsNumeric(volumeId))
        {
            // The refresh flag only applies to the issue itself; a series row from the cache is fine here.
            var series = await GetSeriesAsync(new Ctx(ctx.Snapshot, ctx.Options with { RefreshCache = false }), volumeId, cancellationToken).ConfigureAwait(false);
            if (series is not null)
            {
                return series;
            }

            _logger.LogWarning("Series {SeriesId} of issue {IssueId} no longer exists; using the embedded volume data", volumeId, issue.Str("id"));
        }

        return CvMapper.MapEmbeddedSeries(issue, fallbackSeriesId);
    }

    /// <inheritdoc />
    public async Task<GenericMetadata?> FetchIssueBySeriesAndNumberAsync(string seriesId, string issueNumber, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        var id = ValidateId(seriesId, "series");
        var ctx = NewCtx(options);
        var wanted = NormalizeNumber(issueNumber);
        var (items, _) = await GetIssueListAsync(ctx, id, cancellationToken).ConfigureAwait(false);
        var found = items.FirstOrDefault(i => NormalizeNumber(i.Metadata.Issue, blankIsOne: false) == wanted && i.Metadata.IssueId is not null);
        if (found is null)
        {
            return null;
        }

        if (found.Complete && !found.Metadata.IsEmpty)
        {
            return found.Metadata;
        }

        return await GetIssueDetailAsync(ctx, found.Metadata.IssueId!, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Candidates by series + number (+ year) (spec 05 §7.11, T3, T25, T28, SRC-23)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<IReadOnlyList<GenericMetadata>> FetchIssuesBySeriesAndNumberAsync(IReadOnlyList<string> seriesIds, string issueNumber, int? year, int yearTolerance, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seriesIds);
        var ids = seriesIds.Select(s => ValidateId(s, "series")).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var ctx = NewCtx(options);
        var wanted = NormalizeNumber(issueNumber);
        int? minYear = null;
        int? maxYear = null;
        if (year is { } y)
        {
            var tolerance = Math.Max(0, yearTolerance);
            minYear = Math.Max(1, y - tolerance);
            maxYear = y + tolerance + 1;
        }

        bool Matches(JsonElement issue) =>
            issue.Str("id") is not null && NormalizeNumber(issue.Str("issue_number"), blankIsOne: false) == wanted && YearMatches(issue, minYear, maxYear);

        var negativeKeyRange = minYear is null ? "any" : $"{minYear}-{maxYear}";
        string NegativeKey(string sid) => $"{sid}|{wanted}|{negativeKeyRange}";

        var found = new List<JsonElement>();
        var needed = new List<string>();
        foreach (var sid in ids)
        {
            if (ctx.Refresh)
            {
                needed.Add(sid);
                continue;
            }

            var seriesRec = await CacheCallAsync(() => Cache.GetSeriesAsync(Id, sid, TimeSpan.FromHours(ctx.CacheSettings.SeriesTtlHours), cancellationToken), null).ConfigureAwait(false);
            var cachedIssues = await CacheCallAsync(() => Cache.GetSeriesIssuesAsync(Id, sid, TimeSpan.FromHours(ctx.CacheSettings.IssueListTtlHours), cancellationToken), []).ConfigureAwait(false);
            var matches = new List<JsonElement>();
            var parsed = 0;
            foreach (var rec in cachedIssues)
            {
                if (ParseClone(rec.Json) is { } el)
                {
                    parsed++;
                    if (Matches(el))
                    {
                        matches.Add(el);
                    }
                }
            }

            if (matches.Count > 0)
            {
                found.AddRange(matches.Select(m => WithVolume(m, sid)));
                continue;
            }

            var listComplete = parsed > 0 && seriesRec is not null && ParseClone(seriesRec.Json)?.Int("count_of_issues") is { } count && count == parsed;
            if (listComplete)
            {
                continue; // negative answer from a complete, fresh issue list (same predicate as online, T3)
            }

            if (await CacheCallAsync(() => Cache.HasNegativeLookupAsync(Id, NegativeKey(sid), TimeSpan.FromHours(ctx.CacheSettings.NegativeTtlHours), cancellationToken), false).ConfigureAwait(false))
            {
                continue;
            }

            needed.Add(sid);
        }

        if (needed.Count > 0)
        {
            List<JsonElement> fetched;
            if (wanted.IndexOfAny([',', '|', ':']) >= 0)
            {
                // T28: the number would break the CV filter syntax -> load whole series and match locally.
                fetched = [];
                foreach (var sid in needed)
                {
                    fetched.AddRange((await FetchSeriesIssuesRawAsync(ctx, sid, cancellationToken).ConfigureAwait(false)).Select(i => WithVolume(i, sid)));
                }
            }
            else
            {
                var filter = "volume:" + string.Join('|', needed) + ",issue_number:" + wanted;
                if (minYear is not null)
                {
                    filter += $",cover_date:{minYear}-1-1|{maxYear}-12-31";
                }

                var parameters = new List<KeyValuePair<string, string>> { new("field_list", IssueFieldList), new("filter", filter) };
                fetched = await GetOffsetPagedAsync(ctx, "issues/", parameters, cancellationToken).ConfigureAwait(false);
                await StoreIssuesAsync(fetched, null, false, cancellationToken).ConfigureAwait(false);
            }

            var onlineMatches = fetched.Where(Matches).ToList();
            found.AddRange(onlineMatches);
            var foundVolumes = onlineMatches.Select(CvMapper.VolumeId).Where(v => v is not null).ToHashSet(StringComparer.Ordinal);
            foreach (var sid in needed.Where(s => !foundVolumes.Contains(s)))
            {
                await CacheCallAsync(async () =>
                {
                    await Cache.AddNegativeLookupAsync(Id, NegativeKey(sid), cancellationToken).ConfigureAwait(false);
                    return true;
                }, false).ConfigureAwait(false);
            }
        }

        // Series details for all candidates (cache first; deleted series -> candidate skipped, T25).
        var distinct = new List<JsonElement>();
        var seenIssues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var issue in found)
        {
            if (issue.Str("id") is { } iid && seenIssues.Add(iid))
            {
                distinct.Add(issue);
            }
        }

        var seriesMap = await GetSeriesBulkAsync(ctx, distinct.Select(i => CvMapper.VolumeId(i)).OfType<string>(), cancellationToken).ConfigureAwait(false);
        var result = new List<(int Order, GenericMetadata Md)>();
        foreach (var issue in distinct)
        {
            var vid = CvMapper.VolumeId(issue);
            if (vid is null || !seriesMap.TryGetValue(vid, out var series))
            {
                _logger.LogWarning("Skipping issue {IssueId}: its series {SeriesId} could not be loaded", issue.Str("id"), vid);
                continue;
            }

            var order = ids.IndexOf(vid);
            result.Add((order < 0 ? int.MaxValue : order, CvMapper.MapIssue(issue, series, ctx.Cv)));
        }

        return [.. result.OrderBy(r => r.Order).Select(r => r.Md)];
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Bulk issues by id (spec 05 §7.12, T4, SRC-22)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<IReadOnlyList<GenericMetadata>> FetchIssuesAsync(IReadOnlyList<string> issueIds, MetadataRequestOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issueIds);
        var ids = issueIds.Select(i => ValidateId(i, "issue")).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var ctx = NewCtx(options);
        var byId = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var maxAge = TimeSpan.FromDays(Math.Max(ctx.CacheSettings.IssueTtlDays, ctx.CacheSettings.RecentIssueTtlDays));
        var needed = new List<string>();
        foreach (var id in ids)
        {
            if (!ctx.Refresh)
            {
                var rec = await CacheCallAsync(() => Cache.GetIssueAsync(Id, id, maxAge, cancellationToken), null).ConfigureAwait(false);
                if (rec is not null && ParseClone(rec.Json) is { } el && (!rec.Complete || !IsStale(el, rec, ctx)))
                {
                    byId[id] = el;
                    continue;
                }
            }

            needed.Add(id);
        }

        foreach (var chunk in needed.Chunk(MaxIdsPerRequest))
        {
            var parameters = new List<KeyValuePair<string, string>> { new("filter", "id:" + string.Join('|', chunk)) };
            using var doc = await _http.GetAsync(ctx.Call, "issues/", parameters, cancellationToken).ConfigureAwait(false);
            var batch = doc.RootElement.Arr("results").Select(r => r.Clone()).ToList();
            foreach (var issue in batch)
            {
                if (issue.Str("id") is { } id)
                {
                    byId[id] = issue;
                }
            }

            // The /issues/ endpoint never provides credits -> incomplete. Each batch is written once (no re-upsert, T4).
            await StoreIssuesAsync(batch, null, false, cancellationToken).ConfigureAwait(false);
            foreach (var missing in chunk.Where(c => !byId.ContainsKey(c)))
            {
                _logger.LogWarning("Comic Vine issue id {IssueId} does not exist (anymore)", missing);
            }
        }

        var volumeIds = byId.Values.Select(i => CvMapper.VolumeId(i)).OfType<string>().Where(IsNumeric);
        var seriesMap = await GetSeriesBulkAsync(new Ctx(ctx.Snapshot, ctx.Options with { RefreshCache = false }), volumeIds, cancellationToken).ConfigureAwait(false);
        var result = new List<GenericMetadata>(byId.Count);
        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var issue))
            {
                continue; // missing ids are simply absent
            }

            var vid = CvMapper.VolumeId(issue);
            var series = vid is not null && seriesMap.TryGetValue(vid, out var full) ? full : CvMapper.MapEmbeddedSeries(issue);
            result.Add(CvMapper.MapIssue(issue, series, ctx.Cv));
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // URL / id recognition (#233, #612, plan 05)
    // ------------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public SourceUrlReference? ParseUrl(string url)
    {
        var text = url?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var bare = BareIdRegex().Match(text);
        if (bare.Success)
        {
            return ToReference(bare.Groups[1].Value, bare.Groups[2].Value);
        }

        if (!text.Contains("://", StringComparison.Ordinal) && text.Contains("comicvine", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || !IsKnownHost(uri.Host))
        {
            return null;
        }

        var matches = PathIdRegex().Matches(uri.AbsolutePath);
        return matches.Count == 0 ? null : ToReference(matches[^1].Groups[1].Value, matches[^1].Groups[2].Value);
    }

    private bool IsKnownHost(string host)
    {
        if (host.Equals("comicvine.gamespot.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".comicvine.gamespot.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var configured = SourceUrls.FixUrl(Settings.Current.ComicVine.ApiUrl);
        return Uri.TryCreate(configured, UriKind.Absolute, out var api) && host.Equals(api.Host, StringComparison.OrdinalIgnoreCase);
    }

    private static SourceUrlReference? ToReference(string type, string id) => type switch
    {
        ComicVineConstants.VolumeTypeId => new SourceUrlReference(SourceUrlKind.Series, id),
        ComicVineConstants.IssueTypeId => new SourceUrlReference(SourceUrlKind.Issue, id),
        _ => null,
    };

    /// <inheritdoc />
    public string? FindSeriesId(GenericMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.DataOrigin?.Id == ComicVineConstants.SourceId && metadata.SeriesId is { } sid && IsNumeric(sid.Trim()))
        {
            return sid.Trim();
        }

        foreach (var link in metadata.WebLinks)
        {
            if (ParseUrl(link.Raw) is { Kind: SourceUrlKind.Series } reference)
            {
                return reference.Id;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public string? FindIssueId(GenericMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.Notes is { Length: > 0 } notes)
        {
            var match = NotesIdRegex().Match(notes);
            if (match.Success)
            {
                return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            }
        }

        if (metadata.DataOrigin?.Id == ComicVineConstants.SourceId && metadata.IssueId is { } iid && IsNumeric(iid.Trim()))
        {
            return iid.Trim();
        }

        foreach (var link in metadata.WebLinks)
        {
            if (ParseUrl(link.Raw) is { Kind: SourceUrlKind.Issue } reference)
            {
                return reference.Id;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>T27: ids must be digits only.</summary>
    private static string ValidateId(string? id, string what)
    {
        var trimmed = id?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !IsNumeric(trimmed))
        {
            var shown = trimmed is null ? "" : (trimmed.Length > 40 ? trimmed[..40] + "..." : trimmed);
            throw new MetadataSourceException(ComicVineConstants.Name, MetadataSourceErrorKind.DataUnexpected, $"'{shown}' is not a valid Comic Vine {what} id (digits expected).");
        }

        return trimmed;
    }

    private static bool IsNumeric(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

    /// <summary>Normalised comparison form of an issue number (blank counts as "1" when asked, spec 05 §7.8).</summary>
    private static string NormalizeNumber(string? number, bool blankIsOne = true)
    {
        var normalised = new IssueString(number?.Trim()).AsString();
        if (normalised.Length == 0 && blankIsOne)
        {
            normalised = "1";
        }

        return UnicodeText.CaseFold(normalised);
    }

    private static bool YearMatches(JsonElement issue, int? minYear, int? maxYear)
    {
        if (minYear is null)
        {
            return true;
        }

        return CvJson.ParseCoverDate(issue.Str("cover_date")).Year is { } y && y >= minYear && y <= maxYear;
    }

    /// <summary>Makes sure an issue record carries its volume id (needed to look up the series when the list endpoint omitted it).</summary>
    private static JsonElement WithVolume(JsonElement issue, string seriesId)
    {
        if (CvMapper.VolumeId(issue) is not null)
        {
            return issue;
        }

        var node = System.Text.Json.Nodes.JsonNode.Parse(issue.GetRawText())!.AsObject();
        node["volume"] = new System.Text.Json.Nodes.JsonObject { ["id"] = long.Parse(seriesId, System.Globalization.CultureInfo.InvariantCulture) };
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static JsonElement? ParseClone(string json)
    {
        using var doc = CvHttpClient.TryParse(json);
        return doc is not null && doc.RootElement.IsObject() ? doc.RootElement.Clone() : null;
    }

    /// <summary>Cache access must never fail a request (corrupt/locked DB): errors are logged and replaced by <paramref name="fallback"/>.</summary>
    private async Task<T> CacheCallAsync<T>(Func<Task<T>> action, T fallback)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Online cache access failed; continuing without the cache");
            return fallback;
        }
    }

    [GeneratedRegex(@"^(?:(4050|4000)-)(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex BareIdRegex();

    [GeneratedRegex(@"/(4050|4000)-(\d+)(?=/|$)", RegexOptions.CultureInvariant)]
    private static partial Regex PathIdRegex();

    [GeneratedRegex(@"\[Issue ID\s*(\d+)\]|\[CVDB\s*(\d+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotesIdRegex();
}
