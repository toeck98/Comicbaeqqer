using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// <see cref="IUpdateService"/> on top of the GitHub Releases API (plan 16 section 16.2): <c>GET /repos/{owner}/{repo}/releases</c> with a User-Agent,
/// no drafts, pre-releases only on request, answer buffered in memory for 6 hours, friendly messages instead of exceptions when GitHub is not
/// reachable or the rate limit is exhausted. After a failed query the next buffered call does not ask again for 5 minutes (no hammering).
/// </summary>
public sealed class UpdateService : IUpdateService
{
    /// <summary>Name of the <see cref="HttpClient"/> registered for the update check.</summary>
    public const string HttpClientName = "ComicBaeqqer.Updates";

    /// <summary>How long a list of releases is reused.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromHours(6);

    /// <summary>How long after a failed query buffered calls stay quiet.</summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(5);

    private const string ApiBase = "https://api.github.com/";
    private const int PageSize = 30;
    private const int MaxManifests = 10;
    private const long MaxManifestBytes = 256 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly IHttpClientFactory _http;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateService> _logger;
    private readonly InstalledVersionInfo _installed;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ReleaseCache? _cache;
    private QueryFailure? _failure;

    /// <summary>
    /// Creates the service. The installed version is read from this assembly (the build passes <c>-p:Version</c> to all projects) and the host
    /// environment; <paramref name="installed"/> replaces it (tests).
    /// </summary>
    public UpdateService(IHttpClientFactory http, ISettingsStore settings, TimeProvider time, ILogger<UpdateService> logger, IHostEnvironment? environment = null, InstalledVersionInfo? installed = null)
    {
        _http = http;
        _settings = settings;
        _time = time;
        _logger = logger;
        _installed = installed ?? ReadInstalled(typeof(UpdateService).Assembly, environment?.IsDevelopment() == true, Environment.GetEnvironmentVariable);
    }

    /// <inheritdoc />
    public event EventHandler<UpdateCheckResult>? Checked;

    /// <inheritdoc />
    public InstalledVersionInfo GetInstalled() => _installed;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(bool forceRefresh, CancellationToken ct)
    {
        var data = await LoadAsync(forceRefresh, ct).ConfigureAwait(false);
        return Eligible(data.Releases);
    }

