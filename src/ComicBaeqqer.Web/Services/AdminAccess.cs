using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Checks whether the current user may perform server-level administrative actions (in-app updates, rollbacks, manual backups; plan 16 16.2).
/// </summary>
public interface IAdminAccess
{
    /// <summary>
    /// True when authentication is <c>"None"</c> (trust model of docs/HOSTING.md), or when authentication is <c>"Windows"</c> and the
    /// authenticated user matches an entry in <c>ComicBaeqqer:Security:Administrators</c> (user name or group/role).
    /// </summary>
    Task<bool> IsAdministratorAsync();
}

/// <summary>Default <see cref="IAdminAccess"/>.</summary>
public sealed class AdminAccess : IAdminAccess
{
    private readonly SecurityOptions _security;
    private readonly AuthenticationStateProvider? _auth;

    /// <summary>Creates the checker from options and optional Blazor authentication state.</summary>
    public AdminAccess(IOptions<ComicBaeqqerOptions> options, IServiceProvider services)
        : this(options.Value.Security, services.GetService<AuthenticationStateProvider>())
    {
    }

    /// <summary>Creates the checker directly (tests).</summary>
    internal AdminAccess(SecurityOptions security, AuthenticationStateProvider? auth)
    {
        _security = security;
        _auth = auth;
    }

    /// <inheritdoc />
    public async Task<bool> IsAdministratorAsync()
    {
        if (!string.Equals(_security.Authentication, AuthenticationModes.Windows, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (_auth is null || _security.Administrators.Count == 0)
        {
            return false;
        }

        // AdminAccess queries authentication state on demand and never caches it across calls.
#pragma warning disable BL0013
        var state = await _auth.GetAuthenticationStateAsync().ConfigureAwait(false);
#pragma warning restore BL0013
        var user = state.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var name = user.Identity.Name;
        foreach (var entry in _security.Administrators)
        {
            var trimmed = entry?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (name is not null && string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (user.IsInRole(trimmed))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Wires <see cref="IUpdateMaintenanceCoordinator"/> to <see cref="IJobService"/> (pauses both lanes during updates/rollbacks).</summary>
internal sealed class JobServiceMaintenanceCoordinator : IUpdateMaintenanceCoordinator
{
    private readonly IJobService _jobs;

    public JobServiceMaintenanceCoordinator(IJobService jobs)
    {
        _jobs = jobs;
    }

    public async Task<IDisposable> EnterAsync(string reason, TimeSpan drainTimeout, CancellationToken cancellationToken)
    {
        await _jobs.EnterMaintenanceAsync(reason, drainTimeout, cancellationToken).ConfigureAwait(false);
        return new MaintenanceLease(_jobs);
    }

    private sealed class MaintenanceLease(IJobService jobs) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                jobs.ExitMaintenance();
            }
        }
    }
}
