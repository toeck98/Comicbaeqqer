using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Online.Sources;

/// <summary>URL helpers of the talker layer (Python <c>talker_utils</c>, spec 05 §4.1/§4.2). Module online-comicvine.</summary>
public static partial class SourceUrls
{
    /// <summary>Replacement text for redacted API keys.</summary>
    public const string RedactedKey = "api_key=[REDACTED]";

    /// <summary>
    /// Normalises a configured API base URL so relative joins append (always ends with '/'); null/blank -> "".
    /// Vectors: talker-fix_url.json (rows marked "port should reject" are validation errors in the settings page).
    /// Equivalent to Python <c>urlsplit</c> + <c>posixpath.normpath</c> (no System.Uri normalisation); the input is trimmed (T29).
    /// </summary>
    public static string FixUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return "";
        }

        var rest = url.Trim();
        var scheme = "";
        var colon = rest.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && IsSchemeName(rest.AsSpan(0, colon)))
        {
            scheme = rest[..colon].ToLowerInvariant();
            rest = rest[(colon + 1)..];
        }

        var netloc = "";
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            var end = rest.IndexOfAny(['/', '?', '#'], 2);
            if (end < 0)
            {
                end = rest.Length;
            }

            netloc = rest[2..end];
            rest = rest[end..];
        }

        var fragment = "";
        var hash = rest.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            fragment = rest[(hash + 1)..];
            rest = rest[..hash];
        }

        var query = "";
        var q = rest.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0)
        {
            query = rest[(q + 1)..];
            rest = rest[..q];
        }

        var path = PosixNormPath(rest);
        if (path is "." or "/")
        {
            path = "";
        }

        var sb = new StringBuilder();
        if (scheme.Length > 0)
        {
            sb.Append(scheme).Append(':');
        }

        if (netloc.Length > 0)
        {
            sb.Append("//").Append(netloc);
        }

        sb.Append(path).Append('/');
        if (query.Length > 0)
        {
            sb.Append('?').Append(query);
        }

        if (fragment.Length > 0)
        {
            sb.Append('#').Append(fragment);
        }

        return sb.ToString();
    }

    /// <summary>True if <paramref name="url"/> is an absolute http(s) URL with a host (validation for the settings page).</summary>
    public static bool IsAbsoluteHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;

    /// <summary>Joins like Python urljoin for bases ending in '/' (vectors talker-urljoin.json).</summary>
    public static string Join(string baseUrl, string relative)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentNullException.ThrowIfNull(relative);
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) && Uri.TryCreate(b, relative, out var joined))
        {
            return joined.AbsoluteUri;
        }

        // Non-absolute base: Python urljoin semantics for plain relative references.
        if (baseUrl.Length == 0)
        {
            return relative;
        }

        var slash = baseUrl.LastIndexOf('/');
        return (slash < 0 ? "" : baseUrl[..(slash + 1)]) + relative;
    }

    /// <summary>Redacts <c>api_key=...</c> query values in any text (logs, exception messages; T16).</summary>
    public static string RedactApiKey(string text) =>
        string.IsNullOrEmpty(text) ? text ?? "" : ApiKeyRegex().Replace(text, RedactedKey);

    /// <summary>Short non-reversible fingerprint of an API key for limiter/cache keys (e.g. first 16 hex chars of SHA-256).</summary>
    public static string KeyFingerprint(string? apiKey)
    {
        var key = apiKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return "nokey";
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static bool IsSchemeName(ReadOnlySpan<char> s)
    {
        if (s.Length == 0 || !char.IsAsciiLetter(s[0]))
        {
            return false;
        }

        foreach (var c in s)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Python <c>posixpath.normpath</c> (spec 05 §4.1 Port notes).</summary>
    private static string PosixNormPath(string path)
    {
        if (path.Length == 0)
        {
            return ".";
        }

        var initialSlashes = path.StartsWith('/') ? (path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith("///", StringComparison.Ordinal) ? 2 : 1) : 0;
        var parts = new List<string>();
        foreach (var c in path.Split('/'))
        {
            if (c.Length == 0 || c == ".")
            {
                continue;
            }

            if (c != ".." || (initialSlashes == 0 && parts.Count == 0) || (parts.Count > 0 && parts[^1] == ".."))
            {
                parts.Add(c);
            }
            else if (parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
        }

        var result = string.Join('/', parts);
        if (initialSlashes > 0)
        {
            result = new string('/', initialSlashes) + result;
        }

        return result.Length == 0 ? "." : result;
    }

    [GeneratedRegex(@"api_key=[^&\s""'<>]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyRegex();
}
