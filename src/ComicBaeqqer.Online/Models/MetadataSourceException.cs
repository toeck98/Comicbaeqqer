using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Online.Models;

/// <summary>
/// Error kinds of metadata sources (Python TalkerError codes/sub-codes, spec 05 §3.2, mapped per §7.4 "Port HTTP client";
/// T14, T15, T17). The user-visible English texts of the original are kept in <see cref="MetadataSourceException"/>.
/// </summary>
public enum MetadataSourceErrorKind
{
    /// <summary>General error (code 1).</summary>
    General,

    /// <summary>General network error (code 2, sub 0).</summary>
    Network,

    /// <summary>Connection refused (sub 1).</summary>
    ConnectionRefused,

    /// <summary>Invalid / missing API key (sub 2; CV status 100, HTTP 401).</summary>
    ApiKey,

    /// <summary>Rate limit exceeded (sub 3; HTTP 429/420, CV status 107, limiter max wait exceeded).</summary>
    RateLimit,

    /// <summary>Timeout (sub 4).</summary>
    Timeout,

    /// <summary>Retries exceeded (sub 5).</summary>
    RetriesExceeded,

    /// <summary>Blocked (HTTP 403, e.g. user agent).</summary>
    Blocked,

    /// <summary>Object not found (CV status 101, HTTP 404).</summary>
    NotFound,

    /// <summary>Unexpected data (data code 3, sub 1).</summary>
    DataUnexpected,

    /// <summary>Malformed data / not JSON (sub 2).</summary>
    DataMalformed,

    /// <summary>Missing data (sub 3).</summary>
    DataMissing,

    /// <summary>Source not configured (no API key set; the port ships no default key, spec 05 §7.1).</summary>
    NotConfigured,
}

/// <summary>
/// Exception of every metadata source call. Message format "{SourceName} encountered a {Category} error. {Description}"
/// (spec 05 §3.2); NEVER contains the API key (T16: redact <c>api_key=[^&amp;\s]*</c>). Maps to <see cref="OperationStatus.FetchFailed"/>
/// or <see cref="OperationStatus.RateLimited"/> (never NoMatch, #692, SRC-27).
/// </summary>
public sealed class MetadataSourceException : ComicBaeqqerException
{
    /// <summary>Creates the exception.</summary>
    public MetadataSourceException(string sourceName, MetadataSourceErrorKind kind, string description, Exception? inner = null)
        : base($"{sourceName} encountered a {CategoryOf(kind)} error. {description}", null, kind == MetadataSourceErrorKind.RateLimit ? OperationStatus.RateLimited : OperationStatus.FetchFailed, inner)
    {
        SourceName = sourceName;
        Kind = kind;
        Description = description;
    }

    /// <summary>Display name of the source.</summary>
    public string SourceName { get; }

    /// <summary>Error kind.</summary>
    public MetadataSourceErrorKind Kind { get; }

    /// <summary>Description part of the message.</summary>
    public string Description { get; }

    /// <summary>"General", "Network", "Data" or "Other" (Python code_name).</summary>
    public string Category => CategoryOf(Kind);

    private static string CategoryOf(MetadataSourceErrorKind kind) => kind switch
    {
        MetadataSourceErrorKind.General => "General",
        MetadataSourceErrorKind.DataUnexpected or MetadataSourceErrorKind.DataMalformed or MetadataSourceErrorKind.DataMissing => "Data",
        MetadataSourceErrorKind.NotConfigured => "Other",
        _ => "Network",
    };
}
