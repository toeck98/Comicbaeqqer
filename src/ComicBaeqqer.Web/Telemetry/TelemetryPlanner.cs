namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Turns validated options into the effective <see cref="TelemetryPlan"/> (plan 10 rules): local directory, endpoint
/// resolution, preset handling, authentication and TLS checks, and the fallback to local storage when server mode is not
/// usable. Never throws.
/// </summary>
public static class TelemetryPlanner
{
    /// <summary>Directory name below the data directory.</summary>
    public const string DefaultDirectoryName = "telemetry";

    /// <summary>Creates the plan.</summary>
    /// <param name="load">Result of <see cref="TelemetryOptionsLoader.Load"/>.</param>
    /// <param name="dataDirectory">Absolute data directory.</param>
    public static TelemetryPlan Create(TelemetryOptionsLoadResult load, string dataDirectory)
    {
        var options = load.Options;
        var warnings = new List<string>(load.Warnings);
        var notes = new List<string>();
        var plan = new TelemetryPlan(options)
        {
            Enabled = options.Enabled,
            RequestedMode = string.Equals(options.Mode, "Server", StringComparison.OrdinalIgnoreCase) ? TelemetryMode.Server : TelemetryMode.Local,
            LocalDirectory = ResolveDirectory(options.Local.Directory, dataDirectory),
            LocalMaxBytes = options.Local.MaxSizeMB * 1024L * 1024L,
            LocalMaxAgeDays = options.Local.MaxAgeDays,
        };
        plan.EffectiveMode = plan.RequestedMode;

        var enabledSignals = new HashSet<TelemetrySignal>();
        if (options.Enabled)
        {
            foreach (var signal in Enum.GetValues<TelemetrySignal>())
            {
                if (options.Signals.IsEnabled(signal))
                {
                    enabledSignals.Add(signal);
                }
            }
        }

        plan.EnabledSignals = enabledSignals;
        var preset = TelemetryPresets.Find(options.Server.Preset);
        plan.Preset = preset;
        plan.Transport = ResolveTransport(options.Server.Protocol, preset, warnings);

        if (plan.RequestedMode == TelemetryMode.Local || !options.Enabled)
        {
            plan.LocalSignals = enabledSignals;
        }
        else
        {
            PlanServer(plan, options, preset, enabledSignals, warnings, notes);
        }

        plan.ConfigurationWarnings = warnings;
        plan.Notes = notes;
        return plan;
    }

    /// <summary>Resolves the local directory (empty = default below the data directory, relative = below the data directory).</summary>
    public static string ResolveDirectory(string? configured, string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(Path.Combine(dataDirectory, DefaultDirectoryName));
        }

