using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Updates;

public sealed class UpdateInstallerTests
{
    private readonly IUpdateService _updates = Substitute.For<IUpdateService>();
    private readonly IReleaseStore _releases = Substitute.For<IReleaseStore>();
    private readonly IBackupService _backups = Substitute.For<IBackupService>();
    private readonly IUpdateStateStore _state = Substitute.For<IUpdateStateStore>();
    private readonly IUpdateMaintenanceCoordinator _maintenance = Substitute.For<IUpdateMaintenanceCoordinator>();
    private readonly IUpdateRestartTrigger _restart = Substitute.For<IUpdateRestartTrigger>();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IDisposable _lease = Substitute.For<IDisposable>();

    public UpdateInstallerTests()
    {
        _updates.GetInstalled().Returns(new InstalledVersionInfo("0.1.0", null, 1, 1, HostingKind.Native));
        _releases.GetCapability().Returns(ReleaseStoreCapability.Available(HostingKind.Native));
        _releases.GetCurrentVersion().Returns("0.1.0");
        _releases.GetInstalledReleases().Returns([new InstalledRelease("0.1.0", "v0.1.0", true, true, new ReleaseManifest("0.1.0", DateTimeOffset.UtcNow, 1, 1, 1, 1, []), DateTimeOffset.UtcNow)]);
        _releases.GetFreeSpace().Returns(500_000_000L);
        _maintenance.EnterAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(_lease);
        _settings.Current.Returns(new AppSettings());
        _backups.ListBackupsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<BackupInfo>());
    }

    [Fact]
    public async Task InstallRunsFullFlowAndRequestsRestart()
    {
        var release = MakeRelease("0.2.0", settingsSchema: 2, dbSchema: 1);
        _updates.GetReleasesAsync(false, Arg.Any<CancellationToken>()).Returns([release]);
        _releases.FindAsset(release).Returns(new PlatformAsset(release.Assets[0], "abc"));
        var backup = new BackupInfo("v0.1.0_20261207-100000", "0.1.0", 1, 1, DateTimeOffset.UtcNow, "Vor Update", 1024, true, true);
        _backups.CreateBackupAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(backup);
        _releases.InstallAsync(release, Arg.Any<IProgress<UpdateProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new InstalledRelease("0.2.0", "v0.2.0", false, false, release.Manifest, DateTimeOffset.UtcNow));

        var installer = CreateInstaller();
        var plan = await installer.PrepareUpdateAsync("0.2.0", CancellationToken.None);
        Assert.True(plan.CanProceed);
        Assert.True(plan.HasSchemaUpgrade);
        Assert.Single(plan.Warnings);

        var result = await installer.InstallAsync("0.2.0", null, CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(result.RestartRequested);
        Assert.Equal(backup, result.Backup);
        _state.Received(1).RecordSwitch("0.1.0", "0.2.0");
        _releases.Received(1).SwitchCurrent("0.2.0");
        _releases.Received(1).ApplyRetention(3, Arg.Any<IReadOnlyCollection<string>>());
        _restart.Received(1).RequestRestart();
        _lease.Received(1).Dispose();
    }

    [Fact]
    public async Task InstallLeavesMaintenanceAndDoesNotSwitchWhenBackupFails()
    {
        var release = MakeRelease("0.2.0");
        _updates.GetReleasesAsync(false, Arg.Any<CancellationToken>()).Returns([release]);
        _releases.FindAsset(release).Returns(new PlatformAsset(release.Assets[0], "abc"));
        _backups.CreateBackupAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<BackupInfo>(_ => throw new BackupException("Platte voll"));

        var result = await CreateInstaller().InstallAsync("0.2.0", null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Platte voll", result.Message, StringComparison.Ordinal);
        _releases.DidNotReceive().SwitchCurrent(Arg.Any<string>());
        _restart.DidNotReceive().RequestRestart();
        _lease.Received(1).Dispose();
    }

    [Fact]
    public async Task RollbackWithSchemaDowngradeRestoresMatchingBackup()
    {
        _updates.GetInstalled().Returns(new InstalledVersionInfo("0.2.0", null, 2, 1, HostingKind.Native));
        _releases.GetCurrentVersion().Returns("0.2.0");
        var older = new InstalledRelease("0.1.0", "v0.1.0", false, false, new ReleaseManifest("0.1.0", DateTimeOffset.UtcNow, 1, 1, 1, 1, []), DateTimeOffset.UtcNow);
        var current = new InstalledRelease("0.2.0", "v0.2.0", true, true, new ReleaseManifest("0.2.0", DateTimeOffset.UtcNow, 2, 1, 1, 1, []), DateTimeOffset.UtcNow);
        _releases.GetInstalledReleases().Returns([current, older]);

        var matchingBackup = new BackupInfo("v0.1.0_20261207-090000", "0.1.0", 1, 1, DateTimeOffset.UtcNow.AddHours(-1), "Vor Update", 2048, true, true);
        _backups.ListBackupsAsync(Arg.Any<CancellationToken>()).Returns([matchingBackup]);
        _backups.RestoreBackupAsync(matchingBackup.Name, backupCurrentFirst: true, Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var installer = CreateInstaller();
        var plan = await installer.PrepareRollbackAsync("0.1.0", CancellationToken.None);
        Assert.True(plan.CanProceed);
        Assert.True(plan.RequiresDataLoss);
        Assert.Equal(matchingBackup, plan.RestoreBackup);

        var result = await installer.RollbackAsync("0.1.0", null, CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(result.RestartRequested);
        await _backups.Received(1).RestoreBackupAsync(matchingBackup.Name, backupCurrentFirst: true, Arg.Any<CancellationToken>());
        _state.Received(1).RecordSwitch("0.2.0", "0.1.0");
        _releases.Received(1).SwitchCurrent("0.1.0");
        _restart.Received(1).RequestRestart();
    }

    [Fact]
    public async Task RollbackIsBlockedWhenSchemaDowngradeHasNoMatchingBackup()
    {
        _updates.GetInstalled().Returns(new InstalledVersionInfo("0.2.0", null, 2, 1, HostingKind.Native));
        _releases.GetCurrentVersion().Returns("0.2.0");
        var older = new InstalledRelease("0.1.0", "v0.1.0", false, false, new ReleaseManifest("0.1.0", DateTimeOffset.UtcNow, 1, 1, 1, 1, []), DateTimeOffset.UtcNow);
        _releases.GetInstalledReleases().Returns([older]);
        _backups.ListBackupsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<BackupInfo>());

        var plan = await CreateInstaller().PrepareRollbackAsync("0.1.0", CancellationToken.None);

        Assert.False(plan.CanProceed);
        Assert.NotNull(plan.BlockReason);
    }

    private UpdateInstaller CreateInstaller() =>
        new(_updates, _releases, _backups, _state, _maintenance, _restart, _settings, NullLogger<UpdateInstaller>.Instance, TimeSpan.FromSeconds(5));

    private static ReleaseInfo MakeRelease(string version, int settingsSchema = 1, int dbSchema = 1)
    {
        var asset = new ReleaseAsset("ComicBaeqqer-v" + version + "-linux-x64.tar.gz", 10_000, "https://example.invalid/a.tar.gz");
        var manifest = new ReleaseManifest(version, DateTimeOffset.UtcNow, settingsSchema, 1, dbSchema, 1, [new ManifestAsset(asset.Name, "abc")]);
        return new ReleaseInfo(version, "v" + version, "v" + version, DateTimeOffset.UtcNow, false, "## Neu", "https://github.com/toeck98/Comicbaeqqer/releases", [asset], manifest);
    }
}
