using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Web.Services;

/// <summary>Adding the explorer selection to a project (docs/plans/03-projektansicht.md "Dateien hinzufügen"). No UI.</summary>
public static class ProjectAddLogic
{
    /// <summary>Distinct file locations of a selection (placeholders and rows without location are skipped, first occurrence wins).</summary>
    public static IReadOnlyList<FileLocation> LocationsOf(IReadOnlyList<FileEntry> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var seen = new HashSet<FileLocation>(FileLocation.Comparer);
        var result = new List<FileLocation>();
        foreach (var entry in selection)
        {
            if (entry.State != FileEntryState.Placeholder && entry.Location is { } location && seen.Add(location))
            {
                result.Add(location);
            }
        }

        return result;
    }

    /// <summary>Adds the selection to the project and returns the store result; null when the selection holds no file.</summary>
    public static async Task<ProjectAddResult?> AddAsync(IProjectStore store, Guid projectId, IReadOnlyList<FileEntry> selection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var locations = LocationsOf(selection);
        if (locations.Count == 0)
        {
            return null;
        }

        return await store.AddFilesAsync(projectId, locations, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>German toast text, e.g. "2 Dateien zu „X-Men“ hinzugefügt. 3 Dateien waren bereits im Projekt."</summary>
    public static string ResultText(ProjectAddResult result, string? projectName)
    {
        ArgumentNullException.ThrowIfNull(result);
        var target = string.IsNullOrWhiteSpace(projectName) ? "dem Projekt" : $"„{projectName}“";
        var parts = new List<string>();
        if (result.Added > 0)
        {
            parts.Add(result.Added == 1 ? $"1 Datei zu {target} hinzugefügt." : $"{result.Added} Dateien zu {target} hinzugefügt.");
        }

        if (result.AlreadyPresent > 0)
        {
            parts.Add(result.AlreadyPresent == 1 ? "1 Datei war bereits im Projekt." : $"{result.AlreadyPresent} Dateien waren bereits im Projekt.");
        }

        return parts.Count == 0 ? "Keine Dateien hinzugefügt." : string.Join(' ', parts);
    }

    /// <summary>Toast severity: duplicates only is informational, nothing added is a warning.</summary>
    public static bool AddedAnything(ProjectAddResult result) => result.Added > 0;
}