        var value = configured.Trim();
        return Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(dataDirectory, value));
    }

    private static OtlpTransport ResolveTransport(string? configured, TelemetryPreset preset, List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return preset.DefaultProtocol;
        }

        var transport = string.Equals(configured, "Grpc", StringComparison.OrdinalIgnoreCase) ? OtlpTransport.Grpc : OtlpTransport.HttpProtobuf;
        if (!preset.Supports(transport))
        {
            warnings.Add($"{preset.DisplayName} accepts only HTTP; Protocol Grpc is replaced by HttpProtobuf.");
            return OtlpTransport.HttpProtobuf;
        }

        return transport;
    }

    private static void PlanServer(TelemetryPlan plan, TelemetryOptions options, TelemetryPreset preset, HashSet<TelemetrySignal> enabled, List<string> warnings, List<string> notes)
    {
        var server = options.Server;
        var baseEndpoint = TelemetryEndpoint.ResolveBase(server.Endpoint, plan.Transport, preset);
        var perSignal = new Dictionary<TelemetrySignal, EndpointResolution>();
        foreach (var signal in Enum.GetValues<TelemetrySignal>())
        {
            perSignal[signal] = TelemetryEndpoint.ResolveBase(server.SignalEndpoints.Get(signal), plan.Transport, preset);
        }

        var anySignalEndpoint = perSignal.Values.Any(r => !r.Empty);
        string? failure = null;
        var reason = TelemetryFallbackReason.None;

        if (!baseEndpoint.Empty && !baseEndpoint.IsValid)
        {
            reason = TelemetryFallbackReason.InvalidEndpoint;
            failure = "Endpoint: " + baseEndpoint.Error;
        }
        else if (perSignal.Any(p => !p.Value.Empty && !p.Value.IsValid))
        {
            var bad = perSignal.First(p => !p.Value.Empty && !p.Value.IsValid);
            reason = TelemetryFallbackReason.InvalidEndpoint;
            failure = "SignalEndpoints:" + bad.Key + ": " + bad.Value.Error;
        }
        else if (baseEndpoint.Empty && !anySignalEndpoint)
        {
            reason = TelemetryFallbackReason.NoEndpoint;
            failure = "No Server:Endpoint configured";
        }

        AuthenticationResult? auth = null;
        if (reason == TelemetryFallbackReason.None)
        {
            auth = TelemetryAuthentication.Build(server.Authentication, preset);
            if (!auth.IsComplete)
            {
                reason = TelemetryFallbackReason.IncompleteAuthentication;
                failure = auth.Error;
            }
        }

        TelemetryTlsMaterial? tls = null;
        if (reason == TelemetryFallbackReason.None)
        {
            tls = TelemetryTlsMaterial.TryLoad(server.Tls, out var tlsError);
            if (tls is null)
            {
                reason = TelemetryFallbackReason.InvalidTls;
                failure = tlsError;
            }
        }

        if (reason != TelemetryFallbackReason.None)
        {
            plan.EffectiveMode = TelemetryMode.Local;
            plan.Fallback = reason;
            plan.FallbackDetail = failure;
            plan.LocalSignals = enabled;
            return;
        }

        plan.Authentication = auth!;
        plan.Tls = tls!;

        var targets = new Dictionary<TelemetrySignal, TelemetryServerTarget>();
        var local = new HashSet<TelemetrySignal>();
        var discarded = new HashSet<TelemetrySignal>();
        foreach (var signal in enabled)
        {
            var explicitAddress = perSignal[signal];
            var accepted = preset.Accepts(signal) || explicitAddress.IsValid;
            Uri? target = null;
            if (explicitAddress.IsValid)
            {
                target = TelemetryEndpoint.BuildSignalUri(explicitAddress.Uri!, signal, plan.Transport, preset, isSignalAddress: true);
            }
            else if (accepted && baseEndpoint.IsValid)
            {
                target = TelemetryEndpoint.BuildSignalUri(baseEndpoint.Uri!, signal, plan.Transport, preset, isSignalAddress: false);
            }

            if (target is not null)
            {
                targets[signal] = new TelemetryServerTarget(signal, target, plan.Transport);
            }
            else if (!accepted)
            {
                notes.Add($"{preset.DisplayName} nimmt keine {SignalName(signal)} an – {SignalName(signal)} werden " + (server.AlsoWriteLocal.Enabled ? "lokal gespeichert." : "verworfen."));
            }
            else
            {
                warnings.Add($"No address for {signal}: Server:Endpoint is empty and SignalEndpoints:{signal} is not set.");
                notes.Add($"Für {SignalName(signal)} ist keine Serveradresse angegeben – sie werden " + (server.AlsoWriteLocal.Enabled ? "lokal gespeichert." : "verworfen."));
            }

            if (server.AlsoWriteLocal.Enabled)
            {
                local.Add(signal);
            }
            else if (target is null)
            {
                discarded.Add(signal);
            }
        }

        plan.ServerTargets = targets;
        plan.LocalSignals = local;
        plan.DiscardedSignals = discarded;
        if (server.AlsoWriteLocal.Enabled)
        {
            plan.LocalMaxAgeDays = server.AlsoWriteLocal.MaxAgeDays;
        }
    }

    /// <summary>German plural noun of a signal for UI texts.</summary>
    public static string SignalName(TelemetrySignal signal) => signal switch
    {
        TelemetrySignal.Logs => "Logs",
        TelemetrySignal.Traces => "Traces",
        _ => "Metriken",
    };
}
