using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Hosting;

namespace ComicBaeqqer.Web.Services;

/// <summary>Default <see cref="IJobService"/> + hosted worker (module web-explorer-editor).</summary>
public sealed class JobService : BackgroundService, IJobService
{
    private readonly ILogger<JobService> _logger;

    /// <summary>Creates the service (must not throw).</summary>
    public JobService(IProjectStore projects, IFileAccessPolicy policy, TimeProvider timeProvider, ILogger<JobService> logger)
    {
        Projects = projects;
        Policy = policy;
        TimeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Project store (per-file results of project jobs -> project_items.last_status, plan 03).</summary>
    public IProjectStore Projects { get; }

    /// <summary>Policy (absolute path -> FileLocation for the project status update).</summary>
    public IFileAccessPolicy Policy { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public JobSnapshot Enqueue(JobRequest request) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §5 Port requirements, docs/spec/07-renamer-cbl-cli-settings.md §6.14");

    /// <inheritdoc />
    public IReadOnlyList<JobSnapshot> GetJobs() => [];

    /// <inheritdoc />
    public JobSnapshot? Get(Guid id) => null;

    /// <inheritdoc />
    public bool Cancel(Guid id) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §8 (cancel)");

    /// <inheritdoc />
    public JobSnapshot? RetryFailed(Guid id) =>
        throw new NotImplementedException("web-explorer-editor: see docs/ARCHITECTURE.md (Jobs panel: retry failed)");

    /// <inheritdoc />
    public bool Remove(Guid id) =>
        throw new NotImplementedException("web-explorer-editor: see docs/ARCHITECTURE.md (Jobs panel)");

    /// <inheritdoc />
    public IDisposable Subscribe(Action<JobSnapshot> onChanged) =>
        throw new NotImplementedException("web-explorer-editor: see docs/ARCHITECTURE.md (Jobs panel), KI-REQ-12");

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // web-explorer-editor: process the job channel here. The stub idles so the host starts.
        _logger.LogDebug("JobService worker started (not implemented yet)");
        return Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
    }
}
