using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Folders;

/// <summary>Default <see cref="IFolderOperationService"/> (docs/plans/15-auftraege-ordner-formatzusatz-restpunkte.md section 15.6, package F1).</summary>
public sealed class FolderOperationService : IFolderOperationService
{
    private const int MaxNameLength = 255;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    private static readonly char[] InvalidNameChars = [.. Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*")];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly IFileAccessPolicy _policy;
    private readonly ISafeFileOperations _fileOperations;
    private readonly IPathLockProvider _locks;
    private readonly IFileEventBus _events;
    private readonly IFilingIo _io;
    private readonly IChangeLog? _changeLog;
    private readonly ISettingsStore? _settings;
    private readonly FilingSupport _support;

    /// <summary>Creates the service. Does no I/O.</summary>
    public FolderOperationService(
        IFileAccessPolicy policy,
        ISafeFileOperations fileOperations,
        IPathLockProvider locks,
        IFileEventBus events,
        IFilingIo? io = null,
        IChangeLog? changeLog = null,
        ISettingsStore? settings = null)
    {
        _policy = policy;
        _fileOperations = fileOperations;
        _locks = locks;
        _events = events;
        _io = io ?? new FilingIo();
        _changeLog = changeLog;
        _settings = settings;
        _support = new FilingSupport(policy, fileOperations, locks, events, _io, changeLog);
    }

    /// <inheritdoc />
    public string? ValidateName(string? name)
    {
        var text = name?.Trim() ?? "";
        if (text.Length == 0 || text.Length > MaxNameLength || text is "." or "..")
        {
            return "invalid-name";
        }

        if (text.IndexOfAny(InvalidNameChars) >= 0)
        {
            return "invalid-name";
        }

        if (OperatingSystem.IsWindows())
        {
            var stem = text.Split('.')[0].TrimEnd();
            if (text.EndsWith('.') || text.EndsWith(' ') || ReservedNames.Contains(stem))
            {
                return "invalid-name";
            }
        }

        return null;
    }

    /// <inheritdoc />
    public FolderOperationResult? CheckFolder(FileLocation folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (folder.RelativePath.Length == 0)
        {
            return Fail(folder, FolderOperationStatus.Blocked, "root", $"'{folder}' is the root of a share and cannot be renamed or moved");
        }

        var map = new LibraryFolderMap(_settings?.Current.Library);
        if (map.Classify(folder).Kind != LibraryFolderKind.None)
        {
            return Fail(folder, FolderOperationStatus.Blocked, "role-folder", $"'{folder}' is a configured download or library folder; change it in the settings first");
        }

        if (ContainsRoleFolder(map, folder))
        {
            return Fail(folder, FolderOperationStatus.Blocked, "contains-role-folder", $"'{folder}' contains a configured download or library folder; change it in the settings first");
        }

        var check = _policy.Resolve(folder, FileAccessKind.Delete);
        if (!check.Allowed || check.FullPath is null)
        {
            return Denied(folder, check.DenialReason);
        }

        return Directory.Exists(check.FullPath) ? null : Fail(folder, FolderOperationStatus.NotFound, "not-found", $"Folder '{folder}' does not exist");
    }

    /// <inheritdoc />
    public bool RequiresCopy(FileLocation folder, FileLocation targetParent)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(targetParent);
        var source = _policy.Resolve(folder, FileAccessKind.List);
        var target = _policy.Resolve(targetParent, FileAccessKind.List);
        return source.Allowed && target.Allowed && source.FullPath is not null && target.FullPath is not null
            && !_io.IsSameVolume(source.FullPath, target.FullPath);
    }

    /// <inheritdoc />
    public Task<FolderOperationResult> RenameAsync(FileLocation folder, string newName, CancellationToken cancellationToken)
        => Trace("folder rename", folder, _ => RenameCoreAsync(folder, newName, cancellationToken));

