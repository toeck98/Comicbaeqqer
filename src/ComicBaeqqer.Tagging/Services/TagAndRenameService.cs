using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>Rename-after-tagging options (plan 07 §7.6: "Nach dem Speichern umbenennen").</summary>
public sealed record TagRenameOptions
{
    /// <summary>The switch. Off = tags only.</summary>
    public bool Enabled { get; init; }

    /// <summary>Own template; null = the template of the settings (group "File Rename").</summary>
    public string? Template { get; init; }

    /// <summary>Overrides "move into sub folders"; null = settings.</summary>
    public bool? Move { get; init; }

    /// <summary>Overrides the target directory; null = settings.</summary>
    public string? Directory { get; init; }
}

/// <summary>Kind of a preview warning.</summary>
public enum TagRenameWarningKind
{
    /// <summary>Invalid template or invalid resulting name.</summary>
    Invalid,

    /// <summary>The name or path is too long.</summary>
    TooLong,

    /// <summary>The target exists already (the file gets " (n)") or two files claim the same target.</summary>
    Collision,

    /// <summary>The file or the target folder is read-only.</summary>
    ReadOnly,

    /// <summary>Another remark of the renamer (e.g. shortened parts).</summary>
    Other,
}

/// <summary>A warning of the combined preview.</summary>
public sealed record TagRenameWarning(TagRenameWarningKind Kind, string Message);

/// <summary>One changed field of the tag diff ("alt -> neu").</summary>
public sealed record TagFieldChange(string Field, string? Before, string? After);

/// <summary>Input of the preview: a file and the metadata that will be written to it.</summary>
public sealed record TagRenameInput(string Path, GenericMetadata Metadata);

