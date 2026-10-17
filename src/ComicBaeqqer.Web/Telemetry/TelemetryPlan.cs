namespace ComicBaeqqer.Web.Telemetry;

/// <summary>Why server mode fell back to local storage.</summary>
public enum TelemetryFallbackReason
{
    /// <summary>No fallback.</summary>
    None,

    /// <summary>Server mode without any endpoint.</summary>
    NoEndpoint,

    /// <summary>Endpoint could not be resolved.</summary>
    InvalidEndpoint,

    /// <summary>Authentication chosen but incomplete or unknown.</summary>
    IncompleteAuthentication,

    /// <summary>TLS file missing or unreadable.</summary>
    InvalidTls,
}

/// <summary>Where one signal is sent on the server.</summary>
/// <param name="Signal">The signal.</param>
/// <param name="Endpoint">Full address (path included for HTTP).</param>
/// <param name="Transport">Protocol.</param>
public sealed record TelemetryServerTarget(TelemetrySignal Signal, Uri Endpoint, OtlpTransport Transport);

/// <summary>
/// Effective telemetry configuration derived from <see cref="TelemetryOptions"/> by <see cref="TelemetryPlanner"/>: what is
/// written where, whether a fallback happened and why. <see cref="ToString"/> never contains secrets.
/// </summary>
public sealed class TelemetryPlan
{
    internal TelemetryPlan(TelemetryOptions options)
    {
        Options = options;
    }

    /// <summary>The validated raw options (contain secrets; internal on purpose).</summary>
    internal TelemetryOptions Options { get; }

    /// <summary>Authentication headers (secret values; internal on purpose).</summary>
    internal AuthenticationResult Authentication { get; set; } = new(TelemetryAuthType.None, [], null);

    /// <summary>TLS material for the server connection.</summary>
    internal TelemetryTlsMaterial Tls { get; set; } = TelemetryTlsMaterial.Empty;

    /// <summary>false = no OpenTelemetry output.</summary>
    public bool Enabled { get; internal set; }

    /// <summary>Mode as configured.</summary>
    public TelemetryMode RequestedMode { get; internal set; }

    /// <summary>Mode in effect (Local after a fallback).</summary>
    public TelemetryMode EffectiveMode { get; internal set; }

    /// <summary>Reason of the fallback, <see cref="TelemetryFallbackReason.None"/> otherwise.</summary>
    public TelemetryFallbackReason Fallback { get; internal set; }

    /// <summary>English detail of the fallback (no secrets).</summary>
    public string? FallbackDetail { get; internal set; }

    /// <summary>Preset in use.</summary>
    public TelemetryPreset Preset { get; internal set; } = TelemetryPresets.Generic;

    /// <summary>Protocol in use for the server.</summary>
    public OtlpTransport Transport { get; internal set; }

    /// <summary>Signals enabled by configuration (empty when disabled).</summary>
    public IReadOnlySet<TelemetrySignal> EnabledSignals { get; internal set; } = new HashSet<TelemetrySignal>();

    /// <summary>Signals written to local files.</summary>
    public IReadOnlySet<TelemetrySignal> LocalSignals { get; internal set; } = new HashSet<TelemetrySignal>();

    /// <summary>Signals sent to the server with their target.</summary>
    public IReadOnlyDictionary<TelemetrySignal, TelemetryServerTarget> ServerTargets { get; internal set; } = new Dictionary<TelemetrySignal, TelemetryServerTarget>();

    /// <summary>Absolute local directory.</summary>
    public string LocalDirectory { get; internal set; } = "";

    /// <summary>Local size limit in bytes (0 = unlimited).</summary>
    public long LocalMaxBytes { get; internal set; }

    /// <summary>Local retention in days (0 = unlimited).</summary>
    public int LocalMaxAgeDays { get; internal set; }

    /// <summary>Service name.</summary>
    public string ServiceName => Options.ServiceName;

    /// <summary>Minimum log level.</summary>
    public Microsoft.Extensions.Logging.LogLevel MinimumLogLevel => TelemetryOptionsLoader.ParseLogLevel(Options.MinimumLogLevel);

    /// <summary>Trace sampling ratio.</summary>
    public double TraceSampling => Options.TraceSampling;

    /// <summary>Include file names in telemetry.</summary>
    public bool IncludeFileNames => Options.IncludeFileNames;

    /// <summary>Export timeout.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(Options.Server.TimeoutSeconds);

    /// <summary>Warn after this long without a successful export (zero = immediately).</summary>
    public TimeSpan WarnAfter => TimeSpan.FromMinutes(Options.Server.WarnAfterFailureMinutes);

    /// <summary>Whether any signal goes to the server.</summary>
    public bool UsesServer => ServerTargets.Count > 0;

    /// <summary>Whether any signal is written locally.</summary>
    public bool UsesLocal => LocalSignals.Count > 0;

    /// <summary>Whether anything at all is produced.</summary>
    public bool Active => Enabled && (UsesServer || UsesLocal);

    /// <summary>Warnings about replaced invalid values (English, no secrets).</summary>
    public IReadOnlyList<string> ConfigurationWarnings { get; internal set; } = [];

    /// <summary>Notes about signals the backend does not accept (German, for the settings page).</summary>
    public IReadOnlyList<string> Notes { get; internal set; } = [];

    /// <summary>Signals enabled but written nowhere (backend does not accept them and no local copy).</summary>
    public IReadOnlySet<TelemetrySignal> DiscardedSignals { get; internal set; } = new HashSet<TelemetrySignal>();

    /// <summary>Description without secrets.</summary>
    public override string ToString() =>
        $"Telemetry enabled={Enabled} requested={RequestedMode} effective={EffectiveMode} fallback={Fallback} preset={Preset.Name} protocol={Transport} " +
        $"local=[{string.Join(",", LocalSignals)}] server=[{string.Join(",", ServerTargets.Values.Select(t => t.Signal + "=" + TelemetryEndpoint.Display(t.Endpoint)))}] " +
        $"auth={Authentication.Describe()} dir={LocalDirectory}";
}
