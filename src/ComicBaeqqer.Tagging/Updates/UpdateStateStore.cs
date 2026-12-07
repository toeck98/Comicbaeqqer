using System.Text.Json;
using ComicBaeqqer.Core.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Reads and writes <c>&lt;DataDirectory&gt;/update-state.json</c> (plan 16 16.2 step 6): recorded when <c>current</c> is switched and
/// confirmed when the new version finishes starting up.
/// </summary>
public interface IUpdateStateStore
{
    /// <summary>Reads the current state file; null when it does not exist or cannot be parsed.</summary>
    UpdateState? Read();

    /// <summary>Writes the state file atomically (temp file + replace).</summary>
    void Write(UpdateState state);

    /// <summary>Records a freshly switched target version (unconfirmed, 0 failed attempts).</summary>
    UpdateState RecordSwitch(string? previousVersion, string targetVersion);

    /// <summary>
    /// Confirms the running version when <c>update-state.json</c> names it as an unconfirmed target, recording the reached schema versions.
    /// Returns true when the state was updated.
    /// </summary>
    bool ConfirmCurrent(InstalledVersionInfo installed);
}

/// <summary>Default <see cref="IUpdateStateStore"/> storing camelCase JSON in <c>&lt;DataDirectory&gt;/update-state.json</c>.</summary>
public sealed class UpdateStateStore : IUpdateStateStore
{
    /// <summary>File name inside the data directory.</summary>
    public const string FileName = "update-state.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateStateStore> _logger;
    private readonly object _gate = new();

    /// <summary>Creates the store for <paramref name="paths"/>.</summary>
    public UpdateStateStore(IAppPaths paths, TimeProvider time, ILogger<UpdateStateStore> logger)
        : this(Path.Combine(paths.DataDirectory, FileName), time, logger)
    {
    }

    /// <summary>Creates the store for an explicit file path (tests).</summary>
    internal UpdateStateStore(string filePath, TimeProvider time, ILogger<UpdateStateStore> logger)
    {
        _filePath = filePath;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc />
    public UpdateState? Read()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                return JsonSerializer.Deserialize<UpdateState>(json, JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(ex, "Could not read update-state.json");
                return null;
            }
        }
    }

    /// <inheritdoc />
    public void Write(UpdateState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _filePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            var json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(temp, json);
            File.Move(temp, _filePath, overwrite: true);
        }
    }

    /// <inheritdoc />
    public UpdateState RecordSwitch(string? previousVersion, string targetVersion)
    {
        var state = new UpdateState(
            previousVersion,
            targetVersion,
            _time.GetUtcNow(),
            Confirmed: false,
            FailedAttempts: 0);
        Write(state);
        return state;
    }

    /// <inheritdoc />
    public bool ConfirmCurrent(InstalledVersionInfo installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        lock (_gate)
        {
            var state = Read();
            if (state is null || state.Confirmed)
            {
                return false;
            }

            if (!SemanticVersion.SameVersion(state.TargetVersion, installed.Version))
            {
                return false;
            }

            var confirmed = state with
            {
                Confirmed = true,
                ConfirmedAtUtc = _time.GetUtcNow(),
                SettingsSchemaVersion = installed.SettingsSchemaVersion,
                DbSchemaVersion = installed.DatabaseSchemaVersion,
            };
            Write(confirmed);
            return true;
        }
    }
}

/// <summary>
/// Startup service (plan 16 16.2 step 6): marks a freshly activated release as confirmed in <c>update-state.json</c> and cleans up unfinished
/// work in <c>releases/</c>. Never fails startup.
/// </summary>
internal sealed class UpdateConfirmationService : IHostedService
{
    private readonly IUpdateService _updates;
    private readonly IUpdateStateStore _stateStore;
    private readonly IReleaseStore _releaseStore;
    private readonly ILogger<UpdateConfirmationService> _logger;

    public UpdateConfirmationService(
        IUpdateService updates,
        IUpdateStateStore stateStore,
        IReleaseStore releaseStore,
        ILogger<UpdateConfirmationService> logger)
    {
        _updates = updates;
        _stateStore = stateStore;
        _releaseStore = releaseStore;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var installed = _updates.GetInstalled();
            if (_stateStore.ConfirmCurrent(installed))
            {
                _logger.LogInformation("Confirmed update to version {Version} (settings schema {SettingsSchema}, db schema {DbSchema})",
                    installed.Version, installed.SettingsSchemaVersion, installed.DatabaseSchemaVersion);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Confirming update-state.json failed");
        }

        try
        {
            var cleaned = _releaseStore.CleanupLeftovers();
            if (cleaned > 0)
            {
                _logger.LogInformation("Removed {Count} leftover temporary item(s) from releases/", cleaned);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cleaning up release leftovers failed");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
