namespace ComicBaeqqer.Web.Telemetry;

/// <summary>Where telemetry goes (<c>ComicBaeqqer:Telemetry:Mode</c>).</summary>
public enum TelemetryMode
{
    /// <summary>OTLP JSON files in the local telemetry directory.</summary>
    Local,

    /// <summary>OTLP export to a telemetry server.</summary>
    Server,
}

/// <summary>OTLP transport protocol.</summary>
public enum OtlpTransport
{
    /// <summary>OTLP over gRPC (default port 4317).</summary>
    Grpc,

    /// <summary>OTLP over HTTP with protobuf bodies (default port 4318).</summary>
    HttpProtobuf,
}

/// <summary>Telemetry signal.</summary>
public enum TelemetrySignal
{
    /// <summary>Log records.</summary>
    Logs,

    /// <summary>Traces (spans).</summary>
    Traces,

    /// <summary>Metrics.</summary>
    Metrics,
}

/// <summary>Authentication variant for the telemetry server.</summary>
public enum TelemetryAuthType
{
    /// <summary>No authentication.</summary>
    None,

    /// <summary><c>Authorization: Bearer &lt;Token&gt;</c>.</summary>
    Bearer,

    /// <summary>Custom header carrying the token (for example <c>X-Seq-ApiKey</c>).</summary>
    ApiKeyHeader,

    /// <summary>HTTP basic authentication.</summary>
    Basic,

    /// <summary>Free header list.</summary>
    Headers,
}

/// <summary>
/// Raw telemetry configuration (<c>ComicBaeqqer:Telemetry</c>, plan 10). Enum-like values are kept as strings so that invalid
/// values can be reported and replaced by defaults instead of crashing (see <see cref="TelemetryOptionsLoader"/>).
/// </summary>
public sealed class TelemetryOptions
{
    /// <summary>Configuration section path below the configuration root.</summary>
    public const string SectionPath = "ComicBaeqqer:Telemetry";

    /// <summary>false = no OpenTelemetry output (the normal log stays).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>"Local" or "Server".</summary>
    public string Mode { get; set; } = "Local";

    /// <summary>Signals to produce.</summary>
    public TelemetrySignalsOptions Signals { get; set; } = new();

    /// <summary>Service name shown in the telemetry server.</summary>
    public string ServiceName { get; set; } = "ComicBaeqqer";

    /// <summary>Minimum log level forwarded to OpenTelemetry.</summary>
    public string MinimumLogLevel { get; set; } = "Information";

    /// <summary>Local storage settings.</summary>
    public TelemetryLocalOptions Local { get; set; } = new();

    /// <summary>Server settings.</summary>
    public TelemetryServerOptions Server { get; set; } = new();

    /// <summary>Fraction of recorded traces (1.0 = all).</summary>
    public double TraceSampling { get; set; } = 1.0;

    /// <summary>Include file names in telemetry (false = hash only).</summary>
    public bool IncludeFileNames { get; set; } = true;
}

/// <summary>Enabled signals.</summary>
public sealed class TelemetrySignalsOptions
{
    /// <summary>Logs.</summary>
    public bool Logs { get; set; } = true;

    /// <summary>Traces.</summary>
    public bool Traces { get; set; } = true;

    /// <summary>Metrics.</summary>
    public bool Metrics { get; set; } = true;

    /// <summary>Whether <paramref name="signal"/> is enabled.</summary>
    public bool IsEnabled(TelemetrySignal signal) => signal switch
    {
        TelemetrySignal.Logs => Logs,
        TelemetrySignal.Traces => Traces,
        _ => Metrics,
    };
}

/// <summary>Local storage settings.</summary>
public sealed class TelemetryLocalOptions
{
    /// <summary>Empty = <c>&lt;DataDirectory&gt;/telemetry</c>.</summary>
    public string Directory { get; set; } = "";

    /// <summary>Total size limit in MB (0 = unlimited).</summary>
    public int MaxSizeMB { get; set; } = 500;

    /// <summary>Retention in days (0 = unlimited).</summary>
    public int MaxAgeDays { get; set; } = 14;
}

/// <summary>Server settings.</summary>
public sealed class TelemetryServerOptions
{
    /// <summary>Preset name.</summary>
    public string Preset { get; set; } = "Generic";

    /// <summary>Server address (IP, IP:port, host, URL).</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>"" = preset default, "Grpc" or "HttpProtobuf".</summary>
    public string Protocol { get; set; } = "";

    /// <summary>Optional address per signal.</summary>
    public TelemetrySignalEndpointsOptions SignalEndpoints { get; set; } = new();

    /// <summary>Authentication.</summary>
    public TelemetryAuthenticationOptions Authentication { get; set; } = new();

    /// <summary>TLS.</summary>
    public TelemetryTlsOptions Tls { get; set; } = new();

    /// <summary>Export timeout.</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>Warn when exports fail longer than this many minutes.</summary>
    public int WarnAfterFailureMinutes { get; set; } = 5;

    /// <summary>Additional local copy.</summary>
    public TelemetryAlsoLocalOptions AlsoWriteLocal { get; set; } = new();
}

/// <summary>Per signal addresses.</summary>
public sealed class TelemetrySignalEndpointsOptions
{
    /// <summary>Logs address.</summary>
    public string Logs { get; set; } = "";

    /// <summary>Traces address.</summary>
    public string Traces { get; set; } = "";

    /// <summary>Metrics address.</summary>
    public string Metrics { get; set; } = "";

    /// <summary>Address of <paramref name="signal"/>.</summary>
    public string Get(TelemetrySignal signal) => signal switch
    {
        TelemetrySignal.Logs => Logs,
        TelemetrySignal.Traces => Traces,
        _ => Metrics,
    };
}

/// <summary>Authentication settings. Secrets are never logged or shown (see <see cref="TelemetryRedactor"/>).</summary>
public sealed class TelemetryAuthenticationOptions
{
    /// <summary>None, Bearer, ApiKeyHeader, Basic or Headers.</summary>
    public string Type { get; set; } = "None";

    /// <summary>Secret token (Bearer, ApiKeyHeader).</summary>
    public string Token { get; set; } = "";

    /// <summary>Header name (ApiKeyHeader).</summary>
    public string HeaderName { get; set; } = "";

    /// <summary>User name (Basic).</summary>
    public string Username { get; set; } = "";

    /// <summary>Secret password (Basic).</summary>
    public string Password { get; set; } = "";

    /// <summary>Free headers "Name=Value,Name2=Value2".</summary>
    public string Headers { get; set; } = "";
}

/// <summary>TLS settings (verification can not be disabled).</summary>
public sealed class TelemetryTlsOptions
{
    /// <summary>Own certification authority (PEM).</summary>
    public string CaCertificateFile { get; set; } = "";

    /// <summary>Client certificate for mTLS (PEM).</summary>
    public string ClientCertificateFile { get; set; } = "";

    /// <summary>Client key (PEM), empty when contained in the certificate file.</summary>
    public string ClientKeyFile { get; set; } = "";
}

/// <summary>Additional local copy in server mode.</summary>
public sealed class TelemetryAlsoLocalOptions
{
    /// <summary>Also write locally.</summary>
    public bool Enabled { get; set; }

    /// <summary>Retention in days (0 = unlimited).</summary>
    public int MaxAgeDays { get; set; } = 14;
}
