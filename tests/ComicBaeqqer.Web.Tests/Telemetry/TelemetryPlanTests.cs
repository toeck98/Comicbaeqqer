using System.Text;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Web.Tests.Telemetry;

public sealed class TelemetryPlannerTests
{
    private static readonly string DefaultDir = Path.GetFullPath(Path.Combine(TelemetryTestHelper.DataDir, "telemetry"));

    [Fact]
    public void Defaults_write_locally_to_the_telemetry_folder_below_the_data_directory()
    {
        var plan = TelemetryTestHelper.Plan();

        Assert.True(plan.Enabled);
        Assert.Equal(TelemetryMode.Local, plan.EffectiveMode);
        Assert.Equal(TelemetryFallbackReason.None, plan.Fallback);
        Assert.Equal(DefaultDir, plan.LocalDirectory);
        Assert.Equal(3, plan.LocalSignals.Count);
        Assert.False(plan.UsesServer);
        Assert.Equal(500L * 1024 * 1024, plan.LocalMaxBytes);
        Assert.Equal(14, plan.LocalMaxAgeDays);
        Assert.True(plan.Active);
    }

    [Fact]
    public void Relative_local_directory_is_below_the_data_directory()
    {
        var plan = TelemetryTestHelper.Plan(("Local:Directory", "tel-out"));

        Assert.Equal(Path.GetFullPath(Path.Combine(TelemetryTestHelper.DataDir, "tel-out")), plan.LocalDirectory);
    }

    [Fact]
    public void Disabled_telemetry_is_inactive()
    {
        var plan = TelemetryTestHelper.Plan(("Enabled", "false"), ("Mode", "Server"));

        Assert.False(plan.Active);
        Assert.Empty(plan.EnabledSignals);
        Assert.Empty(new TelemetryStatus(plan, new ExportFailureTracker()).GetNotices());
    }

    [Fact]
    public void Signals_can_be_switched_off_individually()
    {
        var plan = TelemetryTestHelper.Plan(("Signals:Traces", "false"));

        Assert.Equal([TelemetrySignal.Logs, TelemetrySignal.Metrics], plan.LocalSignals.OrderBy(s => s));
    }

    [Fact]
    public void Server_mode_without_endpoint_falls_back_to_local_with_the_documented_banner()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"));
        var status = new TelemetryStatus(plan, new ExportFailureTracker());

