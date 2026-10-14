using Comicbaecker.Core.Identifiers;
using Comicbaecker.Tagging.Data;

namespace Comicbaecker.Tagging.Identification;

/// <summary>Scope of a remembered volume assignment (plan 05 "Für diesen Ordner/dieses Projekt merken").</summary>
public enum VolumeAssignmentScope
{
    /// <summary>A folder (key = FileLocation.ToString() of the folder).</summary>
    Folder,

    /// <summary>A project (key = project id).</summary>
    Project,
}

/// <summary>A remembered assignment (table <c>volume_assignments(scope_type, scope_key, volume_ids, updated_utc)</c>).</summary>
/// <param name="Scope">Scope type.</param>
/// <param name="ScopeKey">Folder location text ("Root:/rel") or project id.</param>
/// <param name="VolumeIds">Comic Vine volume ids.</param>
/// <param name="UpdatedUtc">Last update.</param>
public sealed record VolumeAssignment(VolumeAssignmentScope Scope, string ScopeKey, IReadOnlyList<ComicVineId> VolumeIds, DateTimeOffset UpdatedUtc);

/// <summary>Remembered volume ids per folder/project in <c>comicbaecker.db</c> (component "volume-assignments"). Module tagging-identify.</summary>
public interface IVolumeAssignmentStore
{
    /// <summary>Gets an assignment or null.</summary>
    Task<VolumeAssignment?> GetAsync(VolumeAssignmentScope scope, string scopeKey, CancellationToken cancellationToken);

    /// <summary>Gets assignments for many keys (auto-tag dialog per-folder table).</summary>
    Task<IReadOnlyList<VolumeAssignment>> GetManyAsync(VolumeAssignmentScope scope, IReadOnlyCollection<string> scopeKeys, CancellationToken cancellationToken);

    /// <summary>Stores/overwrites an assignment (empty list = delete).</summary>
    Task SetAsync(VolumeAssignmentScope scope, string scopeKey, IReadOnlyList<ComicVineId> volumeIds, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IVolumeAssignmentStore"/> (module tagging-identify).</summary>
public sealed class VolumeAssignmentStore(IAppDatabase database, TimeProvider timeProvider) : IVolumeAssignmentStore
{
    /// <summary>Migrations of component "volume-assignments" (defined by the module).</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations = [];

    /// <summary>Database.</summary>
    public IAppDatabase Database { get; } = database;

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public Task<VolumeAssignment?> GetAsync(VolumeAssignmentScope scope, string scopeKey, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-identify: see docs/plans/05-autotag-volume-id.md (Gemerkte Zuordnungen)");

    /// <inheritdoc />
    public Task<IReadOnlyList<VolumeAssignment>> GetManyAsync(VolumeAssignmentScope scope, IReadOnlyCollection<string> scopeKeys, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-identify: see docs/plans/05-autotag-volume-id.md (In Projekten mit mehreren Serien)");

    /// <inheritdoc />
    public Task SetAsync(VolumeAssignmentScope scope, string scopeKey, IReadOnlyList<ComicVineId> volumeIds, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-identify: see docs/plans/05-autotag-volume-id.md (Gemerkte Zuordnungen)");
}
