using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>Result of <see cref="TelemetryEndpoint.ResolveBase"/>.</summary>
/// <param name="Uri">Normalised address (null when invalid or empty).</param>
/// <param name="Error">English reason when <see cref="Uri"/> is null and the input was not empty.</param>
/// <param name="Empty">The input was empty.</param>
public sealed record EndpointResolution(Uri? Uri, string? Error, bool Empty)
{
    /// <summary>The address is usable.</summary>
    public bool IsValid => Uri is not null;
}

/// <summary>
/// Endpoint resolution (plan 10): accepts an IP address, <c>IP:port</c>, host name, <c>host:port</c> or a URL. A bare
/// address gets the scheme <c>http</c> and the default port of the protocol (4317 gRPC / 4318 HTTP, preset specific);
/// a URL with scheme is kept (an explicit scheme without port keeps the scheme's own port).
/// </summary>
public static partial class TelemetryEndpoint
{
    [GeneratedRegex(@":(\d{1,5})$")]
    private static partial Regex PortSuffix();

    /// <summary>Resolves a configured address. Never throws.</summary>
    public static EndpointResolution ResolveBase(string? input, OtlpTransport transport, TelemetryPreset preset)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new EndpointResolution(null, null, true);
        }

        var text = input.Trim();
        try
        {
            if (text.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed))
                {
                    return Invalid("not a valid URL");
                }

                return Validate(parsed);
            }

            // Bare IPv6 address without brackets ("::1", "fe80::1").
            if (!text.Contains('[', StringComparison.Ordinal) && IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                text = "[" + ip + "]";
            }

            var authorityEnd = text.IndexOfAny(['/', '?', '#']);
            var authority = authorityEnd < 0 ? text : text[..authorityEnd];
            var hasPort = PortSuffix().IsMatch(authority);
            if (!Uri.TryCreate("http://" + text, UriKind.Absolute, out var uri))
            {
                return Invalid("not a valid address");
            }

            var checkedUri = Validate(uri);
            if (!checkedUri.IsValid || hasPort)
            {
                return checkedUri;
            }

            var builder = new UriBuilder(checkedUri.Uri!) { Port = preset.PortFor(transport) > 0 ? preset.PortFor(transport) : (transport == OtlpTransport.Grpc ? 4317 : 4318) };
            return new EndpointResolution(builder.Uri, null, false);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            return Invalid("not a valid address");
        }
    }

    /// <summary>
    /// Address a signal is sent to. gRPC uses the base address; HTTP appends the signal path. A base address without path
    /// gets the preset path of the signal; a base address with a path is a prefix to which <c>/v1/&lt;signal&gt;</c> is added
    /// (unless it already ends with it). A per-signal address (<paramref name="isSignalAddress"/>) that carries a path is
    /// used exactly as given.
    /// </summary>
    public static Uri BuildSignalUri(Uri baseUri, TelemetrySignal signal, OtlpTransport transport, TelemetryPreset preset, bool isSignalAddress)
    {
        if (transport == OtlpTransport.Grpc)
        {
            return baseUri;
        }

        var presetPath = preset.PathOf(signal) ?? "/v1/" + signal.ToString().ToLowerInvariant();
        var suffix = "/v1/" + signal.ToString().ToLowerInvariant();
        var path = baseUri.AbsolutePath.TrimEnd('/');
        string newPath;
        if (path.Length == 0)
        {
            newPath = presetPath;
        }
        else if (isSignalAddress || path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            newPath = path;
        }
        else
        {
            newPath = path + suffix;
        }

        return new UriBuilder(baseUri) { Path = newPath, Query = "", Fragment = "" }.Uri;
    }

    /// <summary>Address without credentials, query or fragment for display and logging.</summary>
    public static string Display(Uri uri) => uri.GetLeftPart(UriPartial.Path);

    private static EndpointResolution Validate(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return Invalid("only http and https are supported");
        }

        if (string.IsNullOrEmpty(uri.Host) || Uri.CheckHostName(uri.Host) == UriHostNameType.Unknown)
        {
            return Invalid("the host name is not valid");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return Invalid("credentials in the address are not supported (use Authentication)");
        }

        if (uri.Port is < 1 or > 65535)
        {
            return Invalid("the port must be between 1 and 65535");
        }

        return new EndpointResolution(uri, null, false);
    }

    private static EndpointResolution Invalid(string reason) => new(null, reason, false);
}
