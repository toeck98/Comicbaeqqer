using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ComicBaeqqer.Web.Services;

// Confirmation before a batch write replaces a foreign archive comment (plan 09 9.3, plan 15 H1 item 20). The editor save asks per file
// (WorkspaceActions.Editor); batch flows ask once for all affected files.
public sealed partial class WorkspaceActions
{
    private const int MaxListedForeignComments = 8;

    /// <summary>
    /// Asks once when a write of ComicBookLover tags (<paramref name="formats"/>, default the context's write formats) would replace the
    /// archive comment of one of <paramref name="paths"/> that is not ComicBookInfo. Returns the context with
    /// <see cref="TaggingContext.OverwriteForeignComment"/> set when the user agrees (and the context unchanged when nothing is affected);
    /// null when the user declines, so nothing is started.
    /// </summary>
    private async Task<TaggingContext?> ConfirmForeignCommentsAsync(TaggingContext context, IReadOnlyCollection<string> paths, IReadOnlyCollection<string>? formats = null)
    {
        if (context.OverwriteForeignComment || !(formats ?? context.WriteFormats).Contains("cbl", StringComparer.OrdinalIgnoreCase))
        {
            return context;
        }

        var archives = Services.GetService<IComicArchiveFactory>();
        if (archives is null)
        {
            return context;
        }

        var affected = await Task.Run(() => FindForeignComments(archives, paths)).ConfigureAwait(false);
        if (affected.Count == 0)
        {
            return context;
        }

        var names = string.Join(", ", affected.Take(MaxListedForeignComments).Select(Path.GetFileName));
        var more = affected.Count > MaxListedForeignComments ? $" und {affected.Count - MaxListedForeignComments} weitere" : "";
        var text = affected.Count == 1
            ? $"'{names}' hat bereits einen Archivkommentar, der kein ComicBookLover-Tag ist. Beim Speichern im Format ComicBookLover würde er ersetzt (das Änderungsprotokoll kann ihn wiederherstellen). Trotzdem speichern?"
            : $"{affected.Count} Archive haben bereits einen Archivkommentar, der kein ComicBookLover-Tag ist ({names}{more}). Beim Speichern im Format ComicBookLover würde er ersetzt (das Änderungsprotokoll kann ihn wiederherstellen). Trotzdem speichern? Bei „Abbrechen“ wird nichts gestartet.";
        if (!await Ui.ConfirmAsync("Vorhandene Archivkommentare", text, "Kommentare ersetzen", "Abbrechen", destructive: true).ConfigureAwait(false))
        {
            return null;
        }

        return context with { OverwriteForeignComment = true };
    }

    private static List<string> FindForeignComments(IComicArchiveFactory archives, IEnumerable<string> paths)
    {
        var found = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                using var archive = archives.Open(path);
                if (archive.GetComment().Length > 0 && !archive.HasTags("cbl"))
                {
                    found.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ComicBaeqqerException)
            {
                // an unreadable archive is reported by the write itself
            }
        }

        return found;
    }
}
