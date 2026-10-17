using ComicBaeqqer.Web.Telemetry;
using Microsoft.Extensions.Configuration;

namespace ComicBaeqqer.Web.Tests.Telemetry;

/// <summary>Shared helpers of the telemetry tests.</summary>
internal static class TelemetryTestHelper
{
    public static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>("ComicBaeqqer:Telemetry:" + v.Key, v.Value))).Build();

    public static TelemetryPlan Plan(params (string Key, string? Value)[] values) =>
        TelemetryPlanner.Create(TelemetryOptionsLoader.Load(Config(values)), DataDir);

    public static string DataDir { get; } = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cb-tel-data"));

    /// <summary>Reads all lines of a file that the exporters may still hold open for appending (share read/write).</summary>
    public static string[] ReadLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    public static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cb-tel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public sealed class TelemetryOptionsLoaderTests
{
    [Fact]
    public void Missing_section_gives_safe_defaults_without_warnings()
    {
        var result = TelemetryOptionsLoader.Load(new ConfigurationBuilder().Build());

        Assert.True(result.Options.Enabled);
        Assert.Equal("Local", result.Options.Mode);
        Assert.Equal(500, result.Options.Local.MaxSizeMB);
        Assert.Equal(14, result.Options.Local.MaxAgeDays);
        Assert.Equal(10, result.Options.Server.TimeoutSeconds);
        Assert.Equal(5, result.Options.Server.WarnAfterFailureMinutes);
        Assert.False(result.Options.Server.AlsoWriteLocal.Enabled);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Valid_values_are_read_case_insensitively()
    {
        var result = TelemetryOptionsLoader.Load(TelemetryTestHelper.Config(
            ("Enabled", "false"), ("Mode", "server"), ("Server:Preset", "seq"), ("Server:Protocol", "httpprotobuf"),
            ("Local:MaxSizeMB", "0"), ("Local:MaxAgeDays", "0"), ("TraceSampling", "0.25"), ("MinimumLogLevel", "warning")));

        Assert.False(result.Options.Enabled);
        Assert.Equal("Server", result.Options.Mode);
        Assert.Equal("Seq", result.Options.Server.Preset);
        Assert.Equal("HttpProtobuf", result.Options.Server.Protocol);
        Assert.Equal(0, result.Options.Local.MaxSizeMB);
        Assert.Equal(0, result.Options.Local.MaxAgeDays);
        Assert.Equal(0.25, result.Options.TraceSampling);
        Assert.Equal("Warning", result.Options.MinimumLogLevel);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("Mode", "Cloud")]
    [InlineData("Enabled", "maybe")]
    [InlineData("Local:MaxSizeMB", "-5")]
    [InlineData("Local:MaxSizeMB", "lots")]
    [InlineData("Local:MaxAgeDays", "-1")]
    [InlineData("Server:TimeoutSeconds", "0")]
    [InlineData("Server:WarnAfterFailureMinutes", "-3")]
    [InlineData("Server:Protocol", "Carrier-Pigeon")]
    [InlineData("Server:Preset", "Datadog")]
    [InlineData("TraceSampling", "2")]
    [InlineData("TraceSampling", "-0.1")]
    [InlineData("MinimumLogLevel", "Loud")]
    [InlineData("Signals:Logs", "2")]
    public void Invalid_values_never_throw_and_fall_back_to_defaults_with_a_warning(string key, string value)
    {
        var defaults = new TelemetryOptions();

        var result = TelemetryOptionsLoader.Load(TelemetryTestHelper.Config((key, value)));

        Assert.Single(result.Warnings);
        Assert.Contains(key, result.Warnings[0], StringComparison.Ordinal);
        Assert.Equal(defaults.Mode, result.Options.Mode);
        Assert.Equal(defaults.Local.MaxSizeMB, result.Options.Local.MaxSizeMB);
        Assert.Equal(defaults.Server.TimeoutSeconds, result.Options.Server.TimeoutSeconds);
        Assert.Equal(defaults.TraceSampling, result.Options.TraceSampling);
    }

    [Fact]
    public void Unknown_authentication_type_is_kept_so_the_planner_can_fall_back()
    {
        var result = TelemetryOptionsLoader.Load(TelemetryTestHelper.Config(("Server:Authentication:Type", "Kerberos")));

        Assert.Equal("Kerberos", result.Options.Server.Authentication.Type);
    }

    [Fact]
    public void Invalid_mode_leads_to_a_local_plan_and_a_banner_notice()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Cloud"));
        var status = new TelemetryStatus(plan, new ExportFailureTracker());

        Assert.Equal(TelemetryMode.Local, plan.EffectiveMode);
        Assert.Contains(status.GetNotices(), n => n.Key == "config");
    }
}

