using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>A named hash of a local image variant ("0", "double page", "black border cropped", ...).</summary>
/// <param name="Name">Variant name.</param>
/// <param name="Hash">64-bit hash.</param>
public sealed record LocalImageHash(string Name, ulong Hash);

/// <summary>A remote cover hash together with the URL it belongs to ("" for provided hashes without URL).</summary>
/// <param name="Url">Image URL.</param>
/// <param name="Hash">64-bit hash.</param>
public sealed record RemoteImageHash(string Url, ulong Hash);

/// <summary>
/// Resolves hashes of remote images by URL (downloading and hashing). Implementations must isolate per-URL failures by
/// simply omitting that URL from the result (KI-REQ-03).
/// </summary>
/// <param name="urls">Image URLs, in order.</param>
/// <param name="cancellationToken">Cancellation token.</param>
public delegate Task<IReadOnlyList<RemoteImageHash>> RemoteHashResolver(
    IReadOnlyList<string> urls, CancellationToken cancellationToken);

/// <summary>Cover match score (<c>_get_issue_cover_match_score</c>, docs/spec/06 §3.11).</summary>
public static class CoverMatchScorer
{
    /// <summary>Distance up to which a match is considered strong and all further comparisons are skipped.</summary>
    public const int StrongMatchDistance = 8;

    /// <summary>Score value of the "no usable cover" placeholder.</summary>
    public const int NoMatchValue = 100;

    /// <summary>The placeholder score used when nothing can be compared.</summary>
    public static Score NoMatch { get; } = new(NoMatchValue, string.Empty, 0, "0", 0);

    /// <summary>
    /// Computes the best score of the local image hashes against the primary and alternate online covers.
    /// </summary>
    /// <param name="primary">Primary cover (hash or URL) of the candidate; null yields <see cref="NoMatch"/>.</param>
    /// <param name="alternates">Alternate covers (ignored when <paramref name="primary"/> is empty).</param>
    /// <param name="localHashes">Local variants in order.</param>
    /// <param name="resolveRemote">Downloads and hashes URL-only covers.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<Score> GetScoreAsync(
        ImageHash? primary,
        IReadOnlyList<ImageHash> alternates,
        IReadOnlyList<LocalImageHash> localHashes,
        RemoteHashResolver resolveRemote,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alternates);
        ArgumentNullException.ThrowIfNull(localHashes);
        ArgumentNullException.ThrowIfNull(resolveRemote);
        if (primary is null || (string.IsNullOrEmpty(primary.Kind) && string.IsNullOrEmpty(primary.Url)))
        {
            return NoMatch;
        }

        var remote = new List<RemoteImageHash>();
        if (!string.IsNullOrEmpty(primary.Kind))
        {
            remote.Add(new RemoteImageHash(primary.Url, primary.Hash));
        }
        else
        {
            remote.AddRange(await resolveRemote([primary.Url], cancellationToken).ConfigureAwait(false));
        }

        var onlyUrls = new List<string>();
        foreach (var alt in alternates)
        {
            if (!string.IsNullOrEmpty(alt.Kind))
            {
                remote.Add(new RemoteImageHash(alt.Url, alt.Hash));
            }
            else if (!string.IsNullOrEmpty(alt.Url))
            {
                onlyUrls.Add(alt.Url);
            }
        }

        if (onlyUrls.Count > 0)
        {
            remote.AddRange(await resolveRemote(onlyUrls, cancellationToken).ConfigureAwait(false));
        }

        return BestScore(localHashes, remote);
    }

    /// <summary>
    /// Pure comparison loop: outer local images, inner remote hashes, stop everything at the first distance &lt;= 8, first
    /// minimal score wins on ties; <see cref="NoMatch"/> when nothing was compared.
    /// </summary>
    public static Score BestScore(IReadOnlyList<LocalImageHash> localHashes, IReadOnlyList<RemoteImageHash> remote)
    {
        Score? best = null;
        foreach (var local in localHashes)
        {
            foreach (var r in remote)
            {
                var d = ImageHasher.HammingDistance(local.Hash, r.Hash);
                if (best is null || d < best.Value)
                {
                    best = new Score(d, r.Url, r.Hash, local.Name, local.Hash);
                }

                if (d <= StrongMatchDistance)
                {
                    return best;
                }
            }
        }

        return best ?? NoMatch;
    }
}