        Assert.Equal(TelemetryMode.Server, plan.RequestedMode);
        Assert.Equal(TelemetryMode.Local, plan.EffectiveMode);
        Assert.Equal(TelemetryFallbackReason.NoEndpoint, plan.Fallback);
        Assert.Equal(3, plan.LocalSignals.Count);
        Assert.Empty(plan.ServerTargets);
        var notice = Assert.Single(status.GetNotices(), n => n.Key == "fallback");
        Assert.Equal("Telemetrie: Kein Server konfiguriert (ComicBaeqqer:Telemetry:Server:Endpoint) – es wird lokal unter " + DefaultDir + " gespeichert.", notice.Text);
    }

    [Theory]
    [InlineData("ftp://host")]
    [InlineData("host:99999")]
    [InlineData("not a host")]
    public void Server_mode_with_invalid_endpoint_falls_back_to_local(string endpoint)
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", endpoint));
        var status = new TelemetryStatus(plan, new ExportFailureTracker());

        Assert.Equal(TelemetryFallbackReason.InvalidEndpoint, plan.Fallback);
        Assert.Equal(TelemetryMode.Local, plan.EffectiveMode);
        Assert.Contains("ungültig", status.FallbackText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_signal_endpoint_falls_back_to_local()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:SignalEndpoints:Logs", "ftp://x"));

        Assert.Equal(TelemetryFallbackReason.InvalidEndpoint, plan.Fallback);
        Assert.Contains("Logs", plan.FallbackDetail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Basic", "Server:Authentication:Username", "u")]
    [InlineData("Bearer", "Server:Authentication:HeaderName", "x")]
    [InlineData("ApiKeyHeader", "Server:Authentication:Token", "")]
    [InlineData("Headers", "Server:Authentication:Token", "t")]
    [InlineData("Kerberos", "Server:Authentication:Token", "t")]
    public void Incomplete_or_unknown_authentication_falls_back_to_local(string type, string key, string value)
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:Authentication:Type", type), (key, value));
        var status = new TelemetryStatus(plan, new ExportFailureTracker());

        Assert.Equal(TelemetryFallbackReason.IncompleteAuthentication, plan.Fallback);
        Assert.Equal(TelemetryMode.Local, plan.EffectiveMode);
        Assert.Empty(plan.ServerTargets);
        Assert.Contains("Anmeldung", status.FallbackText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_tls_file_falls_back_to_local()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "https://h:4317"), ("Server:Tls:CaCertificateFile", Path.Combine(Path.GetTempPath(), "does-not-exist.pem")));

        Assert.Equal(TelemetryFallbackReason.InvalidTls, plan.Fallback);
        Assert.Equal(TelemetryMode.Local, plan.EffectiveMode);
    }

    [Fact]
    public void Valid_server_configuration_sends_all_signals_to_the_server_and_not_locally()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "192.168.1.20"));

        Assert.Equal(TelemetryMode.Server, plan.EffectiveMode);
        Assert.Equal(TelemetryFallbackReason.None, plan.Fallback);
        Assert.Equal(3, plan.ServerTargets.Count);
        Assert.All(plan.ServerTargets.Values, t => Assert.Equal("http://192.168.1.20:4317/", t.Endpoint.AbsoluteUri));
        Assert.Empty(plan.LocalSignals);
        Assert.Empty(plan.ConfigurationWarnings);
    }

    [Fact]
    public void Http_protocol_uses_port_4318_and_signal_paths()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "otel.local"), ("Server:Protocol", "HttpProtobuf"));

        Assert.Equal("http://otel.local:4318/v1/logs", plan.ServerTargets[TelemetrySignal.Logs].Endpoint.AbsoluteUri);
        Assert.Equal("http://otel.local:4318/v1/traces", plan.ServerTargets[TelemetrySignal.Traces].Endpoint.AbsoluteUri);
        Assert.Equal("http://otel.local:4318/v1/metrics", plan.ServerTargets[TelemetrySignal.Metrics].Endpoint.AbsoluteUri);
    }

    [Fact]
    public void Jaeger_accepts_only_traces_and_the_rest_is_discarded_with_a_note()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Preset", "Jaeger"), ("Server:Endpoint", "jaeger"));

        Assert.Equal([TelemetrySignal.Traces], plan.ServerTargets.Keys);
        Assert.Equal([TelemetrySignal.Logs, TelemetrySignal.Metrics], plan.DiscardedSignals.OrderBy(s => s));
        Assert.Empty(plan.LocalSignals);
        Assert.Equal(2, plan.Notes.Count);
        Assert.Contains(plan.Notes, n => n.Contains("Jaeger nimmt keine Logs an", StringComparison.Ordinal) && n.EndsWith("verworfen.", StringComparison.Ordinal));
    }

    [Fact]
    public void Jaeger_with_a_local_copy_stores_the_unsupported_signals_locally()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Preset", "Jaeger"), ("Server:Endpoint", "jaeger"), ("Server:AlsoWriteLocal:Enabled", "true"));

        Assert.Empty(plan.DiscardedSignals);
        Assert.Equal(3, plan.LocalSignals.Count);
        Assert.All(plan.Notes, n => Assert.EndsWith("lokal gespeichert.", n, StringComparison.Ordinal));
    }

    [Fact]
    public void Loki_takes_only_logs_over_http_on_port_3100()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Preset", "Loki"), ("Server:Endpoint", "loki"));

        var target = Assert.Single(plan.ServerTargets.Values);
        Assert.Equal(TelemetrySignal.Logs, target.Signal);
        Assert.Equal(OtlpTransport.HttpProtobuf, target.Transport);
        Assert.Equal("http://loki:3100/otlp/v1/logs", target.Endpoint.AbsoluteUri);
    }

    [Fact]
    public void Grpc_on_a_http_only_preset_is_replaced_with_a_warning()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Preset", "Seq"), ("Server:Endpoint", "seq"), ("Server:Protocol", "Grpc"));

        Assert.Equal(OtlpTransport.HttpProtobuf, plan.Transport);
        Assert.Single(plan.ConfigurationWarnings);
    }

    [Fact]
    public void Signal_endpoints_distribute_the_signals_over_different_systems()
    {
        var plan = TelemetryTestHelper.Plan(
            ("Mode", "Server"), ("Server:Protocol", "HttpProtobuf"),
            ("Server:SignalEndpoints:Logs", "loki:3100"), ("Server:SignalEndpoints:Traces", "tempo:4318"));

        Assert.Equal(TelemetryFallbackReason.None, plan.Fallback);
        Assert.Equal("http://loki:3100/v1/logs", plan.ServerTargets[TelemetrySignal.Logs].Endpoint.AbsoluteUri);
        Assert.Equal("http://tempo:4318/v1/traces", plan.ServerTargets[TelemetrySignal.Traces].Endpoint.AbsoluteUri);
        Assert.False(plan.ServerTargets.ContainsKey(TelemetrySignal.Metrics));
        Assert.Contains(TelemetrySignal.Metrics, plan.DiscardedSignals);
    }

    [Fact]
    public void Signal_endpoint_overrides_a_preset_that_does_not_accept_the_signal()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Preset", "Jaeger"), ("Server:Endpoint", "jaeger"), ("Server:SignalEndpoints:Logs", "collector:4317"));

        Assert.True(plan.ServerTargets.ContainsKey(TelemetrySignal.Logs));
        Assert.Equal("http://collector:4317/", plan.ServerTargets[TelemetrySignal.Logs].Endpoint.AbsoluteUri);
    }

    [Fact]
    public void Also_write_local_uses_its_own_max_age_and_the_local_size_limit()
    {
        var plan = TelemetryTestHelper.Plan(
            ("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:AlsoWriteLocal:Enabled", "true"), ("Server:AlsoWriteLocal:MaxAgeDays", "3"),
            ("Local:MaxAgeDays", "99"), ("Local:MaxSizeMB", "7"));

        Assert.Equal(3, plan.LocalSignals.Count);
        Assert.Equal(3, plan.ServerTargets.Count);
        Assert.Equal(3, plan.LocalMaxAgeDays);
        Assert.Equal(7L * 1024 * 1024, plan.LocalMaxBytes);
    }

    [Fact]
    public void Also_write_local_age_zero_means_unlimited()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:AlsoWriteLocal:Enabled", "true"), ("Server:AlsoWriteLocal:MaxAgeDays", "0"));

        Assert.Equal(0, plan.LocalMaxAgeDays);
    }

    [Fact]
    public void Local_mode_zero_limits_mean_unlimited()
    {
        var plan = TelemetryTestHelper.Plan(("Local:MaxSizeMB", "0"), ("Local:MaxAgeDays", "0"));

        Assert.Equal(0, plan.LocalMaxBytes);
        Assert.Equal(0, plan.LocalMaxAgeDays);
    }

    [Fact]
    public void Fallback_keeps_the_local_age_limit_of_local_mode()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Local:MaxAgeDays", "21"));

        Assert.Equal(21, plan.LocalMaxAgeDays);
    }

    [Fact]
    public void Warnings_and_fallback_produce_separate_banner_notices_in_order()
    {
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Local:MaxSizeMB", "-1"));
        var status = new TelemetryStatus(plan, new ExportFailureTracker());

        Assert.Equal(["fallback", "config"], status.GetNotices().Select(n => n.Key));
    }
}

