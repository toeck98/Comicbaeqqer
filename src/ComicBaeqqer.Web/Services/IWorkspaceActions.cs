namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Orchestrates the toolbar / context-menu actions on the selection (docs/ARCHITECTURE.md "Toolbar / context menu",
/// docs/plans/02-dateiexplorer.md "Aktionen", spec 08 §1.13–§1.16): dirty checks (IUiDialogService), typed dialogs
/// (IDialogLauncher), background jobs (IJobService with a settings snapshot; ProjectId set when the active file set is a
/// project so statuses are written back), toasts. Write actions are disabled for read-only roots (capabilities); RAR targets
/// ask for conversion (plan 01). Every method catches and reports errors (never kills the circuit). Scoped. Module web-explorer-editor.
/// </summary>
public interface IWorkspaceActions
{
    /// <summary>"Speichern" (prompt_on_save, concurrent-change question, CBR conversion question; spec 08 §1.14, plans 01/02).</summary>
    Task SaveAsync();

    /// <summary>"Speichern &amp; nächste" (plan 02).</summary>
    Task SaveAndNextAsync();

    /// <summary>"Tags löschen" for the selection (job; Entf key after confirmation).</summary>
    Task RemoveTagsAsync();

    /// <summary>"Tags kopieren" for the selection (job).</summary>
    Task CopyTagsAsync();

    /// <summary>"Online suchen" / literal search for the single selected file (spec 09 §1; volume/issue id field, plan 05).</summary>
    Task SearchOnlineAsync(bool literal);

    /// <summary>"Automatisch identifizieren" for the single selected file (spec 09 §1.10).</summary>
    Task AutoIdentifyAsync();

    /// <summary>"Auto-Tag" for the selection (start dialog incl. search scope/volume ids, job, review of LowConfidence/MultipleMatches).</summary>
    Task AutoTagAsync();

    /// <summary>"Cover austauschen" for the selected files (dialog walks through the files: source, replace/add, preview, rule for all; plan 07 7.9, plan 15 15.4).</summary>
    Task ReplaceCoverAsync();

    /// <summary>"Cover von Comic Vine einsetzen" for the selection (list preview, then job; plan 07 7.9).</summary>
    Task SetCoversOnlineAsync();

    /// <summary>"Umbenennen" for the selection (preview dialog, job with the approved preview).</summary>
    Task RenameAsync();

    /// <summary>"Als CBZ exportieren/konvertieren" for the selection (convert dialog, job).</summary>
    Task ConvertAsync();

    /// <summary>"Dateiname -> Metadaten": single file -> into the form; several -> job (spec 08 §1.16).</summary>
    Task ParseFilenameAsync(bool splitWords = false);

    /// <summary>"CBL-Transformation": single file -> form; several -> job.</summary>
    Task ApplyCblTransformAsync();

    /// <summary>"Auto-Imprint" on the form (spec 08 §1.16).</summary>
    Task AutoImprintAsync();

    /// <summary>"Archivinformationen neu berechnen" (spec 08 §1.16, GM-11) – background.</summary>
    Task RecalculateArchiveInfoAsync();

    /// <summary>Bulk edit: preview dialog for the editor's BulkEditSpec, then job (plan 04).</summary>
    Task BulkEditAsync(ComicBaeqqer.Core.BulkEdit.BulkEditSpec spec);

    /// <summary>Undo of a finished bulk edit job (plan 04 "Rückgängig").</summary>
    Task UndoJobAsync(Guid jobId);

    /// <summary>"Zu Projekt hinzufügen …" (dialog; Ctrl+P adds to the active target project without dialog, plan 03).</summary>
    Task AddToProjectAsync(bool useActiveTarget);

    /// <summary>"Pfad kopieren" (display path "Root:/rel" to the clipboard).</summary>
    Task CopyPathAsync();

    /// <summary>Opens the review dialog for the review-needing results of a finished auto-tag job.</summary>
    Task ReviewAutoTagResultsAsync(Guid jobId);

    /// <summary>Asks the dirty question if needed; true = continue (saved or discarded).</summary>
    Task<bool> ConfirmLeaveCurrentAsync();

    /// <summary>"In Bibliothek verschieben" for the selected files (plan 09 section 9.1): preview dialog, then a job.</summary>
    Task MoveToLibraryAsync();

    /// <summary>"Serie fertig": files all comics of a download folder (with sub folders) into the library (preview dialog, then a job).</summary>
    Task MoveFolderToLibraryAsync(ComicBaeqqer.Core.FileSystem.FileLocation folder);

    /// <summary>Files all comics of the open project into the library (preview dialog, then a job).</summary>
    Task MoveProjectToLibraryAsync();

    /// <summary>"In Ordner einsortieren …" for the selected files (plan 14 section 14.2; selected folders mean all comics inside): overview dialog, then a job.</summary>
    Task SortIntoFoldersAsync();

    /// <summary>"Inhalt in Ordner einsortieren …": sorts all comics of a folder (with sub folders) by their tags (overview dialog, then a job).</summary>
    Task SortFolderIntoFoldersAsync(ComicBaeqqer.Core.FileSystem.FileLocation folder);

    /// <summary>Sorts all comics of the open project into folders by their tags (overview dialog, then a job).</summary>
    Task SortProjectIntoFoldersAsync();

    /// <summary>Asks for a new name and renames the folder (plan 15 15.6).</summary>
    Task RenameFolderAsync(ComicBaeqqer.Core.FileSystem.FileLocation folder);

    /// <summary>Asks for a target folder (also in another share) and moves the folder; onto another volume as a job with progress.</summary>
    Task MoveFolderAsync(ComicBaeqqer.Core.FileSystem.FileLocation folder);

    /// <summary>Asks for a name and creates a folder below <paramref name="parent"/>.</summary>
    Task NewFolderAsync(ComicBaeqqer.Core.FileSystem.FileLocation parent);

    /// <summary>Moves the folder of a logged rename/move back (change log entry id).</summary>
    Task UndoFolderOperationAsync(long changeEntryId);
}

/// <summary>Default <see cref="IWorkspaceActions"/> (module web-explorer-editor).</summary>
public sealed partial class WorkspaceActions : IWorkspaceActions
{
    /// <summary>Creates the actions service.</summary>
    public WorkspaceActions(IWorkspace workspace, IJobService jobs, IDialogLauncher dialogs, IUiDialogService ui, IServiceProvider services)
    {
        Workspace = workspace;
        Jobs = jobs;
        Dialogs = dialogs;
        Ui = ui;
        Services = services;
    }

    /// <summary>Workspace.</summary>
    public IWorkspace Workspace { get; }

    /// <summary>Jobs.</summary>
    public IJobService Jobs { get; }

    /// <summary>Typed dialogs.</summary>
    public IDialogLauncher Dialogs { get; }

    /// <summary>Generic dialogs/toasts.</summary>
    public IUiDialogService Ui { get; }

    /// <summary>Service provider (batch operations, bulk edit, projects, settings, tagging).</summary>
    public IServiceProvider Services { get; }
}
