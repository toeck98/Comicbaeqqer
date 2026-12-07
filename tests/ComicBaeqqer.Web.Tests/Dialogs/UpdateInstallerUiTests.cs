using System.Security.Claims;
using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class AdminAccessTests
{
    [Fact]
    public async Task NoneAuthenticationAllowsEveryone()
    {
        var access = new AdminAccess(new SecurityOptions { Authentication = AuthenticationModes.None }, auth: null);
        Assert.True(await access.IsAdministratorAsync());
    }

    [Fact]
    public async Task WindowsAuthenticationChecksConfiguredUsersAndGroups()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "DOMAIN\\alice"), new Claim(ClaimTypes.Role, "ComicAdmins")],
            "Negotiate"));
        var auth = Substitute.For<AuthenticationStateProvider>();
        auth.GetAuthenticationStateAsync().Returns(new AuthenticationState(user));

        var empty = new AdminAccess(new SecurityOptions { Authentication = AuthenticationModes.Windows, Administrators = [] }, auth);
        var byName = new AdminAccess(new SecurityOptions { Authentication = AuthenticationModes.Windows, Administrators = ["domain\\alice"] }, auth);
        var byRole = new AdminAccess(new SecurityOptions { Authentication = AuthenticationModes.Windows, Administrators = ["ComicAdmins"] }, auth);
        var other = new AdminAccess(new SecurityOptions { Authentication = AuthenticationModes.Windows, Administrators = ["DOMAIN\\bob"] }, auth);

        Assert.False(await empty.IsAdministratorAsync());
        Assert.True(await byName.IsAdministratorAsync());
        Assert.True(await byRole.IsAdministratorAsync());
        Assert.False(await other.IsAdministratorAsync());
    }
}

public sealed class UpdateInstallerUiTests : BunitContext
{
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IUpdateService _updates = Substitute.For<IUpdateService>();
    private readonly IUpdateInstaller _installer = Substitute.For<IUpdateInstaller>();
    private readonly IAdminAccess _admin = Substitute.For<IAdminAccess>();
    private readonly AppSettings _settings = new();

    public UpdateInstallerUiTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        _settings.General.CheckForNewVersion = true;
        _store.Current.Returns(_settings);
        _admin.IsAdministratorAsync().Returns(true);
        _updates.GetInstalled().Returns(new InstalledVersionInfo("0.1.0", null, 1, 1, HostingKind.Native));

        var release = new ReleaseInfo("0.2.0", "v0.2.0", "v0.2.0", DateTimeOffset.UtcNow, false, "## Neu\n\n- Besser", "https://github.com/toeck98/Comicbaeqqer/releases/tag/v0.2.0", [], new ReleaseManifest("0.2.0", DateTimeOffset.UtcNow, 2, 1, 1, 1, []));
        _updates.CheckAsync(Arg.Any<CancellationToken>()).Returns(new UpdateCheckResult(true, release, false, DateTimeOffset.UtcNow, null));
        _updates.GetReleasesAsync(false, Arg.Any<CancellationToken>()).Returns([release]);

