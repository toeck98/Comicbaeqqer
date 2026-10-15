using System.Globalization;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>An id in a source domain (Python <c>ID</c> NamedTuple; ordering by domain, then id, ordinal; spec 06 §6.2).</summary>
/// <param name="Domain">Domain, e.g. "comicvine.gamespot.com".</param>
/// <param name="Id">Id inside the domain.</param>
internal readonly record struct HashId(string Domain, string Id) : IComparable<HashId>
{
    /// <inheritdoc />
    public int CompareTo(HashId other)
    {
        var c = string.CompareOrdinal(Domain, other.Domain);
        return c != 0 ? c : string.CompareOrdinal(Id, other.Id);
    }
}

/// <summary>One server hit (Python <c>Result</c>, spec 06 §6.3).</summary>
/// <param name="Hash">Stored hash value.</param>
/// <param name="Kind">Hash kind.</param>
/// <param name="Id">Primary id of the server.</param>
/// <param name="Distance">Hamming distance to the query hash.</param>
/// <param name="EquivalentIds">Equivalent ids in other domains.</param>
internal sealed record HashHit(ulong Hash, HashKind Kind, HashId Id, int Distance, IReadOnlyList<HashId> EquivalentIds);

/// <summary>
/// Per-id aggregate of server hits (Python <c>Hashes</c>, spec 06 §6.4) with the fixed behaviour: QT-1 (filler 85), QT-2 (best hit
/// per kind, so the count never exceeds 3), QT-13 (the FIRST equivalent id in the wanted domain wins).
/// </summary>
internal sealed class Hashes
{
    /// <summary>Orders aggregates by key (more hits first, then distances; stable when used with LINQ OrderBy).</summary>
    public static readonly IComparer<Hashes> KeyComparer = Comparer<Hashes>.Create(CompareKeys);

    /// <summary>Creates the aggregate.</summary>
    /// <param name="hits">All hits of one id (at least one).</param>
    /// <param name="domain">Wanted domain for the resolved id (null: keep).</param>
    /// <param name="id">Explicit id (the server's primary id); null = id of the first hit.</param>
    public Hashes(IEnumerable<HashHit> hits, string? domain, HashId? id = null)
    {
        // De-dupe by (hash, kind, id): first position kept, last value wins (dict semantics).
        var order = new List<(ulong, HashKind, HashId)>();
        var map = new Dictionary<(ulong, HashKind, HashId), HashHit>();
        foreach (var hit in hits)
        {
            var key = (hit.Hash, hit.Kind, hit.Id);
            if (!map.ContainsKey(key))
            {
                order.Add(key);
            }

            map[key] = hit;
        }

        if (order.Count == 0)
        {
            throw new ArgumentException("At least one hit is required.", nameof(hits));
        }

        var deduped = order.Select(k => map[k]).OrderBy(h => (int)h.Kind).ToList(); // stable sort by kind
        // QT-2: keep the best (smallest distance, first on a tie) hit per kind.
        Items = [.. deduped.GroupBy(h => h.Kind).OrderBy(g => (int)g.Key).Select(g => g.OrderBy(h => h.Distance).First())];

        var resolved = id ?? Items[0].Id;
        if (!string.IsNullOrEmpty(domain) && resolved.Domain != domain)
        {
            foreach (var hit in deduped)
            {
                var equivalent = hit.EquivalentIds.Cast<HashId?>().FirstOrDefault(e => e!.Value.Domain == domain);
                if (equivalent is not null)
                {
                    resolved = equivalent.Value; // QT-13: first match wins
                    break;
                }
            }
        }

        Id = resolved;
        Distances = [.. Items.Select(h => (h.Kind, h.Distance))];
    }

    /// <summary>Hits, one per kind, ordered phash, dhash, ahash.</summary>
    public IReadOnlyList<HashHit> Items { get; }

    /// <summary>Number of hits (1..3).</summary>
    public int Count => Items.Count;

    /// <summary>Resolved id (talker domain when an equivalent id exists).</summary>
    public HashId Id { get; }

    /// <summary>Distances in hit order.</summary>
    public IReadOnlyList<(HashKind Kind, int Distance)> Distances { get; }

