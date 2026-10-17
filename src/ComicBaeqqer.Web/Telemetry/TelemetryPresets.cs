namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Backend preset (plan 10 table). Pure data: default protocol and ports, HTTP paths per signal, accepted signals, typical
/// authentication. Every value can be overridden in <c>appsettings.json</c>.
/// </summary>
/// <param name="Name">Preset name as used in <c>Server:Preset</c>.</param>
/// <param name="DisplayName">Product name for messages.</param>
/// <param name="DefaultProtocol">Protocol when <c>Server:Protocol</c> is empty.</param>
/// <param name="GrpcPort">Default gRPC port (0 = gRPC not offered, HTTP is used).</param>
/// <param name="HttpPort">Default HTTP port.</param>
/// <param name="LogsPath">HTTP path for logs (null = signal not accepted).</param>
/// <param name="TracesPath">HTTP path for traces (null = signal not accepted).</param>
/// <param name="MetricsPath">HTTP path for metrics (null = signal not accepted).</param>
/// <param name="ApiKeyHeaderName">Default header name for <see cref="TelemetryAuthType.ApiKeyHeader"/>.</param>
public sealed record TelemetryPreset(
    string Name,
    string DisplayName,
    OtlpTransport DefaultProtocol,
    int GrpcPort,
    int HttpPort,
    string? LogsPath,
    string? TracesPath,
    string? MetricsPath,
    string? ApiKeyHeaderName = null)
{
    /// <summary>HTTP path of <paramref name="signal"/>, null when the backend does not accept it.</summary>
    public string? PathOf(TelemetrySignal signal) => signal switch
    {
        TelemetrySignal.Logs => LogsPath,
        TelemetrySignal.Traces => TracesPath,
        _ => MetricsPath,
    };

    /// <summary>Whether the backend accepts <paramref name="signal"/>.</summary>
    public bool Accepts(TelemetrySignal signal) => PathOf(signal) is not null;

    /// <summary>Whether this backend can be reached with <paramref name="transport"/>.</summary>
    public bool Supports(OtlpTransport transport) => transport == OtlpTransport.HttpProtobuf || GrpcPort > 0;

    /// <summary>Default port for <paramref name="transport"/>.</summary>
    public int PortFor(OtlpTransport transport) => transport == OtlpTransport.Grpc ? GrpcPort : HttpPort;

    /// <summary>Signals this backend does not accept.</summary>
    public IEnumerable<TelemetrySignal> Unsupported() => Enum.GetValues<TelemetrySignal>().Where(s => !Accepts(s));
}

/// <summary>The preset table.</summary>
public static class TelemetryPresets
{
    /// <summary>Generic OTLP receiver.</summary>
    public static readonly TelemetryPreset Generic = new("Generic", "OTLP", OtlpTransport.Grpc, 4317, 4318, "/v1/logs", "/v1/traces", "/v1/metrics");

    /// <summary>OpenTelemetry Collector.</summary>
    public static readonly TelemetryPreset Collector = Generic with { Name = "Collector", DisplayName = "OpenTelemetry Collector" };

    /// <summary>Grafana Alloy (forwards to Loki/Tempo/Mimir).</summary>
    public static readonly TelemetryPreset Alloy = Generic with { Name = "Alloy", DisplayName = "Grafana Alloy" };

    /// <summary>Jaeger (traces only).</summary>
    public static readonly TelemetryPreset Jaeger = new("Jaeger", "Jaeger", OtlpTransport.Grpc, 4317, 4318, null, "/v1/traces", null);

    /// <summary>Grafana Tempo (traces only).</summary>
    public static readonly TelemetryPreset Tempo = new("Tempo", "Tempo", OtlpTransport.Grpc, 4317, 4318, null, "/v1/traces", null);

    /// <summary>Grafana Loki OTLP endpoint (logs only, HTTP).</summary>
    public static readonly TelemetryPreset Loki = new("Loki", "Loki", OtlpTransport.HttpProtobuf, 0, 3100, "/otlp/v1/logs", null, null);

    /// <summary>Seq (logs and traces, HTTP, API key header).</summary>
    public static readonly TelemetryPreset Seq = new("Seq", "Seq", OtlpTransport.HttpProtobuf, 0, 5341, "/ingest/otlp/v1/logs", "/ingest/otlp/v1/traces", null, "X-Seq-ApiKey");

    /// <summary>Elastic APM / OTLP intake (all signals, port 8200).</summary>
    public static readonly TelemetryPreset Elastic = new("Elastic", "Elastic", OtlpTransport.Grpc, 8200, 8200, "/v1/logs", "/v1/traces", "/v1/metrics", "Authorization");

    /// <summary>All presets.</summary>
    public static IReadOnlyList<TelemetryPreset> All { get; } = [Generic, Collector, Alloy, Jaeger, Tempo, Loki, Seq, Elastic];

    /// <summary>Finds a preset by name (case-insensitive); unknown names give <see cref="Generic"/>.</summary>
    public static TelemetryPreset Find(string? name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Generic;
}
