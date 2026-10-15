using System.Globalization;
using System.Text.Json;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>
/// Default <see cref="IQuickTagService"/> (module tagging-identify, docs/spec/06-identification.md §6). Stateless apart from the
/// bad-id table in the cache database (short-lived connections, QT-12); per-file state lives in a private run object.
/// </summary>
public sealed class QuickTagService : IQuickTagService
{
    /// <summary>HttpClient name.</summary>
    public const string HttpClientName = "quicktag";

    private const string FailedPrefix = "QuickTagFailed: ";
    private readonly QuickTagBadIds _badIds;
    private readonly ILogger? _logger;

    /// <summary>Creates the service.</summary>
    public QuickTagService(IHttpClientFactory httpClientFactory, IMetadataSourceRegistry sources, IImageHasher hasher, IAppPaths paths, ILogger<QuickTagService>? logger = null)
    {
        HttpClientFactory = httpClientFactory;
        Sources = sources;
        Hasher = hasher;
        Paths = paths;
        _logger = logger;
        _badIds = new QuickTagBadIds(() => paths.CacheDatabase, logger: logger);
    }

    /// <summary>HTTP client factory.</summary>
    public IHttpClientFactory HttpClientFactory { get; }

    /// <summary>Metadata sources.</summary>
    public IMetadataSourceRegistry Sources { get; }

    /// <summary>Hasher.</summary>
    public IImageHasher Hasher { get; }

    /// <summary>Paths (bad-id table lives in the cache DB).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Removes all stored bad ids (QT-5: clearing must be possible).</summary>
    public void ClearBadIds() => _badIds.Clear();

    /// <inheritdoc />
    public async Task<QuickTagOutcome> IdentifyAsync(IComicArchive archive, GenericMetadata searchTerms, QuickTagSettings settings, string sourceId, bool allowSelection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(searchTerms);
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Sources.Find(sourceId) ?? throw new InvalidOperationException($"Metadata source '{sourceId}' is not available");
            var domain = new Uri(source.Website).Host;
            var run = new Run(this, source, domain, searchTerms.Clone(), settings, allowSelection);
            return await run.ExecuteAsync(archive, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // KI-REQ-03: every problem becomes a Failed outcome; the caller continues with the classic identifier.
            _logger?.LogWarning(ex, "Quick-tag failed for {Path}", archive.Path);
            return new QuickTagOutcome { Status = QuickTagStatus.Failed, Message = FailedPrefix + ex.Message };
        }
    }

    /// <summary>Builds the request URI (spec 06 §6.3): relative join (QT-9), fixed parameter order, empty value for unselected kinds, "True"/"False".</summary>
    internal static Uri BuildRequestUri(string baseUrl, int max, IReadOnlyCollection<HashKind> kinds, ImageHashes hashes, bool exactOnly)
    {
        var text = string.IsNullOrWhiteSpace(baseUrl) ? throw new ArgumentException("Hash server URL is empty.", nameof(baseUrl)) : baseUrl.Trim();
        var baseUri = new Uri(text.EndsWith('/') ? text : text + "/", UriKind.Absolute);
        string Hex(HashKind kind) => kinds.Contains(kind) ? hashes.Get(kind).ToString("x", CultureInfo.InvariantCulture) : "";
        var query = string.Create(CultureInfo.InvariantCulture, $"max={max}&ahash={Hex(HashKind.AHash)}&dhash={Hex(HashKind.DHash)}&phash={Hex(HashKind.PHash)}&exactOnly={(exactOnly ? "True" : "False")}");
        return new UriBuilder(new Uri(baseUri, "match_cover_hash")) { Query = query }.Uri;
    }

