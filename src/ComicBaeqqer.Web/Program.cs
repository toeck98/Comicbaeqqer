// Shared startup file. Configuration layering: see Configuration/ConfigurationLayers.cs.
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.DependencyInjection;
using ComicBaeqqer.Online.DependencyInjection;
using ComicBaeqqer.Tagging.DependencyInjection;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components;
using ComicBaeqqer.Web.Configuration;
using ComicBaeqqer.Web.DependencyInjection;
using ComicBaeqqer.Web.Endpoints;
using ComicBaeqqer.Web.Logging;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.AspNetCore.Authentication.Negotiate;
using MudBlazor.Services;
using Serilog;

// Content root = working directory if it holds the configuration, otherwise the folder of the executable (see ConfigurationLayers).
var workingDirectory = Directory.GetCurrentDirectory();
var contentRoot = ConfigurationLayers.ResolveContentRoot(workingDirectory, AppContext.BaseDirectory);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = contentRoot });

// Personal settings (appsettings.Local.json next to the program / in the content root, file named by COMICBAEQQER_CONFIG) sit above
// appsettings(.Environment).json and below environment variables and the command line; they are git-ignored.
var configurationReport = ConfigurationLayers.Apply(
    builder.Configuration, builder.Environment.ContentRootPath, workingDirectory, AppContext.BaseDirectory,
    Environment.GetEnvironmentVariable(ConfigurationLayers.ConfigEnvironmentVariable), builder.Environment.EnvironmentName);
builder.Services.AddSingleton(configurationReport);

// ---- Admin configuration (appsettings.json section "ComicBaeqqer", docs/ARCHITECTURE.md "Configuration") ----
var comicbaeqqerOptions = builder.Configuration.GetSection(ComicBaeqqerOptions.SectionName).Get<ComicBaeqqerOptions>() ?? new ComicBaeqqerOptions();
var appPaths = new AppPaths(comicbaeqqerOptions.DataDirectory, builder.Environment.ContentRootPath, comicbaeqqerOptions.Tools.SevenZip.ExtractCacheDirectory);
appPaths.EnsureCreated();
builder.Services.AddSingleton<IAppPaths>(appPaths);
configurationReport.ShareCount = comicbaeqqerOptions.FileAccess.Roots.Count;

// ---- Logging: Microsoft.Extensions.Logging -> Serilog (console, rolling shared file, in-app ring buffer) ----
var logBuffer = new InMemoryLogBuffer(10_000);
builder.Services.AddSingleton<ILogBuffer>(logBuffer);
builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(appPaths.LogDirectory, "comicbaeqqer-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 10,
        shared: true,
        outputTemplate: "{Timestamp:yyyy-MM-ddTHH:mm:ss.fff} | {SourceContext,-40} | {Level:u3} | {Message:lj}{NewLine}{Exception}")
    .WriteTo.Sink(new InMemoryLogSink(logBuffer))
    .WriteTo.Sink(new OpenTelemetryLogSink(services))); // plan 10: log events additionally flow to OpenTelemetry

// ---- Application services ----
builder.Services
    .AddComicBaeqqerCore(builder.Configuration, builder.Environment.ContentRootPath)
    .AddComicBaeqqerOnline()
    .AddComicBaeqqerTagging()
    .AddComicBaeqqerWeb(appPaths);

// ---- Telemetry (plan 10): OpenTelemetry to local OTLP JSON files and/or an OTLP server; never fatal ----
builder.Services.AddComicBaeqqerTelemetry(builder.Configuration, appPaths, builder.Environment.EnvironmentName);

builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ---- Optional Windows authentication (ComicBaeqqer:Security:Authentication == "Windows") ----
var useWindowsAuthentication = string.Equals(comicbaeqqerOptions.Security.Authentication, AuthenticationModes.Windows, StringComparison.OrdinalIgnoreCase);
if (useWindowsAuthentication)
{
    builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
    builder.Services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
}
else
{
    builder.Services.AddAuthorization();
}

builder.Services.AddCascadingAuthenticationState();

var app = builder.Build();

// ---- User settings: tolerant load, never a startup crash (KI-REQ-13) ----
try
{
    await app.Services.GetRequiredService<ISettingsStore>().LoadAsync(CancellationToken.None);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Loading user settings failed; using defaults");
}

// ---- 7-Zip availability check (logged; RAR/7z/TAR shown as unsupported when missing, plan 01) ----
try
{
    var sevenZip = await app.Services.GetRequiredService<ISevenZipRunner>().CheckAsync(CancellationToken.None);
    app.Logger.LogInformation("7-Zip: available={Available} version={Version} variant={Variant} {Message}", sevenZip.Available, sevenZip.Version, sevenZip.Variant, sevenZip.Message);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "7-Zip check failed; RAR/CB7/CBT files are not supported until it is configured");
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseSerilogRequestLogging();

if (useWindowsAuthentication)
{
    app.UseAuthentication();
}

app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapComicBaeqqerEndpoints();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

foreach (var file in configurationReport.Files)
{
    if (file.Error is not null)
    {
        app.Logger.LogWarning("Configuration file ({Role}) {Path} is invalid and was skipped: {Error}", file.Role, file.Path, file.Error);
        continue;
    }

    app.Logger.LogInformation("Configuration file ({Role}): {Path} [{State}]", file.Role, file.Path, file.Exists ? "loaded" : "not found");
}

if (configurationReport.ContentRootFallback)
{
    app.Logger.LogInformation("Working directory {WorkingDirectory} has no configuration; using the program folder {ContentRoot}", configurationReport.WorkingDirectory, configurationReport.ContentRoot);
}

if (configurationReport.ShareCount == 0)
{
    app.Logger.LogWarning("No file shares are configured (ComicBaeqqer:FileAccess:Roots). Create {File} to add them", configurationReport.SuggestedLocalFile);
}

app.Logger.LogInformation("ComicBaeqqer started. Data directory: {DataDirectory}; file roots configured: {RootCount}", appPaths.DataDirectory, comicbaeqqerOptions.FileAccess.Roots.Count);
await app.RunAsync();

/// <summary>Entry point class (public for WebApplicationFactory in ComicBaeqqer.Web.Tests).</summary>
public partial class Program;
