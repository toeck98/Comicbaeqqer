using System.Text.Json;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Settings;

namespace ComicBaeqqer.Online.ComicVine;

/// <summary>
/// Maps raw Comic Vine JSON to <see cref="ComicSeries"/> / <see cref="GenericMetadata"/> (spec 05 §7.13, §7.14) with fixes
/// T19 (null-safe), T20 (no volume from the volume object), T21 (no fabricated year), T22 (strict start year), T23 (0 day/month),
/// T24 (role title case) and SRC-21 (issue count only on request). Pure and thread-safe; the cache stores RAW JSON, so every
/// read maps again.
/// </summary>
internal static class CvMapper
{
    /// <summary>Maps a volume record (<c>_format_series</c>). Description stays raw HTML.</summary>
    public static ComicSeries MapSeries(JsonElement record)
    {
        var series = new ComicSeries
        {
            Id = record.Str("id") ?? "",
            Name = record.Str("name") ?? "",
            CountOfIssues = record.Int("count_of_issues"),
            Description = record.Str("description"),
            ImageUrl = record.Obj("image").Str("super_url") ?? "",
            Publisher = record.Obj("publisher").Str("name") ?? "",
            StartYear = CvJson.StrictYear(record.Str("start_year")),
        };
        series.Aliases.AddRange(CvJson.SplitItems(record.Str("aliases"), '\n'));
        AddWebLink(series.WebLinks, record.Str("site_detail_url"));
        return series;
    }

    /// <summary>Builds a minimal series from the small volume object embedded in an issue record (fallback, T25).</summary>
    public static ComicSeries MapEmbeddedSeries(JsonElement issue, string? fallbackId = null)
    {
        var volume = issue.Obj("volume");
        var series = new ComicSeries
        {
            Id = volume.Str("id") ?? fallbackId ?? "",
            Name = volume.Str("name") ?? "",
        };
        AddWebLink(series.WebLinks, volume.Str("site_detail_url"));
        return series;
    }

    /// <summary>Id of the volume referenced by an issue record, or null.</summary>
    public static string? VolumeId(JsonElement issue) => issue.Obj("volume").Str("id");

    /// <summary>Maps an issue record (<c>_map_comic_issue_to_metadata</c>).</summary>
    public static GenericMetadata MapIssue(JsonElement issue, ComicSeries series, ComicVineSettings settings)
    {
        var md = new GenericMetadata
        {
            DataOrigin = new MetadataOrigin(ComicVineConstants.SourceId, ComicVineConstants.Name),
            IssueId = NullIfBlank(issue.Str("id")),
            SeriesId = NullIfBlank(series.Id),
            Publisher = NullIfBlank(series.Publisher),
            Description = issue.Str("description"),
            Issue = IssueString.Normalize(issue.Str("issue_number")),
            IssueCount = settings.WriteIssueCount ? series.CountOfIssues : null,
            Title = NullIfBlank(issue.Str("name")),
            Series = NullIfBlank(series.Name),
            Volume = settings.UseSeriesStartAsVolume ? series.StartYear : null,
            SeriesAliases = series.Aliases.Clone(),
        };
        md.TitleAliases.AddRange(CvJson.SplitItems(issue.Str("aliases"), '\n'));
        AddWebLink(md.WebLinks, issue.Str("site_detail_url"));

        var cover = issue.Obj("image").Str("super_url");
        if (!string.IsNullOrWhiteSpace(cover))
        {
            md.CoverImage = new ImageHash(0, "", cover);
        }

        foreach (var alt in issue.Arr("associated_images"))
        {
            var url = alt.Str("original_url");
            if (!string.IsNullOrWhiteSpace(url))
            {
                md.AlternateImages.Add(new ImageHash(0, "", url));
            }
        }

        AddNames(md.Characters, issue.Arr("character_credits"));
        AddNames(md.Locations, issue.Arr("location_credits"));
        AddNames(md.Teams, issue.Arr("team_credits"));
        foreach (var arc in issue.Arr("story_arc_credits"))
        {
            var name = arc.Str("name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                md.StoryArcs.Add(name);
            }
        }

        foreach (var person in issue.Arr("person_credits"))
        {
            var name = person.Str("name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            foreach (var role in CvJson.SplitItems(person.Str("role"), ','))
            {
                md.AddCredit(name, UnicodeText.PyTitle(role));
            }
        }

        var coverDate = issue.Str("cover_date");
        if (!string.IsNullOrWhiteSpace(coverDate))
        {
            (md.Year, md.Month, md.Day) = CvJson.ParseCoverDate(coverDate);
        }
        else if (settings.UseSeriesStartYearAsFallbackYear && series.StartYear is { } start)
        {
            md.Year = start;
        }

        return md;
    }

    private static void AddNames(OrderedStringSet target, IReadOnlyList<JsonElement> credits)
    {
        foreach (var credit in credits)
        {
            var name = credit.Str("name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                target.Add(name);
            }
        }
    }

    private static void AddWebLink(List<WebLink> links, string? url)
    {
        if (WebLink.TryParse(url) is { IsValid: true } link)
        {
            links.Add(link);
        }
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
