using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Dialogs;
using Microsoft.Extensions.Logging;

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

    /// <summary>
    /// The user confirmed replacing an archive comment that is not ComicBookInfo when <see cref="SaveCurrentAsync"/> writes "cbl"
    /// (plan 09 9.3; result Detail "foreign-comment" otherwise). Applies to the saves of the editor only; the UI resets it after the save.
    /// </summary>
    bool OverwriteForeignComment { get => false; set { } }
}

/// <summary>Default <see cref="IWorkspace"/> (module web-explorer-editor). Constructor must not throw (pages render before any use).</summary>
public sealed class WorkspaceState : IWorkspace, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly IFileAccessPolicy? _policy;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private readonly IServiceProvider? _services;
    private ITagAndRenameService? _tagAndRename;
    private volatile bool _overwriteForeignComment;
    private CancellationTokenSource? _persistCts;
    private bool _persistPending;
    private CancellationTokenSource? _loadCts;
    private int _generation;

    /// <summary>Creates the workspace.</summary>
    public WorkspaceState(ITaggingService tagging, IMetadataFormatRegistry formats, ISettingsStore settings, IFileAccessPolicy? policy = null, ILogger<WorkspaceState>? logger = null, ITagAndRenameService? tagAndRename = null, IServiceProvider? services = null)
    {
        _tagAndRename = tagAndRename;
        _services = services;
        Tagging = tagging;
        Formats = formats;
        Settings = settings;
        _policy = policy;
        _logger = logger;
        ReadFormats = [.. settings.Current.Ui.ReadTags];
        WriteFormats = [.. settings.Current.Ui.WriteTags];
        EnabledFields = ComputeEnabledFields();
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
    public IReadOnlySet<MetadataField> EnabledFields { get; private set; }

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
            ResetEditorState();
        }

        if (previous is not null && !ReferenceEquals(previous, fileSet))
        {
            // "Die Arbeit bricht ab, wenn der Ordner verlassen wird": stops watchers and pending indexing
            await previous.DisposeAsync().ConfigureAwait(false);
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public async Task SetSelectionAsync(IReadOnlyList<FileEntry> selection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        FileEntry? toLoad = null;
        lock (_gate)
        {
            Selection = [.. selection];
            var next = Selection.Count == 1 ? Selection[0] : null;
            if (next is null)
            {
                ResetEditorState();
            }
            else if (Current is not null && Current.Key == next.Key && (LoadedMetadata is not null || IsBusy))
            {
                Current = next; // same file (row refreshed by the file set): keep the edits
            }
            else
            {
                ResetEditorState();
                Current = next;
                toLoad = next;
            }
        }

        RaiseChanged();
        if (toLoad is not null)
        {
            await LoadAsync(toLoad, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ReloadCurrentAsync(CancellationToken cancellationToken)
    {
        FileEntry? entry;
        lock (_gate)
        {
            entry = Current;
        }

        if (entry is not null)
        {
            await LoadAsync(entry, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void UpdateEditedMetadata(GenericMetadata edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        lock (_gate)
        {
            if (Current is null || LoadedMetadata is null || IsBusy)
            {
                return; // nothing loaded (or loading/saving): the form is disabled
            }

            EditedMetadata = edited.Clone();
            IsDirty = !EditedMetadata.ValueEquals(LoadedMetadata);
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public void ClearForm()
    {
        lock (_gate)
        {
            if (Current is null || LoadedMetadata is null)
            {
                return;
            }

            // GM-12: the form no longer matches the file -> dirty is computed from the snapshot, never forced to false
            EditedMetadata = new GenericMetadata();
            IsDirty = !EditedMetadata.ValueEquals(LoadedMetadata);
        }

        RaiseChanged();
    }

    private ITagAndRenameService? ResolveTagAndRename()
    {
        if (_tagAndRename is null && _services is not null)
        {
            try
            {
                _tagAndRename = TagAndRenameService.Create(_services);
            }
            catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException)
            {
                _logger?.LogWarning(ex, "The rename-after-tagging service is not available");
            }
        }

        return _tagAndRename;
    }

    /// <inheritdoc />
    public async Task<FileResult> SaveCurrentAsync(bool force, ConversionConfirmResult? conversion, CancellationToken cancellationToken)
    {
        FileEntry? entry;
        GenericMetadata? edited;
        FileVersion? expected;
        IReadOnlyDictionary<string, string>? unreadable;
        lock (_gate)
        {
            entry = Current;
            edited = EditedMetadata?.Clone();
            expected = force ? null : LoadedVersion;
            unreadable = CurrentReadResult?.FormatErrors;
        }

        var path = entry is null ? null : PathOf(entry);
        if (entry is null || path is null || edited is null)
        {
            return FileResult.Fail(path ?? entry?.Name ?? "", OperationStatus.Skipped, "No file is loaded in the editor") with { Detail = "no-file" };
        }

        if (WriteFormats.Count == 0)
        {
            return FileResult.Fail(path, OperationStatus.Skipped, "No write tags selected") with { Detail = "no-write-formats" };
        }

        var errors = MetadataValidator.Validate(edited).Where(i => i.IsError).ToList();
        if (errors.Count > 0)
        {
            return FileResult.Fail(path, OperationStatus.Skipped, "Invalid values: " + string.Join("; ", errors.Select(e => e.Message))) with { Detail = "invalid" };
        }

        // SRC-14: an existing tag block that could not be parsed would be replaced by the form content (data loss) -> confirm first.
        if (!force && unreadable is { Count: > 0 } && WriteFormats.Where(unreadable.ContainsKey).ToList() is { Count: > 0 } damaged)
        {
            return FileResult.Fail(path, OperationStatus.Skipped,
                $"The existing {string.Join(", ", damaged)} tags of '{path}' could not be read; saving would replace them") with { Detail = "unreadable-tags" };
        }

        if (!await _saveGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return FileResult.Fail(path, OperationStatus.Skipped, "Another save is still running") with { Detail = "busy" };
        }

        try
        {
            SetBusy(true);
            FileResult result;
            try
            {
                var renameOptions = TagAndRenameService.FromSettings(Settings.Current);
                if (renameOptions.Enabled && ResolveTagAndRename() is { } tagAndRename)
                {
                    // plan 07 §7.6: tags first (verified), then the rename; both steps are reported, the tag step stays when the rename fails
                    var combined = await tagAndRename.SaveAndRenameAsync(path, edited, CreateContext(conversion: conversion) with { OverwriteForeignComment = _overwriteForeignComment }, renameOptions, expected, cancellationToken).ConfigureAwait(false);
                    result = combined.ToFileResult();
                }
                else
                {
                    result = await Tagging.SaveMetadataAsync(path, edited, CreateContext(conversion: conversion) with { OverwriteForeignComment = _overwriteForeignComment }, cancellationToken, expected).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result = FileResult.Fail(path, OperationStatus.Cancelled, "Save cancelled");
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Saving tags of {Path} failed", path);
                result = FileResult.Fail(path, OperationStatus.WriteFailed, $"Saving '{path}' failed: {ex.Message}");
            }

            if (result.Status != OperationStatus.Success)
            {
                return result;
            }

            var target = entry;
            if (!string.IsNullOrEmpty(result.NewPath) && !string.Equals(result.NewPath, path, StringComparison.Ordinal))
            {
                target = MoveCurrentTo(entry, result.NewPath);
            }

            var reread = await ReadAsync(target, cancellationToken).ConfigureAwait(false);
            if (reread is { } read)
            {
                Apply(target, read.Result, read.Version, generation: null);
                if (read.Result.Status.IsFailure())
                {
                    result = result with { Warnings = [.. result.Warnings, "Read Failed: " + (read.Result.Message ?? "unknown error")] };
                }
            }

            return result;
        }
        finally
        {
            SetBusy(false);
            _saveGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SetReadFormatsAsync(IReadOnlyList<string> formatIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(formatIds);
        var cleaned = CleanFormats(formatIds);
        if (cleaned.SequenceEqual(ReadFormats, StringComparer.Ordinal))
        {
            return; // GM-25: only a real change reloads (and costs the form)
        }

        ReadFormats = cleaned;
        SchedulePersistFormats();
        RaiseChanged();
        await ReloadCurrentAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void SetWriteFormats(IReadOnlyList<string> formatIds)
    {
        ArgumentNullException.ThrowIfNull(formatIds);
        WriteFormats = CleanFormats(formatIds);
        EnabledFields = ComputeEnabledFields();
        SchedulePersistFormats();
        RaiseChanged();
    }

    /// <summary>Delay before a changed read/write format choice is written to the settings (debounce, GM-42); tests set it to zero.</summary>
    public TimeSpan PersistDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Writes the read/write format choice to the settings store now (GM-42: runtime state is persisted immediately, debounced,
    /// not only on shutdown). An empty write format list is not stored (the settings keep the last valid choice). Never throws.
    /// </summary>
    public async Task PersistFormatsNowAsync()
    {
        var read = ReadFormats.ToList();
        var write = WriteFormats.ToList();
        await _persistGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                _persistPending = false;
            }

            var ui = Settings.Current.Ui;
            var readChanged = read.Count > 0 && !read.SequenceEqual(ui.ReadTags, StringComparer.Ordinal);
            var writeChanged = write.Count > 0 && !write.SequenceEqual(ui.WriteTags, StringComparer.Ordinal);
            if (!readChanged && !writeChanged)
            {
                return;
            }

            await UiStatePersistence.SaveAsync(Settings, s =>
            {
                if (readChanged)
                {
                    s.Ui.ReadTags = [.. read];
                }

                if (writeChanged)
                {
                    s.Ui.WriteTags = [.. write];
                }
            }, _logger).ConfigureAwait(false);
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private void SchedulePersistFormats()
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            _persistCts?.Cancel();
            _persistCts?.Dispose();
            cts = _persistCts = new CancellationTokenSource();
            _persistPending = true;
        }

        _ = PersistAfterDelayAsync(cts.Token);
    }

    private async Task PersistAfterDelayAsync(CancellationToken token)
    {
        try
        {
            if (PersistDelay > TimeSpan.Zero)
            {
                await Task.Delay(PersistDelay, token).ConfigureAwait(false);
            }

            await PersistFormatsNowAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer change or the circuit ended (flushed by DisposeAsync)
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The format choice could not be saved");
        }
    }

    /// <inheritdoc />
    public bool OverwriteForeignComment
    {
        get => _overwriteForeignComment;
        set => _overwriteForeignComment = value;
    }

    /// <inheritdoc />
    public TaggingContext CreateContext(bool dryRun = false, ConversionConfirmResult? conversion = null) => new()
    {
        Settings = Settings.Current,
        ReadFormats = [.. ReadFormats],
        WriteFormats = [.. WriteFormats],
        DryRun = dryRun,
        AllowConversion = conversion is not null,
        ConversionTarget = conversion?.Target,
        DeleteOriginalAfterConversion = conversion?.DeleteOriginal,
    };

    /// <summary>Disposes the active file set (end of the circuit).</summary>
    public async ValueTask DisposeAsync()
    {
        IFileSet? set;
        bool flush;
        lock (_gate)
        {
            set = FileSet;
            FileSet = null;
            _loadCts?.Cancel();
            _persistCts?.Cancel();
            flush = _persistPending;
        }

        if (flush)
        {
            // the debounce timer is cancelled: write the last choice now so it survives the end of the circuit
            try
            {
                await PersistFormatsNowAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "The format choice could not be saved");
            }
        }

        if (set is not null)
        {
            await set.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ---- internals -------------------------------------------------------------------------------------------------------

    private string? PathOf(FileEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.FullPath))
        {
            return entry.FullPath;
        }

        return entry.Location is { } location && _policy is not null && _policy.Resolve(location, FileAccessKind.Read) is { Allowed: true, FullPath: { } full } ? full : null;
    }

    private IReadOnlyList<string> CleanFormats(IReadOnlyList<string> ids)
    {
        var result = new List<string>();
        foreach (var id in ids)
        {
            if (!string.IsNullOrWhiteSpace(id) && !result.Contains(id, StringComparer.Ordinal) && Formats.Find(id) is { Enabled: true })
            {
                result.Add(id);
            }
        }

        return result;
    }

    private IReadOnlySet<MetadataField> ComputeEnabledFields()
    {
        try
        {
            return new HashSet<MetadataField>(Formats.SupportedFieldsOf(WriteFormats));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not determine the fields supported by the write formats");
            return new HashSet<MetadataField>();
        }
    }

    // caller holds _gate
    private void ResetEditorState()
    {
        _generation++;
        _loadCts?.Cancel();
        Current = null;
        CurrentReadResult = null;
        LoadedMetadata = null;
        LoadedVersion = null;
        EditedMetadata = null;
        IsDirty = false;
        IsBusy = false;
    }

    private void SetBusy(bool busy)
    {
        lock (_gate)
        {
            IsBusy = busy;
        }

        RaiseChanged();
    }

    private FileEntry MoveCurrentTo(FileEntry old, string newPath)
    {
        var location = _policy?.ToLocation(newPath);
        var moved = old with
        {
            FullPath = newPath,
            Name = System.IO.Path.GetFileName(newPath),
            Location = location ?? old.Location,
            Version = null,
            Index = null,
            Capabilities = null,
            State = FileEntryState.Listed,
        };
        lock (_gate)
        {
            if (Current is not null && Current.Key == old.Key)
            {
                Current = moved;
            }

            Selection = [.. Selection.Select(s => s.Key == old.Key ? moved : s)];
        }

        return moved;
    }

    private async Task LoadAsync(FileEntry entry, CancellationToken cancellationToken)
    {
        CancellationTokenSource cts;
        int generation;
        lock (_gate)
        {
            _loadCts?.Cancel();
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loadCts = cts;
            generation = ++_generation;
            IsBusy = true;
        }

        RaiseChanged();
        try
        {
            var read = await ReadAsync(entry, cts.Token).ConfigureAwait(false);
            if (read is { } value)
            {
                Apply(entry, value.Result, value.Version, generation);
            }
        }
        finally
        {
            lock (_gate)
            {
                if (generation == _generation)
                {
                    IsBusy = false;
                }
            }

            RaiseChanged();
        }
    }

    private async Task<(LocalMetadataResult Result, FileVersion? Version)?> ReadAsync(FileEntry entry, CancellationToken cancellationToken)
    {
        var path = PathOf(entry);
        if (path is null)
        {
            return (new LocalMetadataResult { Path = entry.Name, Metadata = new GenericMetadata(), Status = OperationStatus.ReadFailed, Message = $"'{entry.Name}' cannot be resolved to an allowed path" }, null);
        }

        var version = FileVersion.Of(path); // before reading: a change during the read is detected on save
        try
        {
            var result = await Tagging.ReadLocalMetadataAsync(path, CreateContext(), new ReadMetadataOptions(), cancellationToken).ConfigureAwait(false);
            result ??= new LocalMetadataResult { Path = path, Metadata = new GenericMetadata(), Status = OperationStatus.ReadFailed, Message = $"Failed to load tags from '{path}': no result" };
            return (result, version);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Reading tags of {Path} failed", path);
            return (new LocalMetadataResult { Path = path, Metadata = new GenericMetadata(), Status = OperationStatus.ReadFailed, Message = $"Failed to load tags from '{path}': {ex.Message}" }, version);
        }
    }

    private void Apply(FileEntry entry, LocalMetadataResult result, FileVersion? version, int? generation)
    {
        lock (_gate)
        {
            if ((generation is not null && generation != _generation) || Current is null || Current.Key != entry.Key)
            {
                return; // another file was selected meanwhile
            }

            CurrentReadResult = result;
            LoadedMetadata = result.Metadata.Clone();
            EditedMetadata = result.Metadata.Clone();
            LoadedVersion = version;
            IsDirty = false;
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
}