public sealed class TelemetryAuthenticationTests
{
    private static AuthenticationResult Build(string type, string token = "", string header = "", string user = "", string password = "", string headers = "", TelemetryPreset? preset = null) =>
        TelemetryAuthentication.Build(new TelemetryAuthenticationOptions { Type = type, Token = token, HeaderName = header, Username = user, Password = password, Headers = headers }, preset ?? TelemetryPresets.Generic);

    [Fact]
    public void None_has_no_headers_and_empty_type_means_none()
    {
        Assert.Empty(Build("None").Headers);
        Assert.True(Build("").IsComplete);
        Assert.Equal("", Build("None").ToHeaderString());
    }

    [Fact]
    public void Bearer_sets_the_authorization_header()
    {
        var result = Build("Bearer", token: "abc123");

        var header = Assert.Single(result.Headers);
        Assert.Equal("Authorization", header.Key);
        Assert.Equal("Bearer abc123", header.Value);
        Assert.Equal("Authorization=Bearer abc123", result.ToHeaderString());
    }

    [Fact]
    public void Api_key_header_uses_the_given_name_or_the_preset_default()
    {
        Assert.Equal(new KeyValuePair<string, string>("X-Custom", "k"), Assert.Single(Build("ApiKeyHeader", token: "k", header: "X-Custom").Headers));
        Assert.Equal(new KeyValuePair<string, string>("X-Seq-ApiKey", "k"), Assert.Single(Build("ApiKeyHeader", token: "k", preset: TelemetryPresets.Seq).Headers));
    }

