using System.Text;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>Result of <see cref="TelemetryAuthentication.Build"/>.</summary>
/// <param name="Type">Parsed type (None when unknown).</param>
/// <param name="Headers">Header name/value pairs to send (contain secrets: never log them).</param>
/// <param name="Error">English reason when the authentication is incomplete or invalid (no secret values).</param>
public sealed record AuthenticationResult(TelemetryAuthType Type, IReadOnlyList<KeyValuePair<string, string>> Headers, string? Error)
{
    /// <summary>The authentication is complete.</summary>
    public bool IsComplete => Error is null;

    /// <summary>Header list in the <c>Name=Value,Name2=Value2</c> form of the OTLP exporter options.</summary>
    public string ToHeaderString() => string.Join(",", Headers.Select(h => h.Key + "=" + h.Value));

    /// <summary>Safe description for logs and the UI: type and header names, never values.</summary>
    public string Describe() => Type == TelemetryAuthType.None
        ? "none"
        : Type + " (" + (Headers.Count == 0 ? "incomplete" : "headers: " + string.Join(", ", Headers.Select(h => h.Key)) + "; secret set") + ")";
}

/// <summary>Builds the authentication headers of the telemetry server (plan 10 "Anmeldung am Server").</summary>
public static partial class TelemetryAuthentication
{
    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$")]
    private static partial Regex HeaderNamePattern();

    /// <summary>
    /// Builds the headers for <paramref name="options"/>. An unknown type or missing parts (for example Basic without password)
    /// give an incomplete result with an <see cref="AuthenticationResult.Error"/>; the planner then falls back to local storage.
    /// </summary>
    public static AuthenticationResult Build(TelemetryAuthenticationOptions options, TelemetryPreset preset)
    {
        var typeText = string.IsNullOrWhiteSpace(options.Type) ? "None" : options.Type.Trim();
        if (!Enum.TryParse<TelemetryAuthType>(typeText, true, out var type) || !Enum.IsDefined(type))
        {
            return new AuthenticationResult(TelemetryAuthType.None, [], $"Unknown authentication type \"{typeText}\"");
        }

        switch (type)
        {
            case TelemetryAuthType.None:
                return new AuthenticationResult(type, [], null);

            case TelemetryAuthType.Bearer:
                if (string.IsNullOrWhiteSpace(options.Token))
                {
                    return Incomplete(type, "Bearer authentication needs Token");
                }

                return Ok(type, ("Authorization", "Bearer " + options.Token.Trim()));

            case TelemetryAuthType.ApiKeyHeader:
            {
                if (string.IsNullOrWhiteSpace(options.Token))
                {
                    return Incomplete(type, "ApiKeyHeader authentication needs Token");
                }

                var name = string.IsNullOrWhiteSpace(options.HeaderName) ? preset.ApiKeyHeaderName : options.HeaderName.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    return Incomplete(type, "ApiKeyHeader authentication needs HeaderName");
                }

                if (!IsValidHeaderName(name))
                {
                    return Incomplete(type, "HeaderName is not a valid HTTP header name");
                }

                var value = options.Token.Trim();
                if (string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("ApiKey ", StringComparison.OrdinalIgnoreCase))
                {
                    value = "ApiKey " + value;
                }

                return Ok(type, (name, value));
            }

            case TelemetryAuthType.Basic:
                if (string.IsNullOrWhiteSpace(options.Username) || string.IsNullOrEmpty(options.Password))
                {
                    return Incomplete(type, "Basic authentication needs Username and Password");
                }

                return Ok(type, ("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(options.Username.Trim() + ":" + options.Password))));

            default:
                return ParseHeaders(options.Headers);
        }
    }

    /// <summary>Whether <paramref name="name"/> is a valid HTTP header name (RFC 9110 token).</summary>
    public static bool IsValidHeaderName(string name) => HeaderNamePattern().IsMatch(name);

    private static AuthenticationResult ParseHeaders(string? text)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return Incomplete(TelemetryAuthType.Headers, "Headers authentication needs Headers (Name=Value,Name2=Value2)");
        }

        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                return Incomplete(TelemetryAuthType.Headers, "Headers must have the form Name=Value,Name2=Value2");
            }

            var name = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            if (!IsValidHeaderName(name) || value.Length == 0 || value.Any(char.IsControl))
            {
                return Incomplete(TelemetryAuthType.Headers, "Headers contains an invalid header name or an empty or invalid value");
            }

            list.Add(new KeyValuePair<string, string>(name, value));
        }

        return list.Count == 0
            ? Incomplete(TelemetryAuthType.Headers, "Headers authentication needs Headers (Name=Value,Name2=Value2)")
            : new AuthenticationResult(TelemetryAuthType.Headers, list, null);
    }

    private static AuthenticationResult Ok(TelemetryAuthType type, (string Name, string Value) header) =>
        new(type, [new KeyValuePair<string, string>(header.Name, header.Value)], null);

    private static AuthenticationResult Incomplete(TelemetryAuthType type, string error) => new(type, [], error);
}

