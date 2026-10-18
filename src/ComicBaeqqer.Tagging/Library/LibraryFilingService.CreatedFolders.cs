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
    public static bool IsCreatedFolderEntry(ChangeLogEntry entry) => FilingSupport.IsCreatedFolderEntry(entry, FolderMarker);

    // Logs every missing folder from directory upwards (shallowest first) before the filing creates it. Stops at the first existing
    // folder, at a configured download/target folder and at the root of a share.
    private Task RecordNewFoldersAsync(string directory, LibraryFolderMap map, Guid jobId, CancellationToken cancellationToken) =>
        _support.RecordNewFoldersAsync(directory, map, jobId, FolderMarker, cancellationToken);

    // After the files of a job went back: removes the logged folders that are empty now, deepest first.
    private Task<List<string>> RemoveCreatedFoldersAsync(IEnumerable<ChangeLogEntry> entries, CancellationToken cancellationToken) =>
        _support.RemoveCreatedFoldersAsync(entries, FolderMarker, cancellationToken);
}
