using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>Result of <see cref="TelemetryOptionsLoader.Load"/>.</summary>
/// <param name="Options">Validated options (invalid values replaced by defaults).</param>
/// <param name="Warnings">One English line per replaced value (no secrets).</param>
public sealed record TelemetryOptionsLoadResult(TelemetryOptions Options, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads and validates <c>ComicBaeqqer:Telemetry</c>. Never throws: an unparsable or out-of-range value is replaced by its
/// default and reported as a warning (plan 10, invalid configuration never crashes).
/// </summary>
public static class TelemetryOptionsLoader
{
    private static readonly string[] ModeNames = ["Local", "Server"];
    private static readonly string[] ProtocolNames = ["", "Grpc", "HttpProtobuf"];
    private static readonly string[] LevelNames = ["Trace", "Debug", "Information", "Warning", "Error", "Critical"];

    /// <summary>Loads the options from <paramref name="configuration"/> (root configuration).</summary>
    public static TelemetryOptionsLoadResult Load(IConfiguration configuration)
    {
        var warnings = new List<string>();
        var options = new TelemetryOptions();
        try
        {
            var section = configuration.GetSection(TelemetryOptions.SectionPath);
            if (!section.Exists())
            {
                return new TelemetryOptionsLoadResult(options, warnings);
            }

            var r = new Reader(section, warnings, TelemetryOptions.SectionPath);
            options.Enabled = r.Bool("Enabled", options.Enabled);
            options.Mode = r.Choice("Mode", options.Mode, ModeNames);
            options.ServiceName = r.Text("ServiceName", options.ServiceName, allowEmpty: false);
            options.MinimumLogLevel = r.Choice("MinimumLogLevel", options.MinimumLogLevel, LevelNames);
            options.TraceSampling = r.Double("TraceSampling", options.TraceSampling, 0, 1);
            options.IncludeFileNames = r.Bool("IncludeFileNames", options.IncludeFileNames);

            var signals = r.Sub("Signals");
            options.Signals.Logs = signals.Bool("Logs", true);
            options.Signals.Traces = signals.Bool("Traces", true);
            options.Signals.Metrics = signals.Bool("Metrics", true);

            var local = r.Sub("Local");
            options.Local.Directory = local.Text("Directory", "", allowEmpty: true);
            options.Local.MaxSizeMB = local.Int("MaxSizeMB", options.Local.MaxSizeMB, 0, 10_000_000);
            options.Local.MaxAgeDays = local.Int("MaxAgeDays", options.Local.MaxAgeDays, 0, 36_500);

            var server = r.Sub("Server");
            options.Server.Preset = server.Choice("Preset", options.Server.Preset, TelemetryPresets.All.Select(p => p.Name).ToArray());
            options.Server.Endpoint = server.Text("Endpoint", "", allowEmpty: true);
            options.Server.Protocol = server.Choice("Protocol", "", ProtocolNames);
            options.Server.TimeoutSeconds = server.Int("TimeoutSeconds", options.Server.TimeoutSeconds, 1, 3600);
            options.Server.WarnAfterFailureMinutes = server.Int("WarnAfterFailureMinutes", options.Server.WarnAfterFailureMinutes, 0, 100_000);

            var endpoints = server.Sub("SignalEndpoints");
            options.Server.SignalEndpoints.Logs = endpoints.Text("Logs", "", allowEmpty: true);
            options.Server.SignalEndpoints.Traces = endpoints.Text("Traces", "", allowEmpty: true);
            options.Server.SignalEndpoints.Metrics = endpoints.Text("Metrics", "", allowEmpty: true);

            var auth = server.Sub("Authentication");
            // An unknown authentication type is NOT replaced by "None" (that would silently send without credentials);
            // it is kept and treated as incomplete authentication by the planner (fallback to local).
            options.Server.Authentication.Type = auth.Text("Type", "None", allowEmpty: true);
            options.Server.Authentication.Token = auth.Text("Token", "", allowEmpty: true);
            options.Server.Authentication.HeaderName = auth.Text("HeaderName", "", allowEmpty: true);
            options.Server.Authentication.Username = auth.Text("Username", "", allowEmpty: true);
            options.Server.Authentication.Password = auth.Text("Password", "", allowEmpty: true);
            options.Server.Authentication.Headers = auth.Text("Headers", "", allowEmpty: true);

            var tls = server.Sub("Tls");
            options.Server.Tls.CaCertificateFile = tls.Text("CaCertificateFile", "", allowEmpty: true);
            options.Server.Tls.ClientCertificateFile = tls.Text("ClientCertificateFile", "", allowEmpty: true);
            options.Server.Tls.ClientKeyFile = tls.Text("ClientKeyFile", "", allowEmpty: true);

            var also = server.Sub("AlsoWriteLocal");
            options.Server.AlsoWriteLocal.Enabled = also.Bool("Enabled", false);
            options.Server.AlsoWriteLocal.MaxAgeDays = also.Int("MaxAgeDays", options.Server.AlsoWriteLocal.MaxAgeDays, 0, 36_500);
        }
        catch (Exception ex)
        {
            warnings.Add("The telemetry configuration could not be read (" + ex.GetType().Name + "); defaults are used.");
            return new TelemetryOptionsLoadResult(new TelemetryOptions(), warnings);
        }

        return new TelemetryOptionsLoadResult(options, warnings);
    }

    /// <summary>Parses a log level name (case-insensitive); falls back to Information.</summary>
    public static Microsoft.Extensions.Logging.LogLevel ParseLogLevel(string? value) =>
        Enum.TryParse<Microsoft.Extensions.Logging.LogLevel>(value, true, out var level) && level != Microsoft.Extensions.Logging.LogLevel.None
            ? level
            : Microsoft.Extensions.Logging.LogLevel.Information;

    private sealed class Reader(IConfiguration section, List<string> warnings, string path)
    {
        public Reader Sub(string name) => new(section.GetSection(name), warnings, path + ":" + name);

        public bool Bool(string key, bool fallback)
        {
            var raw = section[key];
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            if (bool.TryParse(raw.Trim(), out var value))
            {
                return value;
            }

            warnings.Add($"{path}:{key} is not true/false; default {fallback.ToString().ToLowerInvariant()} is used.");
            return fallback;
        }

        public int Int(string key, int fallback, int min, int max)
        {
            var raw = section[key];
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
            {
                return value;
            }

            warnings.Add($"{path}:{key} must be a whole number from {min} to {max}; default {fallback} is used.");
            return fallback;
        }

        public double Double(string key, double fallback, double min, double max)
        {
            var raw = section[key];
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !double.IsNaN(value) && value >= min && value <= max)
            {
                return value;
            }

            warnings.Add($"{path}:{key} must be a number from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}; default {fallback.ToString(CultureInfo.InvariantCulture)} is used.");
            return fallback;
        }

        public string Text(string key, string fallback, bool allowEmpty)
        {
            var raw = section[key];
            if (raw is null)
            {
                return fallback;
            }

            raw = raw.Trim();
            if (raw.Length == 0 && !allowEmpty)
            {
                warnings.Add($"{path}:{key} must not be empty; default \"{fallback}\" is used.");
                return fallback;
            }

            return raw;
        }

        public string Choice(string key, string fallback, string[] allowed)
        {
            var raw = section[key];
            if (raw is null)
            {
                return fallback;
            }

            raw = raw.Trim();
            var match = allowed.FirstOrDefault(a => string.Equals(a, raw, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }

            warnings.Add($"{path}:{key} has the unknown value \"{raw}\" (allowed: {string.Join(", ", allowed.Where(a => a.Length > 0))}); default \"{fallback}\" is used.");
            return fallback;
        }
    }
}