    /// <inheritdoc />
    public Task<FolderOperationResult> MoveAsync(FileLocation folder, FileLocation targetParent, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
        => Trace("folder move", folder, _ => MoveCoreAsync(folder, targetParent, progress, cancellationToken));

    /// <inheritdoc />
    public Task<FolderOperationResult> CreateAsync(FileLocation parent, string name, CancellationToken cancellationToken)
        => Trace("folder create", parent, _ => CreateCoreAsync(parent, name, cancellationToken));

    /// <inheritdoc />
    public Task<FolderOperationResult> UndoAsync(long changeEntryId, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
        => Trace("folder undo", null, scope =>
        {
            scope.Tag("undo.change_entry", changeEntryId);
            return UndoCoreAsync(changeEntryId, progress, cancellationToken);
        });

    private static Task<FolderOperationResult> Trace(string operation, FileLocation? folder, Func<OperationScope, Task<FolderOperationResult>> body)
        => OperationScope.TraceAsync(
            operation,
            scope =>
            {
                if (folder is not null)
                {
                    var location = folder.ToString();
                    scope.Tag("folder.location", ComicTelemetry.IncludeFileNames ? location : "folder-" + ComicTelemetry.Hash(location));
                }

                return body(scope);
            },
            (scope, result) =>
            {
                scope.Tag("folder.status", result.Status.ToString());
                scope.Tag("folder.code", result.Code);
                var status = result.Status switch
                {
                    FolderOperationStatus.Success or FolderOperationStatus.Unchanged => OperationScope.Ok,
                    FolderOperationStatus.Cancelled => OperationScope.Cancelled,
                    _ => OperationScope.Failed,
                };
                scope.Complete(status, result.Code);
            });

    private async Task<FolderOperationResult> RenameCoreAsync(FileLocation folder, string newName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        try
        {
            var blocked = CheckFolder(folder);
            if (blocked is not null)
            {
                return blocked;
            }

            var name = newName?.Trim() ?? "";
            if (ValidateName(name) is not null)
            {
                return Fail(folder, FolderOperationStatus.InvalidName, "invalid-name", $"'{name}' is not a valid folder name");
            }

            var sourceFull = _policy.Resolve(folder, FileAccessKind.Delete).FullPath!;
            var parentFull = Path.GetDirectoryName(sourceFull)!;
            var targetFull = Path.Combine(parentFull, name);
            var targetCheck = _policy.Check(targetFull, FileAccessKind.Create);
            if (!targetCheck.Allowed)
            {
                return Denied(folder, targetCheck.DenialReason);
            }

            targetFull = targetCheck.FullPath!;
            if (string.Equals(sourceFull, targetFull, StringComparison.Ordinal))
            {
                return Fail(folder, FolderOperationStatus.Unchanged, "same", $"'{folder}' already has this name");
            }

            var caseOnly = CaseInsensitiveFileSystem && string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && (Directory.Exists(targetFull) || File.Exists(targetFull)))
            {
                return Fail(folder, FolderOperationStatus.TargetExists, "target-exists", $"'{targetFull}' already exists; folders are never merged");
            }

            return await ExecuteAsync(folder, sourceFull, targetFull, ChangeAction.RenameFolder, null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Fail(folder, FolderOperationStatus.Cancelled, "cancelled", $"Renaming '{folder}' was cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return Fail(folder, FolderOperationStatus.Failed, "error", $"Cannot rename '{folder}': {ex.Message}");
        }
    }

    private async Task<FolderOperationResult> MoveCoreAsync(FileLocation folder, FileLocation targetParent, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(targetParent);
        try
        {
            var blocked = CheckFolder(folder);
            if (blocked is not null)
            {
                return blocked;
            }

            var parentCheck = _policy.ResolveWritableDirectory(targetParent);
            if (!parentCheck.Allowed || parentCheck.FullPath is null)
            {
                return Denied(folder, parentCheck.DenialReason);
            }

            var parentFull = parentCheck.FullPath;
            if (!Directory.Exists(parentFull))
            {
                return Fail(folder, FolderOperationStatus.NotFound, "target-missing", $"The target folder '{targetParent}' does not exist");
            }

            var sourceFull = _policy.Resolve(folder, FileAccessKind.Delete).FullPath!;
            if (string.Equals(Path.GetDirectoryName(sourceFull), parentFull, FilingSupport.PathComparison))
            {
                return Fail(folder, FolderOperationStatus.Unchanged, "same", $"'{folder}' already is in '{targetParent}'");
            }

            if (FilingSupport.IsSameOrBelow(sourceFull, parentFull))
            {
                return Fail(folder, FolderOperationStatus.Blocked, "target-inside-source", $"'{folder}' cannot be moved into itself or one of its sub folders");
            }

            var targetFull = Path.Combine(parentFull, Path.GetFileName(sourceFull));
            var targetCheck = _policy.Check(targetFull, FileAccessKind.Create);
            if (!targetCheck.Allowed)
            {
                return Denied(folder, targetCheck.DenialReason);
            }

            targetFull = targetCheck.FullPath!;
            if (Directory.Exists(targetFull) || File.Exists(targetFull))
            {
                return Fail(folder, FolderOperationStatus.TargetExists, "target-exists", $"'{targetFull}' already exists; folders are never merged");
            }

            return await ExecuteAsync(folder, sourceFull, targetFull, ChangeAction.MoveFolder, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Fail(folder, FolderOperationStatus.Cancelled, "cancelled", $"Moving '{folder}' was cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return Fail(folder, FolderOperationStatus.Failed, "error", $"Cannot move '{folder}': {ex.Message}");
        }
    }

    private async Task<FolderOperationResult> CreateCoreAsync(FileLocation parent, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var asked = parent.Combine(name?.Trim() ?? "");
        try
        {
            var text = name?.Trim() ?? "";
            if (ValidateName(text) is not null)
            {
                return Fail(asked, FolderOperationStatus.InvalidName, "invalid-name", $"'{text}' is not a valid folder name");
            }

            var parentCheck = _policy.ResolveWritableDirectory(parent);
            if (!parentCheck.Allowed || parentCheck.FullPath is null)
            {
                return Denied(asked, parentCheck.DenialReason);
            }

            if (!Directory.Exists(parentCheck.FullPath))
            {
                return Fail(asked, FolderOperationStatus.NotFound, "target-missing", $"The folder '{parent}' does not exist");
            }

            var target = _policy.Check(Path.Combine(parentCheck.FullPath, text), FileAccessKind.Create);
            if (!target.Allowed)
            {
                return Denied(asked, target.DenialReason);
            }

            var full = target.FullPath!;
            if (Directory.Exists(full) || File.Exists(full))
            {
                return Fail(asked, FolderOperationStatus.TargetExists, "target-exists", $"'{full}' already exists");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() => Directory.CreateDirectory(full), cancellationToken).ConfigureAwait(false);
            _events.Publish(new FileEvent(FileEventKind.Created, full));
            return new FolderOperationResult(FolderOperationStatus.Success, "ok", $"Created folder '{full}'", asked) { NewLocation = asked, NewPath = full };
        }
        catch (OperationCanceledException)
        {
            return Fail(asked, FolderOperationStatus.Cancelled, "cancelled", $"Creating '{asked}' was cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return Fail(asked, FolderOperationStatus.Failed, "error", $"Cannot create '{asked}': {ex.Message}");
        }
    }

    private async Task<FolderOperationResult> UndoCoreAsync(long changeEntryId, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        var unknown = new FileLocation("", "");
        if (_changeLog is null)
        {
            return Fail(unknown, FolderOperationStatus.Failed, "no-change-log", "The change log is not available");
        }

        try
        {
            var entry = await _changeLog.GetAsync(changeEntryId, cancellationToken).ConfigureAwait(false);
            if (entry is null || entry.Action is not (ChangeAction.RenameFolder or ChangeAction.MoveFolder) || entry.State != ChangeState.Done || entry.After is null)
            {
                return Fail(unknown, FolderOperationStatus.Failed, "not-undoable", $"Change log entry {changeEntryId} is not a finished folder rename or move");
            }

            var from = _changeLog.ToFullPath(entry.After);
            var to = _changeLog.ToFullPath(entry.Before);
            var current = entry.After.ToLocation();
            if (entry.RevertedUtc is not null)
            {
                return Fail(current, FolderOperationStatus.Unchanged, "already-reverted", $"The change {changeEntryId} was undone already");
            }

            if (from is null || to is null)
            {
                return Fail(current, FolderOperationStatus.Failed, "denied", "The share of the folder is not known any more");
            }

            var location = _policy.ToLocation(from) ?? current;
            if (!Directory.Exists(from))
            {
                return Fail(location, FolderOperationStatus.NotFound, "not-found", $"'{from}' no longer exists");
            }

            var blocked = CheckFolder(location);
            if (blocked is not null)
            {
                return blocked;
            }

            var toCheck = _policy.Check(to, FileAccessKind.Create);
            if (!toCheck.Allowed)
            {
                return Denied(location, toCheck.DenialReason);
            }

            var fromFull = _policy.Resolve(location, FileAccessKind.Delete).FullPath!;
            to = toCheck.FullPath!;
            var caseOnly = CaseInsensitiveFileSystem && string.Equals(fromFull, to, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && (Directory.Exists(to) || File.Exists(to)))
            {
                return Fail(location, FolderOperationStatus.TargetExists, "target-exists", $"'{to}' is occupied; the folder was not moved back");
            }

            var parentOfTo = Path.GetDirectoryName(to);
            if (parentOfTo is null || (!Directory.Exists(parentOfTo) && _policy.CheckWritableDirectory(parentOfTo) is { Allowed: false }))
            {
                return Fail(location, FolderOperationStatus.Failed, "target-missing", $"The folder '{parentOfTo}' is not available");
            }

            var result = await ExecuteAsync(location, fromFull, to, ChangeAction.Restore, progress, cancellationToken).ConfigureAwait(false);
            if (result.Success)
            {
                await _changeLog.MarkRevertedAsync([entry.Id], CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return Fail(unknown, FolderOperationStatus.Cancelled, "cancelled", "Undoing the folder change was cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            return Fail(unknown, FolderOperationStatus.Failed, "error", $"Cannot undo the folder change: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------------------------------------------ execution

    private static bool CaseInsensitiveFileSystem => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    private async Task<FolderOperationResult> ExecuteAsync(FileLocation folder, string sourceFull, string targetFull, ChangeAction action, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(folder, FolderOperationStatus.Failed, "error", $"Cannot read the content of '{folder}': {ex.Message}");
        }

        // Every file of the folder is locked; a running job (or another operation) holding one of them stops the operation before anything moves.
        var held = new List<IAsyncDisposable>();
        try
        {
            foreach (var file in files)
            {
                var handle = await _locks.TryAcquireAsync(file, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return Fail(folder, FolderOperationStatus.Locked, "locked", $"'{file}' is in use by a running job; '{folder}' was not changed");
                }

                held.Add(handle);
            }

            return await TransferLoggedAsync(folder, sourceFull, targetFull, files, action, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var handle in held)
            {
                await handle.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<FolderOperationResult> TransferLoggedAsync(FileLocation folder, string sourceFull, string targetFull, List<string> files, ChangeAction action, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        FolderOperationResult? outcome = null;
        var logged = await _changeLog.RecordMoveAsync(sourceFull, action, async () =>
        {
            try
            {
                var (final, copied) = await TransferAsync(sourceFull, targetFull, files, progress, cancellationToken).ConfigureAwait(false);
                _events.Publish(new FileEvent(FileEventKind.Moved, sourceFull, final));
                var how = copied ? "copied, verified and removed" : "moved";
                var location = _policy.ToLocation(final);
                outcome = new FolderOperationResult(FolderOperationStatus.Success, "ok", $"Folder '{sourceFull}' {how} to '{final}'", folder)
                {
                    NewLocation = location,
                    OldPath = sourceFull,
                    NewPath = final,
                    Copied = copied,
                    FileCount = files.Count,
                };
                return FileResult.Ok(sourceFull, outcome.Message) with { NewPath = final };
            }
            catch (OperationCanceledException)
            {
                outcome = Fail(folder, FolderOperationStatus.Cancelled, "cancelled", $"Moving '{sourceFull}' was cancelled; nothing was changed");
                return new FileResult(sourceFull, OperationStatus.Cancelled, outcome.Message);
            }
            catch (FolderOperationException ex)
            {
                outcome = Fail(folder, ex.Status, ex.Code, ex.Message);
                return FileResult.Fail(sourceFull, OperationStatus.WriteFailed, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
            {
                var locked = ex is UnauthorizedAccessException || (ex is IOException io && IsSharingViolation(io));
                outcome = locked
                    ? Fail(folder, FolderOperationStatus.Locked, "locked", $"'{sourceFull}' is in use ({ex.Message}); nothing was moved")
                    : ex is IOException && ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase)
                        ? Fail(folder, FolderOperationStatus.TargetExists, "target-exists", $"'{targetFull}' already exists; folders are never merged")
                        : Fail(folder, FolderOperationStatus.Failed, "error", $"Cannot move '{sourceFull}' to '{targetFull}': {ex.Message}");
                return FileResult.Fail(sourceFull, OperationStatus.WriteFailed, outcome.Message);
            }
        }, cancellationToken).ConfigureAwait(false);

        if (outcome is null)
        {
            // the change log refused to start (nothing was done)
            return Fail(folder, FolderOperationStatus.Failed, "error", logged.Message ?? $"Cannot move '{sourceFull}'");
        }

        if (outcome.Success && _changeLog is not null)
        {
            try
            {
                var entries = await _changeLog.QueryAsync(new ChangeLogQuery { Actions = [action], FilePath = outcome.NewPath, States = [ChangeState.Done], Limit = 1 }, CancellationToken.None).ConfigureAwait(false);
                if (entries.Count == 1)
                {
                    outcome = outcome with { ChangeEntryId = entries[0].Id };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning($"Cannot look up the change log entry of '{sourceFull}': {ex.Message}");
            }
        }

        return outcome;
    }

    private async Task<(string FinalPath, bool Copied)> TransferAsync(string sourceFull, string targetFull, List<string> files, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        if (_io.IsSameVolume(sourceFull, targetFull))
        {
            try
            {
                var moved = await _fileOperations.MoveAsync(sourceFull, targetFull, ConflictPolicy.Fail, cancellationToken).ConfigureAwait(false);
                return (moved.FinalPath, false);
            }
            catch (IOException ex) when (!OperatingSystem.IsWindows() && !ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(sourceFull) && !Directory.Exists(targetFull))
            {
                // POSIX: the "volume" check cannot tell mount points apart; the operating system refused the rename, so take the verified copy route.
            }
        }

        await CopyVerifyRemoveAsync(sourceFull, targetFull, files, progress, cancellationToken).ConfigureAwait(false);
        return (targetFull, true);
    }

    private async Task CopyVerifyRemoveAsync(string sourceFull, string targetFull, List<string> files, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        var directories = new List<string>();
        var stack = new Stack<string>();
        stack.Push(sourceFull);
        if (_io.IsLink(sourceFull))
        {
            throw new FolderOperationException(FolderOperationStatus.Blocked, "contains-links", $"'{sourceFull}' is a link; it is not copied to another volume");
        }

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var entry in _io.ListEntries(current))
            {
                if (_io.IsLink(entry))
                {
                    throw new FolderOperationException(FolderOperationStatus.Blocked, "contains-links", $"'{entry}' is a link; a folder with links is not copied to another volume");
                }

                if (Directory.Exists(entry))
                {
                    directories.Add(entry);
                    stack.Push(entry);
                }
            }
        }

        var targetRoot = _policy.EnsureAllowed(targetFull, FileAccessKind.Create);
        if (Directory.Exists(targetRoot) || File.Exists(targetRoot))
        {
            throw new FolderOperationException(FolderOperationStatus.TargetExists, "target-exists", $"'{targetRoot}' already exists; folders are never merged");
        }

        try
        {
            Directory.CreateDirectory(targetRoot);
            foreach (var directory in directories)
            {
                Directory.CreateDirectory(_policy.EnsureAllowed(Path.Combine(targetRoot, Path.GetRelativePath(sourceFull, directory)), FileAccessKind.Create));
            }

            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = files[i];
                progress?.Report(new BatchProgress { Index = i + 1, Total = files.Count, CurrentPath = file });
                var desired = Path.Combine(targetRoot, Path.GetRelativePath(sourceFull, file));
                await _support.CopyVerifiedAsync(file, desired, keepBoth: false, cancellationToken).ConfigureAwait(false);
                progress?.Report(new BatchProgress { Index = i + 1, Total = files.Count, CurrentPath = file, Completed = FileResult.Ok(file, $"Copied '{file}' to '{desired}'") with { NewPath = desired } });
            }
        }
        catch
        {
            await RemoveQuietlyAsync(targetRoot).ConfigureAwait(false);
            throw;
        }

        try
        {
            // Not cancellable any more: the copy is complete and verified, a half-removed source would only confuse.
            await _fileOperations.DeleteAsync(sourceFull, recursiveDirectory: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FolderOperationException(
                FolderOperationStatus.Failed,
                "source-not-removed",
                $"'{sourceFull}' was copied completely to '{targetRoot}' but the original could not be removed completely: {ex.Message}");
        }
    }

    private async Task RemoveQuietlyAsync(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                await _fileOperations.DeleteAsync(directory, recursiveDirectory: true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cannot remove the incomplete copy '{directory}': {ex.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------- helpers

    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is SharingViolation or LockViolation;

    private static bool ContainsRoleFolder(LibraryFolderMap map, FileLocation folder)
    {
        bool Below(FileLocation other) =>
            string.Equals(other.RootName, folder.RootName, StringComparison.OrdinalIgnoreCase)
            && other.RelativePath.StartsWith(folder.RelativePath + "/", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        return map.DownloadFolders.Any(Below) || map.Targets.Any(t => Below(t.Folder));
    }

    private static FolderOperationResult Fail(FileLocation folder, FolderOperationStatus status, string code, string message) => new(status, code, message, folder);

    private static FolderOperationResult Denied(FileLocation folder, string? reason) =>
        reason is not null && reason.Contains("read-only", StringComparison.OrdinalIgnoreCase)
            ? Fail(folder, FolderOperationStatus.Blocked, "read-only", $"'{folder}' is on a read-only share")
            : Fail(folder, FolderOperationStatus.Blocked, "denied", $"Access to '{folder}' is not allowed: {reason ?? "denied"}");

    private sealed class FolderOperationException(FolderOperationStatus status, string code, string message) : Exception(message)
    {
        public FolderOperationStatus Status { get; } = status;

        public string Code { get; } = code;
    }
}
