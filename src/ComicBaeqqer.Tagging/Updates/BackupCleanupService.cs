using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>Removes unfinished backups (<c>*.partial</c> folders of an interrupted update) when the application starts (plan 16 16.3). Never stops the start.</summary>
public sealed class BackupCleanupService(IBackupService backups, ILogger<BackupCleanupService> logger) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            backups.CleanupIncompleteBackups();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cleaning up unfinished backups failed");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
