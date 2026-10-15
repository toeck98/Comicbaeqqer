using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Dialogs;

namespace ComicBaeqqer.Web.Services;

/// <summary>
/// Per-circuit (scoped) session state (docs/plans/02-dateiexplorer.md "IWorkspace behält nur noch den Zustand pro Sitzung:
/// aktives IFileSet, Auswahl, geladene Metadaten, Dirty-Flag und Lese-/Schreibformat"; spec 08 §1.7, §1.10). One selected file
/// = direct edit (loaded + edited metadata, dirty = !Edited.ValueEquals(Loaded), concurrent-change baseline
/// <see cref="LoadedVersion"/>); several files = bulk mode (plan 04, editor works on a BulkEditSpec instead). All file work goes
/// through ITaggingService; nothing here touches the disk directly. Raises <see cref="Changed"/> after every change
/// (components InvokeAsync). Module web-explorer-editor.
/// </summary>
public interface IWorkspace
{
    /// <summary>The active file set (explorer folder or project), null before navigation.</summary>
    IFileSet? FileSet { get; }

    /// <summary>Selected rows in list order (multi-select drives all actions).</summary>
    IReadOnlyList<FileEntry> Selection { get; }

    /// <summary>True when more than one file is selected (editor switches to bulk mode, plan 04).</summary>
    bool IsBulkMode { get; }

    /// <summary>The single file loaded in the editor (null in bulk mode / nothing selected).</summary>
    FileEntry? Current { get; }

    /// <summary>Result of reading the current file (formats read, errors, warnings).</summary>
    LocalMetadataResult? CurrentReadResult { get; }

    /// <summary>Metadata as loaded/saved (dirty baseline).</summary>
    GenericMetadata? LoadedMetadata { get; }

    /// <summary>Version (size + mtime) at load time – concurrent-change check on save (plan 02).</summary>
    FileVersion? LoadedVersion { get; }

    /// <summary>The form model edited by the metadata editor; editors replace it via <see cref="UpdateEditedMetadata"/>.</summary>
    GenericMetadata? EditedMetadata { get; }

    /// <summary>True if the form differs from <see cref="LoadedMetadata"/>.</summary>
    bool IsDirty { get; }

    /// <summary>True while loading/saving.</summary>
    bool IsBusy { get; }

    /// <summary>Read formats in overlay order; initialised from settings Ui.ReadTags.</summary>
    IReadOnlyList<string> ReadFormats { get; }

    /// <summary>Write formats; initialised from settings Ui.WriteTags.</summary>
    IReadOnlyList<string> WriteFormats { get; }

    /// <summary>Fields writable with the current write formats (others greyed, spec 08 §1.10).</summary>
    IReadOnlySet<MetadataField> EnabledFields { get; }

    /// <summary>
    /// The active target project of this session (plan 03 "Ein aktives Projekt kann als Ziel gewählt werden"): Strg+P / the
    /// row button add the selection to it without a dialog. Null = none. Shown/changed in the ProjectsPanel and set by the
    /// "Zu Projekt hinzufügen" dialog (AddToProjectResult.SetAsActiveTarget).
    /// </summary>
    Guid? TargetProjectId { get; }

    /// <summary>Raised after every state change (may be raised from background threads).</summary>
    event Action? Changed;

    /// <summary>Sets or clears the active target project (raises <see cref="Changed"/>).</summary>
    void SetTargetProject(Guid? projectId);

    /// <summary>Activates a file set (disposes the previous one, clears the selection; caller performed the dirty check).</summary>
    Task SetFileSetAsync(IFileSet fileSet, CancellationToken cancellationToken);

    /// <summary>Replaces the selection (caller performed the dirty check). One file -> loads it; several -> bulk mode.</summary>
    Task SetSelectionAsync(IReadOnlyList<FileEntry> selection, CancellationToken cancellationToken);

    /// <summary>Re-reads the current file (after save/jobs/"neu laden").</summary>
    Task ReloadCurrentAsync(CancellationToken cancellationToken);

    /// <summary>Replaces the edited form model (editor components call this on every change) and recomputes <see cref="IsDirty"/>.</summary>
    void UpdateEditedMetadata(GenericMetadata edited);

    /// <summary>Resets the form to an empty model (dirty if a file is loaded, GM-12).</summary>
    void ClearForm();

    /// <summary>
    /// Saves the current form (validates first; never silent no-op). Without <paramref name="force"/> the concurrent-change
    /// check uses <see cref="LoadedVersion"/> (result Detail "modified-externally" -> UI asks "neu laden / trotzdem speichern").
    /// On success re-reads and clears dirty; a conversion (CBR) moves <see cref="Current"/> to the new file.
    /// </summary>
    /// <param name="force">Skip the concurrent-change check ("trotzdem speichern").</param>
    /// <param name="conversion">Confirmed conversion for files that cannot be written in place (RAR/CBR, plan 01); null = not confirmed (result Unsupported, Detail "needs-conversion").</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FileResult> SaveCurrentAsync(bool force, ConversionConfirmResult? conversion, CancellationToken cancellationToken);