    /// <inheritdoc />
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct) =>
        _settings.Current.General.CheckForNewVersion ? await EvaluateAsync(force: false, ct).ConfigureAwait(false) : UpdateCheckResult.Disabled;

    /// <inheritdoc />
    public Task<UpdateCheckResult> CheckNowAsync(CancellationToken ct) => EvaluateAsync(force: true, ct);

    /// <summary>
    /// Reads the installed version from the assembly: <c>AssemblyInformationalVersion</c> without the "+commit" build metadata, optional
    /// <c>AssemblyMetadata("BuildDate", ...)</c>. Hosting: <c>DOTNET_RUNNING_IN_CONTAINER=true</c> = Docker, Development environment = Development.
    /// </summary>
    internal static InstalledVersionInfo ReadInstalled(Assembly assembly, bool isDevelopment, Func<string, string?> getEnvironmentVariable)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
        var version = StripBuildMetadata(informational);

        DateTimeOffset? buildDate = null;
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => string.Equals(a.Key, "BuildDate", StringComparison.OrdinalIgnoreCase));
        if (metadata?.Value is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            buildDate = parsed;
        }

        var hosting = string.Equals(getEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase)
            ? HostingKind.Docker
            : isDevelopment ? HostingKind.Development : HostingKind.Native;
        return new InstalledVersionInfo(version, buildDate, AppSettings.CurrentSchemaVersion, AppDatabaseSchema.CurrentVersion, hosting);
    }

    /// <summary>"0.2.0+abc123" (the SDK appends the commit) becomes "0.2.0".</summary>
    internal static string StripBuildMetadata(string version)
    {
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return (plus >= 0 ? version[..plus] : version).Trim();
    }

    private async Task<UpdateCheckResult> EvaluateAsync(bool force, CancellationToken ct)
    {
        var data = await LoadAsync(force, ct).ConfigureAwait(false);
        var releases = Eligible(data.Releases);
        var latest = releases.Count > 0 ? releases[0] : null;
        var hasUpdate = latest?.Semantic is { } newest && _installed.Semantic is { } current && newest > current;
        var skipped = hasUpdate && latest is not null && SemanticVersion.SameVersion(_settings.Current.Ui.DontNotifyAboutThisVersion, latest.Version);
        var result = new UpdateCheckResult(hasUpdate, latest, skipped, data.FetchedAt, data.Error);
        if (data.Queried)
        {
            RaiseChecked(result);
        }

        return result;
    }

    private IReadOnlyList<ReleaseInfo> Eligible(IReadOnlyList<ReleaseInfo> releases)
    {
        var includePrereleases = _settings.Current.General.IncludePrereleases;
        return includePrereleases ? releases : [.. releases.Where(r => !r.IsPrerelease && r.Semantic is { IsPreRelease: false })];
    }

    private void RaiseChecked(UpdateCheckResult result)
    {
        try
        {
            Checked?.Invoke(this, result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "A handler of the update check result failed");
        }
    }

    private async Task<LoadResult> LoadAsync(bool force, CancellationToken ct)
    {
        var repository = _settings.Current.General.UpdateRepository?.Trim() ?? "";
        if (!SettingsRules.IsValidRepository(repository))
        {
            return new LoadResult([], null, "Das Repository für die Update-Prüfung ist ungültig. Erwartet wird die Form „Eigentümer/Name“.", Queried: false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            var cache = _cache is { } c && string.Equals(c.Repository, repository, StringComparison.OrdinalIgnoreCase) ? c : null;
            if (!force)
            {
                if (cache is not null && now - cache.FetchedAt < CacheDuration)
                {
                    return new LoadResult(cache.Releases, cache.FetchedAt, null, Queried: false);
                }

                if (_failure is { } failure && string.Equals(failure.Repository, repository, StringComparison.OrdinalIgnoreCase) && now - failure.At < FailureBackoff)
                {
                    return new LoadResult(cache?.Releases ?? [], cache?.FetchedAt, failure.Message, Queried: false);
                }
            }

            try
            {
                var releases = await QueryAsync(repository, ct).ConfigureAwait(false);
                _cache = new ReleaseCache(repository, releases, now);
                _failure = null;
                return new LoadResult(releases, now, null, Queried: true);
            }
            catch (UpdateQueryException ex)
            {
                _logger.LogInformation("The update check failed: {Message} ({Detail})", ex.Message, ex.Detail);
                _failure = new QueryFailure(repository, now, ex.Message);
                return new LoadResult(cache?.Releases ?? [], cache?.FetchedAt, ex.Message, Queried: true);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<ReleaseInfo>> QueryAsync(string repository, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var client = _http.CreateClient(HttpClientName);
            using var request = NewRequest(ApiBase + "repos/" + repository + "/releases?per_page=" + PageSize.ToString(CultureInfo.InvariantCulture), json: true);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(response, repository);
            }

            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            IReadOnlyList<ReleaseInfo> releases;
            try
            {
                releases = GitHubReleaseParser.ParseReleases(body);
            }
            catch (JsonException ex)
            {
                throw new UpdateQueryException("Die Antwort von GitHub konnte nicht gelesen werden.", ex.Message);
            }

            return await AttachManifestsAsync(client, releases, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateQueryException("GitHub ist nicht erreichbar. Bitte die Internetverbindung des Servers prüfen.", ex.Message);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UpdateQueryException("GitHub hat nicht rechtzeitig geantwortet.", ex.Message);
        }
    }

    private async Task<IReadOnlyList<ReleaseInfo>> AttachManifestsAsync(HttpClient client, IReadOnlyList<ReleaseInfo> releases, CancellationToken ct)
    {
        var result = new List<ReleaseInfo>(releases.Count);
        var fetched = 0;
        foreach (var release in releases)
        {
            var asset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, GitHubReleaseParser.ManifestAssetName, StringComparison.OrdinalIgnoreCase));
            if (asset is null || fetched >= MaxManifests)
            {
                result.Add(release);
                continue;
            }

            fetched++;
            result.Add(release with { Manifest = await TryReadManifestAsync(client, asset, ct).ConfigureAwait(false) });
        }

        return result;
    }

    private async Task<ReleaseManifest?> TryReadManifestAsync(HttpClient client, ReleaseAsset asset, CancellationToken ct)
    {
        try
        {
            using var request = NewRequest(asset.DownloadUrl, json: false);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxManifestBytes)
            {
                return null;
            }

            return GitHubReleaseParser.ParseManifest(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogDebug(ex, "The release manifest {Asset} could not be read", asset.Name);
            return null; // the release is still listed, just without the schema information
        }
    }

    private HttpRequestMessage NewRequest(string url, bool json)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ComicBaeqqer/" + (SemanticVersion.TryParse(_installed.Version)?.ToString() ?? "0.0.0"));
        if (json)
        {
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        }

        return request;
    }

    private static UpdateQueryException Failure(HttpResponseMessage response, string repository)
    {
        var status = (int)response.StatusCode;
        var detail = $"HTTP {status}";
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateQueryException($"Das Repository „{repository}“ wurde auf GitHub nicht gefunden (oder es ist nicht öffentlich).", detail);
        }

        var exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.FirstOrDefault() == "0";
        if (response.StatusCode == HttpStatusCode.TooManyRequests || (response.StatusCode == HttpStatusCode.Forbidden && exhausted))
        {
            return new UpdateQueryException("Das Anfragelimit von GitHub ist erreicht. Bitte später noch einmal versuchen.", detail);
        }

        return new UpdateQueryException($"GitHub hat die Anfrage nicht beantwortet (Status {status}). Bitte später noch einmal versuchen.", detail);
    }

    private sealed record ReleaseCache(string Repository, IReadOnlyList<ReleaseInfo> Releases, DateTimeOffset FetchedAt);

    private sealed record QueryFailure(string Repository, DateTimeOffset At, string Message);

    private sealed record LoadResult(IReadOnlyList<ReleaseInfo> Releases, DateTimeOffset? FetchedAt, string? Error, bool Queried);

    private sealed class UpdateQueryException(string message, string detail) : Exception(message)
    {
        public string Detail { get; } = detail;
    }
}
