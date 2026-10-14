namespace Comicbaecker.Web.Services;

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
    Task BulkEditAsync(Comicbaecker.Core.BulkEdit.BulkEditSpec spec);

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
}

/// <summary>Default <see cref="IWorkspaceActions"/> (module web-explorer-editor).</summary>
public sealed class WorkspaceActions : IWorkspaceActions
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

    /// <inheritdoc />
    public Task SaveAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.14, GM-02, docs/plans/01-7zip-integration.md, docs/plans/02-dateiexplorer.md");

    /// <inheritdoc />
    public Task SaveAndNextAsync() => throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Speichern & nächste)");

    /// <inheritdoc />
    public Task RemoveTagsAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.15");

    /// <inheritdoc />
    public Task CopyTagsAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.15, GM-06, GM-18");

    /// <inheritdoc />
    public Task SearchOnlineAsync(bool literal) => throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §1 query_online");

    /// <inheritdoc />
    public Task AutoIdentifyAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §1, §1.10");

    /// <inheritdoc />
    public Task AutoTagAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §5, docs/plans/05-autotag-volume-id.md");

    /// <inheritdoc />
    public Task RenameAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §10.1");

    /// <inheritdoc />
    public Task ConvertAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.15, docs/plans/01-7zip-integration.md");

    /// <inheritdoc />
    public Task ParseFilenameAsync(bool splitWords = false) => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.16");

    /// <inheritdoc />
    public Task ApplyCblTransformAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.16");

    /// <inheritdoc />
    public Task AutoImprintAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.16");

    /// <inheritdoc />
    public Task RecalculateArchiveInfoAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.16, GM-11");

    /// <inheritdoc />
    public Task BulkEditAsync(Comicbaecker.Core.BulkEdit.BulkEditSpec spec) => throw new NotImplementedException("web-explorer-editor: see docs/plans/04-massenbearbeitung.md (Vorschau, Anwenden)");

    /// <inheritdoc />
    public Task UndoJobAsync(Guid jobId) => throw new NotImplementedException("web-explorer-editor: see docs/plans/04-massenbearbeitung.md (Rückgängig machen)");

    /// <inheritdoc />
    public Task AddToProjectAsync(bool useActiveTarget) => throw new NotImplementedException("web-explorer-editor: see docs/plans/03-projektansicht.md (Dateien hinzufügen)");

    /// <inheritdoc />
    public Task CopyPathAsync() => throw new NotImplementedException("web-explorer-editor: see docs/plans/02-dateiexplorer.md (Aktionen: Pfad kopieren)");

    /// <inheritdoc />
    public Task ReviewAutoTagResultsAsync(Guid jobId) => throw new NotImplementedException("web-explorer-editor: see docs/spec/09-gui-dialogs.md §5 step 6, §9");

    /// <inheritdoc />
    public Task<bool> ConfirmLeaveCurrentAsync() => throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.7, GM-01");
}
