using System.Net;
using OpenTelemetry;
using OpenTelemetry.Logs;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace ComicBaeqqer.Web.Tests.Telemetry;

public sealed class TelemetryHostTests : IDisposable
{
    private readonly string _data = TelemetryTestHelper.NewTempDir();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_data, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private WebApplicationFactory<Program> Factory(params (string Key, string Value)[] settings) => FactoryIn(_data, settings);

    private static WebApplicationFactory<Program> FactoryIn(string data, params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ComicBaeqqer:DataDirectory", data);
            builder.UseSetting("ComicBaeqqer:Tools:SevenZip:Path", "");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting("ComicBaeqqer:Telemetry:" + key, value);
            }
        });

    [Fact]
    public async Task Default_configuration_writes_traces_and_metrics_locally_below_the_data_directory()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var factory = Factory();
        using (var client = factory.CreateClient())
        {
            using var response = await client.GetAsync("/", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await factory.DisposeAsync();

        var dir = Path.Combine(_data, "telemetry");
        var traces = string.Join(" ", Directory.GetFiles(dir, "traces-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines));
        Assert.Contains("resourceSpans", traces, StringComparison.Ordinal);
        Assert.Contains("\"service.name\"", traces, StringComparison.Ordinal);
        Assert.Contains("ComicBaeqqer", traces, StringComparison.Ordinal);
        Assert.NotEmpty(Directory.GetFiles(dir, "metrics-*.jsonl"));
        // The normal Serilog file log is untouched.
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_data, "logs"), "comicbaeqqer-*.log"));
    }

    [Fact]
    public async Task Disabled_telemetry_writes_nothing_and_keeps_the_normal_log()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var factory = Factory(("Enabled", "false"));
        using (var client = factory.CreateClient())
        {
            using var response = await client.GetAsync("/", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await factory.DisposeAsync();

        Assert.False(Directory.Exists(Path.Combine(_data, "telemetry")) && Directory.GetFiles(Path.Combine(_data, "telemetry"), "*.jsonl").Length > 0);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_data, "logs")));
    }

    [Fact]
    public async Task Hosts_in_one_process_keep_their_own_log_file_when_another_host_stops()
    {
        // Regression: AddSerilog replaced the static Log.Logger, so after a second host was built and disposed the first host
        // logged into the disposed logger of the other one and its own log file stayed empty (flaky under parallel tests).
        var ct = Xunit.TestContext.Current.CancellationToken;
        var otherData = TelemetryTestHelper.NewTempDir();
        try
        {
            await using var first = Factory(("Enabled", "false"));
            using var firstClient = first.CreateClient();
            var second = FactoryIn(otherData, ("Enabled", "false"));
            using (var secondClient = second.CreateClient())
            {
                using var warmup = await secondClient.GetAsync("/", ct);
            }

            await second.DisposeAsync();

            using var response = await firstClient.GetAsync("/", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await first.DisposeAsync();

            var text = string.Join(" ", Directory.GetFiles(Path.Combine(_data, "logs"), "comicbaeqqer-*.log").SelectMany(TelemetryTestHelper.ReadLines));
            Assert.Contains("HTTP GET / responded 200", text, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(otherData, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task Server_mode_without_endpoint_starts_falls_back_and_shows_the_banner_on_pages_and_settings()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await using var factory = Factory(("Mode", "Server"));
        using var client = factory.CreateClient();
        var status = factory.Services.GetRequiredService<TelemetryStatus>();

        var explorer = await client.GetStringAsync("/explorer", ct);
        var settings = await client.GetStringAsync("/settings?tab=telemetry", ct);

        Assert.Equal(TelemetryFallbackReason.NoEndpoint, status.FallbackReason);
        Assert.Equal(TelemetryMode.Local, status.EffectiveMode);
        Assert.Contains("Kein Server konfiguriert", explorer, StringComparison.Ordinal);
        Assert.Contains("ComicBaeqqer:Telemetry:Server:Endpoint", explorer, StringComparison.Ordinal);
        Assert.Contains("Kein Server konfiguriert", settings, StringComparison.Ordinal);
        Assert.Contains("Telemetrie", settings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_configuration_never_prevents_startup()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await using var factory = Factory(("Mode", "Cloud"), ("Local:MaxSizeMB", "minus"), ("Server:Authentication:Type", "Kerberos"), ("TraceSampling", "7"));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/settings", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = factory.Services.GetRequiredService<TelemetryStatus>();
        Assert.NotEmpty(status.Plan.ConfigurationWarnings);
        Assert.Contains(status.GetNotices(), n => n.Key == "config");
    }

    [Fact]
    public async Task Unreachable_server_does_not_prevent_startup_or_page_rendering()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await using var factory = Factory(("Mode", "Server"), ("Server:Endpoint", "127.0.0.1:1"), ("Server:Protocol", "HttpProtobuf"), ("Server:TimeoutSeconds", "1"));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TelemetryMode.Server, factory.Services.GetRequiredService<TelemetryStatus>().EffectiveMode);
    }

    [Fact]
    public async Task Maintenance_removes_old_telemetry_files()
    {
        var dir = Path.Combine(_data, "telemetry");
        Directory.CreateDirectory(dir);
        var old = Path.Combine(dir, "logs-20200101.jsonl");
        File.WriteAllText(old, "x\n");
        File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await using var factory = Factory(("Local:MaxAgeDays", "7"));
        using var client = factory.CreateClient();
        var ct = Xunit.TestContext.Current.CancellationToken;
        await client.GetAsync("/", ct);

        var maintenance = factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<ComicBaeqqer.Web.Services.Hosting.MaintenanceService>().Single();
        await maintenance.RunOnceAsync(ct);

        Assert.False(File.Exists(old));
    }
}

public sealed class TelemetryBannerTests : BunitContext
{
    private static TelemetryStatus FallbackStatus() => new(TelemetryTestHelper.Plan(("Mode", "Server")), new ExportFailureTracker());

    [Fact]
    public void Banner_shows_the_fallback_text_and_can_be_dismissed_for_the_session()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();Services.AddLogging();
        Services.AddSingleton(FallbackStatus());
        Services.AddScoped<TelemetryBannerState>();
        var cut = Render<TelemetryBanner>();

        Assert.Contains("Kein Server konfiguriert", cut.Markup, StringComparison.Ordinal);
        cut.Find("button").Click();

        Assert.DoesNotContain("Kein Server konfiguriert", cut.Markup, StringComparison.Ordinal);
        // A second component in the same session stays hidden, a permanent one (settings page) is always shown.
        Assert.Empty(Render<TelemetryBanner>().FindAll("[data-testid=telemetry-banner]"));
        var permanent = Render<TelemetryBanner>(p => p.Add(b => b.Permanent, true));
        Assert.Contains("Kein Server konfiguriert", permanent.Markup, StringComparison.Ordinal);
        Assert.Empty(permanent.FindAll("button"));
    }

    [Fact]
    public void Banner_renders_nothing_without_a_telemetry_status_or_without_notices()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();Services.AddLogging();

        Assert.Empty(Render<TelemetryBanner>().FindAll("[data-testid=telemetry-banner]"));
    }

    [Fact]
    public void Banner_renders_nothing_when_there_is_nothing_to_warn_about()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();Services.AddLogging();
        Services.AddSingleton(new TelemetryStatus(TelemetryTestHelper.Plan(), new ExportFailureTracker()));

        Assert.Empty(Render<TelemetryBanner>().FindAll("[data-testid=telemetry-banner]"));
    }

    [Fact]
    public void Tab_shows_mode_target_keys_and_never_the_secrets()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();Services.AddLogging();
        var plan = TelemetryTestHelper.Plan(
            ("Mode", "Server"), ("Server:Preset", "Jaeger"), ("Server:Endpoint", "jaeger.local"),
            ("Server:Authentication:Type", "Bearer"), ("Server:Authentication:Token", "TOPSECRET-TOKEN"));
        Services.AddSingleton(new TelemetryStatus(plan, new ExportFailureTracker()));

        var cut = Render<TelemetryTab>();

        Assert.Contains("Server", cut.Find("[data-testid=tel-mode]").TextContent, StringComparison.Ordinal);
        Assert.Contains("http://jaeger.local:4317/", cut.Find("[data-testid=tel-target]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Jaeger nimmt keine Logs an", cut.Find("[data-testid=tel-note]").TextContent, StringComparison.Ordinal);
        Assert.Contains("ComicBaeqqer:Telemetry:Server:Endpoint", cut.Find("[data-testid=tel-keys]").TextContent, StringComparison.Ordinal);
        Assert.Contains("ComicBaeqqer__Telemetry__Server__Authentication__Token", cut.Find("[data-testid=tel-howto]").TextContent, StringComparison.Ordinal);
        Assert.Contains("gesetzt", cut.Find("[data-testid=tel-keys]").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("TOPSECRET-TOKEN", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(plan.LocalDirectory, cut.Find("[data-testid=tel-directory]").GetAttribute("value"));
    }
}

public sealed class TelemetryTlsTests : IDisposable
{
    private readonly string _dir = TelemetryTestHelper.NewTempDir();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static (X509Certificate2 Ca, X509Certificate2 Server) CreateChain(string host)
    {
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        using var serverKey = RSA.Create(2048);
        var serverRequest = new CertificateRequest("CN=" + host, serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var serial = new byte[8];
        RandomNumberGenerator.Fill(serial);
        var server = serverRequest.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(29), serial);
        return (ca, server);
    }

    private string WriteCa(X509Certificate2 ca)
    {
        var path = Path.Combine(_dir, "ca-" + Guid.NewGuid().ToString("N") + ".pem");
        File.WriteAllText(path, ca.ExportCertificatePem());
        return path;
    }

    [Fact]
    public void Server_certificate_signed_by_the_configured_ca_is_accepted_but_a_name_mismatch_is_not()
    {
        var (ca, server) = CreateChain("otel.local");
        var material = TelemetryTlsMaterial.TryLoad(new TelemetryTlsOptions { CaCertificateFile = WriteCa(ca) }, out var error)!;

        Assert.Null(error);
        Assert.True(material.HasCustomAuthority);
        Assert.True(material.Validate(server, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(material.Validate(server, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(material.Validate(server, SslPolicyErrors.RemoteCertificateNotAvailable));
        Assert.False(material.Validate(null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(material.Validate(server, SslPolicyErrors.None));
    }

    [Fact]
    public void Server_certificate_of_another_authority_is_rejected()
    {
        var (ca, _) = CreateChain("a.local");
        var (_, foreign) = CreateChain("a.local");
        var material = TelemetryTlsMaterial.TryLoad(new TelemetryTlsOptions { CaCertificateFile = WriteCa(ca) }, out _)!;

        Assert.False(material.Validate(foreign, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void Without_a_custom_authority_chain_errors_are_not_accepted_by_the_material()
    {
        var material = TelemetryTlsMaterial.Empty;

        Assert.False(material.HasCustomAuthority);
        Assert.False(material.Validate(new X509Certificate2(CreateChain("x").Server), SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.NotNull(material.CreateHandler());
    }

    [Fact]
    public void Client_certificate_and_key_files_are_loaded_for_mutual_tls()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=client", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var certFile = Path.Combine(_dir, "client.pem");
        var keyFile = Path.Combine(_dir, "client.key");
        File.WriteAllText(certFile, cert.ExportCertificatePem());
        File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());

        var material = TelemetryTlsMaterial.TryLoad(new TelemetryTlsOptions { ClientCertificateFile = certFile, ClientKeyFile = keyFile }, out var error);

        Assert.Null(error);
        Assert.NotNull(material);
        Assert.True(material!.HasClientCertificate);
        Assert.NotNull(material.CreateHandler());
    }

    [Theory]
    [InlineData("missing-ca")]
    [InlineData("bad-ca")]
    [InlineData("key-only")]
    [InlineData("missing-key")]
    public void Missing_or_broken_files_give_an_error_without_throwing(string scenario)
    {
        var bad = Path.Combine(_dir, "bad.pem");
        File.WriteAllText(bad, "this is not a certificate");
        var options = scenario switch
        {
            "missing-ca" => new TelemetryTlsOptions { CaCertificateFile = Path.Combine(_dir, "nope.pem") },
            "bad-ca" => new TelemetryTlsOptions { CaCertificateFile = bad },
            "key-only" => new TelemetryTlsOptions { ClientKeyFile = bad },
            _ => new TelemetryTlsOptions { ClientCertificateFile = bad, ClientKeyFile = Path.Combine(_dir, "nope.key") },
        };

        var material = TelemetryTlsMaterial.TryLoad(options, out var error);

        Assert.Null(material);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Nothing_configured_gives_the_empty_material()
    {
        var material = TelemetryTlsMaterial.TryLoad(new TelemetryTlsOptions(), out var error);

        Assert.Same(TelemetryTlsMaterial.Empty, material);
        Assert.Null(error);
    }

    [Fact]
    public void There_is_no_option_to_disable_certificate_verification()
    {
        var names = typeof(TelemetryTlsOptions).GetProperties().Select(p => p.Name).Concat(typeof(TelemetryServerOptions).GetProperties().Select(p => p.Name));

        Assert.DoesNotContain(names, n => n.Contains("Insecure", StringComparison.OrdinalIgnoreCase) || n.Contains("SkipVerif", StringComparison.OrdinalIgnoreCase) || n.Contains("DisableVerif", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class OpenTelemetryLogSinkTests : IDisposable
{
    private readonly string _dir = TelemetryTestHelper.NewTempDir();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private ServiceProvider Build(params (string Key, string? Value)[] settings)
    {
        var data = Path.Combine(_dir, "data");
        var configuration = TelemetryTestHelper.Config(settings);
        var services = new ServiceCollection();
        services.AddComicBaeqqerTelemetry(configuration, new ComicBaeqqer.Core.Configuration.AppPaths(data, _dir), "Test");
        return services.BuildServiceProvider();
    }

    private static Serilog.Core.Logger Logger(IServiceProvider sp) =>
        new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new OpenTelemetryLogSink(sp)).CreateLogger();

    [Fact]
    public void Serilog_events_flow_to_the_local_log_files_with_level_message_properties_and_exception()
    {
        // Regression: both events end up in one batch; pooled log records must be serialised while enumerating (attributes were lost).
        var sp = Build();
        using (var logger = Logger(sp))
        {
            logger.ForContext("SourceContext", "My.Category").Warning(new InvalidOperationException("kaputt"), "File {FileName} failed after {Seconds}s", "a.cbz", 3);
            logger.Information("plain message");
        }

        sp.GetRequiredService<OpenTelemetry.Logs.LoggerProvider>().ForceFlush(10000);
        sp.Dispose();

        var lines = Directory.GetFiles(Path.Combine(_dir, "data", "telemetry"), "logs-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines).ToList();
        var text = string.Join(" ", lines);
        Assert.Contains("File a.cbz failed after 3s", text, StringComparison.Ordinal);
        Assert.Contains("My.Category", text, StringComparison.Ordinal);
        Assert.Contains("\"FileName\"", text, StringComparison.Ordinal);
        Assert.Contains("exception.message", text, StringComparison.Ordinal);
        Assert.Contains("\"severityNumber\":13", text, StringComparison.Ordinal);
        Assert.Contains("plain message", text, StringComparison.Ordinal);
        Assert.Contains("deployment.environment", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Minimum_log_level_of_the_telemetry_applies_to_the_forwarded_events()
    {
        var sp = Build(("MinimumLogLevel", "Error"));
        using (var logger = Logger(sp))
        {
            logger.Warning("quiet warning");
            logger.Error("loud error");
        }

        sp.GetRequiredService<OpenTelemetry.Logs.LoggerProvider>().ForceFlush(10000);
        sp.Dispose();

        var text = string.Join(" ", Directory.GetFiles(Path.Combine(_dir, "data", "telemetry"), "logs-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines));
        Assert.Contains("loud error", text, StringComparison.Ordinal);
        Assert.DoesNotContain("quiet warning", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Disabled_logs_or_missing_registration_make_the_sink_a_no_op()
    {
        using var disabled = Build(("Signals:Logs", "false"));
        using var empty = new ServiceCollection().BuildServiceProvider();

        using (var logger = Logger(disabled))
        {
            logger.Error("goes nowhere");
        }

        using (var logger = Logger(empty))
        {
            var ex = Record.Exception(() => logger.Error("also nowhere"));
            Assert.Null(ex);
        }

        Assert.Empty(Directory.Exists(Path.Combine(_dir, "data", "telemetry")) ? Directory.GetFiles(Path.Combine(_dir, "data", "telemetry"), "logs-*") : Array.Empty<string>());
    }

    [Fact]
    public async Task Shutdown_flush_service_writes_pending_batches_without_waiting_for_the_timer()
    {
        var sp = Build();
        using (var logger = Logger(sp))
        {
            logger.Information("pending at shutdown");
        }

        var flush = sp.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<TelemetryFlushService>().Single();
        await flush.StopAsync(Xunit.TestContext.Current.CancellationToken);

        var text = string.Join(" ", Directory.GetFiles(Path.Combine(_dir, "data", "telemetry"), "logs-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines));
        Assert.Contains("pending at shutdown", text, StringComparison.Ordinal);
        sp.Dispose();
    }
}
