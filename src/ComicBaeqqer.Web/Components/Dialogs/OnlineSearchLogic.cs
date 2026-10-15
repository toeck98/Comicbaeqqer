using System.Globalization;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Models;
using Ganss.Xss;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>A series with its ranking scores (spec 09 §1.5.1 "Port requirement - ranking").</summary>
/// <param name="Series">The series.</param>
/// <param name="RatioFull">Full-sanitised similarity to the search string.</param>
/// <param name="RatioBasic">Basic-sanitised similarity to the search string.</param>
/// <param name="Category">0 = basic ratio above 0.9, 1 = full ratio above 0.9, 2 = rest.</param>
public sealed record RankedSeries(ComicSeries Series, double RatioFull, double RatioBasic, int Category);

/// <summary>Ranking and filtering of the series list (spec 09 §1.5, §1.7; fixes GD-01, GD-03, GD-04, GD-17).</summary>
public static class SeriesRanking
{
    /// <summary>Removes series whose case-folded publisher is in the filter list (exact equality, spec 09 §1.5 step 4).</summary>
    public static IReadOnlyList<ComicSeries> FilterPublishers(IEnumerable<ComicSeries> series, IEnumerable<string> publisherFilter)
    {
        var set = new HashSet<string>(publisherFilter.Select(p => UnicodeText.CaseFold((p ?? "").Trim())), StringComparer.Ordinal);
        return [.. series.Where(s => !set.Contains(UnicodeText.CaseFold(s.Publisher ?? "")))];
    }

    /// <summary>Ranks the series: ratio, optional year sort, optional exact-matches-first partition (independent steps, GD-01).</summary>
    public static IReadOnlyList<RankedSeries> Rank(string search, IEnumerable<ComicSeries> series, bool sortByYear, bool exactMatchesFirst)
    {
        var searchFull = TitleText.SanitizeTitle(search ?? "", false);
        var searchBasic = TitleText.SanitizeTitle(search ?? "", true);
        IEnumerable<RankedSeries> order = series.Select(s =>
        {
            var full = new SequenceMatcher(searchFull, TitleText.SanitizeTitle(s.Name ?? "", false)).Ratio();
            var basic = new SequenceMatcher(searchBasic, TitleText.SanitizeTitle(s.Name ?? "", true)).Ratio();
            return new RankedSeries(s, full, basic, basic > 0.9 ? 0 : full > 0.9 ? 1 : 2);
        }).ToList();

        // Stable steps. The vectors (gui-dialogs-series-ranking.json, "expectedOrder") show that the second step ALWAYS runs: by
        // start year then issue count when "sort by year" is on, by issue count otherwise (setting label: "sort by Starting Year
        // instead of No. Issues"); the ratio order only decides between series with identical keys. Numeric, nulls last (GD-04).
        order = order.OrderByDescending(r => r.RatioFull).ToList();
        order = sortByYear
            ? order
                .OrderBy(r => r.Series.StartYear is null ? 1 : 0).ThenByDescending(r => r.Series.StartYear ?? 0)
                .ThenBy(r => r.Series.CountOfIssues is null ? 1 : 0).ThenByDescending(r => r.Series.CountOfIssues ?? 0)
                .ToList()
            : order
                .OrderBy(r => r.Series.CountOfIssues is null ? 1 : 0).ThenByDescending(r => r.Series.CountOfIssues ?? 0)
                .ToList();

        if (exactMatchesFirst)
        {
            order = order.OrderBy(r => r.Category).ToList();
        }

        return [.. order];
    }

    /// <summary>
    /// Filter box (spec 09 §1.7, GD-17): an empty/blank filter shows everything, otherwise at least one cell must contain the
    /// TRIMMED filter text (case-insensitive).
    /// </summary>
    public static bool MatchesFilter(string? filter, IEnumerable<string?> cells)
    {
        var text = (filter ?? "").Trim();
        if (text.Length == 0)
        {
            return true;
        }

        return cells.Any(c => (c ?? "").Contains(text, StringComparison.CurrentCultureIgnoreCase));
    }
}

/// <summary>Texts and sort rules shared by the online dialogs (spec 09 §1.6, §1.9, §2.2 - §2.4, §3).</summary>
public static class OnlineDialogText
{
    /// <summary>Year column of the series list: zero padded to four digits, empty when null.</summary>
    public static string SeriesYear(int? year) => year is { } y and not 0 ? y.ToString("D4", CultureInfo.InvariantCulture) : "";

    /// <summary>Issue dialog date column (GD-18: the tooltip equals the text).</summary>
    public static string IssueDate(int? year, int? month)
    {
        var s = "";
        if (year is { } y)
        {
            s += "-" + y.ToString("D4", CultureInfo.InvariantCulture);
        }

        if (month is { } m)
        {
            s += "-" + m.ToString("D2", CultureInfo.InvariantCulture);
        }

        return s.Trim('-');
    }

    /// <summary>Match dialog date column ("????" without a year, year is not padded).</summary>
    public static string MatchDate(int? year, int? month) =>
        (year is { } y ? y.ToString(CultureInfo.InvariantCulture) : "????") + (month is { } m ? "-" + m.ToString("D2", CultureInfo.InvariantCulture) : "");

    /// <summary>Rate-limit text (spec 09 §1.9): "%.0f" uses banker's rounding.</summary>
    public static string RateLimitMessage(double fullTimeSeconds, double sleepTimeSeconds) =>
        $"Rate limit reached: {Whole(fullTimeSeconds)}s until next request. Waiting {Whole(sleepTimeSeconds)}s for ratelimit";

