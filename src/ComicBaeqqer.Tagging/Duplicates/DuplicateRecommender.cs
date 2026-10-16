using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>Pure logic of the duplicate finder: "keep" recommendation, differences and tag completeness.</summary>
public static class DuplicateRecommender
{
    private const double Epsilon = 1e-9;

    /// <summary>
    /// Scores the members, marks exactly one as recommended and lists the criteria in which it is strictly better than all others.
    /// The member order is kept.
    /// </summary>
    public static IReadOnlyList<DuplicateMember> Recommend(IReadOnlyList<DuplicateMember> members, DuplicateWeights weights)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(weights);
        if (members.Count == 0)
        {
            return [];
        }

        var maxPages = members.Max(m => m.PageCount ?? 0);
        var maxPixels = members.Max(m => m.Pixels);
        var maxSize = members.Max(m => m.SizeBytes);
        var newest = members.Max(m => m.ModifiedUtc);
        var oldest = members.Min(m => m.ModifiedUtc);

        var criteria = new (DuplicateReason Reason, double Weight, Func<DuplicateMember, double> Value)[]
        {
            (DuplicateReason.MorePages, weights.Pages, m => maxPages > 0 ? (m.PageCount ?? 0) / (double)maxPages : 0),
            (DuplicateReason.HigherResolution, weights.Resolution, m => maxPixels > 0 ? m.Pixels / (double)maxPixels : 0),
            (DuplicateReason.BetterTags, weights.TagQuality, m => m.TagCompleteness),
            (DuplicateReason.WritableFormat, weights.WritableFormat, m => m.ReadOnly ? 0 : 1),
            (DuplicateReason.LargerFile, weights.Size, m => maxSize > 0 ? m.SizeBytes / (double)maxSize : 0),
            (DuplicateReason.HasIssueId, weights.IssueId, m => m.HasIssueId ? 1 : 0),
            (DuplicateReason.Newer, weights.Newer, m => newest > oldest && m.ModifiedUtc == newest ? 1 : 0),
        };

        var scores = members.Select(m => criteria.Sum(c => Math.Max(0, c.Weight) * c.Value(m))).ToArray();
        var best = Enumerable.Range(0, members.Count)
            .OrderByDescending(i => scores[i])
            .ThenByDescending(i => members[i].SizeBytes)
            .ThenByDescending(i => members[i].ModifiedUtc)
            .ThenBy(i => members[i].FullPath, StringComparer.Ordinal)
            .First();

        var result = new List<DuplicateMember>(members.Count);
        for (var i = 0; i < members.Count; i++)
        {
            var reasons = new List<DuplicateReason>();
            if (i == best)
            {
                foreach (var (reason, weight, value) in criteria)
                {
                    if (weight <= 0)
                    {
                        continue;
                    }

                    var mine = value(members[i]);
                    if (members.Where((_, j) => j != i).All(o => mine > value(o) + Epsilon))
                    {
                        reasons.Add(reason);
                    }
                }
            }

            result.Add(members[i] with { Score = scores[i], Recommended = i == best, Reasons = reasons });
        }

        return result;
    }

    /// <summary>Fields whose values differ between at least two members.</summary>
    public static IReadOnlySet<DuplicateField> Differences(IReadOnlyList<DuplicateMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var result = new HashSet<DuplicateField>();
        if (members.Count < 2)
        {
            return result;
        }

        void Check<T>(DuplicateField field, Func<DuplicateMember, T> get)
        {
            var first = get(members[0]);
            if (members.Skip(1).Any(m => !EqualityComparer<T>.Default.Equals(first, get(m))))
            {
                result.Add(field);
            }
        }

        Check(DuplicateField.Folder, m => m.Location.RootName.ToUpperInvariant() + "/" + m.Folder.ToUpperInvariant());
        Check(DuplicateField.Name, m => m.Location.Name.ToUpperInvariant());
        Check(DuplicateField.Format, m => m.Format);
        Check(DuplicateField.Size, m => m.SizeBytes);
        Check(DuplicateField.Pages, m => m.PageCount);
        Check(DuplicateField.Resolution, m => (m.Width, m.Height));
        Check(DuplicateField.TagQuality, m => Math.Round(m.TagCompleteness * 100));
        Check(DuplicateField.Modified, m => m.ModifiedUtc);
        Check(DuplicateField.ReadOnly, m => m.ReadOnly);
        return result;
    }

    /// <summary>Share (0..1) of filled tag fields of an index entry; 0 without tags.</summary>
    public static double TagCompleteness(IndexEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.HasTags)
        {
            return 0;
        }

        var filled = 0;
        var total = 0;

        void Count(bool present)
        {
            total++;
            if (present)
            {
                filled++;
            }
        }

        Count(!string.IsNullOrWhiteSpace(entry.Series));
        Count(!string.IsNullOrWhiteSpace(entry.Issue));
        Count(!string.IsNullOrWhiteSpace(entry.Title));
        Count(entry.Volume is not null);
        Count(entry.Year is not null);
        Count(entry.Month is not null);
        Count(!string.IsNullOrWhiteSpace(entry.Publisher));
        Count(!string.IsNullOrWhiteSpace(entry.Language));
        Count(entry.Genres.Count > 0);
        Count(entry.Credits.Count > 0);
        Count(entry.Characters.Count > 0);
        Count(!string.IsNullOrWhiteSpace(entry.AgeRating));
        Count(!string.IsNullOrWhiteSpace(entry.SourceIssueId));
        return total == 0 ? 0 : filled / (double)total;
    }

    /// <summary>Series + number + year key of level 3 (null when one part is missing); series is normalised like the index.</summary>
    public static string? IssueKey(IndexEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Series) || string.IsNullOrWhiteSpace(entry.Issue) || entry.Year is null)
        {
            return null;
        }

        var series = ComicBaeqqer.Core.Text.UnicodeText.NormalizeForSearch(entry.Series);
        var number = ComicBaeqqer.Core.Metadata.IssueString.Normalize(entry.Issue);
        if (series.Length == 0 || string.IsNullOrEmpty(number))
        {
            return null;
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{series}\u001f{number}\u001f{entry.Year}");
    }
}
