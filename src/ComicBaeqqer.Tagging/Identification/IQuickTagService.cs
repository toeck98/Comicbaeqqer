using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>Outcome kind of a quick-tag attempt (spec 06 §6.10 Port).</summary>
public enum QuickTagStatus
{
    /// <summary>A confident/probable/exact match was found (<see cref="QuickTagOutcome.MatchedIssueId"/>).</summary>
    Matched,

    /// <summary>Candidates exist but the user must choose (review dialog).</summary>
    NeedsSelection,

    /// <summary>No usable result.</summary>
    NoMatch,

    /// <summary>Quick-tag failed (server down, HTTP/JSON error, corrupt cover...). The classic identifier continues; the reason is recorded.</summary>
    Failed,
}

/// <summary>One quick-tag candidate (Python <c>Hashes</c> + basic metadata, spec 06 §6.4).</summary>
/// <param name="Domain">ID domain (e.g. "comicvine.gamespot.com").</param>
/// <param name="Id">Issue id in that domain.</param>
/// <param name="Distances">Distance per hash kind in hash order (display "phash=0, dhash=1").</param>
/// <param name="Distance">Floor of the mean distance.</param>
/// <param name="Score">Score 0..100 (fixed formula, QT-1/QT-2).</param>
/// <param name="Exact">score ≥ 95 and more than one hash.</param>
/// <param name="SurvivedAggressiveFilter">Marked "*" in the original list.</param>
/// <param name="Metadata">Basic metadata of the issue (may be null if not fetched).</param>
public sealed record QuickTagCandidate(string Domain, string Id, IReadOnlyList<(HashKind Kind, int Distance)> Distances, int Distance, int Score, bool Exact, bool SurvivedAggressiveFilter, GenericMetadata? Metadata);

/// <summary>Result of <see cref="IQuickTagService.IdentifyAsync"/>.</summary>
public sealed record QuickTagOutcome
{
    /// <summary>Status.</summary>
    public required QuickTagStatus Status { get; init; }

    /// <summary>Matched issue id (source domain) when <see cref="QuickTagStatus.Matched"/>.</summary>
    public string? MatchedIssueId { get; init; }

    /// <summary>Ranked candidates.</summary>
    public IReadOnlyList<QuickTagCandidate> Candidates { get; init; } = [];

    /// <summary>Message (e.g. "QuickTagFailed: &lt;reason&gt;").</summary>
    public string? Message { get; init; }
}

/// <summary>
/// Hash-server quick-tag (Python <c>quick_tag.py</c>, docs/spec/06-identification.md §6): hashes the cover, queries
/// <c>{url}/match_cover_hash</c> (named HttpClient "quicktag", explicit timeout, QT-9), groups/scores/filters results with the
/// FIXED behaviour (QT-1..QT-8, QT-12..QT-14; vectors identify-quicktag-*.json <c>*Fixed</c> columns), bad ids stored with TTL
/// in the cache DB and actually applied (QT-5), name matching with titles_match threshold 70. Works on a COPY of the search
/// terms. Errors -> <see cref="QuickTagStatus.Failed"/> (never throws except OperationCanceledException). Module tagging-identify.
/// </summary>
public interface IQuickTagService
{
    /// <summary>Runs quick-tag for one comic.</summary>
    /// <param name="archive">The comic.</param>
    /// <param name="searchTerms">Local metadata used for name matching (not mutated).</param>
    /// <param name="settings">Quick-tag settings.</param>
    /// <param name="sourceId">Metadata source used to fetch candidate metadata.</param>
    /// <param name="allowSelection">True: return NeedsSelection instead of NoMatch when candidates exist (interactive review).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<QuickTagOutcome> IdentifyAsync(IComicArchive archive, GenericMetadata searchTerms, QuickTagSettings settings, string sourceId, bool allowSelection, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IQuickTagService"/> (module tagging-identify).</summary>
public sealed class QuickTagService : IQuickTagService
{
    /// <summary>HttpClient name.</summary>
    public const string HttpClientName = "quicktag";

    /// <summary>Creates the service.</summary>
    public QuickTagService(IHttpClientFactory httpClientFactory, IMetadataSourceRegistry sources, IImageHasher hasher, IAppPaths paths)
    {
        HttpClientFactory = httpClientFactory;
        Sources = sources;
        Hasher = hasher;
        Paths = paths;
    }

    /// <summary>HTTP client factory.</summary>
    public IHttpClientFactory HttpClientFactory { get; }

    /// <summary>Metadata sources.</summary>
    public IMetadataSourceRegistry Sources { get; }

    /// <summary>Hasher.</summary>
    public IImageHasher Hasher { get; }

    /// <summary>Paths (bad-id table lives in the cache DB).</summary>
    public IAppPaths Paths { get; }

    /// <inheritdoc />
    public Task<QuickTagOutcome> IdentifyAsync(IComicArchive archive, GenericMetadata searchTerms, QuickTagSettings settings, string sourceId, bool allowSelection, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-identify: see docs/spec/06-identification.md §6, QT-1..QT-14");
}
