using System.Globalization;
using System.Text.Json.Nodes;

namespace ComicBaeqqer.FakeComicVine;

/// <summary>
/// A small fake of the Comic Vine API (<c>/api/search/</c>, <c>volume/4050-id/</c>, <c>volumes/</c>, <c>issue/4000-id/</c>,
/// <c>issues/</c>, <c>team/1/</c>) and its cover images (<c>/images/seed.png</c>), served from <see cref="FakeCatalog"/>.
/// Any non-empty <c>api_key</c> is accepted. Intended for development and tests only.
/// </summary>
public static class FakeComicVineServer
{
    /// <summary>Default listen address when nothing else is configured.</summary>
    public const string DefaultUrl = "http://127.0.0.1:5190";

    /// <summary>Builds the (not yet started) web application. Use <c>--urls</c> / <c>ASPNETCORE_URLS</c> to choose the address.</summary>
    public static WebApplication Create(string[] args, bool logRequests = true)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (string.IsNullOrEmpty(builder.Configuration["urls"]))
        {
            builder.WebHost.UseUrls(DefaultUrl);
        }

        if (!logRequests)
        {
            builder.Logging.ClearProviders();
        }

        var app = builder.Build();
        Map(app);
        return app;
    }

    private static void Map(WebApplication app)
    {
        app.MapGet("/", (HttpContext http) => Results.Text(Index(Origin(http)), "text/plain"));
        app.MapGet("/images/{seed}.png", (string seed) => int.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var s)
            ? Results.File(PatternImage.Render(s), "image/png")
            : Results.NotFound());

        var api = app.MapGroup("/api");
        api.MapGet("/search/", (HttpContext http) => Guarded(http, () => Search(http)));
        api.MapGet("/volume/4050-{id:int}/", (HttpContext http, int id) => Guarded(http, () => Volume(http, id)));
        api.MapGet("/volumes/", (HttpContext http) => Guarded(http, () => Volumes(http)));
        api.MapGet("/issue/4000-{id:int}/", (HttpContext http, int id) => Guarded(http, () => IssueDetail(http, id)));
        api.MapGet("/issues/", (HttpContext http) => Guarded(http, () => Issues(http)));
        api.MapGet("/team/1/", (HttpContext http) => Guarded(http, () => Envelope(new JsonObject { ["id"] = 1, ["name"] = "Fake team" })));
    }

    private static string Origin(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}";

    private static IResult Guarded(HttpContext http, Func<IResult> action)
    {
        if (string.IsNullOrWhiteSpace(http.Request.Query["api_key"]))
        {
            return Failure(100, "Invalid API Key", 401);
        }

        return action();
    }

    private static IResult Failure(int status, string error, int http = 200) =>
        Results.Json(new JsonObject { ["error"] = error, ["limit"] = 0, ["offset"] = 0, ["number_of_page_results"] = 0, ["number_of_total_results"] = 0, ["status_code"] = status, ["results"] = new JsonArray() }, statusCode: http);

    private static IResult Envelope(JsonNode results, int total = 1, int offset = 0, int limit = 100)
    {
        var count = results is JsonArray arr ? arr.Count : 1;
        return Results.Json(new JsonObject
        {
            ["error"] = "OK",
            ["limit"] = limit,
            ["offset"] = offset,
            ["number_of_page_results"] = count,
            ["number_of_total_results"] = total,
            ["status_code"] = 1,
            ["results"] = results,
        });
    }

    private static IResult Paged(HttpContext http, List<JsonNode> all, int defaultLimit = 100)
    {
        var limit = IntQuery(http, "limit") is { } l and > 0 ? Math.Min(l, 100) : defaultLimit;
        var offset = IntQuery(http, "offset") ?? ((IntQuery(http, "page") ?? 1) - 1) * limit;
        var page = new JsonArray();
        foreach (var item in all.Skip(Math.Max(offset, 0)).Take(limit))
        {
            page.Add(item);
        }

        return Envelope(page, all.Count, Math.Max(offset, 0), limit);
    }

    private static int? IntQuery(HttpContext http, string key) =>
        int.TryParse(http.Request.Query[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static IResult Search(HttpContext http)
    {
        var query = http.Request.Query["query"].ToString();
        var origin = Origin(http);
        var results = FakeCatalog.Search(query).Select(v => (JsonNode)VolumeNode(v, origin, withIssues: false)).ToList();
        return Paged(http, results);
    }

    private static IResult Volume(HttpContext http, int id) =>
        FakeCatalog.FindVolume(id) is { } v ? Envelope(VolumeNode(v, Origin(http), withIssues: true)) : Failure(101, "Object Not Found");

    private static IResult Volumes(HttpContext http)
    {
        var filters = ParseFilter(http.Request.Query["filter"].ToString());
        var ids = filters.TryGetValue("id", out var list) ? list.Select(s => int.TryParse(s, out var i) ? i : -1).ToHashSet() : null;
        var origin = Origin(http);
        var results = FakeCatalog.Volumes.Where(v => ids is null || ids.Contains(v.Id)).Select(v => (JsonNode)VolumeNode(v, origin, withIssues: false)).ToList();
        return Paged(http, results);
    }

    private static IResult IssueDetail(HttpContext http, int id) =>
        FakeCatalog.FindIssue(id) is { } hit ? Envelope(IssueNode(hit.Volume, hit.Issue, Origin(http), detail: true)) : Failure(101, "Object Not Found");

    private static IResult Issues(HttpContext http)
    {
        var filters = ParseFilter(http.Request.Query["filter"].ToString());
        var origin = Origin(http);
        var all = FakeCatalog.Volumes.SelectMany(v => v.Issues.Select(i => (Volume: v, Issue: i)));
        if (filters.TryGetValue("volume", out var volumes))
        {
            var set = volumes.Select(s => int.TryParse(s, out var i) ? i : -1).ToHashSet();
            all = all.Where(x => set.Contains(x.Volume.Id));
        }

        if (filters.TryGetValue("id", out var ids))
        {
            var set = ids.Select(s => int.TryParse(s, out var i) ? i : -1).ToHashSet();
            all = all.Where(x => set.Contains(x.Issue.Id));
        }

        if (filters.TryGetValue("issue_number", out var numbers))
        {
            all = all.Where(x => numbers.Contains(x.Issue.Number, StringComparer.OrdinalIgnoreCase));
        }

        return Paged(http, all.Select(x => (JsonNode)IssueNode(x.Volume, x.Issue, origin, detail: false)).ToList());
    }

    /// <summary>Parses "name:a|b,other:c" (Comic Vine filter syntax) into name -> values.</summary>
    public static Dictionary<string, List<string>> ParseFilter(string filter)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in filter.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = part.IndexOf(':');
            if (colon > 0)
            {
                result[part[..colon]] = [.. part[(colon + 1)..].Split('|', StringSplitOptions.RemoveEmptyEntries)];
            }
        }

        return result;
    }

    private static JsonObject ImageNode(string origin, int seed)
    {
        var url = $"{origin}/images/{seed}.png";
        return new JsonObject
        {
            ["icon_url"] = url,
            ["medium_url"] = url,
            ["screen_url"] = url,
            ["screen_large_url"] = url,
            ["small_url"] = url,
            ["super_url"] = url,
            ["thumb_url"] = url,
            ["tiny_url"] = url,
            ["original_url"] = url,
            ["image_tags"] = "All Images",
        };
    }

    private static JsonObject VolumeNode(FakeVolume v, string origin, bool withIssues)
    {
        var node = new JsonObject
        {
            ["id"] = v.Id,
            ["name"] = v.Name,
            ["start_year"] = v.StartYear.ToString(CultureInfo.InvariantCulture),
            ["count_of_issues"] = v.Issues.Count,
            ["description"] = v.Description,
            ["aliases"] = null,
            ["publisher"] = new JsonObject { ["id"] = 500 + v.Id, ["name"] = v.Publisher, ["api_detail_url"] = $"{origin}/api/publisher/4010-{500 + v.Id}/" },
            ["image"] = ImageNode(origin, v.Issues[0].CoverSeed),
            ["api_detail_url"] = $"{origin}/api/volume/4050-{v.Id}/",
            ["site_detail_url"] = $"{origin}/volume/4050-{v.Id}/",
        };
        if (withIssues)
        {
            var issues = new JsonArray();
            foreach (var i in v.Issues)
            {
                issues.Add(new JsonObject { ["id"] = i.Id, ["name"] = i.Name, ["issue_number"] = i.Number, ["api_detail_url"] = $"{origin}/api/issue/4000-{i.Id}/" });
            }

            node["issues"] = issues;
        }

        return node;
    }

    private static JsonObject IssueNode(FakeVolume v, FakeIssue i, string origin, bool detail)
    {
        var node = new JsonObject
        {
            ["id"] = i.Id,
            ["name"] = i.Name,
            ["issue_number"] = i.Number,
            ["cover_date"] = i.CoverDate,
            ["date_added"] = "2020-01-01 00:00:00",
            ["date_last_updated"] = "2020-01-02 00:00:00",
            ["description"] = $"<p>{i.Name}: issue {i.Number} of {v.Name}.</p>",
            ["aliases"] = null,
            ["image"] = ImageNode(origin, i.CoverSeed),
            ["associated_images"] = new JsonArray(),
            ["volume"] = new JsonObject { ["id"] = v.Id, ["name"] = v.Name, ["api_detail_url"] = $"{origin}/api/volume/4050-{v.Id}/", ["site_detail_url"] = $"{origin}/volume/4050-{v.Id}/" },
            ["api_detail_url"] = $"{origin}/api/issue/4000-{i.Id}/",
            ["site_detail_url"] = $"{origin}/issue/4000-{i.Id}/",
        };
        if (detail)
        {
            node["person_credits"] = new JsonArray(
                new JsonObject { ["id"] = 7001, ["name"] = "Ada Writer", ["role"] = "writer" },
                new JsonObject { ["id"] = 7002, ["name"] = "Bo Penciller", ["role"] = "penciler, cover" });
            node["character_credits"] = new JsonArray(new JsonObject { ["id"] = 8001, ["name"] = v.Name + " Hero" });
            node["team_credits"] = new JsonArray();
            node["location_credits"] = new JsonArray();
            node["story_arc_credits"] = new JsonArray();
        }

        return node;
    }

    private static string Index(string origin)
    {
        var lines = new List<string>
        {
            "ComicBaeqqer fake Comic Vine server (development only).",
            $"Set the app's Comic Vine API URL to {origin}/api/ (any non-empty API key works).",
            string.Empty,
            "Volumes:",
        };
        lines.AddRange(FakeCatalog.Volumes.Select(v => $"  {v.Id} {v.Name} ({v.StartYear}), {v.Issues.Count} issue(s)"));
        lines.Add(string.Empty);
        lines.Add("Sample archives (generate with: dotnet run --project tools/ComicBaeqqer.FakeComicVine -- samples <dir>):");
        lines.AddRange(FakeCatalog.Samples.Select(s => $"  {s.FileName}: {s.Scenario}"));
        return string.Join('\n', lines);
    }
}
