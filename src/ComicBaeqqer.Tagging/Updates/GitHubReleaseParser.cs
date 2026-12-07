using System.Globalization;
using System.Text.Json;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Reads the answers of GitHub (<c>GET /repos/{owner}/{repo}/releases</c>) and the <c>release-manifest.json</c> asset. Tolerant: entries that
/// cannot be understood (draft, tag that is no semantic version, missing fields) are skipped instead of failing the whole list.
/// </summary>
internal static class GitHubReleaseParser
{
    /// <summary>Name of the manifest asset written by the release workflow.</summary>
    public const string ManifestAssetName = "release-manifest.json";

    /// <summary>Parses the release list; drafts and releases whose tag is no semantic version are left out. Throws <see cref="JsonException"/> when the document is not a JSON array.</summary>
    public static IReadOnlyList<ReleaseInfo> ParseReleases(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The release list is not an array.");
        }

        var releases = new List<ReleaseInfo>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object || Bool(element, "draft"))
            {
                continue;
            }

            var tag = String(element, "tag_name");
            var version = SemanticVersion.TryParse(tag);
            if (version is null)
            {
                continue;
            }

            var assets = new List<ReleaseAsset>();
            if (element.TryGetProperty("assets", out var assetArray) && assetArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetArray.EnumerateArray())
                {
                    var name = String(asset, "name");
                    var url = String(asset, "browser_download_url");
                    if (name.Length > 0 && IsHttps(url))
                    {
                        assets.Add(new ReleaseAsset(name, Long(asset, "size"), url));
                    }
                }
            }

            var title = String(element, "name");
            releases.Add(new ReleaseInfo(
                version.ToString(),
                tag,
                title.Length > 0 ? title : tag,
                Date(element, "published_at"),
                Bool(element, "prerelease"),
                String(element, "body"),
                String(element, "html_url"),
                assets,
                null));
        }

        return [.. releases.OrderByDescending(r => r.Semantic!)];
    }

    /// <summary>Parses the manifest; null when it is no JSON object or lacks the version.</summary>
    public static ReleaseManifest? ParseManifest(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var version = String(root, "version");
            if (version.Length == 0)
            {
                return null;
            }

            var assets = new List<ManifestAsset>();
            if (root.TryGetProperty("assets", out var assetArray) && assetArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetArray.EnumerateArray())
                {
                    var file = String(asset, "fileName");
                    var sha = String(asset, "sha256").ToLowerInvariant();
                    if (file.Length > 0 && sha.Length > 0)
                    {
                        assets.Add(new ManifestAsset(file, sha));
                    }
                }
            }

            var settingsSchema = Int(root, "settingsSchemaVersion", 1);
            var dbSchema = Int(root, "dbSchemaVersion", 1);
            return new ReleaseManifest(
                version,
                Date(root, "publishedAt"),
                settingsSchema,
                Int(root, "minSettingsSchemaVersion", settingsSchema),
                dbSchema,
                Int(root, "minDbSchemaVersion", dbSchema),
                assets);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static string String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Bool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    private static int Int(JsonElement element, string name, int fallback) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : fallback;

    private static DateTimeOffset? Date(JsonElement element, string name) =>
        DateTimeOffset.TryParse(String(element, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
}
