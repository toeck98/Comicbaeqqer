using System.Globalization;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Models;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>Search keys of one identification (Python <c>SearchKeys</c>, spec 06 §3.5).</summary>
internal sealed record SearchKeys(
    string Series,
    string IssueNumber,
    string AlternateNumber,
    int? Month,
    int? Year,
    int? IssueCount,
    int? AlternateCount,
    string? Publisher,
    string? Imprint,
    int PageCount);

/// <summary>Result of the two cover matching rounds (spec 06 §3.9).</summary>
/// <param name="Final">Sorted, pared list.</param>
/// <param name="Full">Python's "full" list (unpared if the pared list has at most 5 entries); kept for the vectors only (ID-B9).</param>
/// <param name="Round2Consulted">True if round 2 ran.</param>
internal sealed record CoverRounds(IReadOnlyList<IssueResult> Final, IReadOnlyList<IssueResult> Full, bool Round2Consulted);

/// <summary>Pure helpers of the identifier (no I/O): search keys, series filter, TPB filter, round logic, classification.</summary>
internal static partial class IdentifySupport
{
    private static readonly string[] LegacyTpbFormats =
    [
        "annual", "anthology", "box set", "box-set", "directors cut", "giant", "giant size", "giant-size", "hardcover",
        "hard-cover", "king", "king size", "king-size", "one shot", "one-shot", "point 1", "special", "tpb",
        "trade paper back", "year 1", "year one",
    ];

    // ID-B7: only formats that really are collected editions.
    private static readonly string[] TpbFormats = ["tpb", "trade paper back", "trade paperback", "hardcover", "hard-cover", "box set", "box-set"];

    [GeneratedRegex(@"^[\d.]+")]
    private static partial Regex LeadingNumbers();

    /// <summary>IssueString normalisation that never throws (Python crashes for "-" and "+": the text is returned unchanged).</summary>
    public static string NormalizeIssue(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        try
        {
            return new IssueString(text).AsString();
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException)
        {
            return text;
        }
    }

    /// <summary>Comparison key of an issue number: normalised, a dot in front of the suffix is ignored ("1.MU" = "1MU").</summary>
    public static string IssueKey(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        try
        {
            var parsed = new IssueString(text);
            if (parsed.Num is null && parsed.Prefix.Length == 0 && parsed.AsFloat() is { } fraction)
            {
                return fraction.ToString("R", CultureInfo.InvariantCulture); // "½" = "0.5"
            }

            var key = parsed.AsString();
            if (parsed.Num is not null && parsed.Suffix.StartsWith('.') && key.EndsWith(parsed.Suffix, StringComparison.Ordinal))
            {
                key = string.Concat(key.AsSpan(0, key.Length - parsed.Suffix.Length), parsed.Suffix.AsSpan(1));
            }

            return key;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException)
        {
            return text;
        }
    }