    [Fact]
    public void Api_key_header_for_elastic_adds_the_ApiKey_scheme_once()
    {
        Assert.Equal("ApiKey xyz", Assert.Single(Build("ApiKeyHeader", token: "xyz", preset: TelemetryPresets.Elastic).Headers).Value);
        Assert.Equal("ApiKey xyz", Assert.Single(Build("ApiKeyHeader", token: "ApiKey xyz", header: "Authorization").Headers).Value);
    }

    [Fact]
    public void Api_key_header_without_any_header_name_is_incomplete()
    {
        var result = Build("ApiKeyHeader", token: "k");

        Assert.False(result.IsComplete);
        Assert.Contains("HeaderName", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Basic_encodes_user_and_password()
    {
        var result = Build("Basic", user: "alice", password: "p:ss=w0rd");

        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:p:ss=w0rd"));
        Assert.Equal(expected, Assert.Single(result.Headers).Value);
    }

    [Theory]
    [InlineData("Basic", "", "pw")]
    [InlineData("Basic", "u", "")]
    public void Basic_needs_user_and_password(string type, string user, string password)
    {
        Assert.False(Build(type, user: user, password: password).IsComplete);
    }

    [Fact]
    public void Free_headers_are_parsed_and_validated()
    {
        var result = Build("Headers", headers: "X-A=1, X-B = two words ,X-C=a=b");

        Assert.Equal(["X-A", "X-B", "X-C"], result.Headers.Select(h => h.Key));
        Assert.Equal(["1", "two words", "a=b"], result.Headers.Select(h => h.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("novalue")]
    [InlineData("=x")]
    [InlineData("bad name=x")]
    [InlineData("X-A=")]
    public void Invalid_free_headers_are_incomplete(string headers)
    {
        Assert.False(Build("Headers", headers: headers).IsComplete);
    }

    [Fact]
    public void Unknown_type_is_incomplete()
    {
        var result = Build("Kerberos");

        Assert.False(result.IsComplete);
        Assert.Contains("Kerberos", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_never_appear_in_descriptions_errors_or_the_plan_text()
    {
        const string Token = "SuperSecretToken-4711";
        const string Password = "TopSecretPassword-4712";

        var bearer = Build("Bearer", token: Token);
        var basic = Build("Basic", user: "alice", password: Password);
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:Authentication:Type", "Basic"), ("Server:Authentication:Username", "alice"), ("Server:Authentication:Password", Password));

        Assert.DoesNotContain(Token, bearer.Describe(), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, basic.Describe(), StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:" + Password)), plan.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, plan.ToString(), StringComparison.Ordinal);
        Assert.Contains("Authorization", plan.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, Build("Bearer", token: "").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Redactor_removes_secrets_from_urls_and_messages()
    {
        Assert.Equal("https://comicvine.gamespot.com/api/volumes/?api_key=REDACTED&format=json", TelemetryRedactor.RedactUrl("https://comicvine.gamespot.com/api/volumes/?api_key=abcdef123&format=json"));
        Assert.Equal("https://x/y?a=1&token=REDACTED", TelemetryRedactor.RedactUrl("https://x/y?a=1&token=zzz"));
        Assert.Equal("https://x/y?a=1", TelemetryRedactor.RedactUrl("https://x/y?a=1"));
        Assert.Equal("gesetzt", TelemetryRedactor.SecretState("x"));
        Assert.Equal("nicht gesetzt", TelemetryRedactor.SecretState(" "));
        Assert.Equal("failed with REDACTED", TelemetryRedactor.Scrub("failed with hunter22", "hunter22"));
    }
}

public sealed class TelemetryStatusTests
{
    [Fact]
    public void Tracker_counts_failures_and_resets_the_series_on_success()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero));
        var tracker = new ExportFailureTracker(time);

        tracker.RecordFailure(TelemetrySignal.Traces, "boom");
        time.Advance(TimeSpan.FromMinutes(2));
        tracker.RecordFailure(TelemetrySignal.Traces, "boom again");

        var state = tracker.GetState(TelemetrySignal.Traces);
        Assert.Equal(2, state.ConsecutiveFailures);
        Assert.Equal(2, tracker.TotalFailures);
        Assert.Equal("boom again", state.LastError);
        Assert.Equal(new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero), state.FailingSinceUtc);

        tracker.RecordSuccess(TelemetrySignal.Traces);

        state = tracker.GetState(TelemetrySignal.Traces);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.Null(state.FailingSinceUtc);
        Assert.Equal(2, tracker.TotalFailures);
        Assert.NotNull(tracker.LastSuccessUtc);
    }

    [Fact]
    public void Unreachable_warning_appears_only_after_the_configured_time()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero));
        var tracker = new ExportFailureTracker(time);
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:WarnAfterFailureMinutes", "5"));
        var status = new TelemetryStatus(plan, tracker, null, time);

        Assert.Empty(status.GetNotices());
        tracker.RecordFailure(TelemetrySignal.Logs, "down");
        time.Advance(TimeSpan.FromMinutes(4));
        Assert.Empty(status.GetNotices());

        time.Advance(TimeSpan.FromMinutes(1));
        var notice = Assert.Single(status.GetNotices());
        Assert.Equal("unreachable", notice.Key);
        Assert.Contains("Telemetrie-Server nicht erreichbar", notice.Text, StringComparison.Ordinal);
        Assert.Contains("gehen die Daten der Ausfallzeit verloren", notice.Text, StringComparison.Ordinal);

        tracker.RecordSuccess(TelemetrySignal.Logs);
        Assert.Empty(status.GetNotices());
    }

    [Fact]
    public void Unreachable_warning_says_nothing_is_lost_with_a_local_copy()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero));
        var tracker = new ExportFailureTracker(time);
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:AlsoWriteLocal:Enabled", "true"), ("Server:WarnAfterFailureMinutes", "1"));
        var status = new TelemetryStatus(plan, tracker, null, time);

