using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Default <see cref="IUpdateInstaller"/> (plan 16 16.2 / 16.3, step U7). Serializes mutations so two updates or rollbacks can never
/// overlap. Any error before switching <c>current</c> leaves maintenance mode cleanly and returns a German <see cref="UpdateResult"/>.
/// </summary>
public sealed class UpdateInstaller : IUpdateInstaller
{
    /// <summary>Default maximum wait for running jobs before cancelling them.</summary>
    public static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromMinutes(2);

    private readonly IUpdateService _updates;
    private readonly IReleaseStore _releases;
    private readonly IBackupService _backups;
    private readonly IUpdateStateStore _stateStore;
    private readonly IUpdateMaintenanceCoordinator _maintenance;
    private readonly IUpdateRestartTrigger _restart;
    private readonly ISettingsStore _settings;
    private readonly ILogger<UpdateInstaller> _logger;
    private readonly TimeSpan _drainTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the installer.</summary>
    public UpdateInstaller(
        IUpdateService updates,
        IReleaseStore releases,
        IBackupService backups,
        IUpdateStateStore stateStore,
        IUpdateMaintenanceCoordinator maintenance,
        IUpdateRestartTrigger restart,
        ISettingsStore settings,
        ILogger<UpdateInstaller> logger,
        TimeSpan? drainTimeout = null)
    {
        _updates = updates;
        _releases = releases;
        _backups = backups;
        _stateStore = stateStore;
        _maintenance = maintenance;
        _restart = restart;
        _settings = settings;
        _logger = logger;
        _drainTimeout = drainTimeout ?? DefaultDrainTimeout;
    }

    /// <inheritdoc />
    public ReleaseStoreCapability GetCapability() => _releases.GetCapability();

    /// <inheritdoc />
    public IReadOnlyList<InstalledRelease> GetInstalledReleases() => _releases.GetInstalledReleases();