    /// <summary>Parses the <c>results</c> array of a 200 response (missing key or invalid JSON throws).</summary>
    internal static List<HashHit> ParseResults(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var hits = new List<HashHit>();
        foreach (var item in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            var kindText = item.GetProperty("Hash").GetProperty("Kind").GetString();
            HashKind? kind = kindText switch { "phash" => HashKind.PHash, "dhash" => HashKind.DHash, "ahash" => HashKind.AHash, _ => null };
            if (kind is null)
            {
                continue; // unknown kind: ignore the hit
            }

            var equivalents = new List<HashId>();
            if (item.TryGetProperty("EquivalentIDs", out var eq) && eq.ValueKind == JsonValueKind.Array)
            {
                equivalents.AddRange(eq.EnumerateArray().Select(ReadId));
            }

            hits.Add(new HashHit(item.GetProperty("Hash").GetProperty("Hash").GetUInt64(), kind.Value, ReadId(item.GetProperty("ID")), item.GetProperty("Distance").GetInt32(), equivalents));
        }

        return hits;
    }

    private static HashId ReadId(JsonElement e) => new(e.GetProperty("Domain").GetString() ?? "", e.GetProperty("ID").ValueKind == JsonValueKind.Number ? e.GetProperty("ID").GetRawText() : e.GetProperty("ID").GetString() ?? "");

    /// <summary>State and flow of one quick-tag run (one file).</summary>
    private sealed class Run
    {
        private readonly QuickTagService _owner;
        private readonly IMetadataSource _source;
        private readonly string _domain;
        private readonly GenericMetadata _tags;
        private readonly QuickTagSettings _settings;
        private readonly bool _interactive;
        private readonly int _limit;
        private readonly Dictionary<string, GenericMetadata?> _fetched = new(StringComparer.Ordinal);
        private HashSet<HashId> _bad = [];
        private CancellationToken _ct;

        public Run(QuickTagService owner, IMetadataSource source, string domain, GenericMetadata tags, QuickTagSettings settings, bool interactive)
        {
            _owner = owner;
            _source = source;
            _domain = domain;
            _tags = tags;
            _settings = settings;
            _interactive = interactive;
            _limit = settings.AggressiveFiltering ? 15 : 30;
        }

        public async Task<QuickTagOutcome> ExecuteAsync(IComicArchive archive, CancellationToken ct)
        {
            _ct = ct;
            if (!archive.SeemsToBeAComicArchive())
            {
                return Failed($"{archive.Path} is not an archive");
            }

            // 1. Cover and hashes.
            var coverIndex = _tags.GetCoverPageIndexList()[0];
            var page = await archive.ReadPageAsync(coverIndex, ct).ConfigureAwait(false);
            if (page.Data is null)
            {
                return Failed($"cover page {coverIndex} of {archive.Path} could not be read: {page.Error}");
            }

            var hashes = _owner.Hasher.ComputeHashes(page.Data);
            if (hashes is null)
            {
                return Failed($"cover of {archive.Path} could not be decoded");
            }

            // 2. Server request.
            IReadOnlyCollection<HashKind> kinds = _settings.Hash.Count == 0 ? [HashKind.PHash, HashKind.DHash, HashKind.AHash] : [.. _settings.Hash];
            var uri = BuildRequestUri(_settings.Url, _settings.Max, kinds, hashes, _settings.ExactOnly);
            var hits = await SearchHashesAsync(uri, ct).ConfigureAwait(false);
            if (hits.Count == 0)
            {
                return new QuickTagOutcome { Status = QuickTagStatus.NoMatch, Message = "No results found for QuickTag" };
            }

            // 3. Group by the server's primary id, aggregate, sort.
            var ids = hits
                .Select((h, i) => (Hit: h, Index: i))
                .OrderBy(x => x.Hit.Id)
                .ThenBy(x => (int)x.Hit.Kind)
                .ThenBy(x => x.Index)
                .GroupBy(x => x.Hit.Id)
                .Select(g => new Hashes(g.Select(x => x.Hit), _domain, g.Key));
            var all = QuickTagMath.Sort(ids);
            _bad = _owner._badIds.Load();

            var (aggressive, display) = QuickTagMath.MatchResults(all, _settings.AggressiveFiltering, _limit);
            return await DisplayResultsAsync(aggressive, display).ConfigureAwait(false);
        }