    /// <summary>German variant of the rate-limit text for the UI (KI-REQ-06).</summary>
    public static string RateLimitMessageGerman(RateLimitWait wait) =>
        $"Rate-Limit erreicht: nächste Anfrage in {Whole(wait.UntilNextRequest.TotalSeconds)} s. Warte {Whole(wait.SleepingFor.TotalSeconds)} s auf das Rate-Limit.";

    /// <summary>Toast duration in milliseconds: <c>abs(int(sleep * 1000) + 200)</c>.</summary>
    public static int RateLimitToastMs(double sleepTimeSeconds) => Math.Abs((int)(sleepTimeSeconds * 1000) + 200);

    private static string Whole(double value) => Math.Round(value, MidpointRounding.ToEven).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Stable sort of issue numbers via <see cref="IssueNumberComparer"/> (spec 09 §2.3).</summary>
    public static IReadOnlyList<T> SortIssues<T>(IEnumerable<T> items, Func<T, string?> number, bool descending = false) =>
        [.. descending
            ? items.OrderByDescending(number, IssueNumberComparer.Instance)
            : items.OrderBy(number, IssueNumberComparer.Instance)];

    /// <summary>Normalised comparison used for the issue pre-selection (spec 09 §2.2, GD-10).</summary>
    public static bool SameIssue(string? listIssue, string? wanted) =>
        UnicodeText.CaseFold(new IssueString(listIssue ?? "").AsString()) == UnicodeText.CaseFold(new IssueString(EffectiveWanted(wanted)).AsString());

    /// <summary>The wanted issue number; an empty value means "1" (spec 09 §2).</summary>
    public static string EffectiveWanted(string? wanted) => string.IsNullOrWhiteSpace(wanted) ? "1" : wanted;

    /// <summary>Index of the FIRST issue (in the given, already sorted order) matching the wanted number, or -1 (GD-10).</summary>
    public static int PreselectIndex(IReadOnlyList<string?> sortedIssueNumbers, string? wanted)
    {
        for (var i = 0; i < sortedIssueNumbers.Count; i++)
        {
            if (SameIssue(sortedIssueNumbers[i], wanted))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// Parser of the "Volume-ID / URL" input (plan 05): <c>4605</c>, <c>4050-4605</c>, <c>4000-1234</c> and Comic Vine URLs
/// (<c>.../4050-4605/</c>, also with query or fragment). Dialog-local so the UI works independent of the core parser.
/// </summary>
public static partial class VolumeInput
{
    [GeneratedRegex(@"^\s*(?:(?<kind>4050|4000)-)?(?<id>\d+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BareRegex();

    [GeneratedRegex(@"^\s*https?://[^\s/]+(?:/[^\s?#]*)?/(?<kind>4050|4000)-(?<id>\d+)/?(?:[?#]\S*)?\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    /// <summary>Parses one id/URL; a bare number takes <paramref name="defaultKind"/>.</summary>
    public static bool TryParse(string? text, ComicVineIdKind defaultKind, out ComicVineId? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var match = BareRegex().Match(text);
        if (!match.Success)
        {
            match = UrlRegex().Match(text);
        }

        if (!match.Success)
        {
            return false;
        }

        var kind = match.Groups["kind"].Success
            ? (match.Groups["kind"].Value == "4000" ? ComicVineIdKind.Issue : ComicVineIdKind.Volume)
            : defaultKind;
        var digits = match.Groups["id"].Value.TrimStart('0');
        if (digits.Length == 0)
        {
            return false; // id 0 does not exist
        }

        id = new ComicVineId(kind, digits);
        return true;
    }

    /// <summary>Parses a list separated by comma, semicolon, whitespace or line breaks; duplicates are dropped.</summary>
    public static (IReadOnlyList<ComicVineId> Ids, IReadOnlyList<string> Invalid) ParseList(string? text, ComicVineIdKind defaultKind)
    {
        var ids = new List<ComicVineId>();
        var invalid = new List<string>();
        foreach (var part in Regex.Split(text ?? "", @"[,;\s]+").Where(p => p.Length > 0))
        {
            if (TryParse(part, defaultKind, out var id) && id is not null)
            {
                if (!ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
            else
            {
                invalid.Add(part);
            }
        }

        return (ids, invalid);
    }
}

/// <summary>Sanitised HTML for series/issue descriptions (spec 09 §0, §1.6: no scripts/handlers/iframes, figure becomes div).</summary>
public static class DescriptionHtml
{
    private static readonly HtmlSanitizer Sanitizer = Create();

    /// <summary>Sanitises untrusted HTML; links open in a new tab with rel noopener noreferrer.</summary>
    public static string Sanitize(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return "";
        }

        var text = html.Replace("</figure>", "</div>", StringComparison.OrdinalIgnoreCase).Replace("<figure", "<div", StringComparison.OrdinalIgnoreCase);
        lock (Sanitizer)
        {
            return Sanitizer.Sanitize(text);
        }
    }

    private static HtmlSanitizer Create()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is AngleSharp.Html.Dom.IHtmlAnchorElement anchor)
            {
                anchor.SetAttribute("target", "_blank");
                anchor.SetAttribute("rel", "noopener noreferrer");
            }
        };
        return sanitizer;
    }
}

/// <summary>Progress sink that invokes the callback directly (the callback marshals to the UI itself, e.g. via InvokeAsync).</summary>
/// <typeparam name="T">Value type.</typeparam>
public sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
{
    /// <summary>Reports a value.</summary>
    public void Report(T value) => report(value);
}