/// <summary>Combined preview of one file: tag diff + new name/folder + warnings.</summary>
public sealed record TagRenamePreviewItem(
    string Path,
    IReadOnlyList<TagFieldChange> TagChanges,
    RenameTarget? Rename,
    IReadOnlyList<TagRenameWarning> Warnings,
    bool Writable,
    string? TemplateError)
{
    /// <summary>True if the file would actually be renamed or moved.</summary>
    public bool WillRename => Rename is { Error: null, Unchanged: false, TargetPath: not null } && Writable && TemplateError is null;

    /// <summary>True if the target folder differs from the source folder.</summary>
    public bool MovesFolder => WillRename && !string.Equals(
        System.IO.Path.GetDirectoryName(Rename!.SourcePath), System.IO.Path.GetDirectoryName(Rename.TargetPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the template is invalid (nothing is written at all).</summary>
    public bool Blocked => TemplateError is not null;
}

/// <summary>Combined preview of several files.</summary>
public sealed record TagRenamePreview(IReadOnlyList<TagRenamePreviewItem> Items, string? TemplateError);

/// <summary>Separate result of the two steps for one file.</summary>
public sealed record TagRenameResult(string Path, FileResult TagStep, FileResult? RenameStep)
{
    /// <summary>The path of the file after both steps (new name when renamed, converted path when converted).</summary>
    public string FinalPath => RenameStep?.NewPath ?? TagStep.NewPath ?? Path;

    /// <summary>True if the tag step succeeded and, when requested, the rename succeeded or was not needed.</summary>
    public bool Succeeded => TagStep.Status == OperationStatus.Success && (RenameStep is null || RenameStep.Status == OperationStatus.Success);

    /// <summary>True if the tag step is done but the rename step failed or was skipped (tags are kept).</summary>
    public bool TagsKeptRenameFailed => TagStep.Status == OperationStatus.Success && RenameStep is { Status: not OperationStatus.Success };

    /// <summary>One result for callers that know only <see cref="FileResult"/>: the tag status, the final path, a warning for a failed rename.</summary>
    public FileResult ToFileResult()
    {
        var warnings = new List<string>(TagStep.Warnings);
        if (RenameStep is { Status: not OperationStatus.Success } failed)
        {
            warnings.Add($"Renaming failed (tags were kept): {failed.Message}");
        }

        return TagStep with
        {
            Path = Path,
            NewPath = FinalPath == Path ? TagStep.NewPath : FinalPath,
            Warnings = warnings,
        };
    }
}

/// <summary>Tags + rename in one flow.</summary>
public interface ITagAndRenameService
{
    /// <summary>Builds the combined preview (tag diff, new name/target folder, warnings) without touching any file.</summary>
    Task<TagRenamePreview> PreviewAsync(IReadOnlyList<TagRenameInput> inputs, TaggingContext context, TagRenameOptions options, CancellationToken cancellationToken);

    /// <summary>Editor save: writes and verifies the tags, then renames. A failed rename keeps the tags.</summary>
    Task<TagRenameResult> SaveAndRenameAsync(string path, GenericMetadata metadata, TaggingContext context, TagRenameOptions options, FileVersion? expectedVersion, CancellationToken cancellationToken);

    /// <summary>Auto-tag one file, then rename it from the tags that were written.</summary>
    Task<TagRenameResult> AutoTagAndRenameAsync(string path, TaggingContext context, AutoTagOptions autoTag, TagRenameOptions options, IProgress<AutoTagFileProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Second step for flows that wrote the tags themselves (bulk edit): verifies the tags and renames from them.</summary>
    Task<FileResult> RenameAfterTagsAsync(string path, TaggingContext context, TagRenameOptions options, CancellationToken cancellationToken);
}

/// <summary>
/// Default <see cref="ITagAndRenameService"/>. The tag step is the normal <see cref="ITaggingService"/> call (one change log entry);
/// the rename is not logged separately, it is tracked through the <see cref="FileEventKind.Moved"/> event (path history of the change
/// log, projects, index), so restoring the entry still finds the file under its new name.
/// </summary>
public sealed class TagAndRenameService(
    ITaggingService tagging,
    IFileRenamer renamer,
    IComicArchiveFactory archives,
    ISafeFileOperations fileOperations,
    IPathLockProvider locks,
    IFileEventBus events,
    IFileAccessPolicy policy,
    ILogger<TagAndRenameService>? logger = null) : ITagAndRenameService
{
    private const int MaxFullPathWindows = 32_000;
    private const int MaxFullPathPosix = 4_000;

    private readonly ILogger _logger = logger ?? NullLogger<TagAndRenameService>.Instance;

    /// <summary>Creates the service from the container (not registered in the frozen DI file).</summary>
    public static TagAndRenameService Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new TagAndRenameService(
            (ITaggingService)services.GetService(typeof(ITaggingService))!,
            (IFileRenamer)services.GetService(typeof(IFileRenamer))!,
            (IComicArchiveFactory)services.GetService(typeof(IComicArchiveFactory))!,
            (ISafeFileOperations)services.GetService(typeof(ISafeFileOperations))!,
            (IPathLockProvider)services.GetService(typeof(IPathLockProvider))!,
            (IFileEventBus)services.GetService(typeof(IFileEventBus))!,
            (IFileAccessPolicy)services.GetService(typeof(IFileAccessPolicy))!,
            services.GetService(typeof(ILogger<TagAndRenameService>)) as ILogger<TagAndRenameService>);
    }

    /// <summary>Rename-after-tagging options from the settings (switch + optional own template).</summary>
    public static TagRenameOptions FromSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var file = settings.FileRename;
        return new TagRenameOptions
        {
            Enabled = file.RenameAfterTagging,
            Template = string.IsNullOrWhiteSpace(file.RenameAfterTaggingTemplate) ? null : file.RenameAfterTaggingTemplate,
        };
    }

    /// <summary>Renamer options for the given settings and overrides.</summary>
    public static FileRenamerOptions RenamerOptions(TaggingContext context, TagRenameOptions options)
    {
        var file = context.Settings.FileRename;
        var built = file.ToRenamerOptions(string.IsNullOrWhiteSpace(options.Template) ? null : options.Template);
        return options.Move is { } move && !file.OnlyMove ? built with { Move = move } : built;
    }

    private static string? DirectoryOf(TaggingContext context, TagRenameOptions options) =>
        options.Directory ?? (string.IsNullOrEmpty(context.Settings.FileRename.Dir) ? null : context.Settings.FileRename.Dir);

    /// <inheritdoc />
    public async Task<TagRenamePreview> PreviewAsync(IReadOnlyList<TagRenameInput> inputs, TaggingContext context, TagRenameOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        var items = new List<TagRenamePreviewItem>(inputs.Count);
        string? templateError = null;
        var claimed = new HashSet<string>(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changes = await DiffAsync(input, context, cancellationToken).ConfigureAwait(false);
            var warnings = new List<TagRenameWarning>();
            RenameTarget? target = null;
            string? rowTemplateError = null;
            var writable = true;
            if (!Writable(input.Path, out var readOnlyReason))
            {
                writable = false;
                warnings.Add(new TagRenameWarning(TagRenameWarningKind.ReadOnly, readOnlyReason!));
            }

            if (options.Enabled)
            {
                (target, rowTemplateError) = ComputeTarget(input.Path, input.Metadata, context, options);
                templateError ??= rowTemplateError;
                if (rowTemplateError is not null)
                {
                    warnings.Add(new TagRenameWarning(TagRenameWarningKind.Invalid, rowTemplateError));
                }

                if (target is not null && rowTemplateError is null)
                {
                    if (target.TargetPath is not null && target.Error is null && !target.Unchanged && !claimed.Add(target.TargetPath))
                    {
                        target = target with { Conflict = true };
                    }

                    AddTargetWarnings(target, warnings, ref writable);
                }
            }

            items.Add(new TagRenamePreviewItem(input.Path, changes, target, warnings, writable, rowTemplateError));
        }

        return new TagRenamePreview(items, templateError);
    }

    /// <inheritdoc />
    public async Task<TagRenameResult> SaveAndRenameAsync(string path, GenericMetadata metadata, TaggingContext context, TagRenameOptions options, FileVersion? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return new TagRenameResult(path, await tagging.SaveMetadataAsync(path, metadata, context, cancellationToken, expectedVersion).ConfigureAwait(false), null);
        }

        // An invalid template disables the whole save (like GD-32 for the batch): nothing is written.
        var (_, templateError) = ComputeTarget(path, metadata, context, options);
        if (templateError is not null)
        {
            var skipped = FileResult.Fail(path, OperationStatus.Skipped, $"The rename template is invalid, nothing was written: {templateError}") with { Detail = "template-error" };
            return new TagRenameResult(path, skipped, null);
        }

        var tagStep = await tagging.SaveMetadataAsync(path, metadata, context, cancellationToken, expectedVersion).ConfigureAwait(false);
        var dry = context.DryRun && tagStep.Detail == "dry-run";
        if (tagStep.Status != OperationStatus.Success && !dry)
        {
            return new TagRenameResult(path, tagStep, Skip(path, "Not renamed: the tags were not written", "tag-step-failed"));
        }

        var current = tagStep.NewPath ?? path;
        var rename = await RenameFromMetadataAsync(current, metadata, context, options, verify: !dry, cancellationToken).ConfigureAwait(false);
        return new TagRenameResult(path, tagStep, rename);
    }

    /// <inheritdoc />
    public async Task<TagRenameResult> AutoTagAndRenameAsync(string path, TaggingContext context, AutoTagOptions autoTag, TagRenameOptions options, IProgress<AutoTagFileProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        var tagStep = await tagging.AutoTagFileAsync(path, context, autoTag, progress, cancellationToken).ConfigureAwait(false);
        if (!options.Enabled)
        {
            return new TagRenameResult(path, tagStep, null);
        }

        if (tagStep.Status != OperationStatus.Success || tagStep.FormatsWritten.Count == 0)
        {
            return new TagRenameResult(path, tagStep, Skip(path, "Not renamed: no tags were written", "tag-step-failed"));
        }

        var rename = await RenameAfterTagsAsync(tagStep.NewPath ?? path, context, options, cancellationToken).ConfigureAwait(false);
        return new TagRenameResult(path, tagStep, rename);
    }

    /// <inheritdoc />
    public async Task<FileResult> RenameAfterTagsAsync(string path, TaggingContext context, TagRenameOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return Skip(path, "Renaming after saving is off", "disabled");
        }

        try
        {
            var (metadata, error) = await ReadVerifiedAsync(path, context, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return FileResult.Fail(path, OperationStatus.ReadFailed, error) with { Detail = "verify-failed" };
            }

            return await RenameFromMetadataAsync(path, metadata!, context, options, verify: false, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FileResult.Fail(path, OperationStatus.Cancelled, $"Renaming of '{path}' was cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot rename {Path} after tagging", path);
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot rename '{path}': {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ internals

    private async Task<FileResult> RenameFromMetadataAsync(string path, GenericMetadata metadata, TaggingContext context, TagRenameOptions options, bool verify, CancellationToken cancellationToken)
    {
        try
        {
            if (verify)
            {
                var (_, error) = await ReadVerifiedAsync(path, context, cancellationToken).ConfigureAwait(false);
                if (error is not null)
                {
                    return FileResult.Fail(path, OperationStatus.ReadFailed, $"Not renamed, the written tags could not be verified: {error}") with { Detail = "verify-failed" };
                }
            }

            if (Missing(path))
            {
                return FileResult.Fail(path, OperationStatus.ReadFailed, $"'{path}' does not exist") with { Detail = "missing" };
            }

            var (target, templateError) = ComputeTarget(path, metadata, context, options);
            if (templateError is not null)
            {
                return Skip(path, $"The rename template is invalid: {templateError}", "template-error");
            }

            if (target is null)
            {
                return Skip(path, $"Cannot build the new name of '{path}'", "target-error");
            }

            if (target.Error is not null)
            {
                return Skip(path, $"'{path}' cannot be renamed: {target.Error}", "target-error");
            }

            if (!Writable(path, out var reason))
            {
                return Skip(path, $"'{path}' cannot be renamed: {reason}", "read-only");
            }

            if (target.Unchanged || target.TargetPath is null)
            {
                return FileResult.Ok(path, $"The name of '{path}' is already good") with { Detail = "unchanged" };
            }

            var desired = target.TargetPath;
            if (context.DryRun)
            {
                var planned = target.CaseOnly ? desired : fileOperations.GetUniquePath(desired);
                return Skip(path, $"Dry run: '{path}' would be renamed to '{planned}'", "dry-run") with { NewPath = planned };
            }

            await using var _ = await locks.AcquireAsync(System.IO.Path.GetFullPath(path), cancellationToken).ConfigureAwait(false);
            var moved = await fileOperations.MoveAsync(path, desired, ConflictPolicy.CreateUnique, cancellationToken).ConfigureAwait(false);
            if (moved.Unchanged)
            {
                return FileResult.Ok(path, $"The name of '{path}' is already good") with { Detail = "unchanged" };
            }

            events.Publish(new FileEvent(FileEventKind.Moved, path, moved.FinalPath));
            var detail = moved.CaseOnly ? "case-only" : !string.Equals(moved.FinalPath, desired, StringComparison.Ordinal) ? "conflict-renamed" : null;
            return FileResult.Ok(path, $"Renamed '{path}' to '{moved.FinalPath}'") with { NewPath = moved.FinalPath, Detail = detail };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FileResult.Fail(path, OperationStatus.Cancelled, $"Renaming of '{path}' was cancelled");
        }
        catch (FileAccessDeniedException ex)
        {
            return Skip(path, ex.Message, "read-only");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot rename {Path} after tagging", path);
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot rename '{path}': {ex.Message}");
        }
    }

    private static bool Missing(string path) => string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path));

    private async Task<(GenericMetadata? Metadata, string? Error)> ReadVerifiedAsync(string path, TaggingContext context, CancellationToken cancellationToken)
    {
        var read = await tagging.ReadLocalMetadataAsync(path, context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
        if (read.Status.IsFailure())
        {
            return (null, read.Message ?? $"Cannot read '{path}'");
        }

        if (!read.HasTags)
        {
            return (null, $"No tags found in '{path}' after writing");
        }

        return (read.Metadata, null);
    }

    private (RenameTarget? Target, string? TemplateError) ComputeTarget(string path, GenericMetadata metadata, TaggingContext context, TagRenameOptions options)
    {
        var renamerOptions = RenamerOptions(context, options);
        string extension;
        try
        {
            using var archive = archives.Open(path);
            extension = context.Settings.FileRename.AutoExtension && (archive.PreferredExtension.Length > 0 || Directory.Exists(path))
                ? archive.PreferredExtension
                : System.IO.Path.GetExtension(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (new RenameTarget(path, null, false, false, false, $"Cannot open '{path}': {ex.Message}", []), null);
        }

        var fileName = System.IO.Path.GetFileName(path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        RenameNameResult name;
        try
        {
            name = renamer.DetermineName(metadata, fileName, extension, renamerOptions);
        }
        catch (TemplateException ex)
        {
            return (new RenameTarget(path, null, false, false, false, ex.Message, []), ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (new RenameTarget(path, null, false, false, false, $"Cannot build the new name: {ex.Message}", []), null);
        }

        var target = renamer.ResolveTarget(path, name, DirectoryOf(context, options), renamerOptions.Move);
        if (target.TargetPath is not null && target.Error is null && ExceedsPathBudget(target.TargetPath))
        {
            target = target with { TargetPath = null, Error = "The resulting path is too long" };
        }

        return (target, null);
    }

    private static bool ExceedsPathBudget(string fullPath) =>
        OperatingSystem.IsWindows()
            ? fullPath.Length > MaxFullPathWindows
            : System.Text.Encoding.UTF8.GetByteCount(fullPath) > MaxFullPathPosix;

    private bool Writable(string path, out string? reason)
    {
        try
        {
            var check = policy.Check(path, FileAccessKind.Write);
            if (!check.Allowed)
            {
                reason = check.DenialReason ?? "The file is read-only";
                return false;
            }

            using var archive = archives.Open(path);
            if (!archive.GetCapabilities().CanRename)
            {
                reason = "The file cannot be renamed";
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reason = ex.Message;
            return false;
        }

        reason = null;
        return true;
    }

    private void AddTargetWarnings(RenameTarget target, List<TagRenameWarning> warnings, ref bool writable)
    {
        if (target.Error is not null)
        {
            var kind = target.Error.Contains("long", StringComparison.OrdinalIgnoreCase) ? TagRenameWarningKind.TooLong : TagRenameWarningKind.Invalid;
            warnings.Add(new TagRenameWarning(kind, target.Error));
        }

        if (target.Conflict && target.Error is null)
        {
            warnings.Add(new TagRenameWarning(TagRenameWarningKind.Collision, $"The target '{target.TargetPath}' exists already; the file gets a number"));
        }

        foreach (var warning in target.Warnings)
        {
            warnings.Add(new TagRenameWarning(TagRenameWarningKind.Other, warning));
        }

        if (target.TargetPath is not null && target.Error is null && !target.Unchanged)
        {
            var check = policy.Check(target.TargetPath, FileAccessKind.Create);
            if (!check.Allowed)
            {
                writable = false;
                warnings.Add(new TagRenameWarning(TagRenameWarningKind.ReadOnly, check.DenialReason ?? "The target folder is read-only"));
            }
        }
    }

    private async Task<IReadOnlyList<TagFieldChange>> DiffAsync(TagRenameInput input, TaggingContext context, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string?> before = new Dictionary<string, string?>();
        try
        {
            if (!Missing(input.Path))
            {
                var read = await tagging.ReadLocalMetadataAsync(input.Path, context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
                if (!read.Status.IsFailure())
                {
                    before = ChangeLogRecording.SnapshotFields(read.Metadata);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Cannot read the current tags of {Path} for the preview", input.Path);
        }

        var after = ChangeLogRecording.SnapshotFields(input.Metadata);
        var changes = new List<TagFieldChange>();
        foreach (var (field, value) in after)
        {
            before.TryGetValue(field, out var old);
            if (!string.Equals(old ?? "", value ?? "", StringComparison.Ordinal))
            {
                changes.Add(new TagFieldChange(field, old, value));
            }
        }

        return changes;
    }

    private static FileResult Skip(string path, string message, string detail) =>
        FileResult.Fail(path, OperationStatus.Skipped, message) with { Detail = detail };
}

/// <summary>Result of <see cref="TagRenameBatch.RenameWrittenAsync"/>.</summary>
/// <param name="Result">The batch result; renamed files carry their new path, a failed rename a warning (the tag step stays successful).</param>
/// <param name="RenameSteps">The separate result of the rename step per renamed file (key = original path).</param>
public sealed record TagRenameBatchResult(BatchResult Result, IReadOnlyDictionary<string, FileResult> RenameSteps)
{
    /// <summary>Number of files whose rename step failed or was skipped.</summary>
    public int RenameProblems => RenameSteps.Values.Count(r => r.Status != OperationStatus.Success);
}

/// <summary>Second step of the batch flows (auto-tag, bulk edit): renames every file whose tags were written.</summary>
public static class TagRenameBatch
{
    /// <summary>True if the tag step of a file result wrote tags and the file may be renamed.</summary>
    public static bool WasWritten(FileResult file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Status != OperationStatus.Success || file.Detail is "unchanged" or "dry-run")
        {
            return false;
        }

        return file is not AutoTagFileResult auto || auto.FormatsWritten.Count > 0;
    }

    /// <summary>Renames the written files from their (verified) tags and merges the new paths into the result.</summary>
    public static async Task<TagRenameBatchResult> RenameWrittenAsync(
        ITagAndRenameService service,
        BatchResult tagResult,
        TaggingContext context,
        TagRenameOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(tagResult);
        var steps = new Dictionary<string, FileResult>(StringComparer.Ordinal);
        if (!options.Enabled)
        {
            return new TagRenameBatchResult(tagResult, steps);
        }

        var files = new List<FileResult>(tagResult.Files.Count);
        foreach (var file in tagResult.Files)
        {
            if (cancellationToken.IsCancellationRequested || !WasWritten(file))
            {
                files.Add(file);
                continue;
            }

            var current = file.NewPath ?? file.Path;
            var step = await service.RenameAfterTagsAsync(current, context, options, cancellationToken).ConfigureAwait(false);
            steps[file.Path] = step;
            if (step.Status != OperationStatus.Success)
            {
                files.Add(file with { Warnings = [.. file.Warnings, $"Renaming failed (tags were kept): {step.Message}"] });
            }
            else if (!string.IsNullOrEmpty(step.NewPath))
            {
                files.Add(file with { NewPath = step.NewPath });
            }
            else
            {
                files.Add(file);
            }
        }

        return new TagRenameBatchResult(tagResult with { Files = files }, steps);
    }
}
