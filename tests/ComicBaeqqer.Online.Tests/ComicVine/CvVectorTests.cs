using System.Text.Json;
using System.Text.Json.Nodes;
using ComicBaeqqer.Online.ComicVine;
using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Online.Sources;

namespace ComicBaeqqer.Online.Tests.ComicVine;

public sealed class CvVectorTests
{
    public static TheoryData<string?, string> FixUrlRows()
    {
        var data = new TheoryData<string?, string>();
        using var doc = TestData.ReadJson("talker-fix_url.json");
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            data.Add(row.GetProperty("input").GetString(), row.GetProperty("expected").GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FixUrlRows))]
    public void FixUrl_Vectors(string? input, string expected) => Assert.Equal(expected, SourceUrls.FixUrl(input));

    [Theory]
    [InlineData("  https://x.y/api \n", "https://x.y/api/")]
    [InlineData("   ", "")]
    public void FixUrl_Trims(string input, string expected) => Assert.Equal(expected, SourceUrls.FixUrl(input));

    [Fact]
    public void FixUrl_RejectedRowIsNotAbsolute()
    {
        // Row "port should reject": no scheme -> the settings page validates with IsAbsoluteHttpUrl.
        Assert.False(SourceUrls.IsAbsoluteHttpUrl(SourceUrls.FixUrl("comicvine.gamespot.com/api")));
        Assert.True(SourceUrls.IsAbsoluteHttpUrl(SourceUrls.FixUrl("https://comicvine.gamespot.com/api")));
        Assert.False(SourceUrls.IsAbsoluteHttpUrl("ftp://x.y/"));
        Assert.False(SourceUrls.IsAbsoluteHttpUrl(null));
    }

    public static TheoryData<string, string, string> JoinRows()
    {
        var data = new TheoryData<string, string, string>();
        using var doc = TestData.ReadJson("talker-urljoin.json");
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            data.Add(row.GetProperty("base").GetString()!, row.GetProperty("relative").GetString()!, row.GetProperty("expected").GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(JoinRows))]
    public void Join_Vectors(string baseUrl, string relative, string expected) => Assert.Equal(expected, SourceUrls.Join(baseUrl, relative));

    [Fact]
    public void Join_NonAbsoluteBase()
    {
        Assert.Equal("search/", SourceUrls.Join("", "search/"));
        Assert.Equal("a/search/", SourceUrls.Join("a/", "search/"));
    }

    public static TheoryData<string, string, string, string> RateLimitRows()
    {
        var data = new TheoryData<string, string, string, string>();
        using var doc = TestData.ReadJson("talker-ratelimit-keys.json");
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            data.Add(row.GetProperty("url").GetString()!, row.GetProperty("api_key").GetString()!, row.GetProperty("expected_key").GetString()!, row.GetProperty("api_url").GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RateLimitRows))]
    public void RateLimitKey_Vectors(string url, string apiKey, string expected, string apiUrl)
    {
        // The port has no built-in default key: the "shared" flag selects the single bucket "cv".
        var shared = apiKey == "27431e6787042105bd3e47e169a624521f89f3a4";
        Assert.Equal(expected, CvHttpClient.RateLimitKey(url, apiUrl, shared));
    }

    public static TheoryData<string, string[], string[]> RoleRows()
    {
        var data = new TheoryData<string, string[], string[]>();
        using var doc = TestData.ReadJson("talker-cv-role-titlecase.json");
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            data.Add(
                row.GetProperty("role_field").GetString()!,
                [.. row.GetProperty("expected_roles").EnumerateArray().Select(e => e.GetString()!)],
                [.. row.GetProperty("expected_roles_port").EnumerateArray().Select(e => e.GetString()!)]);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RoleRows))]
    public void Roles_TitleCase_Port(string roleField, string[] pythonRoles, string[] portRoles)
    {
        _ = pythonRoles;
        var issue = new JsonObject
        {
            ["id"] = 1,
            ["person_credits"] = new JsonArray(new JsonObject { ["name"] = "Pat Person", ["role"] = roleField }),
        };
        using var doc = JsonDocument.Parse(issue.ToJsonString());
        var md = CvMapper.MapIssue(doc.RootElement, new Core.Metadata.ComicSeries { Id = "1", Name = "S" }, new ComicVineSettings());

        // add_credit de-duplicates (person, role) case-insensitively.
        var expected = portRoles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected, md.Credits.Select(c => c.Role).ToArray());
        Assert.All(md.Credits, c => Assert.Equal("Pat Person", c.Person));
    }

    [Fact]
    public void Redact_RemovesKeys()
    {
        var text = "Unable to connect to https://comicvine.gamespot.com/api/search/?api_key=SECRET123&format=json and ?API_KEY=other";
        var redacted = SourceUrls.RedactApiKey(text);
        Assert.DoesNotContain("SECRET123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("other", redacted, StringComparison.Ordinal);
        Assert.Contains("format=json", redacted, StringComparison.Ordinal);
        Assert.Equal("", SourceUrls.RedactApiKey(""));
    }

    [Fact]
    public void Fingerprint_StableAndNotTheKey()
    {
        var a = SourceUrls.KeyFingerprint(" my-key ");
        Assert.Equal(a, SourceUrls.KeyFingerprint("my-key"));
        Assert.NotEqual(a, SourceUrls.KeyFingerprint("other"));
        Assert.DoesNotContain("my-key", a, StringComparison.Ordinal);
        Assert.Equal(16, a.Length);
        Assert.Equal("nokey", SourceUrls.KeyFingerprint(null));
    }

    [Fact]
    public void CustomParameters_ParseLikeParseQsl()
    {
        var parsed = CvHttpClient.ParseCustomParameters("a=1&b=&c=x+y%21&a=2&noequals&=v");
        Assert.Equal([new("c", "x y!"), new("a", "2")], parsed);
        Assert.Empty(CvHttpClient.ParseCustomParameters(null));
    }

    [Theory]
    [InlineData("2007", 2007)]
    [InlineData("c. 2007", 2007)]
    [InlineData("2007-2008", 2007)]
    [InlineData("20072008", null)]
    [InlineData("", null)]
    [InlineData("abc", null)]
    public void StrictYear_T22(string text, int? expected) => Assert.Equal(expected, CvJson.StrictYear(text));

    [Theory]
    [InlineData("2007-10-01", 2007, 10, 1)]
    [InlineData("2007-10-00", 2007, 10, null)]
    [InlineData("2007-00-00", 2007, null, null)]
    [InlineData("2007-13-45", 2007, null, null)]
    [InlineData("2007", 2007, null, null)]
    [InlineData("garbage", null, null, null)]
    [InlineData("", null, null, null)]
    public void CoverDate_T23(string text, int? y, int? m, int? d) => Assert.Equal((y, m, d), CvJson.ParseCoverDate(text));
}