/// <summary>Redaction helpers: secrets and API keys never reach logs, status or telemetry.</summary>
public static partial class TelemetryRedactor
{
    /// <summary>Replacement text for removed values.</summary>
    public const string Redacted = "REDACTED";

    [GeneratedRegex(@"(?i)([?&;](?:[a-z0-9_.\-]*(?:api[_\-]?key|key|token|secret|password|passwd|pwd|auth|signature|sig)[a-z0-9_.\-]*)=)[^&#\s""']*")]
    private static partial Regex SecretQueryValue();

    /// <summary>Replaces the values of secret-looking query parameters (api_key, token, password ...) in a URL or text.</summary>
    public static string RedactUrl(string? url) => string.IsNullOrEmpty(url) ? "" : SecretQueryValue().Replace(url, "$1" + Redacted);

    [GeneratedRegex(@"(?i)([?&;](?:path|file|filename|rel)=)([^&#\s""']*)")]
    private static partial Regex FileQueryValue();

    /// <summary>
    /// Replaces the values of file-name parameters (<c>path</c>, <c>file</c> ...) in a URL by a short hash, used when
    /// <c>IncludeFileNames</c> is false (plan 10 "Datenschutz").
    /// </summary>
    public static string HashFileParameters(string? url) =>
        string.IsNullOrEmpty(url) ? "" : FileQueryValue().Replace(url, m => m.Groups[1].Value + "file-" + ComicBaeqqer.Core.Diagnostics.ComicTelemetry.Hash(Uri.UnescapeDataString(m.Groups[2].Value)));

    [GeneratedRegex(@"(?i)\b((?:api[_\-]?key|apikey|access[_\-]?token|token|secret|password|passwd|pwd)\s*[=:]\s*)(?!REDACTED)[^\s&;,""'<>)]+")]
    private static partial Regex SecretAssignment();

    [GeneratedRegex(@"(?i)\b(Bearer|Basic|ApiKey)\s+(?!REDACTED)[A-Za-z0-9\-._~+/]{8,}=*")]
    private static partial Regex AuthorizationValue();

    [GeneratedRegex(@"(?<![\w])(?:[A-Za-z]:[\\/]|\\\\[^\s\\/""'<>|]+[\\/])[^\s""'<>|*?]*[^\s""'<>|*?.,;:)\]]|(?<![\w:/.\-])/(?:home|mnt|srv|data|var|media|opt|tmp|Users|volume\d*|share|shares|library|comics)/[^\s""'<>|*?]*[^\s""'<>|*?.,;:)\]]")]
    private static partial Regex AbsolutePath();

    /// <summary>
    /// Removes what must never leave the machine from free text such as log messages and exception texts (plan 10
    /// "Datenschutz"): secret query parameters and assignments, authorization values, and absolute paths (replaced by
    /// "share:relative/path" or just the file name, or a hash with <c>IncludeFileNames = false</c>).
    /// </summary>
    public static string RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        var result = RedactUrl(text);
        result = SecretAssignment().Replace(result, "$1" + Redacted);
        result = AuthorizationValue().Replace(result, "$1 " + Redacted);
        return AbsolutePath().Replace(result, m => ComicBaeqqer.Core.Diagnostics.ComicTelemetry.DescribePath(m.Value));
    }

    /// <summary>"gesetzt" / "nicht gesetzt" instead of the secret itself.</summary>
    public static string SecretState(string? secret) => string.IsNullOrWhiteSpace(secret) ? "nicht gesetzt" : "gesetzt";

    /// <summary>Removes every occurrence of the given secrets from <paramref name="text"/>.</summary>
    public static string Scrub(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var result = text;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 3)
            {
                result = result.Replace(secret, Redacted, StringComparison.Ordinal);
            }
        }

        return result;
    }
}
