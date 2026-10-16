using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Converts the selection of the workspace into bulk edit targets (server paths in list order).</summary>
public static class BulkEditTargets
{
    /// <summary>Builds the targets; entries without an accessible path are counted in <c>Skipped</c> (placeholders, denied roots).</summary>
    public static (IReadOnlyList<BulkEditTarget> Targets, int Skipped) Build(IReadOnlyList<FileEntry> selection, IFileAccessPolicy? policy)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var targets = new List<BulkEditTarget>(selection.Count);
        var skipped = 0;
        foreach (var entry in selection)
        {
            var path = PathOf(entry, policy);
            if (path is null)
            {
                skipped++;
                continue;
            }

            targets.Add(new BulkEditTarget(path, entry.ProjectItem?.SortOrder));
        }

        return (targets, skipped);
    }

    /// <summary>Server path of an entry or null.</summary>
    public static string? PathOf(FileEntry entry, IFileAccessPolicy? policy)
    {
        if (!string.IsNullOrEmpty(entry.FullPath))
        {
            return entry.FullPath;
        }

        return entry.Location is { } location && policy?.Resolve(location, FileAccessKind.Read) is { Allowed: true, FullPath: { } full } ? full : null;
    }

    /// <summary>True when the entry is an archive that cannot be written in place (RAR/CBR) and needs the conversion question.</summary>
    public static bool NeedsConversion(FileEntry entry, string path)
    {
        if (entry.Capabilities is { } capabilities)
        {
            return capabilities.NeedsConversionToWrite;
        }

        var extension = System.IO.Path.GetExtension(path);
        return extension.Equals(".cbr", StringComparison.OrdinalIgnoreCase) || extension.Equals(".rar", StringComparison.OrdinalIgnoreCase);
    }
}
