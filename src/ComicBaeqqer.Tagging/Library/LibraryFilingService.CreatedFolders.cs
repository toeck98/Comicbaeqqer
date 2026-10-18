using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Library;

// Folders created in the library by a filing job (plan 12 12.3): each one is logged as an "other" entry of the job with
// FolderMarker as message, so that the undo can remove it again once it is empty. Folders that existed before the filing are
// never logged and therefore never removed; configured folders and share roots are never logged either.
public sealed partial class LibraryFilingService
{
    /// <summary>Message of the change log entry of a folder created in the library by a filing job (plan 12 12.3).</summary>
    public const string FolderMarker = "[library-folder]";

    /// <summary>True for the change log entry of a folder the filing created in the library.</summary>
    public static bool IsCreatedFolderEntry(ChangeLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Action == ChangeAction.Other && string.Equals(entry.Message, FolderMarker, StringComparison.Ordinal);
    }

    // Logs every missing folder from directory upwards (shallowest first) before the filing creates it. Stops at the first existing
    // folder, at a configured download/target folder and at the root of a share.
    private async Task RecordNewFoldersAsync(string directory, LibraryFolderMap map, Guid jobId, CancellationToken cancellationToken)
    {
        if (changeLog is null)
        {
            return;
        }

        var missing = new List<string>();
        var current = Path.GetFullPath(directory);
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current) && !File.Exists(current))
        {
            var location = policy.ToLocation(current);
            if (location is null || location.RelativePath.Length == 0 || map.Classify(location).Kind != LibraryFolderKind.None)
            {
                break;
            }

            missing.Add(current);
            current = Path.GetDirectoryName(current);
        }

        for (var i = missing.Count - 1; i >= 0; i--)
        {
            var folder = missing[i];
            var handle = await changeLog.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Other, PathBefore = folder, JobId = jobId, Message = FolderMarker }, cancellationToken).ConfigureAwait(false);
            await changeLog.CompleteAsync(handle, new ChangeLogCompletion { PathAfter = folder, Message = FolderMarker }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // After the files of a job went back: removes the logged folders that are empty now, deepest first. A folder that still has
    // content (e.g. files added later) stays and its entry stays open; a folder that is gone already counts as removed.
    private async Task<List<string>> RemoveCreatedFoldersAsync(IEnumerable<ChangeLogEntry> entries, CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        var folders = entries
            .Where(IsCreatedFolderEntry)
            .Select(e => (Entry: e, Path: changeLog!.ToFullPath(e.After ?? e.Before)))
            .Where(f => f.Path is not null)
            .OrderByDescending(f => f.Path!.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar))
            .ThenByDescending(f => f.Entry.Id)
            .ToList();
        var done = new List<long>();
        foreach (var (entry, path) in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(path))
            {
                done.Add(entry.Id);
                continue;
            }

            if (await TryDeleteEmptyDirectoryAsync(path!, cancellationToken).ConfigureAwait(false))
            {
                done.Add(entry.Id);
                removed.Add(path!);
                events.Publish(new FileEvent(FileEventKind.Deleted, path!));
            }
        }

        if (done.Count > 0)
        {
            await changeLog!.MarkRevertedAsync(done, CancellationToken.None).ConfigureAwait(false);
        }

        return removed;
    }
}
