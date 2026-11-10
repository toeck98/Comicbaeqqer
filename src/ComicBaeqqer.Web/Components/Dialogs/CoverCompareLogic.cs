using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Identification;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>Traffic light of a cover match (plan 07 7.8).</summary>
public enum MatchLight
{
    /// <summary>No comparison possible.</summary>
    None,

    /// <summary>Distance too large (probably a different cover).</summary>
    Red,

    /// <summary>Uncertain (variant cover or damaged scan).</summary>
    Yellow,

    /// <summary>Strong match.</summary>
    Green,
}

/// <summary>Score of one cover pair from the three hash distances.</summary>
/// <param name="AHashDistance">Hamming distance of the average hashes (0..64).</param>
/// <param name="DHashDistance">Hamming distance of the difference hashes (0..64).</param>
/// <param name="PHashDistance">Hamming distance of the perceptual hashes (0..64).</param>
public sealed record CoverPairScore(int AHashDistance, int DHashDistance, int PHashDistance)
{
    /// <summary>Mean of the three distances.</summary>
    public double MeanDistance => (AHashDistance + DHashDistance + PHashDistance) / 3.0;

    /// <summary>Match in percent (100 = identical hashes), rounded.</summary>
    public int Percent => CoverCompareLogic.Percent(MeanDistance);

    /// <summary>Traffic light.</summary>
    public MatchLight Light => CoverCompareLogic.Light(MeanDistance);
}

/// <summary>Pure helpers of the cover comparison (plan 07 7.8): percentages, traffic light, best pair, remembered choice.</summary>
public static class CoverCompareLogic
{
    /// <summary>Bits per hash.</summary>
    public const int HashBits = 64;

    /// <summary>Mean distance up to which the light is green (same threshold as the identification's strong match).</summary>
    public const double GreenMaxDistance = CoverMatchScorer.StrongMatchDistance;

    /// <summary>Mean distance up to which the light is yellow.</summary>
    public const double YellowMaxDistance = 14;

    /// <summary>Distance (0..64) as match percent (rounded, away from zero; clamped to 0..100).</summary>
    public static int Percent(double distance)
    {
        var d = Math.Clamp(distance, 0, HashBits);
        return (int)Math.Round((HashBits - d) * 100.0 / HashBits, MidpointRounding.AwayFromZero);
    }

    /// <summary>Traffic light of a mean distance.</summary>
    public static MatchLight Light(double meanDistance) =>
        meanDistance <= GreenMaxDistance ? MatchLight.Green : meanDistance <= YellowMaxDistance ? MatchLight.Yellow : MatchLight.Red;

    /// <summary>Scores a pair of hash sets.</summary>
    public static CoverPairScore Score(ImageHashes own, ImageHashes other) => new(
        ImageHasher.HammingDistance(own.AHash, other.AHash),
        ImageHasher.HammingDistance(own.DHash, other.DHash),
        ImageHasher.HammingDistance(own.PHash, other.PHash));

    /// <summary>Index of the best (smallest mean distance, first on ties) non-null score; -1 when none.</summary>
    public static int BestIndex(IReadOnlyList<CoverPairScore?> scores)
    {
        var best = -1;
        for (var i = 0; i < scores.Count; i++)
        {
            if (scores[i] is { } s && (best < 0 || s.MeanDistance < scores[best]!.MeanDistance))
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// Score that counts for the candidate: the one of the cover chosen by the user when it is comparable, otherwise the best one.
    /// </summary>
    public static CoverPairScore? EffectiveScore(IReadOnlyList<CoverPairScore?> scores, int? chosenIndex)
    {
        if (chosenIndex is { } c && c >= 0 && c < scores.Count && scores[c] is { } chosen)
        {
            return chosen;
        }

        var best = BestIndex(scores);
        return best < 0 ? null : scores[best];
    }

    /// <summary>German label of a traffic light.</summary>
    public static string LightLabel(MatchLight light) => light switch
    {
        MatchLight.Green => "Sehr ähnlich",
        MatchLight.Yellow => "Unsicher",
        MatchLight.Red => "Verschieden",
        _ => "Nicht vergleichbar",
    };

    /// <summary>CSS colour of a traffic light.</summary>
    public static string LightColor(MatchLight light) => light switch
    {
        MatchLight.Green => "#2e7d32",
        MatchLight.Yellow => "#f9a825",
        MatchLight.Red => "#c62828",
        _ => "#757575",
    };

    /// <summary>Key of the remembered choice (file path + candidate key, case-insensitive path).</summary>
    public static string ChoiceKey(string? filePath, string? candidateKey) =>
        (filePath ?? string.Empty).ToUpperInvariant() + "\n" + (candidateKey ?? string.Empty);
}

/// <summary>
/// Remembers which alternate cover of an online candidate the user picked for a file. The choice feeds
/// <see cref="CoverCompareLogic.EffectiveScore"/>. Kept in memory and persisted in <c>AppSettings.CoverCompare</c> (plan 15 15.7 item 8):
/// <see cref="Seed"/> loads the stored choices, <see cref="Snapshot"/> yields the entries to store (oldest first, capped). Thread-safe.
/// </summary>
public static class CoverChoiceMemory
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, int> Choices = new(StringComparer.Ordinal);
    private static readonly List<string> Order = [];

    /// <summary>Stores the chosen cover index (the entry becomes the newest one).</summary>
    public static void Remember(string? filePath, string? candidateKey, int index)
    {
        var key = CoverCompareLogic.ChoiceKey(filePath, candidateKey);
        lock (Gate)
        {
            if (Choices.ContainsKey(key))
            {
                Order.Remove(key);
            }

            Choices[key] = index;
            Order.Add(key);
            Trim();
        }
    }

    /// <summary>The remembered index or null.</summary>
    public static int? Recall(string? filePath, string? candidateKey)
    {
        lock (Gate)
        {
            return Choices.TryGetValue(CoverCompareLogic.ChoiceKey(filePath, candidateKey), out var i) ? i : null;
        }
    }

    /// <summary>Forgets one choice.</summary>
    public static void Forget(string? filePath, string? candidateKey)
    {
        var key = CoverCompareLogic.ChoiceKey(filePath, candidateKey);
        lock (Gate)
        {
            if (Choices.Remove(key))
            {
                Order.Remove(key);
            }
        }
    }

    /// <summary>Forgets everything.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Choices.Clear();
            Order.Clear();
        }
    }

    /// <summary>Adds stored choices that are not known yet (a choice made in this process wins); they count as older than the current ones.</summary>
    public static void Seed(IEnumerable<CoverChoiceEntry> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        lock (Gate)
        {
            var insert = 0;
            foreach (var entry in stored)
            {
                if (entry is null || string.IsNullOrEmpty(entry.Key) || entry.Index < 0 || Choices.ContainsKey(entry.Key))
                {
                    continue;
                }

                Choices[entry.Key] = entry.Index;
                Order.Insert(insert++, entry.Key);
            }

            Trim();
        }
    }

    /// <summary>The choices to store, oldest first, at most <see cref="CoverCompareSettings.MaxChoices"/>.</summary>
    public static List<CoverChoiceEntry> Snapshot()
    {
        lock (Gate)
        {
            return [.. Order.Select(k => new CoverChoiceEntry { Key = k, Index = Choices[k] })];
        }
    }

    private static void Trim()
    {
        while (Order.Count > CoverCompareSettings.MaxChoices)
        {
            Choices.Remove(Order[0]);
            Order.RemoveAt(0);
        }
    }
}
