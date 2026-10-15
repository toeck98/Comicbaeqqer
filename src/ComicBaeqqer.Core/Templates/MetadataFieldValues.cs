using System.Globalization;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Templates;

/// <summary>Builds the field dictionary of a metadata object for templates (spec 07 §1.9, §1.10) and lists the known field names.</summary>
internal static class MetadataFieldValues
{
    /// <summary>The eight standard credit roles (deprecated aliases like {writer}).</summary>
    public static readonly string[] StandardCreditRoles = ["writer", "penciller", "inker", "colorist", "letterer", "cover artist", "editor", "translator"];

    private static readonly string[] ComputedNames =
    [
        "month_name", "month_abbr", "date", "genre", "story_arc", "series_group", "web_link", "character", "team", "location",
    ];

    private static readonly Lazy<IReadOnlyList<string>> Known = new(BuildKnownNames);

    public static IReadOnlyList<string> KnownFieldNames => Known.Value;

    public static IReadOnlyDictionary<string, object?> Build(GenericMetadata source, int issueZeroPadding, string culture)
    {
        ArgumentNullException.ThrowIfNull(source);
        var md = source.Clone(); // R-1/SRC-05: never touch the caller's instance
        var cultureInfo = TemplateRenderer.ResolveCulture(culture);
        var d = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["data_origin"] = md.DataOrigin,
            ["issue_id"] = md.IssueId,
            ["series_id"] = md.SeriesId,
            ["original_hash"] = md.OriginalHash,
            ["series"] = md.Series,
            ["series_aliases"] = md.SeriesAliases,
            ["issue"] = new IssueString(md.Issue).AsString(Math.Clamp(issueZeroPadding, 0, 10)),
            ["issue_count"] = md.IssueCount,
            ["title"] = md.Title,
            ["title_aliases"] = md.TitleAliases,
            ["volume"] = md.Volume,
            ["volume_count"] = md.VolumeCount,
            ["genres"] = md.Genres,
            ["description"] = md.Description,
            ["notes"] = md.Notes,
            ["alternate_series"] = md.AlternateSeries,
            ["alternate_number"] = md.AlternateNumber,
            ["alternate_count"] = md.AlternateCount,
            ["story_arcs"] = md.StoryArcs,
            ["story_arc_numbers"] = md.StoryArcNumbers,
            ["series_groups"] = md.SeriesGroups,
            ["gtin"] = md.Gtin,
            ["publisher"] = md.Publisher,
            ["imprint"] = md.Imprint,
            ["day"] = md.Day,
            ["month"] = md.Month,
            ["year"] = md.Year,
            ["language"] = md.Language,
            ["country"] = md.Country,
            ["web_links"] = md.WebLinks,
            ["format"] = md.Format,
            ["manga"] = md.Manga,
            ["black_and_white"] = md.BlackAndWhite,
            ["maturity_rating"] = md.MaturityRating,
            ["critical_rating"] = md.CriticalRating is { } cr ? (double)cr : null,
            ["review"] = md.Review,
            ["main_character_or_team"] = md.MainCharacterOrTeam,
            ["scan_info"] = md.ScanInfo,
            ["tags"] = md.Tags,
            ["pages"] = md.Pages,
            ["page_count"] = md.PageCount,
            ["characters"] = md.Characters,
            ["teams"] = md.Teams,
            ["locations"] = md.Locations,
            ["credits"] = md.Credits,
            ["price"] = md.Price is { } price ? (double)price : null,
            ["is_version_of"] = md.IsVersionOf,
            ["rights"] = md.Rights,
            ["identifier"] = md.Identifier,
            ["last_mark"] = md.LastMark,
            ["is_empty"] = md.IsEmpty,
            ["month_name"] = null,
            ["month_abbr"] = null,
            ["date"] = null,
            ["genre"] = null,
            ["story_arc"] = null,
            ["series_group"] = null,
            ["web_link"] = null,
            ["character"] = null,
            ["team"] = null,
            ["location"] = null,
        };

        // GD-44: aliases of names the old help text documented.
        d["comments"] = md.Description;
        d["tag_origin"] = md.DataOrigin;

        if (md.Month is > 0 and < 13 and var month)
        {
            d["month_name"] = cultureInfo.DateTimeFormat.GetMonthName(month);
            d["month_abbr"] = cultureInfo.DateTimeFormat.GetAbbreviatedMonthName(month);
        }

        d["date"] = BuildDate(md); // R-2: invalid dates are simply absent

        if (md.Genres.Count > 0)
        {
            d["genre"] = md.Genres.Order(PyText.CodePointComparer).First();
        }

        if (md.StoryArcs.Count > 0)
        {
            d["story_arc"] = md.StoryArcs[0];
        }

        if (md.SeriesGroups.Count > 0)
        {
            d["series_group"] = md.SeriesGroups[0];
        }

        if (md.WebLinks.Count > 0)
        {
            d["web_link"] = md.WebLinks[0];
        }

        if (md.Characters.Count > 0)
        {
            d["character"] = md.Characters.Order(PyText.CodePointComparer).First();
        }

        if (md.Teams.Count > 0)
        {
            d["team"] = md.Teams.Order(PyText.CodePointComparer).First();
        }

        if (md.Locations.Count > 0)
        {
            d["location"] = md.Locations.Order(PyText.CodePointComparer).First();
        }

        foreach (var role in md.Credits.Select(c => PyText.Fold(c.Role)).Distinct(StringComparer.Ordinal))
        {
            if (md.GetPrimaryCredit(role) is not { } credit)
            {
                continue;
            }

            if (Array.IndexOf(StandardCreditRoles, role) >= 0)
            {
                d[role] = credit.Person;
            }

            d["credit_" + role] = credit.Person;
            d["credit_item_" + role] = credit;
        }

        foreach (var role in StandardCreditRoles)
        {
            if (!d.ContainsKey(role))
            {
                d[role] = null;
                d["credit_" + role] = null;
                d["credit_item_" + role] = null;
            }
        }

        return d;
    }

    private static DateTime? BuildDate(GenericMetadata md)
    {
        if (md.Year is not { } year || year is < 1 or > 9999)
        {
            return null;
        }

        var month = md.Month is null or 0 ? 1 : md.Month.Value;
        var day = md.Day is null or 0 ? 1 : md.Day.Value;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        return new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
    }

    private static IReadOnlyList<string> BuildKnownNames()
    {
        var names = new List<string>();
        foreach (var info in MetadataFieldInfo.All)
        {
            if (info.TemplateName.Length > 0 && info.TemplateName != "pages")
            {
                names.Add(info.TemplateName);
            }
        }

        names.Add("is_empty");
        names.AddRange(ComputedNames);
        foreach (var role in StandardCreditRoles)
        {
            names.Add(role);
            names.Add("credit_" + role);
            names.Add("credit_item_" + role);
        }

        names.Add("comments");
        names.Add("tag_origin");
        return names.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>True if <paramref name="name"/> (case-folded, no accessors) is a field or a dynamic credit field.</summary>
    public static bool IsKnown(string name) =>
        name.StartsWith("credit_", StringComparison.Ordinal) || KnownFieldNames.Contains(name, StringComparer.Ordinal);
}