    /// <summary>Floor of the mean distance.</summary>
    public int Distance => Items.Sum(h => h.Distance) / Items.Count;

    /// <summary>Score 0..100 (fixed: filler 55/64 = 85, QT-1).</summary>
    public int Score
    {
        get
        {
            var sum = 0;
            for (var i = 0; i < 3; i++)
            {
                sum += i < Items.Count ? ((64 - Items[i].Distance) * 100) / 64 : 85;
            }

            sum += Count switch { 3 => 100, 2 => 93, _ => 90 };
            return sum / 4;
        }
    }

    /// <summary>Score at least 95 with more than one hash.</summary>
    public bool Exact => Score >= 95 && Count > 1;

    /// <summary>Hit of the given kind or null.</summary>
    public HashHit? Hash(HashKind kind) => Items.FirstOrDefault(h => h.Kind == kind);

    /// <summary>Aggressive filtering: does this group end the list after <paramref name="previous"/> (spec 06 §6.4)?</summary>
    public bool ShouldBreak(Hashes previous)
    {
        var groupLimit = 3;
        var diff = previous.Count - Count;
        if (diff == 1)
        {
            groupLimit = 2;
        }
        else if (diff == 2)
        {
            groupLimit = 0;
        }

        if (Distance - previous.Distance > groupLimit)
        {
            return true;
        }

        return Count == 1 && Items[0].Kind == HashKind.AHash && previous.Count > 1;
    }

    /// <summary>"phash=0, dhash=1" display text of the distances.</summary>
    public string DistanceText => string.Join(", ", Distances.Select(d => string.Create(CultureInfo.InvariantCulture, $"{KindName(d.Kind)}={d.Distance}")));

    /// <summary>Lower-case kind name as used by the server.</summary>
    public static string KindName(HashKind kind) => kind switch { HashKind.PHash => "phash", HashKind.DHash => "dhash", _ => "ahash" };

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"Hashes(id={Id.Domain}/{Id.Id}, count={Count}, distance={Distance}, score={Score}, exact={Exact})");

    private static int CompareKeys(Hashes? a, Hashes? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }

        if (a is null)
        {
            return -1;
        }

        if (b is null)
        {
            return 1;
        }

        var c = b.Count.CompareTo(a.Count); // more hashes first
        if (c != 0)
        {
            return c;
        }

        var n = Math.Min(a.Count, b.Count);
        for (var i = 0; i < n; i++)
        {
            c = a.Distances[i].Distance.CompareTo(b.Distances[i].Distance);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }
}

/// <summary>Pure quick-tag selection logic (spec 06 §6.5, §6.8, §6.9) with the fixed behaviour (QT-3, QT-4, QT-8, QT-14).</summary>
internal static class QuickTagMath
{
    /// <summary>Sorts by key (stable).</summary>
    public static List<Hashes> Sort(IEnumerable<Hashes> hashes) => [.. hashes.OrderBy(h => h, Hashes.KeyComparer)];

    /// <summary><c>limit()</c>: runs of equal count; truncate THEN sort; the budget shrinks by the full run length.</summary>
    public static List<List<Hashes>> Limit(IEnumerable<Hashes> results, int limit)
    {
        var output = new List<List<Hashes>>();
        var runs = new List<List<Hashes>>();
        foreach (var item in results)
        {
            if (runs.Count > 0 && runs[^1][0].Count == item.Count)
            {
                runs[^1].Add(item);
            }
            else
            {
                runs.Add([item]);
            }
        }

        foreach (var group in runs)
        {
            output.Add(Sort(group.Take(Math.Max(0, limit))));
            limit -= group.Count;
            if (limit <= 0)
            {
                break;
            }
        }

        return output;
    }

