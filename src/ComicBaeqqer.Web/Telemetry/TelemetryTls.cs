using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// TLS material of the telemetry server connection: optional own certification authority and optional client certificate
/// (mTLS). Verification can not be switched off; with a CA file the server certificate must chain to that CA and the host
/// name must still match.
/// </summary>
public sealed class TelemetryTlsMaterial : IDisposable
{
    /// <summary>No custom TLS material (system trust store, no client certificate).</summary>
    public static TelemetryTlsMaterial Empty { get; } = new(null, null);

    private readonly X509Certificate2Collection? _authorities;
    private readonly X509Certificate2? _client;

    private TelemetryTlsMaterial(X509Certificate2Collection? authorities, X509Certificate2? client)
    {
        _authorities = authorities;
        _client = client;
    }

    /// <summary>Whether a custom CA is configured.</summary>
    public bool HasCustomAuthority => _authorities is { Count: > 0 };

    /// <summary>Whether a client certificate is configured.</summary>
    public bool HasClientCertificate => _client is not null;

    /// <summary>
    /// Loads the configured files. Returns null and an English error (no secrets, file names only) when a file is missing or
    /// not a valid PEM/certificate.
    /// </summary>
    public static TelemetryTlsMaterial? TryLoad(TelemetryTlsOptions options, out string? error)
    {
        error = null;
        X509Certificate2Collection? authorities = null;
        X509Certificate2? client = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(options.CaCertificateFile))
            {
                var path = options.CaCertificateFile.Trim();
                if (!File.Exists(path))
                {
                    error = "CaCertificateFile does not exist";
                    return null;
                }

                authorities = [];
                authorities.ImportFromPemFile(path);
                if (authorities.Count == 0)
                {
                    error = "CaCertificateFile contains no certificate";
                    return null;
                }
            }

            if (!string.IsNullOrWhiteSpace(options.ClientCertificateFile))
            {
                var certPath = options.ClientCertificateFile.Trim();
                var keyPath = string.IsNullOrWhiteSpace(options.ClientKeyFile) ? null : options.ClientKeyFile.Trim();
                if (!File.Exists(certPath))
                {
                    error = "ClientCertificateFile does not exist";
                    return null;
                }

                if (keyPath is not null && !File.Exists(keyPath))
                {
                    error = "ClientKeyFile does not exist";
                    return null;
                }

                using var pem = X509Certificate2.CreateFromPemFile(certPath, keyPath);
                // Re-import through PFX so that the private key is usable by SslStream on Windows.
                client = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pfx), null);
            }
            else if (!string.IsNullOrWhiteSpace(options.ClientKeyFile))
            {
                error = "ClientKeyFile needs ClientCertificateFile";
                return null;
            }
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = "A TLS certificate file could not be read (" + ex.GetType().Name + ")";
            client?.Dispose();
            return null;
        }

        return authorities is null && client is null ? Empty : new TelemetryTlsMaterial(authorities, client);
    }

    /// <summary>Creates an <see cref="HttpMessageHandler"/> that applies this material (and the system defaults otherwise).</summary>
    public HttpMessageHandler CreateHandler()
    {
        var handler = new SocketsHttpHandler
        {
            // The OTLP exporter reuses the connection for all exports.
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            EnableMultipleHttp2Connections = true,
        };
        if (_client is not null)
        {
            handler.SslOptions.ClientCertificates = [_client];
        }

        if (HasCustomAuthority)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) => Validate(certificate, errors);
        }

        return handler;
    }

    /// <summary>
    /// Validation with the custom CA: the host name must match; chain errors are re-evaluated against the custom trust store.
    /// </summary>
    internal bool Validate(X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null || _authorities is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return false;
        }

        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(_authorities);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        return chain.Build(leaf);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (ReferenceEquals(this, Empty))
        {
            return;
        }

        _client?.Dispose();
        if (_authorities is not null)
        {
            foreach (var cert in _authorities)
            {
                cert.Dispose();
            }
        }
    }
}