    /// <summary>Compares two issue numbers after IssueString normalisation (1 = 001 = 1.0, suffixes respected).</summary>
    public static bool SameIssueNumber(string? a, string? b)
    {
        var x = IssueKey(a);
        return x.Length > 0 && string.Equals(x, IssueKey(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Spec 06 §3.5.</summary>
    public static SearchKeys GetSearchKeys(GenericMetadata md) => new(
        md.Series ?? "",
        NormalizeIssue(md.Issue),
        NormalizeIssue(md.AlternateNumber),
        md.Month,
        md.Year,
        md.IssueCount,
        md.AlternateCount,
        md.Publisher,
        md.Imprint,
        md.Pages.Count);

    /// <summary>
    /// "Recommended" leading number removal (vector gui-dialogs-leading-numbers.json): trim, strip <c>^[\d.]+</c>, trim;
    /// the original is kept when nothing remains.
    /// </summary>
    public static string StripLeadingNumbers(string series)
    {
        var stripped = LeadingNumbers().Replace(series.Trim(), "").Trim();
        return stripped.Length == 0 ? series : stripped;
    }

    /// <summary>Builds the search copy of the metadata with the hints applied; the caller's object is never touched (ID-B13, KI-REQ-01).</summary>
    public static GenericMetadata ApplyHints(GenericMetadata original, IdentificationHints hints)
    {
        var md = original.Clone();
        if (!string.IsNullOrWhiteSpace(hints.SeriesOverride))
        {
            md.Series = hints.SeriesOverride.Trim();
        }
        else if (hints.IgnoreLeadingNumbers && hints.SeriesFromFilename && md.Series is { } s)
        {
            md.Series = StripLeadingNumbers(s);
        }

        if (!hints.UseYear)
        {
            md.Year = null;
        }

        if (string.IsNullOrWhiteSpace(md.Issue) && !original.IsEmpty)
        {
            // Spec 09 §7 step 7 / ID-B14: the prepared search terms are what gets searched.
            md.Issue = hints.AssumeIssueOne ? "1" : md.Volume?.ToString(CultureInfo.InvariantCulture);
        }

        return md;
    }

    /// <summary>Series filter of spec 06 §3.8 (order preserved).</summary>
    public static List<ComicSeries> FilterSeries(string termsSeries, int? termsYear, IEnumerable<ComicSeries> candidates, IdentifierOptions options, Action<string>? debug = null)
    {
        var publisherFilter = options.PublisherFilter
            .Select(p => UnicodeText.CaseFold(p.Trim()))
            .ToHashSet(StringComparer.Ordinal);
        var kept = new List<ComicSeries>();
        foreach (var item in candidates)
        {
            var dateApproved = !(termsYear is { } y && item.StartYear is { } sy && sy > y + 1);
            var lengthApproved = TitleText.TitlesMatch(termsSeries, item.Name, options.SeriesMatchIdentifyThreshold)
                || item.Aliases.Any(a => TitleText.TitlesMatch(termsSeries, a, options.SeriesMatchIdentifyThreshold));
            var publisherApproved = !(options.UsePublisherFilter && !string.IsNullOrEmpty(item.Publisher)
                && publisherFilter.Contains(UnicodeText.CaseFold(item.Publisher)));
            if (dateApproved && lengthApproved && publisherApproved)
            {
                kept.Add(item);
            }
            else
            {
                debug?.Invoke($"Filtered out series: {item.Name} [{item.Id}] (date {dateApproved}, name {lengthApproved}, publisher {publisherApproved})");
            }
        }

        return kept;
    }

    /// <summary>Spec 06 §3.12 <c>_comic_is_tpb</c>. <paramref name="legacyFormats"/> = the original (over-broad) format list, ID-B7.</summary>
    public static bool ComicIsTpb(GenericMetadata md, bool legacyFormats = false)
    {
        var title = TitleText.SanitizeTitle(md.Title ?? "", basic: true).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (title.Length > 0)
        {
            if (title.Contains("tpb", StringComparer.Ordinal))
            {
                return true;
            }

            if (title is ["trade", "paper"] or ["trade", "paperback"] or ["trade"])
            {
                return true;
            }
        }

        var format = TitleText.SanitizeTitle((md.Format ?? "").Trim(), basic: true);
        if (format.Length > 0 && (legacyFormats ? LegacyTpbFormats : TpbFormats).Contains(format, StringComparer.Ordinal))
        {
            return true;
        }

        return md.Pages.Count > 100;
    }

    /// <summary>Spec 06 §3.12 <c>_filter_tpb</c>.</summary>
    public static IReadOnlyList<IssueResult> FilterTpb(GenericMetadata md, IReadOnlyList<IssueResult> results, IdentifierOptions options, Action<string> log, bool legacyFormats = false)
    {
        if (!options.TpbDetection)
        {
            return results;
        }

        if (md.IssueCount is null && md.Pages.Count < 1)
        {
            log("Unable to filter TPBs: comic must have a page count > 0");
            return results;
        }

        if (results.Count == 1)
        {
            log("Unable to filter TPBs: Only a single result");
            return results;
        }

        var issueCount = md.IssueCount ?? 0;
        var localIsTpb = ComicIsTpb(md, legacyFormats);
        var kept = new List<IssueResult>();
        foreach (var m in results)
        {
            if (issueCount > 1 && m.Series.CountOfIssues == 1)
            {
                log($"Removing series {m.Series.Name} [{m.Series.Id}] from consideration local comic reports issue count for series at {issueCount} issues. Match issue count is {m.Series.CountOfIssues}");
                continue;
            }

            var matchIsTpb = ComicIsTpb(m.Metadata, legacyFormats);
            if (matchIsTpb == localIsTpb)
            {
                kept.Add(m);
            }
            else
            {
                log($"Removing series {m.Series.Name} [{m.Series.Id}] from consideration match is tpb: {matchIsTpb}, comic is tpb: {localIsTpb}");
            }
        }

        return kept.Count > 0 ? kept : results;
    }

    /// <summary>
    /// Two round cover matching decision (spec 06 §3.9). <paramref name="match"/> scores all candidates (argument: use
    /// alternate covers/extra pages = round 2) and returns them in candidate order.
    /// </summary>
    public static async Task<CoverRounds> RunRoundsAsync(Func<bool, Task<List<IssueResult>>> match, IdentifierOptions options, Action<string> log)
    {
        var m1 = await match(false).ConfigureAwait(false);
        if (m1.Count == 0)
        {
            log(":-( no matches!");
            return new CoverRounds([], [], false);
        }

        m1 = [.. m1.OrderBy(r => r.Distance)]; // stable
        log($"Compared to covers in {m1.Count} issue(s): [{string.Join(", ", m1.Select(r => r.Distance))}]");

        IReadOnlyList<IssueResult> final = m1;
        var round2 = false;
        if (m1[0].Distance >= options.MinScoreThreshold)
        {
            round2 = true;
            log("Very weak scores for the cover. Analyzing alternate pages and covers...");
            var temp = await match(true).ConfigureAwait(false);
            var m2 = temp.Where(r => r.Distance < options.MinAlternateScoreThreshold).OrderBy(r => r.Distance).ToList();
            if (m2.Count > 0)
            {
                log("Success in secondary/alternate cover matching!");
                final = m2;
                log($"[Second round cover matching: best score = {m2[0].Distance}]");
            }
        }

        var best = final[0].Distance;
        var pared = final.Where(r => r.Distance <= best + options.MinScoreDistance).ToList();
        IReadOnlyList<IssueResult> full = pared.Count > 5 ? pared : final;
        return new CoverRounds(pared, full, round2);
    }

    /// <summary>Spec 06 §3.4 step 10: classification of the pared list.</summary>
    public static IdentificationOutcome Classify(IReadOnlyList<IssueResult> final, IdentifierOptions options, Action<string> log)
    {
        var best = final.Count > 0 ? final[0].Distance : 0;
        if (best >= options.MinScoreThreshold)
        {
            if (final.Count == 1)
            {
                log("No matching pages in the issue.");
                log(new string('-', 74));
                log(MatchLine(final[0]));
                return IdentificationOutcome.SingleBadCoverScore;
            }

            log("Multiple bad cover matches!  Need to use other info...");
            return IdentificationOutcome.MultipleBadCoverScores;
        }

        if (final.Count == 1)
        {
            log(MatchLine(final[0]));
            return IdentificationOutcome.SingleGoodMatch;
        }

        if (final.Count == 0)
        {
            log("No matches found :(");
            return IdentificationOutcome.NoMatches;
        }

        log("More than one likely candidate.");
        foreach (var r in final)
        {
            log(MatchLine(r));
        }

        return IdentificationOutcome.MultipleGoodMatches;
    }

    /// <summary>Spec 06 §3.4 match line.</summary>
    public static string MatchLine(IssueResult r)
    {
        static string N(object? v) => v is null ? "None" : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "None";
        var md = r.Metadata;
        return $"-----> {r.Series.Name} #{N(md.Issue)} {N(md.Title)} ({N(md.Month)}/{N(md.Year)}) -- score: {N(r.Score.Value)}";
    }
}
