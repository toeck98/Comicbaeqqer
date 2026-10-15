using System.Text.Json;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tests.Metadata;

/// <summary>Loads the snake_case metadata JSON of the spec vectors into <see cref="GenericMetadata"/> (test helper).</summary>
internal static class MetadataJson
{
    private static readonly Lazy<JsonElement> Fixtures = new(() =>
    {
        using var doc = TestData.ReadJson("metadata-fixtures.json");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.GetProperty("name").GetString() == "md_test")
            {
                return e.GetProperty("metadata").Clone();
            }
        }

        throw new InvalidOperationException("md_test fixture missing");
    });

    public static GenericMetadata MdTest() => Load(Fixtures.Value);

    /// <summary>Loads an object; "$base" = md_test, "$is_empty"/"$replace" are ignored; "$REMOVE" values are collected into <paramref name="remove"/>.</summary>
    public static GenericMetadata Load(JsonElement obj, HashSet<MetadataField>? remove = null)
    {
        var md = new GenericMetadata();
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name == "$base")
            {
                md = MdTest();
                continue;
            }

            if (p.Name.StartsWith('$'))
            {
                continue;
            }

            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "$REMOVE")
            {
                remove?.Add(MetadataFieldInfo.FindByTemplateName(p.Name)!.Field);
                continue;
            }

            Set(md, p.Name, p.Value);
        }

        return md;
    }

    private static string? Str(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : v.GetString();

    private static int? Int(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : v.GetInt32();

    private static IEnumerable<string> Strings(JsonElement v) => v.EnumerateArray().Select(x => x.GetString()!);

    public static Credit LoadCredit(JsonElement e) =>
        new(e.GetProperty("person").GetString()!, e.GetProperty("role").GetString()!, e.GetProperty("primary").GetBoolean(), e.GetProperty("language").GetString()!);

    public static PageInfo LoadPage(JsonElement e)
    {
        var p = new PageInfo
        {
            Filename = e.GetProperty("filename").GetString()!,
            Type = e.GetProperty("type").GetString()!,
            Bookmark = e.GetProperty("bookmark").GetString()!,
            DisplayIndex = e.GetProperty("display_index").GetInt32(),
            ArchiveIndex = e.GetProperty("archive_index").GetInt32(),
        };
        if (e.TryGetProperty("byte_size", out var bs) && bs.ValueKind == JsonValueKind.Number)
        {
            p.ByteSize = bs.GetInt64();
        }

        if (e.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number)
        {
            p.Height = h.GetInt32();
        }

        if (e.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number)
        {
            p.Width = w.GetInt32();
        }

        return p;
    }

    private static void Set(GenericMetadata md, string key, JsonElement v)
    {
        switch (key)
        {
            case "data_origin": md.DataOrigin = v.ValueKind == JsonValueKind.Null ? null : new MetadataOrigin(v.GetProperty("id").GetString()!, v.GetProperty("name").GetString()!); break;
            case "issue_id": md.IssueId = Str(v); break;
            case "series_id": md.SeriesId = Str(v); break;
            case "original_hash": md.OriginalHash = new FileHash(v.GetProperty("name").GetString()!, v.GetProperty("hash").GetString()!); break;
            case "series": md.Series = Str(v); break;
            case "series_aliases": md.SeriesAliases = new OrderedStringSet(Strings(v)); break;
            case "issue": md.Issue = Str(v); break;
            case "issue_count": md.IssueCount = Int(v); break;
            case "title": md.Title = Str(v); break;
            case "title_aliases": md.TitleAliases = new OrderedStringSet(Strings(v)); break;
            case "volume": md.Volume = Int(v); break;
            case "volume_count": md.VolumeCount = Int(v); break;
            case "genres": md.Genres = new OrderedStringSet(Strings(v)); break;
            case "description": md.Description = Str(v); break;
            case "notes": md.Notes = Str(v); break;
            case "alternate_series": md.AlternateSeries = Str(v); break;
            case "alternate_number": md.AlternateNumber = Str(v); break;
            case "alternate_count": md.AlternateCount = Int(v); break;
            case "story_arcs": md.StoryArcs = [.. Strings(v)]; break;
            case "series_groups": md.SeriesGroups = [.. Strings(v)]; break;
            case "gtin": md.Gtin = Str(v); break;
            case "publisher": md.Publisher = Str(v); break;
            case "imprint": md.Imprint = Str(v); break;
            case "day": md.Day = Int(v); break;
            case "month": md.Month = Int(v); break;
            case "year": md.Year = Int(v); break;
            case "language": md.Language = Str(v); break;
            case "country": md.Country = Str(v); break;
            case "web_links": md.WebLinks = [.. Strings(v).Select(x => WebLink.TryParse(x)!)]; break;
            case "format": md.Format = Str(v); break;
            case "manga": md.Manga = Str(v); break;
            case "black_and_white": md.BlackAndWhite = v.ValueKind == JsonValueKind.Null ? null : v.GetBoolean(); break;
            case "maturity_rating": md.MaturityRating = Str(v); break;
            case "critical_rating": md.CriticalRating = v.ValueKind == JsonValueKind.Null ? null : v.GetDecimal(); break;
            case "scan_info": md.ScanInfo = Str(v); break;
            case "tags": md.Tags = new OrderedStringSet(Strings(v)); break;
            case "pages": md.Pages = [.. v.EnumerateArray().Select(LoadPage)]; break;
            case "page_count": md.PageCount = Int(v); break;
            case "characters": md.Characters = new OrderedStringSet(Strings(v)); break;
            case "teams": md.Teams = new OrderedStringSet(Strings(v)); break;
            case "locations": md.Locations = new OrderedStringSet(Strings(v)); break;
            case "credits": md.Credits = [.. v.EnumerateArray().Select(LoadCredit)]; break;
            case "price": md.Price = v.ValueKind == JsonValueKind.Null ? null : v.GetDecimal(); break;
            case "is_version_of": md.IsVersionOf = Str(v); break;
            case "rights": md.Rights = Str(v); break;
            case "identifier": md.Identifier = Str(v); break;
            case "last_mark": md.LastMark = Str(v); break;
            default: throw new InvalidOperationException("Unknown metadata key in vector: " + key);
        }
    }

    /// <summary>Copy with all set-typed fields sorted (Python sets have no order).</summary>
    public static GenericMetadata SortedSets(GenericMetadata md)
    {
        var c = md.Clone();
        c.SeriesAliases = Sort(c.SeriesAliases);
        c.TitleAliases = Sort(c.TitleAliases);
        c.Genres = Sort(c.Genres);
        c.Tags = Sort(c.Tags);
        c.Characters = Sort(c.Characters);
        c.Teams = Sort(c.Teams);
        c.Locations = Sort(c.Locations);
        return c;
    }

    private static OrderedStringSet Sort(OrderedStringSet s) => new(s.OrderBy(x => x, StringComparer.Ordinal));
}
