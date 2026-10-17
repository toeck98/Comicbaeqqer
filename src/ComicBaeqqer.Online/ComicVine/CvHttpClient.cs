using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.RateLimiting;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Online.ComicVine;

/// <summary>Everything one Comic Vine call needs from the settings snapshot (resolved once per public call).</summary>
/// <param name="ApiUrl">Normalised API base URL (ends with '/').</param>
/// <param name="ApiKey">Trimmed API key.</param>
/// <param name="Settings">Comic Vine settings snapshot.</param>
/// <param name="Options">Per-call options.</param>
internal sealed record CvCall(string ApiUrl, string ApiKey, ComicVineSettings Settings, MetadataRequestOptions Options)
{
    /// <summary>Limiter rule set for this key kind (spec 05 §6.1).</summary>
    public IReadOnlyList<RateLimitRule> Rules => Settings.IsSharedKey ? ComicVineConstants.SharedKeyRules : ComicVineConstants.PersonalKeyRules;

    /// <summary>Max time to wait for the limiter.</summary>
    public TimeSpan? MaxWait => Options.MaxRateLimitWait ?? (Settings.MaxRateLimitWaitSeconds > 0 ? TimeSpan.FromSeconds(Settings.MaxRateLimitWaitSeconds) : null);
}

/// <summary>Raw HTTP answer (body already read).</summary>
/// <param name="Status">HTTP status code.</param>
/// <param name="Body">Response body text.</param>
/// <param name="RetryAfter">Parsed Retry-After header, if any.</param>
internal sealed record CvHttpResponse(HttpStatusCode Status, string Body, TimeSpan? RetryAfter);

/// <summary>
/// Comic Vine HTTP client (spec 05 §7.4 "Port HTTP client", T14-T18, T42, SRC-24): IHttpClientFactory client, User-Agent with
/// version, api_key/format query, custom parameters with lowest priority, 4 attempts with exponential back-off (1 s, 2 s, 4 s) for
/// 5xx / timeouts / connection errors, 429/420/107 wait Retry-After (default 10 s, reported as <see cref="RateLimitWait"/>),
/// 401/100 -> ApiKey, 403 -> Blocked, 404/101 -> NotFound, non-JSON -> DataMalformed. The rate limiter runs inside every attempt.
/// The API key never appears in exception messages or logs (T16).
/// </summary>
internal sealed class CvHttpClient
{
    /// <summary>Attempts per request.</summary>
    public const int MaxAttempts = 4;

    /// <summary>Per-request timeout (spec: 60 s).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Wait after a 429/420 without Retry-After.</summary>
    public static readonly TimeSpan DefaultRateLimitWait = TimeSpan.FromSeconds(10);

    private const string RateLimitText = "Rate Limit Error: Check your current API usage limit at https://comicvine.gamespot.com/api/";

    private static readonly string UserAgent = "ComicBaeqqer/" + (typeof(CvHttpClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    private readonly IHttpClientFactory _factory;
    private readonly IRateLimiterRegistry _limiters;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public CvHttpClient(IHttpClientFactory factory, IRateLimiterRegistry limiters, TimeProvider time, ILogger logger)
    {
        _factory = factory;
        _limiters = limiters;
        _time = time;
        _logger = logger;
    }

    /// <summary>User-Agent value sent with every request.</summary>
    public static string UserAgentValue => UserAgent;

    /// <summary>Rate-limit bucket key of a request URL (spec 05 §7.5; vectors talker-ratelimit-keys.json).</summary>
    public static string RateLimitKey(string url, string apiUrl, bool shared)
    {
        if (shared)
        {
            return "cv";
        }

        var key = url.StartsWith(apiUrl, StringComparison.Ordinal) ? url[apiUrl.Length..] : url;
        foreach (var type in new[] { ComicVineConstants.VolumeTypeId, ComicVineConstants.IssueTypeId })
        {
            var marker = "/" + type + "-";
            var idx = key.IndexOf(marker, StringComparison.Ordinal);
            if (idx >= 0)
            {
                key = key[..idx];
            }
        }

        return key;
    }

    /// <summary>Builds the query string (api_key, format, request params, then custom params that do not collide); values escaped.</summary>
    public static string BuildQuery(CvCall call, IEnumerable<KeyValuePair<string, string>> parameters, bool includeKey = true, bool includeCustom = true)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (includeKey)
        {
            list.Add(new("api_key", call.ApiKey));
        }

        list.Add(new("format", "json"));
        list.AddRange(parameters);
        if (includeCustom)
        {
            var taken = new HashSet<string>(list.Select(p => p.Key), StringComparer.Ordinal);
            foreach (var custom in ParseCustomParameters(call.Settings.CustomUrlParameters))
            {
                if (taken.Add(custom.Key))
                {
                    list.Add(custom);
                }
            }
        }

        return string.Join('&', list.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
    }

    /// <summary>Python <c>dict(parse_qsl(...))</c>: blank values dropped, '+' and %xx decoded, duplicate keys last wins (spec 05 §7.2).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseCustomParameters(string? text)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var piece in text.Trim().TrimStart('?').Split(['&', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = piece.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var key = Decode(piece[..eq]);
            var value = Decode(piece[(eq + 1)..]);
            if (key.Length == 0 || value.Length == 0)
            {
                continue;
            }

            result.RemoveAll(p => p.Key == key);
            result.Add(new(key, value));
        }

        return result;

        static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
    }