public sealed class TelemetryEndpointTests
{
    [Theory]
    [InlineData("192.168.1.20", OtlpTransport.Grpc, "http://192.168.1.20:4317/")]
    [InlineData("192.168.1.20", OtlpTransport.HttpProtobuf, "http://192.168.1.20:4318/")]
    [InlineData("192.168.1.20:4317", OtlpTransport.Grpc, "http://192.168.1.20:4317/")]
    [InlineData("192.168.1.20:9999", OtlpTransport.HttpProtobuf, "http://192.168.1.20:9999/")]
    [InlineData("otel.local", OtlpTransport.Grpc, "http://otel.local:4317/")]
    [InlineData("localhost:4318", OtlpTransport.HttpProtobuf, "http://localhost:4318/")]
    [InlineData("https://otel.local:4318", OtlpTransport.HttpProtobuf, "https://otel.local:4318/")]
    [InlineData("https://otel.local", OtlpTransport.HttpProtobuf, "https://otel.local/")]
    [InlineData("http://collector:4317/", OtlpTransport.Grpc, "http://collector:4317/")]
    [InlineData("::1", OtlpTransport.Grpc, "http://[::1]:4317/")]
    [InlineData("[::1]", OtlpTransport.HttpProtobuf, "http://[::1]:4318/")]
    [InlineData("[::1]:5000", OtlpTransport.Grpc, "http://[::1]:5000/")]
    [InlineData("  192.168.1.20  ", OtlpTransport.Grpc, "http://192.168.1.20:4317/")]
    public void Resolves_addresses_and_adds_scheme_and_default_port(string input, OtlpTransport transport, string expected)
    {
        var result = TelemetryEndpoint.ResolveBase(input, transport, TelemetryPresets.Generic);

        Assert.True(result.IsValid, result.Error);
        Assert.Equal(expected, result.Uri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("Loki", "loki.local", "http://loki.local:3100/")]
    [InlineData("Seq", "seq.local", "http://seq.local:5341/")]
    [InlineData("Elastic", "apm.local", "http://apm.local:8200/")]
    [InlineData("Jaeger", "jaeger", "http://jaeger:4317/")]
    public void Preset_default_ports_apply(string presetName, string input, string expected)
    {
        var preset = TelemetryPresets.Find(presetName);

        var result = TelemetryEndpoint.ResolveBase(input, preset.DefaultProtocol, preset);

        Assert.Equal(expected, result.Uri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("ftp://host")]
    [InlineData("http://")]
    [InlineData("host:99999")]
    [InlineData("bad host name")]
    [InlineData("http://user:secret@host:4317")]
    [InlineData("://nothing")]
    [InlineData("http:///path")]
    public void Invalid_addresses_are_rejected_with_a_reason(string input)
    {
        var result = TelemetryEndpoint.ResolveBase(input, OtlpTransport.Grpc, TelemetryPresets.Generic);

        Assert.False(result.IsValid);
        Assert.False(result.Empty);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_input_is_reported_as_empty_not_invalid(string? input)
    {
        var result = TelemetryEndpoint.ResolveBase(input, OtlpTransport.Grpc, TelemetryPresets.Generic);

        Assert.False(result.IsValid);
        Assert.True(result.Empty);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Credentials_in_the_address_are_not_echoed_in_the_error()
    {
        var result = TelemetryEndpoint.ResolveBase("http://user:secret@host", OtlpTransport.Grpc, TelemetryPresets.Generic);

        Assert.DoesNotContain("secret", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Generic", "http://h:4318", "logs", "http://h:4318/v1/logs")]
    [InlineData("Generic", "http://h:4318", "traces", "http://h:4318/v1/traces")]
    [InlineData("Generic", "http://h:4318", "metrics", "http://h:4318/v1/metrics")]
    [InlineData("Loki", "http://h:3100", "logs", "http://h:3100/otlp/v1/logs")]
    [InlineData("Seq", "http://h:5341", "logs", "http://h:5341/ingest/otlp/v1/logs")]
    [InlineData("Seq", "http://h:5341", "traces", "http://h:5341/ingest/otlp/v1/traces")]
    [InlineData("Generic", "http://h:4318/otlp", "traces", "http://h:4318/otlp/v1/traces")]
    [InlineData("Generic", "http://h:4318/otlp/v1/traces", "traces", "http://h:4318/otlp/v1/traces")]
    public void Http_signal_paths_come_from_the_preset_or_extend_a_given_prefix(string presetName, string address, string signalName, string expected)
    {
        var preset = TelemetryPresets.Find(presetName);
        var signal = Enum.Parse<TelemetrySignal>(signalName, true);
        var baseUri = TelemetryEndpoint.ResolveBase(address, OtlpTransport.HttpProtobuf, preset).Uri!;

        var uri = TelemetryEndpoint.BuildSignalUri(baseUri, signal, OtlpTransport.HttpProtobuf, preset, isSignalAddress: false);

        Assert.Equal(expected, uri.AbsoluteUri);
    }

    [Fact]
    public void A_signal_address_with_a_path_is_used_exactly()
    {
        var baseUri = new Uri("http://h:3100/custom/logs-intake");

        var uri = TelemetryEndpoint.BuildSignalUri(baseUri, TelemetrySignal.Logs, OtlpTransport.HttpProtobuf, TelemetryPresets.Loki, isSignalAddress: true);

        Assert.Equal("http://h:3100/custom/logs-intake", uri.AbsoluteUri);
    }

    [Fact]
    public void Grpc_uses_the_base_address_without_a_signal_path()
    {
        var baseUri = new Uri("http://h:4317/");

        var uri = TelemetryEndpoint.BuildSignalUri(baseUri, TelemetrySignal.Traces, OtlpTransport.Grpc, TelemetryPresets.Generic, isSignalAddress: false);

        Assert.Equal("http://h:4317/", uri.AbsoluteUri);
    }
}

public sealed class TelemetryPresetTests
{
    [Theory]
    [InlineData("Generic", "Grpc", 4317, 4318, true, true, true)]
    [InlineData("Collector", "Grpc", 4317, 4318, true, true, true)]
    [InlineData("Alloy", "Grpc", 4317, 4318, true, true, true)]
    [InlineData("Jaeger", "Grpc", 4317, 4318, false, true, false)]
    [InlineData("Tempo", "Grpc", 4317, 4318, false, true, false)]
    [InlineData("Loki", "HttpProtobuf", 0, 3100, true, false, false)]
    [InlineData("Seq", "HttpProtobuf", 0, 5341, true, true, false)]
    [InlineData("Elastic", "Grpc", 8200, 8200, true, true, true)]
    public void Preset_table_matches_plan_10(string name, string protocol, int grpcPort, int httpPort, bool logs, bool traces, bool metrics)
    {
        var preset = TelemetryPresets.Find(name);

        Assert.Equal(name, preset.Name);
        Assert.Equal(Enum.Parse<OtlpTransport>(protocol), preset.DefaultProtocol);
        Assert.Equal(grpcPort, preset.GrpcPort);
        Assert.Equal(httpPort, preset.HttpPort);
        Assert.Equal(logs, preset.Accepts(TelemetrySignal.Logs));
        Assert.Equal(traces, preset.Accepts(TelemetrySignal.Traces));
        Assert.Equal(metrics, preset.Accepts(TelemetrySignal.Metrics));
    }

    [Fact]
    public void Preset_http_paths_are_as_documented()
    {
        Assert.Equal("/otlp/v1/logs", TelemetryPresets.Loki.LogsPath);
        Assert.Equal("/ingest/otlp/v1/logs", TelemetryPresets.Seq.LogsPath);
        Assert.Equal("/ingest/otlp/v1/traces", TelemetryPresets.Seq.TracesPath);
        Assert.Equal("/v1/traces", TelemetryPresets.Jaeger.TracesPath);
        Assert.Equal("X-Seq-ApiKey", TelemetryPresets.Seq.ApiKeyHeaderName);
        Assert.Equal("Authorization", TelemetryPresets.Elastic.ApiKeyHeaderName);
    }

    [Fact]
    public void Unknown_preset_name_gives_generic_and_all_names_are_unique()
    {
        Assert.Same(TelemetryPresets.Generic, TelemetryPresets.Find("nonsense"));
        Assert.Equal(TelemetryPresets.All.Count, TelemetryPresets.All.Select(p => p.Name).Distinct().Count());
        Assert.Equal(8, TelemetryPresets.All.Count);
    }
}
