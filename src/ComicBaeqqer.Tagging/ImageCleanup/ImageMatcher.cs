using System.Numerics;

namespace ComicBaeqqer.Tagging.ImageCleanup;

/// <summary>
/// Decides whether two images are "the same" for the image lists and groups images (plan 07 section 7.10). Conservative: equal exact
/// byte hashes always match; otherwise ALL THREE perceptual hashes (average, difference, perceptual) must be within the threshold, so one
/// coincidental hash collision never causes a false alarm.
/// </summary>
public static class ImageMatcher
{
    /// <summary>Default distance threshold of list entries ("eng").</summary>
    public const int DefaultThreshold = 4;

    /// <summary>Largest threshold the multi-index grouping supports exactly (four 16 bit chunks, pigeonhole principle).</summary>
    public const int MaxGroupingDistance = 3;

    /// <summary>True if the two hash sets describe the same image under the given per-hash Hamming threshold.</summary>
    public static bool IsMatch(ImageHashSet a, ImageHashSet b, int threshold)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (string.Equals(a.ByteHash, b.ByteHash, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (threshold < 0 || !a.HasPerceptual || !b.HasPerceptual)
        {
            return false;
        }

        return BitOperations.PopCount(a.PHash!.Value ^ b.PHash!.Value) <= threshold
            && BitOperations.PopCount(a.DHash!.Value ^ b.DHash!.Value) <= threshold
            && BitOperations.PopCount(a.AHash!.Value ^ b.AHash!.Value) <= threshold;
    }

    /// <summary>Finds the first list entry that matches (using each entry's own threshold), or null.</summary>
    public static ImageListEntry? FindMatch(IReadOnlyList<ImageListEntry> entries, ImageHashSet hashes)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(hashes);
        ImageListEntry? best = null;
        var bestDistance = int.MaxValue;
        foreach (var entry in entries)
        {
            if (!IsMatch(entry.Hashes, hashes, entry.Threshold))
            {
                continue;
            }

            var distance = Distance(entry.Hashes, hashes);
            if (distance < bestDistance)
            {
                best = entry;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>Sum of the three Hamming distances (0 for equal byte hashes); int.MaxValue when not comparable.</summary>
    public static int Distance(ImageHashSet a, ImageHashSet b)
    {
        if (string.Equals(a.ByteHash, b.ByteHash, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (!a.HasPerceptual || !b.HasPerceptual)
        {
            return int.MaxValue;
        }

        return BitOperations.PopCount(a.PHash!.Value ^ b.PHash!.Value)
            + BitOperations.PopCount(a.DHash!.Value ^ b.DHash!.Value)
            + BitOperations.PopCount(a.AHash!.Value ^ b.AHash!.Value);
    }

    /// <summary>
    /// Position label of page <paramref name="index"/> in an archive of <paramref name="pageCount"/> pages: "F1", "F2" (first, second page),
    /// "L1", "L2" (last, second to last) or "mid". A one page archive is "F1"; the first label wins when both ends coincide.
    /// </summary>
    public static string PositionLabel(int index, int pageCount)
    {
        var fromEnd = pageCount - 1 - index;
        if (index <= 1)
        {
            return "F" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return fromEnd <= 1 ? "L" + (fromEnd + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "mid";
    }

    /// <summary>
    /// Groups items whose hashes match within <paramref name="distance"/> (0..3). Equal byte hashes are always one group; near matches are
    /// found through a 4 x 16 bit multi-index (any pair within distance 3 shares at least one chunk), so large collections stay fast.
    /// Returns groups of item indices, each group sorted ascending, groups ordered by their smallest index.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<int>> Group(IReadOnlyList<ImageHashSet> items, int distance)
    {
        ArgumentNullException.ThrowIfNull(items);
        distance = Math.Clamp(distance, 0, MaxGroupingDistance);
        var parent = new int[items.Count];
        for (var i = 0; i < parent.Length; i++)
        {
            parent[i] = i;
        }

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }

            return x;
        }

        void Union(int x, int y)
        {
            var rx = Find(x);
            var ry = Find(y);
            if (rx != ry)
            {
                parent[Math.Max(rx, ry)] = Math.Min(rx, ry);
            }
        }

        var byByteHash = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var representatives = new List<int>();
        for (var i = 0; i < items.Count; i++)
        {
            if (byByteHash.TryGetValue(items[i].ByteHash, out var first))
            {
                Union(first, i);
            }
            else
            {
                byByteHash[items[i].ByteHash] = i;
                representatives.Add(i);
            }
        }

        var chunks = new Dictionary<(int Chunk, ushort Value), List<int>>();
        foreach (var rep in representatives)
        {
            var item = items[rep];
            if (!item.HasPerceptual)
            {
                continue;
            }

            var p = item.PHash!.Value;
            for (var c = 0; c < 4; c++)
            {
                var key = (c, (ushort)(p >> (16 * c)));
                if (!chunks.TryGetValue(key, out var list))
                {
                    chunks[key] = list = [];
                }

                foreach (var other in list)
                {
                    if (Find(other) != Find(rep) && IsMatch(items[other], item, distance))
                    {
                        Union(other, rep);
                    }
                }

                list.Add(rep);
            }
        }

        var groups = new SortedDictionary<int, List<int>>();
        for (var i = 0; i < items.Count; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var list))
            {
                groups[root] = list = [];
            }

            list.Add(i);
        }

        return [.. groups.Values.Select(g => (IReadOnlyList<int>)g)];
    }

    /// <summary>Lower-case hex of an unsigned 64 bit hash (16 digits).</summary>
    public static string ToHex(ulong value) => value.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Parses <see cref="ToHex"/> output; null for null/invalid text.</summary>
    public static ulong? ParseHex(string? text) =>
        ulong.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
}
