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

    /// <summary>True while the file shown in the editor is written by the foreground lane ("wird gespeichert ..."): the form is read-only (plan 15 15.3).</summary>
    bool IsCurrentSaving => false;

    /// <summary>
    /// Takes a snapshot of the form for a save through the foreground lane and validates it like <see cref="SaveCurrentAsync"/> (same
    /// order and details: "no-file", "no-write-formats", "invalid", "unreadable-tags"). The snapshot is also returned with
    /// "unreadable-tags" (the caller asks and continues with <see cref="SaveSnapshot.Force"/>); nothing is marked or written.
    /// </summary>
    SavePreparation PrepareSave(bool force) => throw new NotSupportedException();

    /// <summary>Marks the file of the snapshot as being saved: while it is shown the form is read-only and the form state is kept until <see cref="CompleteSaveAsync"/>.</summary>
    /// <returns>False if the file is already being saved.</returns>
    bool BeginSaving(SaveSnapshot snapshot) => throw new NotSupportedException();

    /// <summary>Writes the snapshot (tags, optional rename). Touches no workspace state; callable from the job thread. Never throws except cancellation turned into a Cancelled result.</summary>
    Task<FileResult> WriteSnapshotAsync(SaveSnapshot snapshot, ConversionConfirmResult? conversion, bool overwriteForeignComment, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>
    /// Finishes a save started with <see cref="BeginSaving"/>: on success the file is re-read if it is still shown (a conversion moves it);
    /// on failure the form state is kept and restored (now, or when the file is selected again) unless <paramref name="keepChangesOnFailure"/> is false
    /// (the user chose to discard them).
    /// </summary>
    Task CompleteSaveAsync(SaveSnapshot snapshot, FileResult result, bool keepChangesOnFailure, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>
    /// The user confirmed replacing an archive comment that is not ComicBookInfo when <see cref="SaveCurrentAsync"/> writes "cbl"
    /// (plan 09 9.3; result Detail "foreign-comment" otherwise). Applies to the saves of the editor only; the UI resets it after the save.
    /// </summary>
    bool OverwriteForeignComment { get => false; set { } }
}

/// <summary>Form state of one file taken for a background save (plan 15 15.3).</summary>
/// <param name="Entry">The file (row) the form belongs to.</param>
/// <param name="Path">Full path of the file.</param>
/// <param name="Edited">Copy of the form model; kept until the save succeeded so a failed save can restore it.</param>
/// <param name="Expected">Version at load time for the concurrent-change check; null = skip it.</param>
/// <param name="Force">The concurrent-change / unreadable-tags checks are skipped ("trotzdem speichern").</param>
/// <param name="DamagedFormats">Write formats whose existing tag block could not be read (saving would replace it).</param>
public sealed record SaveSnapshot(FileEntry Entry, string Path, GenericMetadata Edited, FileVersion? Expected, bool Force, IReadOnlyList<string> DamagedFormats);

/// <summary>Result of <see cref="IWorkspace.PrepareSave"/>.</summary>
/// <param name="Snapshot">The snapshot, null if there is nothing to save (no file / no form).</param>
/// <param name="Failure">Why the snapshot may not be written (Detail "no-file", "no-write-formats", "invalid", "unreadable-tags"), null = fine.</param>
public sealed record SavePreparation(SaveSnapshot? Snapshot, FileResult? Failure);

/// <summary>Default <see cref="IWorkspace"/> (module web-explorer-editor). Constructor must not throw (pages render before any use).</summary>
public sealed class WorkspaceState : IWorkspace, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly IFileAccessPolicy? _policy;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private readonly ITagAndRenameService? _tagAndRename;
    private volatile bool _overwriteForeignComment;
    private CancellationTokenSource? _persistCts;
    private bool _persistPending;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private bool _loading;
    private readonly HashSet<string> _saving = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GenericMetadata> _restorable = new(StringComparer.Ordinal);

    /// <summary>Creates the workspace.</summary>
    public WorkspaceState(ITaggingService tagging, IMetadataFormatRegistry formats, ISettingsStore settings, IFileAccessPolicy? policy = null, ILogger<WorkspaceState>? logger = null, ITagAndRenameService? tagAndRename = null)
    {
        _tagAndRename = tagAndRename;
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
    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _loading || IsCurrentSavingCore();
            }
        }
    }

    /// <inheritdoc />
    public bool IsCurrentSaving
    {
        get
        {
            lock (_gate)
            {
                return IsCurrentSavingCore();
            }
        }
    }

    // caller holds _gate
    private bool IsCurrentSavingCore() => Current is not null && _saving.Contains(Current.Key);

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

    private ITagAndRenameService? ResolveTagAndRename() => _tagAndRename;

    /// <inheritdoc />
    public async Task<FileResult> SaveCurrentAsync(bool force, ConversionConfirmResult? conversion, CancellationToken cancellationToken)
    {
        var preparation = PrepareSave(force);
        if (preparation.Failure is { } rejected)
        {
            return rejected;
        }

        var snapshot = preparation.Snapshot!;
        if (!await _saveGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return FileResult.Fail(snapshot.Path, OperationStatus.Skipped, "Another save is still running") with { Detail = "busy" };
        }

        try
        {
            SetBusy(true);
            var result = await WriteSnapshotAsync(snapshot, conversion, _overwriteForeignComment, cancellationToken).ConfigureAwait(false);
            if (result.Status == OperationStatus.Success)
            {
                result = await ReapplyAsync(snapshot, result, cancellationToken).ConfigureAwait(false);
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
    public SavePreparation PrepareSave(bool force)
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
            return new SavePreparation(null, FileResult.Fail(path ?? entry?.Name ?? "", OperationStatus.Skipped, "No file is loaded in the editor") with { Detail = "no-file" });
        }

        IReadOnlyList<string> damaged = unreadable is { Count: > 0 } ? [.. WriteFormats.Where(unreadable.ContainsKey)] : [];
        var snapshot = new SaveSnapshot(entry, path, edited, expected, force, damaged);
        if (WriteFormats.Count == 0)
        {
            return new SavePreparation(snapshot, FileResult.Fail(path, OperationStatus.Skipped, "No write tags selected") with { Detail = "no-write-formats" });
        }

        var errors = MetadataValidator.Validate(edited).Where(i => i.IsError).ToList();
        if (errors.Count > 0)
        {
            return new SavePreparation(snapshot, FileResult.Fail(path, OperationStatus.Skipped, "Invalid values: " + string.Join("; ", errors.Select(e => e.Message))) with { Detail = "invalid" });
        }

        // SRC-14: an existing tag block that could not be parsed would be replaced by the form content (data loss) -> confirm first.
        if (!force && damaged.Count > 0)
        {
            return new SavePreparation(snapshot, FileResult.Fail(path, OperationStatus.Skipped,
                $"The existing {string.Join(", ", damaged)} tags of '{path}' could not be read; saving would replace them") with { Detail = "unreadable-tags" });
        }

        return new SavePreparation(snapshot, null);
    }

    /// <inheritdoc />
    public bool BeginSaving(SaveSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (!_saving.Add(snapshot.Entry.Key))
            {
                return false;
            }
        }

        RaiseChanged();
        return true;
    }

    /// <inheritdoc />
    public async Task<FileResult> WriteSnapshotAsync(SaveSnapshot snapshot, ConversionConfirmResult? conversion, bool overwriteForeignComment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var path = snapshot.Path;
        var expected = snapshot.Force ? null : snapshot.Expected;
        try
        {
            var context = CreateContext(conversion: conversion) with { OverwriteForeignComment = overwriteForeignComment };
            var renameOptions = TagAndRenameService.FromSettings(Settings.Current);
            if (renameOptions.Enabled && ResolveTagAndRename() is { } tagAndRename)
            {
                // plan 07 §7.6: tags first (verified), then the rename; both steps are reported, the tag step stays when the rename fails
                var combined = await tagAndRename.SaveAndRenameAsync(path, snapshot.Edited, context, renameOptions, expected, cancellationToken).ConfigureAwait(false);
                return combined.ToFileResult();
            }

            return await Tagging.SaveMetadataAsync(path, snapshot.Edited, context, cancellationToken, expected).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FileResult.Fail(path, OperationStatus.Cancelled, "Save cancelled");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Saving tags of {Path} failed", path);
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Saving '{path}' failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task CompleteSaveAsync(SaveSnapshot snapshot, FileResult result, bool keepChangesOnFailure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(result);
        var key = snapshot.Entry.Key;
        if (result.Status == OperationStatus.Success)
        {
            lock (_gate)
            {
                _saving.Remove(key);
                _restorable.Remove(key);
            }

            try
            {
                await ReapplyAsync(snapshot, result, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                RaiseChanged();
            }

            return;
        }

        lock (_gate)
        {
            _saving.Remove(key);
            if (!keepChangesOnFailure || (Current is not null && Current.Key == key))
            {
                // still shown: the form simply becomes editable again with the kept changes (the baseline was never replaced)
                _restorable.Remove(key);
            }
            else
            {
                // another file is shown: the changes come back when the file is selected again
                _restorable[key] = snapshot.Edited.Clone();
            }
        }

        RaiseChanged();
    }

    // Re-reads the saved file when it is still shown (a conversion/rename moved it); a file that is no longer shown is left alone.
    private async Task<FileResult> ReapplyAsync(SaveSnapshot snapshot, FileResult result, CancellationToken cancellationToken)
    {
        var entry = snapshot.Entry;
        var path = snapshot.Path;
        var target = entry;
        if (!string.IsNullOrEmpty(result.NewPath) && !string.Equals(result.NewPath, path, StringComparison.Ordinal))
        {
            target = MoveCurrentTo(entry, result.NewPath);
        }

        bool shown;
        lock (_gate)
        {
            shown = Current is not null && Current.Key == target.Key;
        }

        if (!shown)
        {
            return result;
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
        _loading = false;
    }

    private void SetBusy(bool busy)
    {
        lock (_gate)
        {
            _loading = busy;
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
            _loading = true;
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
                    _loading = false;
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
            if (_restorable.Remove(entry.Key, out var kept) && !result.Status.IsFailure())
            {
                // a background save of this file failed while another file was shown: the changes come back (plan 15 15.3)
                EditedMetadata = kept;
                IsDirty = !kept.ValueEquals(LoadedMetadata);
            }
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
