using System.Text;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>State of one row of the rename preview.</summary>
public enum RenameRowKind
{
    /// <summary>Will be renamed / moved.</summary>
    Rename,

    /// <summary>The name is already correct.</summary>
    Unchanged,

    /// <summary>Not renamed: tag read error or error of the renamer for this row (red).</summary>
    Error,

    /// <summary>Not renamed: the archive is not writable.</summary>
    NotWritable,

    /// <summary>Excluded by the user.</summary>
    Excluded,
}

/// <summary>One displayed row of the rename preview.</summary>
public sealed record RenameRow(RenamePreviewItem Item, string Folder, string OldName, string NewName, RenameRowKind Kind, string Status, IReadOnlyList<string> Notes)
{
    /// <summary>Source path (key of the row).</summary>
    public string SourcePath => Item.Target.SourcePath;
}

/// <summary>
/// Logic of the rename preview dialog (spec 09 §10.2-§10.6, GD-30..GD-33): rows of the preview exactly as they will run, error rows red and
/// excluded, length warnings, collisions between rows and with existing files (the run numbers them "name (1).cbz"), approved preview.
/// </summary>
public static class RenamePreviewLogic
{
    /// <summary>Longest file name component (characters on Windows, UTF-8 bytes elsewhere).</summary>
    public const int MaxNameLength = 255;

    /// <summary>Windows MAX_PATH including the terminating character.</summary>
    public const int MaxWindowsPathLength = 260;

    /// <summary>Longest path on Linux/macOS (PATH_MAX).</summary>
    public const int MaxUnixPathLength = 4096;

    /// <summary>Builds the rows; the order is the order of the preview (list order).</summary>
    public static IReadOnlyList<RenameRow> BuildRows(RenamePreview preview, ISet<string> excluded, bool windows, Func<string, string>? display = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        display ??= p => p;
        var comparer = windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var counted = preview.Items.Where(i => i.WillRename && !excluded.Contains(i.Target.SourcePath)).ToList();
        var duplicateTargets = counted.GroupBy(i => i.Target.TargetPath!, comparer).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(comparer);
        var seen = new HashSet<string>(comparer);
        var rows = new List<RenameRow>();
        foreach (var item in preview.Items)
        {
            var target = item.Target;
            var oldName = Path.GetFileName(target.SourcePath);
            var newName = target.TargetPath is null ? "" : Path.GetFileName(target.TargetPath);
            var folder = target.TargetPath is null ? Path.GetDirectoryName(target.SourcePath) ?? "" : Path.GetDirectoryName(target.TargetPath) ?? "";
            var notes = new List<string>();
            RenameRowKind kind;
            string status;
            if (item.ReadError is not null)
            {
                kind = RenameRowKind.Error;
                status = "Fehler beim Lesen der Tags: " + item.ReadError;
            }
            else if (target.Error is not null)
            {
                kind = RenameRowKind.Error;
                status = target.Error;
            }
            else if (!item.Writable)
            {
                kind = RenameRowKind.NotWritable;
                status = "übersprungen (nicht schreibbar)";
            }
            else if (target.Unchanged || target.TargetPath is null)
            {
                kind = RenameRowKind.Unchanged;
                status = "bereits korrekt";
            }
            else if (excluded.Contains(target.SourcePath))
            {
                kind = RenameRowKind.Excluded;
                status = "ausgeschlossen";
            }
            else
            {
                kind = RenameRowKind.Rename;
                status = target.CaseOnly ? "nur Groß-/Kleinschreibung" : "wird umbenannt";
                if (target.Conflict)
                {
                    notes.Add("Die Zieldatei existiert bereits – es wird eine Nummer angehängt, z. B. „(1)“.");
                }

                if (duplicateTargets.Contains(target.TargetPath))
                {
                    notes.Add(seen.Add(target.TargetPath)
                        ? "Mehrere Archive erhalten diesen Namen – die weiteren bekommen eine Nummer angehängt."
                        : "Dieser Name ist schon für ein anderes Archiv vorgesehen – es wird eine Nummer angehängt.");
                }
            }

            if (target.TargetPath is not null && kind is RenameRowKind.Rename or RenameRowKind.Excluded)
            {
                notes.AddRange(LengthWarnings(target.TargetPath, windows));
            }

            notes.AddRange(target.Warnings);
            rows.Add(new RenameRow(item, display(folder), oldName, newName, kind, status, notes));
        }

        return rows;
    }

    /// <summary>Warnings for a target that is too long for the file system.</summary>
    public static IReadOnlyList<string> LengthWarnings(string targetPath, bool windows)
    {
        var warnings = new List<string>();
        var name = Path.GetFileName(targetPath);
        var nameLength = windows ? name.Length : Encoding.UTF8.GetByteCount(name);
        if (nameLength > MaxNameLength)
        {
            warnings.Add($"Der Dateiname ist mit {nameLength} {(windows ? "Zeichen" : "Bytes")} länger als {MaxNameLength}.");
        }

        var limit = windows ? MaxWindowsPathLength : MaxUnixPathLength;
        if (targetPath.Length >= limit)
        {
            warnings.Add($"Der Pfad ist mit {targetPath.Length} Zeichen länger als erlaubt ({limit - 1}).");
        }

        return warnings;
    }

    /// <summary>
    /// The preview that is executed: exactly the rows shown that will be renamed and were not excluded (GD-30/GD-32: error rows and
    /// excluded rows never run). Returns the same template error state.
    /// </summary>
    public static RenamePreview Approved(RenamePreview preview, ISet<string> excluded) =>
        new([.. preview.Items.Where(i => i.WillRename && !excluded.Contains(i.Target.SourcePath))], preview.TemplateError) { TemplateErrorDetail = preview.TemplateErrorDetail };

    /// <summary>Options of the preview and of the run (renamer options are re-created from the CURRENT settings every time, GD-31).</summary>
    public static RenameBatchOptions BuildOptions(AppSettings settings, TaggingContext context)
    {
        var rename = settings.FileRename;
        var moving = rename.Move || rename.OnlyMove;
        return new RenameBatchOptions
        {
            Context = context,
            Renamer = rename.ToRenamerOptions(),
            AutoExtension = rename.AutoExtension,
            Directory = moving && !string.IsNullOrWhiteSpace(rename.Dir) ? rename.Dir.Trim() : null,
        };
    }
}