    /// <summary>Sets the read formats (caller did the dirty check) and reloads the current file.</summary>
    Task SetReadFormatsAsync(IReadOnlyList<string> formatIds, CancellationToken cancellationToken);

    /// <summary>Sets the write formats and recomputes <see cref="EnabledFields"/>.</summary>
    void SetWriteFormats(IReadOnlyList<string> formatIds);

    /// <summary>
    /// Creates a tagging context from the current settings snapshot and the formats; a confirmed <paramref name="conversion"/>
    /// sets AllowConversion, ConversionTarget and DeleteOriginalAfterConversion.
    /// </summary>
    TaggingContext CreateContext(bool dryRun = false, ConversionConfirmResult? conversion = null);
}

/// <summary>Default <see cref="IWorkspace"/> (module web-explorer-editor). Constructor must not throw (pages render before any use).</summary>
public sealed class WorkspaceState : IWorkspace, IAsyncDisposable
{
    private readonly Lock _gate = new();

    /// <summary>Creates the workspace.</summary>
    public WorkspaceState(ITaggingService tagging, IMetadataFormatRegistry formats, ISettingsStore settings)
    {
        Tagging = tagging;
        Formats = formats;
        Settings = settings;
        ReadFormats = [.. settings.Current.Ui.ReadTags];
        WriteFormats = [.. settings.Current.Ui.WriteTags];
    }

    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; }

    /// <summary>Metadata formats.</summary>
    public IMetadataFormatRegistry Formats { get; }

    /// <summary>Settings store.</summary>
    public ISettingsStore Settings { get; }

    /// <inheritdoc />
    public IFileSet? FileSet { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<FileEntry> Selection { get; private set; } = [];

    /// <inheritdoc />
    public bool IsBulkMode => Selection.Count > 1;

    /// <inheritdoc />
    public FileEntry? Current { get; private set; }

    /// <inheritdoc />
    public LocalMetadataResult? CurrentReadResult { get; private set; }

    /// <inheritdoc />
    public GenericMetadata? LoadedMetadata { get; private set; }

    /// <inheritdoc />
    public FileVersion? LoadedVersion { get; private set; }

    /// <inheritdoc />
    public GenericMetadata? EditedMetadata { get; private set; }

    /// <inheritdoc />
    public bool IsDirty { get; private set; }

    /// <inheritdoc />
    public bool IsBusy { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<string> ReadFormats { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<string> WriteFormats { get; private set; }

    /// <inheritdoc />
    public IReadOnlySet<MetadataField> EnabledFields { get; private set; } = new HashSet<MetadataField>();

    /// <inheritdoc />
    public Guid? TargetProjectId { get; private set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public void SetTargetProject(Guid? projectId)
    {
        if (TargetProjectId == projectId)
        {
            return;
        }

        TargetProjectId = projectId;
        RaiseChanged();
    }

    /// <inheritdoc />
    public async Task SetFileSetAsync(IFileSet fileSet, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSet);
        IFileSet? previous;
        lock (_gate)
        {
            previous = FileSet;
            FileSet = fileSet;
            Selection = [];
            Current = null;
        }

        if (previous is not null && !ReferenceEquals(previous, fileSet))
        {
            // "Die Arbeit bricht ab, wenn der Ordner verlassen wird": stops watchers and pending indexing
            await previous.DisposeAsync().ConfigureAwait(false);
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public Task SetSelectionAsync(IReadOnlyList<FileEntry> selection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        lock (_gate)
        {
            Selection = [.. selection];
            Current = Selection.Count == 1 ? Selection[0] : null;
        }

        // metadata loading / dirty tracking of the single selected file follows with the editor part (P8)
        RaiseChanged();
        return Task.CompletedTask;
    }

    /// <summary>Disposes the active file set (end of the circuit).</summary>
    public async ValueTask DisposeAsync()
    {
        IFileSet? set;
        lock (_gate)
        {
            set = FileSet;
            FileSet = null;
        }

        if (set is not null)
        {
            await set.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
            // a failing subscriber must not break the workspace
        }
    }

    /// <inheritdoc />
    public Task ReloadCurrentAsync(CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.15 _reload_page");

    /// <inheritdoc />
    public void UpdateEditedMetadata(GenericMetadata edited) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.7");

    /// <inheritdoc />
    public void ClearForm() =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.8 clear_form, GM-12");

    /// <inheritdoc />
    public Task<FileResult> SaveCurrentAsync(bool force, ConversionConfirmResult? conversion, CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.14, docs/plans/02-dateiexplorer.md (Gleichzeitiges Arbeiten), docs/plans/01-7zip-integration.md");

    /// <inheritdoc />
    public Task SetReadFormatsAsync(IReadOnlyList<string> formatIds, CancellationToken cancellationToken) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.10, GM-25");

    /// <inheritdoc />
    public void SetWriteFormats(IReadOnlyList<string> formatIds) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/08-gui-main-window.md §1.10");

    /// <inheritdoc />
    public TaggingContext CreateContext(bool dryRun = false, ConversionConfirmResult? conversion = null) =>
        throw new NotImplementedException("web-explorer-editor: see docs/spec/07-renamer-cbl-cli-settings.md §7.6 (snapshot per job)");
}
