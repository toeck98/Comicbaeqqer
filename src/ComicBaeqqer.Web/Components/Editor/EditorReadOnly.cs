using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Web.Components.Shell;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Decides whether the file in the editor may be written at all (read-only share or archive, KI-REQ-04).</summary>
public static class EditorReadOnly
{
    /// <summary>German tooltip/alert text of the read-only state.</summary>
    public const string RootReason = "Die Freigabe ist schreibgeschützt.";

    /// <summary>
    /// The reason why <paramref name="entry"/> cannot be saved (German), or null if saving is possible: a read-only root, or an
    /// archive whose capabilities say it can be neither written nor converted for writing. Conversion-capable files (RAR) stay savable
    /// (the save asks for the conversion).
    /// </summary>
    public static string? Reason(FileEntry? entry, IEnumerable<FileRoot>? roots)
    {
        if (entry is null)
        {
            return null;
        }

        var rootReadOnly = entry.Location is { } location &&
            roots?.FirstOrDefault(r => string.Equals(r.Name, location.RootName, StringComparison.OrdinalIgnoreCase)) is { ReadOnly: true };
        if (rootReadOnly)
        {
            return RootReason;
        }

        if (FileListModel.IsReadOnly(entry, false))
        {
            var detail = entry.Capabilities?.ReadOnlyReason ?? entry.Capabilities?.UnsupportedReason;
            return string.IsNullOrWhiteSpace(detail) ? "Die Datei ist schreibgeschützt." : "Die Datei ist schreibgeschützt: " + detail;
        }

        return null;
    }
}