        tracker.RecordFailure(TelemetrySignal.Metrics, "down");
        time.Advance(TimeSpan.FromMinutes(2));

        var notice = Assert.Single(status.GetNotices());
        Assert.Contains("es geht nichts verloren", notice.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Warn_after_zero_warns_immediately()
    {
        var tracker = new ExportFailureTracker();
        var plan = TelemetryTestHelper.Plan(("Mode", "Server"), ("Server:Endpoint", "h"), ("Server:WarnAfterFailureMinutes", "0"));
        var status = new TelemetryStatus(plan, tracker);

        tracker.RecordFailure(TelemetrySignal.Traces, "x");

        Assert.Contains(status.GetNotices(), n => n.Key == "unreachable");
    }

    [Fact]
    public void Local_storage_failures_raise_a_notice()
    {
        var dir = TelemetryTestHelper.NewTempDir();
        try
        {
            var blocker = Path.Combine(dir, "blocked");
            File.WriteAllText(blocker, "x");
            var store = new TelemetryFileStore(Path.Combine(blocker, "telemetry"), 0, 0);
            var plan = TelemetryTestHelper.Plan();
            var status = new TelemetryStatus(plan, new ExportFailureTracker(), store);

            Assert.False(store.TryAppend(TelemetrySignal.Logs, "{}"));

            Assert.Contains(status.GetNotices(), n => n.Key == "local-storage");
            Assert.Equal(1, status.LocalDroppedLines);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