        private static QuickTagOutcome Failed(string reason) => new() { Status = QuickTagStatus.Failed, Message = FailedPrefix + reason };

        private async Task<List<HashHit>> SearchHashesAsync(Uri uri, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var seconds = Math.Max(1, _settings.TimeoutSeconds);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            try
            {
                var client = _owner.HttpClientFactory.CreateClient(HttpClientName);
                using var response = await client.GetAsync(uri, timeout.Token).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode != 200)
                {
                    var text = ServerMessage(body);
                    if (text == "No hashes found")
                    {
                        return [];
                    }

                    _owner._logger?.LogError("Quick-tag message from server: {Message}", text);
                    throw new InvalidOperationException($"Failed to retrieve results from the server: {text}");
                }

                return ParseResults(body);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The hash server did not answer within {seconds} s");
            }
        }

        private static string ServerMessage(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.GetProperty("msg").GetString() ?? body;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return body;
            }
        }

        // Python display_results (spec 06 §6.10) with QT-6/QT-7 fixed.
        private async Task<QuickTagOutcome> DisplayResultsAsync(List<Hashes> results, List<Hashes> display)
        {
            if (results.Count == 0)
            {
                return new QuickTagOutcome { Status = QuickTagStatus.NoMatch, Message = "No usable results" };
            }

            var noTags = string.IsNullOrEmpty(_tags.Series) && string.IsNullOrEmpty(_tags.Issue);
            if (noTags && !_interactive && _settings.AggressiveFiltering && results.Count == 1 && (results[0].Distance < 4 || results[0].Score >= 95)
                && results[0].Id.Domain == _domain && !_bad.Contains(results[0].Id))
            {
                return Matched(results[0], "Found a single match < 4. Assuming it's correct");
            }

            (Hashes Hashes, GenericMetadata Metadata)? matched = null;
            string? how = null;
            if (results.Count == 1)
            {
                (matched, how) = await CheckMatchesAsync(results).ConfigureAwait(false);
            }

            if (matched is null)
            {
                (matched, how) = await CheckMatchesAsync(display).ConfigureAwait(false);
            }

            if (matched is { } m)
            {
                return Matched(m.Hashes, how);
            }

            if (!_interactive)
            {
                return new QuickTagOutcome { Status = QuickTagStatus.NoMatch, Message = "Quick-tag found no confident match" };
            }

            var aggressiveIds = results.Select(r => r.Id).ToHashSet();
            var limited = QuickTagMath.Limit(display.Where(r => !_bad.Contains(r.Id)), _limit).SelectMany(g => g);
            var byId = new Dictionary<HashId, Hashes>();
            foreach (var h in limited)
            {
                byId[h.Id] = h;
            }

            var mds = await GetMdsAsync(byId.Keys).ConfigureAwait(false);
            var items = mds
                .Select(md => byId.TryGetValue(new HashId(_domain, md.IssueId ?? ""), out var h) ? (Hashes: h, Metadata: md) : default)
                .Where(x => x.Hashes is not null)
                .OrderBy(x => x.Hashes, Hashes.KeyComparer)
                .Select(x => new QuickTagCandidate(x.Hashes.Id.Domain, x.Hashes.Id.Id, x.Hashes.Distances, x.Hashes.Distance, x.Hashes.Score, x.Hashes.Exact, aggressiveIds.Contains(x.Hashes.Id), x.Metadata))
                .ToList();
            return items.Count == 0
                ? new QuickTagOutcome { Status = QuickTagStatus.NoMatch, Message = "Quick-tag found no usable candidates" }
                : new QuickTagOutcome { Status = QuickTagStatus.NeedsSelection, Candidates = items, Message = $"Quick-tag found {items.Count} candidates" };
        }

        private static QuickTagOutcome Matched(Hashes h, string? message) => new() { Status = QuickTagStatus.Matched, MatchedIssueId = h.Id.Id, Message = message };

        // Python check_matches (spec 06 §6.9): QT-14 lookups with TryGetValue.
        private async Task<((Hashes Hashes, GenericMetadata Metadata)?, string?)> CheckMatchesAsync(IEnumerable<Hashes> results)
        {
            if (string.IsNullOrEmpty(_tags.Series) && string.IsNullOrEmpty(_tags.Issue))
            {
                return (null, null);
            }

            var limited = QuickTagMath.Limit(results.Where(r => !_bad.Contains(r.Id)), _limit);
            var ids = new Dictionary<HashId, Hashes>();
            foreach (var h in limited.SelectMany(g => g))
            {
                ids[h.Id] = h; // last Hashes per id wins
            }

            var mds = await GetMdsAsync(ids.Keys).ConfigureAwait(false);
            var pairs = new List<(Hashes, GenericMetadata)>();
            foreach (var md in mds)
            {
                if (ids.TryGetValue(new HashId(_domain, md.IssueId ?? ""), out var h))
                {
                    pairs.Add((h, md));
                }
                else
                {
                    _owner._logger?.LogDebug("Quick-tag: the source returned unrequested issue id {Id}; skipped", md.IssueId);
                }
            }

            var (confident, probable) = QuickTagMath.MatchNames(_tags.Series, _tags.Issue, pairs);
            if (confident.Count == 1)
            {
                var (h, md) = confident[0];
                return ((h, md), $"Found confident ({h.DistanceText}) match with series name {QuickTagMath.PyRepr(md.Series ?? "")}");
            }

            if (probable.Count == 1)
            {
                var (h, md) = probable[0];
                return ((h, md), $"Found probable ({h.DistanceText}) match with series name {QuickTagMath.PyRepr(md.Series ?? "")}");
            }

            return (null, null);
        }

        // Python get_mds (spec 06 §6.9): only ids of the source domain; ids the source does not return become bad ids (QT-5, TTL).
        private async Task<List<GenericMetadata>> GetMdsAsync(IEnumerable<HashId> ids)
        {
            var wanted = ids.Where(i => i.Domain == _domain).Select(i => i.Id).Distinct(StringComparer.Ordinal).ToList();
            var missing = wanted.Where(i => !_fetched.ContainsKey(i)).ToList();
            var extra = new List<GenericMetadata>(); // returned under an id that was not requested (QT-14): callers skip them via TryGetValue
            if (missing.Count > 0)
            {
                var options = MetadataRequestOptions.Default;
                List<GenericMetadata> fetched;
                if (missing.Count > 1)
                {
                    fetched = [.. await _source.FetchIssuesAsync(missing, options, _ct).ConfigureAwait(false)];
                }
                else
                {
                    var one = await _source.FetchIssueAsync(missing[0], options, _ct).ConfigureAwait(false);
                    fetched = one is null ? [] : [one];
                }

                foreach (var md in fetched)
                {
                    if (!string.IsNullOrEmpty(md.IssueId) && missing.Contains(md.IssueId))
                    {
                        _fetched[md.IssueId] = md;
                    }
                    else
                    {
                        extra.Add(md);
                    }
                }

                var absent = missing.Where(i => !_fetched.ContainsKey(i)).ToList();
                foreach (var id in absent)
                {
                    _fetched[id] = null;
                }

                // A completely empty bulk answer looks like a transient failure: do not blacklist everything.
                if (absent.Count > 0 && !(missing.Count > 1 && fetched.Count == 0))
                {
                    var bad = absent.Select(i => new HashId(_domain, i)).ToList();
                    _bad.UnionWith(bad);
                    _owner._badIds.Add(bad);
                }
            }

            // Metadata by the ids the source reported (they may differ in form from the requested ids, QT-14).
            var result = new List<GenericMetadata>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in wanted)
            {
                if (_fetched.TryGetValue(id, out var md) && md is not null && seen.Add(md.IssueId ?? id))
                {
                    result.Add(md);
                }
            }

            result.AddRange(extra);

            return result;
        }
    }
}
