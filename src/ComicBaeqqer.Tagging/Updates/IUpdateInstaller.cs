using Microsoft.Extensions.Hosting;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Abstraction so <c>ComicBaeqqer.Tagging</c> can pause and drain jobs during an update/rollback without depending on <c>ComicBaeqqer.Web</c>.
/// The web layer wires this to <c>IJobService.EnterMaintenanceAsync</c> / <c>ExitMaintenance</c>.
/// </summary>
public interface IUpdateMaintenanceCoordinator
{
    /// <summary>
    /// Enters maintenance mode, waits for running jobs up to <paramref name="drainTimeout"/> and cancels any remaining ones.
    /// Disposing the returned handle leaves maintenance mode.
    /// </summary>
    Task<IDisposable> EnterAsync(string reason, TimeSpan drainTimeout, CancellationToken cancellationToken);
}

/// <summary>Default no-op coordinator when no web job service is registered (e.g. headless tests).</summary>
internal sealed class NoOpUpdateMaintenanceCoordinator : IUpdateMaintenanceCoordinator
{
    private static readonly IDisposable EmptyLease = new EmptyDisposable();

    public Task<IDisposable> EnterAsync(string reason, TimeSpan drainTimeout, CancellationToken cancellationToken) =>
        Task.FromResult(EmptyLease);

    private sealed class EmptyDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Triggers a clean process stop so that systemd (<c>Restart=on-failure</c>) or the Windows service restarts the application from the newly
/// linked <c>current</c> folder (plan 16 16.2 step 5).
/// </summary>
public interface IUpdateRestartTrigger
{
    /// <summary>Schedules a graceful application shutdown with a non-zero exit code (75) so <c>Restart=on-failure</c> restarts the service.</summary>
    void RequestRestart();
}

/// <summary>Default <see cref="IUpdateRestartTrigger"/> setting exit code 75 and stopping the host shortly after returning to the UI.</summary>
internal sealed class HostLifetimeUpdateRestartTrigger : IUpdateRestartTrigger
{
    /// <summary>Exit code 75 (EX_TEMPFAIL) causes systemd Restart=on-failure and Windows service recovery to restart the process.</summary>
    public const int RestartExitCode = 75;

    private readonly IHostApplicationLifetime _lifetime;

    public HostLifetimeUpdateRestartTrigger(IHostApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
    }

    public void RequestRestart()
    {
        Environment.ExitCode = RestartExitCode;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            _lifetime.StopApplication();
        });
    }
}

/// <summary>
/// Orchestrates one-click updates and rollbacks (plan 16 16.2 / 16.3, step U7): prepares plans without modifying anything, coordinates
/// maintenance mode, snapshot backups, download/verification/extraction, <c>update-state.json</c>, atomic <c>current</c> switching and restart.
/// </summary>
public interface IUpdateInstaller
{
    /// <summary>Whether in-app update and rollback are available in this installation.</summary>
    ReleaseStoreCapability GetCapability();

    /// <summary>Installed versions below <c>releases/</c>, newest first.</summary>
    IReadOnlyList<InstalledRelease> GetInstalledReleases();

    /// <summary>Computes what updating to <paramref name="version"/> would do, without changing anything.</summary>
    Task<UpdatePlan> PrepareUpdateAsync(string version, CancellationToken cancellationToken);

    /// <summary>Computes what rolling back to the installed <paramref name="version"/> would do, without changing anything.</summary>
    Task<UpdatePlan> PrepareRollbackAsync(string version, CancellationToken cancellationToken);

    /// <summary>Runs the full update flow: check, maintenance mode, backup, download/verify/extract, state file, switch, retention, restart.</summary>
    Task<UpdateResult> InstallAsync(string version, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Runs the full rollback flow: check, maintenance mode, optional pre-rollback backup + backup restore, state file, switch, restart.</summary>
    Task<UpdateResult> RollbackAsync(string version, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Deletes one inactive installed version from <c>releases/</c>.</summary>
    void DeleteInstalledRelease(string version);
}
