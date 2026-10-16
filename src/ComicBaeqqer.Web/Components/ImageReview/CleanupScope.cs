using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.ImageReview;

/// <summary>Turns the start scope of a cleanup or detection job (selection, folder, project) into absolute archive paths.</summary>
public static class CleanupScope
{
    /// <summary>The archives of the explorer selection (folders are expanded recursively; placeholders and missing files are skipped).</summary>
    public static IReadOnlyList<string> FromSelection(IEnumerable<FileEntry> selection, IFileAccessPolicy policy, IImageCleanupService service)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var result = new List<string>();
        foreach (var entry in selection)
        {
            if (entry.State is FileEntryState.Missing or FileEntryState.RootUnavailable or FileEntryState.Placeholder)
            {
                continue;
            }

            var path = !string.IsNullOrEmpty(entry.FullPath)
                ? entry.FullPath
                : entry.Location is { } location && policy.Resolve(location, FileAccessKind.Read) is { Allowed: true, FullPath: { } full } ? full : null;
            if (path is null)
            {
                continue;
            }

            if (Directory.Exists(path) && !entry.IsFolderComic)
            {
                result.AddRange(service.EnumerateArchives(path, recursive: true));
            }
            else
            {
                result.Add(path);
            }
        }

        return Distinct(result);
    }

    /// <summary>The archives below a folder of a share.</summary>
    public static IReadOnlyList<string> FromFolder(string rootName, string relativeFolder, bool recursive, IFileAccessPolicy policy, IImageCleanupService service)
    {
        var check = policy.Resolve(new FileLocation(rootName, (relativeFolder ?? string.Empty).Trim('/')), FileAccessKind.Read);
        if (!check.Allowed || check.FullPath is not { } full)
        {
            throw new InvalidOperationException("The folder is not accessible: " + (check.DenialReason ?? rootName));
        }

        return Distinct(service.EnumerateArchives(full, recursive));
    }

    /// <summary>The existing files of a project (placeholders and files outside the shares are skipped).</summary>
    public static async Task<IReadOnlyList<string>> FromProjectAsync(Guid projectId, IProjectStore store, IFileAccessPolicy policy, CancellationToken cancellationToken)
    {
        var result = new List<string>();
        foreach (var item in await store.GetItemsAsync(projectId, cancellationToken).ConfigureAwait(false))
        {
            if (item.Location is { } location && policy.Resolve(location, FileAccessKind.Read) is { Allowed: true, FullPath: { } full })
            {
                result.Add(full);
            }
        }

        return Distinct(result);
    }

    private static List<string> Distinct(IEnumerable<string> paths) => [.. paths.Distinct(StringComparer.OrdinalIgnoreCase)];
}