    /// <summary>Fixed <c>_filter_hash_results</c> (QT-3): groups that are substantially worse than the previous ones are dropped.</summary>
    public static List<Hashes> FilterHashResults(IEnumerable<Hashes> results)
    {
        var groups = new List<Hashes>();
        var previous = new Dictionary<HashKind, int>();
        var skipped = false;
        foreach (var group in Sort(results))
        {
            var allWorse = group.Items.Count > 0;
            foreach (var hit in group.Items)
            {
                var worse = previous.TryGetValue(hit.Kind, out var prev) && hit.Distance - prev > 3;
                allWorse &= worse;
                previous[hit.Kind] = hit.Distance;
            }

            if (skipped || allWorse)
            {
                skipped = true;
                continue;
            }

            groups.Add(group);
        }

        return groups;
    }

    /// <summary>Fixed <c>_filter_hashes</c> (QT-4): skipped groups are removed from both lists.</summary>
    public static (List<Hashes> Aggressive, List<Hashes> Normal) FilterHashes(IEnumerable<Hashes> hashes, bool aggressiveFiltering)
    {
        var sorted = Sort(hashes);
        if (sorted.Count == 0)
        {
            return ([], []);
        }

        var normal = new List<Hashes> { sorted[0] };
        var aggressive = new List<Hashes> { sorted[0] };
        var previous = sorted[0];
        var skipped = false;
        var aggressiveSkip = false;
        foreach (var group in sorted.Skip(1))
        {
            if (skipped || group.Distance - previous.Distance > 3)
            {
                skipped = true;
                previous = group;
                continue;
            }

            if (aggressiveFiltering && group.ShouldBreak(previous))
            {
                aggressiveSkip = true; // sticky
            }

            if (!aggressiveSkip)
            {
                aggressive.Add(group);
            }

            normal.Add(group);
            previous = group;
        }

        return (aggressive, normal);
    }

    /// <summary>Python <c>match_results</c> (spec 06 §6.8) on key-sorted results.</summary>
    public static (List<Hashes> Aggressive, List<Hashes> Normal) MatchResults(IReadOnlyList<Hashes> results, bool aggressiveFiltering, int limit)
    {
        var exact = results.Where(r => r.Exact).ToList(); // from ALL results, not the limited ones
        var limited = Limit(results, limit).Select(FilterHashResults);
        var (aggressive, normal) = FilterHashes(limited.SelectMany(g => g), aggressiveFiltering);
        return (exact.Count > 0 ? exact : aggressive, normal);
    }

    /// <summary>Python <c>match_names</c>: confident (title and issue match) and probable (one matches, distance below 6) lists.</summary>
    public static (List<(Hashes Hashes, GenericMetadata Metadata)> Confident, List<(Hashes Hashes, GenericMetadata Metadata)> Probable) MatchNames(
        string? searchSeries, string? searchIssue, IEnumerable<(Hashes Hashes, GenericMetadata Metadata)> results)
    {
        var confident = new List<(Hashes, GenericMetadata)>();
        var probable = new List<(Hashes, GenericMetadata)>();
        var wantedIssue = string.IsNullOrEmpty(searchIssue) ? null : new IssueString(searchIssue).AsString();
        foreach (var (hashes, md) in results)
        {
            // QT-8: incomplete candidates are skipped instead of aborting the whole quick-tag.
            if (string.IsNullOrEmpty(md.IssueId) || string.IsNullOrEmpty(md.Series) || string.IsNullOrEmpty(md.Issue))
            {
                continue;
            }

            var titlesMatch = !string.IsNullOrEmpty(searchSeries) && TitleText.TitlesMatch(searchSeries, md.Series, 70);
            var issuesMatch = wantedIssue is not null && wantedIssue == new IssueString(md.Issue).AsString();
            if (titlesMatch && issuesMatch)
            {
                confident.Add((hashes, md));
            }
            else if ((titlesMatch || issuesMatch) && hashes.Distance < 6)
            {
                probable.Add((hashes, md));
            }
        }

        return (confident, probable);
    }

    /// <summary>Python <c>repr()</c> of a string (quote choice and escapes of the common cases).</summary>
    public static string PyRepr(string value)
    {
        var quote = value.Contains('\'') && !value.Contains('"') ? '"' : '\'';
        var escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);
        if (quote == '\'')
        {
            escaped = escaped.Replace("'", "\\'", StringComparison.Ordinal);
        }

        return quote + escaped + quote;
    }
}
