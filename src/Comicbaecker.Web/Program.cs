// FROZEN shared file (owned by nobody, see docs/IMPLEMENTATION-PLAN.md). Changes only via docs/contract-changes/<module>.md.
using Comicbaecker.Core.Archives.SevenZip;
using Comicbaecker.Core.Configuration;
using Comicbaecker.Core.DependencyInjection;
using Comicbaecker.Online.DependencyInjection;
using Comicbaecker.Tagging.DependencyInjection;
using Comicbaecker.Tagging.Settings;
using Comicbaecker.Web.Components;
using Comicbaecker.Web.DependencyInjection;
using Comicbaecker.Web.Endpoints;
using Comicbaecker.Web.Logging;
using Microsoft.AspNetCore.Authentication.Negotiate;
using MudBlazor.Services;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// ---- Admin configuration (appsettings.json section "Comicbaecker", docs/ARCHITECTURE.md "Configuration") ----
var comicbaeckerOptions = builder.Configuration.GetSection(ComicbaeckerOptions.SectionName).Get<ComicbaeckerOptions>() ?? new ComicbaeckerOptions();
var appPaths = new AppPaths(comicbaeckerOptions.DataDirectory, builder.Environment.ContentRootPath, comicbaeckerOptions.Tools.SevenZip.ExtractCacheDirectory);
appPaths.EnsureCreated();
builder.Services.AddSingleton<IAppPaths>(appPaths);

// ---- Logging: Microsoft.Extensions.Logging -> Serilog (console, rolling shared file, in-app ring buffer) ----
var logBuffer = new InMemoryLogBuffer(10_000);
builder.Services.AddSingleton<ILogBuffer>(logBuffer);
builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(appPaths.LogDirectory, "comicbaecker-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 10,
        shared: true,
        outputTemplate: "{Timestamp:yyyy-MM-ddTHH:mm:ss.fff} | {SourceContext,-40} | {Level:u3} | {Message:lj}{NewLine}{Exception}")
    .WriteTo.Sink(new InMemoryLogSink(logBuffer)));

// ---- Application services ----
builder.Services
    .AddComicbaeckerCore(builder.Configuration, builder.Environment.ContentRootPath)
    .AddComicbaeckerOnline()
    .AddComicbaeckerTagging()
    .AddComicbaeckerWeb(appPaths);

builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ---- Optional Windows authentication (Comicbaecker:Security:Authentication == "Windows") ----
var useWindowsAuthentication = string.Equals(comicbaeckerOptions.Security.Authentication, AuthenticationModes.Windows, StringComparison.OrdinalIgnoreCase);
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
app.MapComicbaeckerEndpoints();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Logger.LogInformation("Comicbaecker started. Data directory: {DataDirectory}; file roots configured: {RootCount}", appPaths.DataDirectory, comicbaeckerOptions.FileAccess.Roots.Count);
await app.RunAsync();

/// <summary>Entry point class (public for WebApplicationFactory in Comicbaecker.Web.Tests).</summary>
public partial class Program;