    /// <inheritdoc />
    public async Task<UpdatePlan> PrepareUpdateAsync(string version, CancellationToken cancellationToken)
    {
        var installed = _updates.GetInstalled();
        var canonical = Normalize(version);
        if (canonical.Length == 0)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Update, version, installed.Version, "Keine gültige Zielversion angegeben.");
        }

        var capability = _releases.GetCapability();
        if (!capability.IsAvailable)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Update, canonical, installed.Version, capability.Reason ?? "In-App-Updates sind in dieser Installation nicht verfügbar.");
        }

        var available = await _updates.GetReleasesAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
        var target = available.FirstOrDefault(r => SemanticVersion.SameVersion(r.Version, canonical));
        if (target is null)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Update, canonical, installed.Version, $"Version v{canonical} wurde in der Releaseliste nicht gefunden.");
        }

        var compatibility = UpdateCompatibilityEvaluator.EvaluateUpdate(DataSchema.From(installed), target, available, installed.Semantic);
        if (!compatibility.CanProceed)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Update, target.Version, installed.Version, compatibility.Message);
        }

        var alreadyInstalled = _releases.GetInstalledReleases().Any(r => SemanticVersion.SameVersion(r.Version, target.Version));
        var downloadSize = 0L;
        if (!alreadyInstalled)
        {
            var asset = _releases.FindAsset(target);
            if (asset is null)
            {
                return UpdatePlan.Blocked(UpdatePlanKind.Update, target.Version, installed.Version, $"Für Version v{target.Version} gibt es kein passendes Archiv mit SHA-256-Prüfsumme für diese Plattform.");
            }

            downloadSize = asset.Asset.Size;
            var free = _releases.GetFreeSpace();
            if (free is { } bytes && downloadSize > 0 && bytes < downloadSize * 3)
            {
                return UpdatePlan.Blocked(UpdatePlanKind.Update, target.Version, installed.Version, "Im Verzeichnis releases/ ist nicht genug freier Speicherplatz für das Update vorhanden.");
            }
        }

        var warnings = new List<string>();
        var hasSchemaUpgrade = compatibility.HasWarning;
        if (hasSchemaUpgrade)
        {
            warnings.Add(compatibility.Message);
        }

        return new UpdatePlan(
            UpdatePlanKind.Update,
            target.Version,
            installed.Version,
            CanProceed: true,
            Summary: $"Update von v{installed.Version} auf v{target.Version}",
            Changelog: target.BodyMarkdown,
            Warnings: warnings,
            BlockReason: null,
            RequiresBackup: true,
            RequiresDataLoss: false,
            RestoreBackup: null,
            NeedsDownload: !alreadyInstalled,
            DownloadSize: downloadSize,
            HasSchemaUpgrade: hasSchemaUpgrade);
    }

    /// <inheritdoc />
    public async Task<UpdatePlan> PrepareRollbackAsync(string version, CancellationToken cancellationToken)
    {
        var installed = _updates.GetInstalled();
        var canonical = Normalize(version);
        if (canonical.Length == 0)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Rollback, version, installed.Version, "Keine gültige Zielversion angegeben.");
        }

        var capability = _releases.GetCapability();
        if (!capability.IsAvailable)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Rollback, canonical, installed.Version, capability.Reason ?? "In-App-Rollbacks sind in dieser Installation nicht verfügbar.");
        }

        var local = _releases.GetInstalledReleases().FirstOrDefault(r => SemanticVersion.SameVersion(r.Version, canonical));
        if (local is null)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Rollback, canonical, installed.Version, $"Version v{canonical} ist unter releases/ nicht installiert.");
        }

        if (local.IsCurrent)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Rollback, local.Version, installed.Version, $"Version v{local.Version} ist bereits die aktive Version.");
        }

        var backups = await _backups.ListBackupsAsync(cancellationToken).ConfigureAwait(false);
        var compatibility = UpdateCompatibilityEvaluator.EvaluateRollback(DataSchema.From(installed), local.Version, local.Manifest, backups);
        if (!compatibility.CanProceed)
        {
            return UpdatePlan.Blocked(UpdatePlanKind.Rollback, local.Version, installed.Version, compatibility.Message);
        }

        var needsRestore = compatibility.RequiresBackupRestore;
        var warnings = new List<string>();
        if (needsRestore)
        {
            warnings.Add(compatibility.Message);
        }

        return new UpdatePlan(
            UpdatePlanKind.Rollback,
            local.Version,
            installed.Version,
            CanProceed: true,
            Summary: $"Rollback von v{installed.Version} auf v{local.Version}",
            Changelog: "",
            Warnings: warnings,
            BlockReason: null,
            RequiresBackup: needsRestore,
            RequiresDataLoss: needsRestore,
            RestoreBackup: compatibility.Backup,
            NeedsDownload: false,
            DownloadSize: 0,
            HasSchemaUpgrade: false);
    }

    /// <inheritdoc />
    public async Task<UpdateResult> InstallAsync(string version, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return UpdateResult.Failure("Es läuft bereits ein Update oder Rollback.");
        }

        BackupInfo? backup = null;
        try
        {
            progress?.Report(new UpdateProgress(UpdateStep.Checking, "Voraussetzungen werden geprüft …"));
            var plan = await PrepareUpdateAsync(version, cancellationToken).ConfigureAwait(false);
            if (!plan.CanProceed)
            {
                return UpdateResult.Failure(plan.BlockReason ?? "Das Update kann nicht gestartet werden.");
            }

            var available = await _updates.GetReleasesAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
            var target = available.FirstOrDefault(r => SemanticVersion.SameVersion(r.Version, plan.Version));
            if (target is null)
            {
                return UpdateResult.Failure($"Version v{plan.Version} wurde in der Releaseliste nicht gefunden.");
            }

            var installed = _updates.GetInstalled();
            var previousVersion = _releases.GetCurrentVersion() ?? installed.Version;

            progress?.Report(new UpdateProgress(UpdateStep.Maintenance, "Wartungsmodus wird aktiviert, laufende Aufträge werden abgewartet …"));
            using var maintenanceLease = await _maintenance.EnterAsync($"Update auf v{plan.Version}", _drainTimeout, cancellationToken).ConfigureAwait(false);

            progress?.Report(new UpdateProgress(UpdateStep.Backup, "Datensicherung wird erstellt …"));
            backup = await _backups.CreateBackupAsync($"Vor Update auf v{plan.Version}", cancellationToken: cancellationToken).ConfigureAwait(false);

            await _releases.InstallAsync(target, progress, cancellationToken).ConfigureAwait(false);

            progress?.Report(new UpdateProgress(UpdateStep.Switch, $"Aktive Version wird auf v{plan.Version} umgestellt …"));
            _stateStore.RecordSwitch(previousVersion, plan.Version);
            _releases.SwitchCurrent(plan.Version);

            var keep = _settings.Current.General.ReleasesToKeep;
            _releases.ApplyRetention(keep, [plan.Version, previousVersion, installed.Version]);

            _logger.LogInformation("Switched active release from v{Previous} to v{Target}; requesting restart", previousVersion, plan.Version);
            progress?.Report(new UpdateProgress(UpdateStep.Restart, $"Update auf v{plan.Version} abgeschlossen. Anwendung startet neu …", 1.0));
            _restart.RequestRestart();
            return new UpdateResult(true, $"Update auf v{plan.Version} abgeschlossen. Die Anwendung startet neu.", RestartRequested: true, Backup: backup);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Update to version {Version} was cancelled", version);
            return UpdateResult.Failure("Das Update wurde abgebrochen. Die aktive Version blieb unverändert.", backup);
        }
        catch (BackupException ex)
        {
            _logger.LogWarning(ex, "Pre-update backup failed");
            return UpdateResult.Failure("Datensicherung fehlgeschlagen: " + ex.Message + " Das Update wurde nicht durchgeführt.");
        }
        catch (ReleaseStoreException ex)
        {
            _logger.LogWarning(ex, "Release installation failed");
            return UpdateResult.Failure(ex.Message, backup);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during update to {Version}", version);
            return UpdateResult.Failure("Das Update ist unerwartet fehlgeschlagen. Die aktive Version blieb unverändert.", backup);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<UpdateResult> RollbackAsync(string version, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return UpdateResult.Failure("Es läuft bereits ein Update oder Rollback.");
        }

        BackupInfo? safetyBackup = null;
        try
        {
            progress?.Report(new UpdateProgress(UpdateStep.Checking, "Rollback wird geprüft …"));
            var plan = await PrepareRollbackAsync(version, cancellationToken).ConfigureAwait(false);
            if (!plan.CanProceed)
            {
                return UpdateResult.Failure(plan.BlockReason ?? "Das Rollback kann nicht gestartet werden.");
            }

            var installed = _updates.GetInstalled();
            var previousVersion = _releases.GetCurrentVersion() ?? installed.Version;

            progress?.Report(new UpdateProgress(UpdateStep.Maintenance, "Wartungsmodus wird aktiviert, laufende Aufträge werden abgewartet …"));
            using var maintenanceLease = await _maintenance.EnterAsync($"Rollback auf v{plan.Version}", _drainTimeout, cancellationToken).ConfigureAwait(false);

            if (plan.RequiresDataLoss && plan.RestoreBackup is { } restoreBackup)
            {
                progress?.Report(new UpdateProgress(UpdateStep.Restore, "Aktueller Stand wird gesichert und Backup wird wiederhergestellt …"));
                await _backups.RestoreBackupAsync(restoreBackup.Name, backupCurrentFirst: true, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new UpdateProgress(UpdateStep.Switch, $"Aktive Version wird auf v{plan.Version} zurückgesetzt …"));
            _stateStore.RecordSwitch(previousVersion, plan.Version);
            _releases.SwitchCurrent(plan.Version);

            _logger.LogInformation("Rolled back active release from v{Previous} to v{Target} (restoredBackup={Restored}); requesting restart",
                previousVersion, plan.Version, plan.RestoreBackup?.Name ?? "none");
            progress?.Report(new UpdateProgress(UpdateStep.Restart, $"Rollback auf v{plan.Version} abgeschlossen. Anwendung startet neu …", 1.0));
            _restart.RequestRestart();
            return new UpdateResult(true, $"Rollback auf v{plan.Version} abgeschlossen. Die Anwendung startet neu.", RestartRequested: true, Backup: safetyBackup);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Rollback to version {Version} was cancelled", version);
            return UpdateResult.Failure("Das Rollback wurde abgebrochen. Die aktive Version blieb unverändert.", safetyBackup);
        }
        catch (BackupException ex)
        {
            _logger.LogWarning(ex, "Backup restore during rollback failed");
            return UpdateResult.Failure("Wiederherstellung der Datensicherung fehlgeschlagen: " + ex.Message, safetyBackup);
        }
        catch (ReleaseStoreException ex)
        {
            _logger.LogWarning(ex, "Rollback switch failed");
            return UpdateResult.Failure(ex.Message, safetyBackup);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during rollback to {Version}", version);
            return UpdateResult.Failure("Das Rollback ist unerwartet fehlgeschlagen.", safetyBackup);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void DeleteInstalledRelease(string version)
    {
        var installed = _updates.GetInstalled();
        _releases.DeleteRelease(Normalize(version), [installed.Version]);
    }

    private static string Normalize(string? version)
    {
        var text = (version ?? "").Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        return text;
    }
}
