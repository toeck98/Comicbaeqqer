using ComicBaeqqer.Core.Filtering;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>
/// Smart projects (docs/plans/07 section 7.5): projects whose files result from a filter over the metadata index and refresh
/// automatically when the index changes. Implemented by <see cref="ProjectStore"/> (same database, same <c>Changed</c> event);
/// use <see cref="IProjectStore.GetItemsAsync"/> to read the current hits like those of a normal project. Module tagging-data.
/// </summary>
public interface ISmartProjectService
{
    /// <summary>The ready-made filters (quality checks of section 7.4).</summary>
    IReadOnlyList<FilterPreset> Presets { get; }

    /// <summary>Creates a smart project; throws <see cref="ArgumentException"/> (message names the problems) for an invalid definition.</summary>
    Task<Project> CreateSmartAsync(string name, string? description, string? owner, bool shared, SmartProjectDefinition definition, CancellationToken cancellationToken);

    /// <summary>The definition of a smart project; null for a manual or unknown project.</summary>
    Task<SmartProjectDefinition?> GetDefinitionAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Replaces the definition of a smart project (<see cref="InvalidOperationException"/> for a manual project, <see cref="ArgumentException"/> for an invalid definition).</summary>
    Task<Project> UpdateDefinitionAsync(Guid projectId, SmartProjectDefinition definition, CancellationToken cancellationToken);

    /// <summary>"In normales Projekt umwandeln": freezes the current hit list as the items of a manual project (statuses are kept).</summary>
    Task<Project> ConvertToManualAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Evaluates a definition without a project (live preview in the filter editor).</summary>
    Task<SmartProjectResult> PreviewAsync(SmartProjectDefinition definition, CancellationToken cancellationToken);
}
