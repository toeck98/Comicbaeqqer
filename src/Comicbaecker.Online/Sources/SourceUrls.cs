namespace Comicbaecker.Online.Sources;

/// <summary>URL helpers of the talker layer (Python <c>talker_utils</c>, spec 05 §4.1/§4.2). Module online-comicvine.</summary>
public static class SourceUrls
{
    /// <summary>
    /// Normalises a configured API base URL so relative joins append (always ends with '/'); null/blank -> "".
    /// Vectors: talker-fix_url.json (rows marked "port should reject" are validation errors in the settings page).
    /// </summary>
    public static string FixUrl(string? url) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §4.1");

    /// <summary>Joins like Python urljoin for bases ending in '/' (vectors talker-urljoin.json).</summary>
    public static string Join(string baseUrl, string relative) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md §4.2");

    /// <summary>Redacts <c>api_key=...</c> query values in any text (logs, exception messages; T16).</summary>
    public static string RedactApiKey(string text) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/05-talkers-cache-images.md T16");

    /// <summary>Short non-reversible fingerprint of an API key for limiter/cache keys (e.g. first 16 hex chars of SHA-256).</summary>
    public static string KeyFingerprint(string? apiKey) =>
        throw new NotImplementedException("online-comicvine: see docs/spec/10-known-github-issues.md KI-REQ-06");
}
