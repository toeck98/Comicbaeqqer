using Comicbaecker.Core.Metadata;
using Comicbaecker.Online.Models;

namespace Comicbaecker.Online.Sources;

/// <summary>
/// An online metadata source (Python <c>ComicTalker</c>, docs/spec/05-talkers-cache-images.md §3.3 "Port interface").
/// Async and cancellable everywhere; caching per spec 05 §5 + KI-REQ-05; throttled by the shared per-key rate limiter
/// (KI-REQ-06); errors as <see cref="MetadataSourceException"/> (never "no result" for network problems, SRC-27).
/// Returned metadata is NEW per call (callers may mutate). Descriptions are RAW source HTML (the consumer converts with
/// HtmlDescriptionCleaner exactly once). Thread-safe singleton; settings are read per call from IOnlineSettingsProvider.
/// </summary>
public interface IMetadataSource
{
    /// <summary>Unique id, also the cache "source" column and settings key, e.g. "comicvine".</summary>
    string Id { get; }

    /// <summary>Display name, e.g. "Comic Vine".</summary>
    string Name { get; }

    /// <summary>Website URL.</summary>
    string Website { get; }

    /// <summary>Logo URL (UI uses a static asset instead, #843).</summary>
    string LogoUrl { get; }

    /// <summary>Attribution HTML ("Metadata provided by ...") – must be shown wherever source data is used.</summary>
    string AttributionHtml { get; }

    /// <summary>About HTML for the settings page.</summary>
    string AboutHtml { get; }

    /// <summary>True if the source is usable with the current settings (e.g. API key configured).</summary>
    bool IsConfigured { get; }

    /// <summary>Tests credentials WITHOUT storing them (Python check_status, spec 05 §7.3 Port; uses the limiter; 10 s timeout).</summary>
    Task<SourceStatus> TestApiKeyAsync(SourceCredentials candidate, CancellationToken cancellationToken);

    /// <summary>
    /// Searches series (spec 05 §7.7): sanitised query (literal = raw), relevance order preserved (rank), max 5 pages/500
    /// results, stop when a page has no title match or is empty (T5), ids de-duplicated (T6), cached with key "L:"/"S:" + name (T13).
    /// </summary>
    Task<IReadOnlyList<ComicSeries>> SearchSeriesAsync(SeriesSearchRequest request, IProgress<SearchProgress>? progress, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>Series details (spec 05 §7.9); null if the id does not exist. Ids validated (^\d+$ for CV, T27).</summary>
    Task<ComicSeries?> FetchSeriesAsync(string seriesId, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>All issues of a series in source order (spec 05 §7.10; list data, usually without credits).</summary>
    Task<IReadOnlyList<GenericMetadata>> FetchIssuesInSeriesAsync(string seriesId, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>Full issue details incl. credits (spec 05 §7.8 by id); null if not found.</summary>
    Task<GenericMetadata?> FetchIssueAsync(string issueId, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>Full issue details by series + issue number (normalised IssueString compare; "" = "1"); null if not found (spec 05 §7.8).</summary>
    Task<GenericMetadata?> FetchIssueBySeriesAndNumberAsync(string seriesId, string issueNumber, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Candidate issues for identification (spec 05 §7.11): one per series whose issue number matches (normalised compare)
    /// and whose cover year is within [year - tolerance, year + tolerance + 1] when <paramref name="year"/> is set; the SAME
    /// predicate for cached and online data (T3, SRC-23). Numbers containing filter separators are matched locally (T28).
    /// </summary>
    Task<IReadOnlyList<GenericMetadata>> FetchIssuesBySeriesAndNumberAsync(IReadOnlyList<string> seriesIds, string issueNumber, int? year, int yearTolerance, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>Bulk issue fetch by ids (spec 05 §7.12, fixes T4/SRC-22); missing ids are simply absent from the result.</summary>
    Task<IReadOnlyList<GenericMetadata>> FetchIssuesAsync(IReadOnlyList<string> issueIds, MetadataRequestOptions options, CancellationToken cancellationToken);

    /// <summary>Parses a pasted source URL/id (site or API URL, e.g. ".../4000-140529/"; CV uses Core ComicVineIdParser) into an issue/series reference (#233, plan 05); null if not recognised.</summary>
    SourceUrlReference? ParseUrl(string url);

    /// <summary>Finds a previously stored issue id in metadata: "[Issue ID n]" / "[CVDB n]" in Notes or a source Web link (#233, #612); null if none.</summary>
    string? FindIssueId(GenericMetadata metadata);

    /// <summary>
    /// Finds a previously stored series (CV volume) id in metadata (Notes / Web link; plan 05 "Volume aus vorhandenen Tags");
    /// null if none can be derived without network access.
    /// </summary>
    string? FindSeriesId(GenericMetadata metadata);
}

/// <summary>All registered metadata sources (spec 05 §2 Port).</summary>
public interface IMetadataSourceRegistry
{
    /// <summary>Sources in registration order.</summary>
    IReadOnlyList<IMetadataSource> All { get; }

    /// <summary>Gets a source by id (ordinal); null if unknown (UI shows "Metadata source '{id}' is not available", GM-15).</summary>
    IMetadataSource? Find(string id);
}

/// <summary>Default <see cref="IMetadataSourceRegistry"/> over the DI-registered sources (complete; duplicates: last wins + warning).</summary>
public sealed class MetadataSourceRegistry : IMetadataSourceRegistry
{
    private readonly Dictionary<string, IMetadataSource> _byId = new(StringComparer.Ordinal);

    /// <summary>Creates the registry.</summary>
    public MetadataSourceRegistry(IEnumerable<IMetadataSource> sources)
    {
        foreach (var source in sources)
        {
            _byId[source.Id] = source;
        }

        All = [.. _byId.Values];
    }

    /// <inheritdoc />
    public IReadOnlyList<IMetadataSource> All { get; }

    /// <inheritdoc />
    public IMetadataSource? Find(string id) => _byId.GetValueOrDefault(id);
}