    /// <summary>
    /// GETs a CV endpoint with retries/mapping and returns the parsed envelope (<c>status_code == 1</c>). The caller disposes it.
    /// </summary>
    public async Task<JsonDocument> GetAsync(CvCall call, string relative, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        // plan 10: one span and the request metrics per logical request (retries included); the URL carries no API key.
        var endpoint = EndpointName(relative);
        using var activity = ComicTelemetry.Start("comicvine " + endpoint, ActivityKind.Client);
        activity?.SetTag("comicvine.endpoint", endpoint);
        var started = Stopwatch.GetTimestamp();
        var outcome = "ok";
        try
        {
            return await GetCoreAsync(call, relative, parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (MetadataSourceException ex)
        {
            outcome = ex.Kind.ToString();
            ComicTelemetry.SetError(activity, ex);
            throw;
        }
        catch (OperationCanceledException)
        {
            outcome = "Cancelled";
            throw;
        }
        catch (Exception ex)
        {
            outcome = "Error";
            ComicTelemetry.SetError(activity, ex);
            throw;
        }
        finally
        {
            var tags = new[] { new KeyValuePair<string, object?>("endpoint", endpoint), new KeyValuePair<string, object?>("outcome", outcome) };
            ComicTelemetry.ComicVineRequests.Add(1, tags);
            ComicTelemetry.ComicVineLatency.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
            activity?.SetTag("comicvine.outcome", outcome);
        }
    }

    /// <summary>First path segment of a relative endpoint ("volume/4050-1/" -> "volume"); never contains ids or keys.</summary>
    internal static string EndpointName(string relative)
    {
        var trimmed = (relative ?? "").Trim('/');
        var slash = trimmed.IndexOf('/', StringComparison.Ordinal);
        var name = slash < 0 ? trimmed : trimmed[..slash];
        var query = name.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? name : name[..query];
    }

    private async Task<JsonDocument> GetCoreAsync(CvCall call, string relative, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        var baseUrl = SourceUrls.Join(call.ApiUrl, relative);
        var url = baseUrl + "?" + BuildQuery(call, parameters);
        var bucket = RateLimitKey(baseUrl, call.ApiUrl, call.Settings.IsSharedKey);
        MetadataSourceException? last = null;
        var rateLimitHits = 0;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await AcquireAsync(call, bucket, call.MaxWait, cancellationToken).ConfigureAwait(false);

            _logger.LogDebug("Requesting (attempt {Attempt}): {Url}", attempt, baseUrl + "?" + BuildQuery(call, parameters, includeKey: false));

            CvHttpResponse response;
            try
            {
                response = await SendAsync(url, RequestTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                last = Error(MetadataSourceErrorKind.Timeout, "The connection timed out.");
                await BackoffAsync(attempt, last, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException ex)
            {
                var refused = ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused };
                last = Error(
                    refused ? MetadataSourceErrorKind.ConnectionRefused : MetadataSourceErrorKind.Network,
                    refused ? "The connection was refused." : SourceUrls.RedactApiKey(ex.Message),
                    ex);
                await BackoffAsync(attempt, last, cancellationToken).ConfigureAwait(false);
                continue;
            }

            using var doc = TryParse(response.Body);
            var cvStatus = doc is null ? (int?)null : doc.RootElement.Int("status_code");
            var cvError = doc is null ? null : doc.RootElement.Str("error");
            var http = (int)response.Status;

            if (cvStatus == 100 || http == 401)
            {
                throw Error(MetadataSourceErrorKind.ApiKey, "Invalid or missing API key (check the key in the Comic Vine settings).");
            }

            if (http == 403)
            {
                throw Error(MetadataSourceErrorKind.Blocked, "Access was blocked (HTTP 403, e.g. user agent or IP blocked by Comic Vine).");
            }

            if (http is 429 or 420 || cvStatus == 107)
            {
                rateLimitHits++;
                last = Error(MetadataSourceErrorKind.RateLimit, RateLimitText);
                if (rateLimitHits > MaxAttempts - 1 || attempt == MaxAttempts)
                {
                    throw last;
                }

                var wait = response.RetryAfter ?? DefaultRateLimitWait;
                if (call.MaxWait is { } max && wait > max)
                {
                    throw Error(MetadataSourceErrorKind.RateLimit, $"{RateLimitText} (Comic Vine asks to wait {wait.TotalSeconds:0} s, longer than the configured maximum)");
                }

                _logger.LogInformation("Comic Vine rate limit encountered. Waiting for {Seconds:0} seconds", wait.TotalSeconds);
                if (!call.Settings.DisableRateLimiting && _limiters.GetLimiter(ComicVineConstants.SourceId, SourceUrls.KeyFingerprint(call.ApiKey), call.Rules) is SlidingWindowRateLimiter shared)
                {
                    shared.BlockFor(bucket, wait); // every session sharing this key waits, not only this one
                }

                call.Options.RateLimitProgress?.Report(new RateLimitWait(wait, wait, ComicVineConstants.SourceId));
                ComicTelemetry.RecordRateLimitWait(wait);
                Activity.Current?.AddEvent(new ActivityEvent("ratelimit.retry_after"));
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (http is 500 or 502 or 503 or 504)
            {
                last = Error(MetadataSourceErrorKind.RetriesExceeded, $"Number of retries exceeded (last answer: HTTP {http}).");
                await BackoffAsync(attempt, last, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (cvStatus == 101)
            {
                throw Error(MetadataSourceErrorKind.NotFound, "Object not found (101).");
            }

            if (http != 200)
            {
                if (http == 404)
                {
                    throw Error(MetadataSourceErrorKind.Network, "HTTP 404: the API URL does not seem to be a Comic Vine API.");
                }

                throw Error(MetadataSourceErrorKind.General, $"HTTP {http}" + (cvStatus is { } s && s != 1 ? $", {s}: {SourceUrls.RedactApiKey(cvError ?? "")}" : ""));
            }

            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Error(MetadataSourceErrorKind.DataMalformed, "Comic Vine did not provide JSON.");
            }

            if (cvStatus is null)
            {
                throw Error(MetadataSourceErrorKind.DataUnexpected, "Unexpected answer: no status_code in the response.");
            }

            if (cvStatus != 1)
            {
                _logger.LogDebug("Comic Vine query failed with error #{Status}: [{Error}]", cvStatus, cvError);
                throw Error(MetadataSourceErrorKind.General, $"{cvStatus}: {SourceUrls.RedactApiKey(cvError ?? "")}");
            }

            // Hand the document to the caller: re-parse is cheap compared with a request, but we can simply clone via re-parse.
            return JsonDocument.Parse(response.Body);
        }

        throw last ?? Error(MetadataSourceErrorKind.RetriesExceeded, "Unknown error occurred");
    }

    /// <summary>Waits for the shared per-key limiter (no-op when rate limiting is disabled); max wait exceeded -> RateLimit exception.</summary>
    public async Task AcquireAsync(CvCall call, string bucket, TimeSpan? maxWait, CancellationToken cancellationToken)
    {
        if (call.Settings.DisableRateLimiting)
        {
            return;
        }

        var limiter = _limiters.GetLimiter(ComicVineConstants.SourceId, SourceUrls.KeyFingerprint(call.ApiKey), call.Rules);
        var started = Stopwatch.GetTimestamp();
        using var activity = Activity.Current is null ? null : ComicTelemetry.Start("comicvine ratelimit wait");
        try
        {
            await limiter.AcquireAsync(bucket, new RateLimitAcquireOptions
            {
                SourceId = ComicVineConstants.SourceId,
                Progress = call.Options.RateLimitProgress,
                MaxWait = maxWait,
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            var waited = Stopwatch.GetElapsedTime(started);
            ComicTelemetry.RecordRateLimitWait(waited);
            activity?.SetTag("ratelimit.wait_seconds", waited.TotalSeconds);
        }
    }

    /// <summary>
    /// One request without retries (API key test). Throws <see cref="HttpRequestException"/> / <see cref="TimeoutException"/> /
    /// <see cref="OperationCanceledException"/> (caller token).
    /// </summary>
    public async Task<CvHttpResponse> SendAsync(string url, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var client = _factory.CreateClient(ComicVineConstants.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (client.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            request.Headers.UserAgent.ParseAdd(UserAgent);
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return new CvHttpResponse(response.StatusCode, body, ParseRetryAfter(response.Headers.RetryAfter));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The request timed out.");
        }
    }

    /// <summary>Parses a body as JSON; null if it is not JSON.</summary>
    public static JsonDocument? TryParse(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (header.Date is { } date)
        {
            var wait = date - _time.GetUtcNow();
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private async Task BackoffAsync(int attempt, MetadataSourceException error, CancellationToken cancellationToken)
    {
        if (attempt >= MaxAttempts)
        {
            throw error;
        }

        var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
        _logger.LogWarning("Comic Vine request failed ({Reason}); retry {Attempt}/{Max} in {Seconds:0} s", SourceUrls.RedactApiKey(error.Description), attempt, MaxAttempts - 1, delay.TotalSeconds);
        await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
    }

    private static MetadataSourceException Error(MetadataSourceErrorKind kind, string description, Exception? inner = null) =>
        new(ComicVineConstants.Name, kind, SourceUrls.RedactApiKey(description), inner);
}