        Services.AddSingleton(_store);
        Services.AddSingleton(_ui);
        Services.AddSingleton(_updates);
        Services.AddSingleton(_installer);
        Services.AddSingleton(_admin);
        Services.AddSingleton<Microsoft.Extensions.Logging.ILogger<SystemTab>>(NullLogger<SystemTab>.Instance);
    }

    [Fact]
    public void DockerHostingDisablesInAppUpdateActionsAndShowsHint()
    {
        _updates.GetInstalled().Returns(new InstalledVersionInfo("0.1.0", null, 1, 1, HostingKind.Docker));
        _installer.GetCapability().Returns(ReleaseStoreCapability.Unavailable(HostingKind.Docker, "Im Docker-Container deaktiviert."));
        _installer.GetInstalledReleases().Returns([]);

        var cut = Render<SystemTab>(p => p.Add(x => x.Settings, _settings));

        Assert.NotEmpty(cut.FindAll("[data-testid=in-app-update-unavailable]"));
        var button = cut.Find("[data-testid=install-version]");
        Assert.True(button.HasAttribute("disabled"));
    }

    [Fact]
    public void NativeHostingAllowsPreparingAndExecutingUpdateWithSchemaWarning()
    {
        _installer.GetCapability().Returns(ReleaseStoreCapability.Available(HostingKind.Native));
        _installer.GetInstalledReleases().Returns([new InstalledRelease("0.1.0", "v0.1.0", true, true, null, DateTimeOffset.UtcNow)]);
        _installer.PrepareUpdateAsync("0.2.0", Arg.Any<CancellationToken>()).Returns(new UpdatePlan(
            UpdatePlanKind.Update, "0.2.0", "0.1.0", true, "Update von v0.1.0 auf v0.2.0", "## Neu",
            ["Schema wird angehoben."], null, true, false, null, true, 1024, true));
        _installer.InstallAsync("0.2.0", Arg.Any<IProgress<UpdateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new UpdateResult(true, "Update abgeschlossen. Anwendung startet neu.", true));

        var cut = Render<SystemTab>(p => p.Add(x => x.Settings, _settings));

        cut.Find("[data-testid=install-version]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=update-plan-dialog]")));
        Assert.Contains("Schema wird angehoben", cut.Find("[data-testid=plan-warning]").TextContent, StringComparison.Ordinal);

        cut.Find("[data-testid=confirm-plan-run]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=update-restart-notice]")));
    }

    [Fact]
    public void InstalledReleasesShowsRollbackAndBlocksWhenSchemaDowngradeHasNoBackup()
    {
        _installer.GetCapability().Returns(ReleaseStoreCapability.Available(HostingKind.Native));
        _installer.GetInstalledReleases().Returns([
            new InstalledRelease("0.2.0", "v0.2.0", true, true, null, DateTimeOffset.UtcNow),
            new InstalledRelease("0.1.0", "v0.1.0", false, false, null, DateTimeOffset.UtcNow.AddDays(-1)),
        ]);
        _installer.PrepareRollbackAsync("0.1.0", Arg.Any<CancellationToken>())
            .Returns(UpdatePlan.Blocked(UpdatePlanKind.Rollback, "0.1.0", "0.2.0", "Kein passendes Backup vorhanden."));

        var cut = Render<SystemTab>(p => p.Add(x => x.Settings, _settings));

        Assert.Equal(2, cut.FindAll("[data-testid=installed-release-item]").Count);
        cut.Find("[data-testid=rollback-version]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=plan-blocked]")));
        Assert.Empty(cut.FindAll("[data-testid=confirm-plan-run]"));
    }

    [Fact]
    public void StorageTabShowsBackupsAndCreatesManualBackup()
    {
        var changeLog = Substitute.For<IChangeLog>();
        changeLog.GetUsageAsync(Arg.Any<CancellationToken>()).Returns(new ChangeLogUsage());
        var paths = Substitute.For<IAppPaths>();
        var temp = Path.Combine(Path.GetTempPath(), "cb-storage-ui-" + Guid.NewGuid().ToString("N")[..6]);
        paths.ThumbnailDirectory.Returns(temp);
        paths.ExtractCacheDirectory.Returns(temp);
        paths.ImageCacheDirectory.Returns(temp);
        paths.CacheDatabase.Returns(Path.Combine(temp, "cache.db"));
        paths.AppDatabase.Returns(Path.Combine(temp, "app.db"));

        var backups = Substitute.For<IBackupService>();
        var existing = new BackupInfo("v0.1.0_20261207-090000", "0.1.0", 1, 1, DateTimeOffset.UtcNow, "Manuell", 4096, true, true);
        backups.ListBackupsAsync(Arg.Any<CancellationToken>()).Returns([existing]);
        backups.GetTotalSizeAsync(Arg.Any<CancellationToken>()).Returns(4096L);
        backups.CreateBackupAsync("Manuelles Backup", Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(existing);

        Services.AddSingleton(changeLog);
        Services.AddSingleton(paths);
        Services.AddSingleton(Substitute.For<IThumbnailService>());
        Services.AddSingleton(Substitute.For<IOnlineCache>());
        Services.AddSingleton(Substitute.For<IImageCache>());
        Services.AddSingleton(Substitute.For<IAppDatabase>());
        Services.AddSingleton(backups);
        Services.AddSingleton<Microsoft.Extensions.Logging.ILogger<StorageTab>>(NullLogger<StorageTab>.Instance);

        var cut = Render<StorageTab>(p => p.Add(x => x.Settings, _settings));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=backup-section]")));
        Assert.Single(cut.FindAll("[data-testid=backup-item]"));

        cut.Find("[data-testid=backup-create-now]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=backup-message]")));
    }
}
