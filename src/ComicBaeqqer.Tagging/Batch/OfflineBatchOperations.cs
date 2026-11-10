using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.Batch;

/// <summary>
/// Shared helpers of the offline batches (rename, convert, remove/copy tags, parse filenames, apply CBL): the per-file loop of
/// <see cref="OnlineBatchRunner"/> plus the "missing file" rule (plan 03 "Fehlende Dateien").
/// </summary>
internal static class OfflineBatchRunner
{
    /// <summary>Runs <paramref name="processFile"/> for every path; a path that no longer exists yields Skipped with Detail "missing".</summary>
    public static Task<BatchResult> RunAsync(
        BatchKind kind,
        IReadOnlyList<string> paths,
        IProgress<BatchProgress>? progress,
        CancellationToken cancellationToken,
        string verb,
        Func<string, Task<FileResult>> processFile)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return OnlineBatchRunner.RunAsync(kind, paths, progress, cancellationToken, async (path, _, _) =>
        {
            if (IsMissing(path))
            {
                return Missing(path);
            }

            return await processFile(path).ConfigureAwait(false);
        }, verb);
    }

    public static bool IsMissing(string path) => string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path));

    public static FileResult Missing(string path) =>
        FileResult.Fail(path, OperationStatus.Skipped, $"'{path}' does not exist (moved or deleted outside the application)") with { Detail = "missing" };

    public static FileResult Skipped(string path, string message, string detail) =>
        FileResult.Fail(path, OperationStatus.Skipped, message) with { Detail = detail };

    /// <summary>Maps a failed read to a ReadFailed result naming the file and the reason.</summary>
    public static FileResult? ReadProblem(string path, LocalMetadataResult read)
    {
        if (read.Status != OperationStatus.Success)
        {
            return FileResult.Fail(path, read.Status, read.Message ?? $"Cannot read '{path}'");
        }

        // A tag format that cannot be parsed must never be silently overwritten (SRC-14).
        if (read.FormatErrors.Count > 0)
        {
            return FileResult.Fail(path, OperationStatus.ReadFailed, read.FormatErrors.Values.First());
        }

        return null;
    }

    /// <summary>Batch that cannot run at all: every file Skipped with the reason, outcome Failed.</summary>
    public static BatchResult Rejected(BatchKind kind, IReadOnlyList<string> paths, string message, string detail)
    {
        var now = DateTimeOffset.UtcNow;
        return new BatchResult
        {
            Kind = kind,
            Files = [.. paths.Select(p => Skipped(p, message, detail))],
            Outcome = BatchOutcome.Failed,
            Message = message,
            StartedUtc = now,
            FinishedUtc = now,
        };
    }
}

/// <summary>
/// Default <see cref="IRenameOperation"/> (module tagging-services). Holds the path lock of each source, moves with
/// ISafeFileOperations (conflicts -> " (n)", case-only renames, SRC-07) and publishes <see cref="FileEventKind.Moved"/> after every
/// successful move so projects, the index and open views follow the file (plan 03 "Pfadänderungen").
/// </summary>
public sealed class RenameOperation(ITaggingService tagging, IFileRenamer renamer, IComicArchiveFactory archives, ISafeFileOperations fileOperations, IPathLockProvider locks, IFileEventBus events, History.IChangeLog? changeLog = null) : IRenameOperation
{
    private const int MaxFullPathWindows = 32_000;
    private const int MaxFullPathPosix = 4_000;

    /// <summary>File events (Moved after each rename).</summary>
    public IFileEventBus Events { get; } = events;

    /// <summary>Tagging service (reads metadata).</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <summary>Renamer.</summary>
    public IFileRenamer Renamer { get; } = renamer;

    /// <summary>Archive factory (extension, writability).</summary>
    public IComicArchiveFactory Archives { get; } = archives;

    /// <summary>Atomic moves.</summary>
    public ISafeFileOperations FileOperations { get; } = fileOperations;

    /// <summary>Change log (null = renames are not recorded).</summary>
    public History.IChangeLog? ChangeLog { get; } = changeLog;

    /// <summary>Path locks.</summary>
    public IPathLockProvider Locks { get; } = locks;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.Rename;

    /// <inheritdoc />
    public async Task<RenamePreview> PreviewAsync(IReadOnlyList<string> paths, RenameBatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var items = new List<RenamePreviewItem>(paths.Count);
        TemplateErrorInfo? templateError = null;
        var claimed = new HashSet<string>(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (item, rowTemplateError) = await PreviewOneAsync(path, options, cancellationToken).ConfigureAwait(false);
            templateError ??= rowTemplateError;

            // Two sources that resolve to the same destination: the later one is a conflict (it gets " (n)" when executed).
            if (item.WillRename && !claimed.Add(item.Target.TargetPath!))
            {
                item = item with { Target = item.Target with { Conflict = true } };
            }

            items.Add(item);
        }

        return new RenamePreview(items, templateError?.Message) { TemplateErrorDetail = templateError };
    }

    /// <inheritdoc />
    public async Task<BatchResult> RunAsync(IReadOnlyList<string> paths, RenameBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        RenamePreview preview;
        try
        {
            preview = options.ApprovedPreview ?? await PreviewAsync(paths, options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return await OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Renaming", _ => Task.FromResult(FileResult.Ok(""))).ConfigureAwait(false);
        }

        if (preview.TemplateError is not null)
        {
            // GD-32: a template error disables the whole batch.
            return OfflineBatchRunner.Rejected(Kind, paths, $"The rename template is invalid: {preview.TemplateError}", "template-error");
        }

        var rows = new Dictionary<string, RenamePreviewItem>(StringComparer.Ordinal);
        foreach (var item in preview.Items)
        {
            rows.TryAdd(item.Target.SourcePath, item);
        }

        return await OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Renaming", path =>
        {
            if (!rows.TryGetValue(path, out var row))
            {
                return Task.FromResult(OfflineBatchRunner.Skipped(path, $"'{path}' is not part of the approved rename preview", "not-in-preview"));
            }

            return RenameOneAsync(path, row, options, cancellationToken);
        }).ConfigureAwait(false);
    }

    private async Task<(RenamePreviewItem Item, TemplateErrorInfo? TemplateError)> PreviewOneAsync(string path, RenameBatchOptions options, CancellationToken cancellationToken)
    {
        (RenamePreviewItem, TemplateErrorInfo?) Row(string? readError, string? targetError, bool writable = true, TemplateErrorInfo? templateError = null) =>
            (new RenamePreviewItem(new RenameTarget(path, null, false, false, false, targetError, []), readError, writable), templateError);

        if (OfflineBatchRunner.IsMissing(path))
        {
            return Row($"'{path}' does not exist", "File not found", writable: false);
        }

        LocalMetadataResult read;
        try
        {
            read = await Tagging.ReadLocalMetadataAsync(path, options.Context, new ReadMetadataOptions { UseFilename = FilenameUse.WhenNoTags }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Row($"Cannot read '{path}': {ex.Message}", null);
        }

        var problem = OfflineBatchRunner.ReadProblem(path, read);
        if (problem is not null)
        {
            return Row(problem.Message, null);
        }

        string extension;
        bool writable;
        try
        {
            using var archive = Archives.Open(path);
            writable = archive.GetCapabilities().CanRename;
            extension = options.AutoExtension && (archive.PreferredExtension.Length > 0 || Directory.Exists(path))
                ? archive.PreferredExtension
                : Path.GetExtension(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Row($"Cannot open '{path}': {ex.Message}", null);
        }

        var fileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        RenameNameResult name;
        try
        {
            name = Renamer.DetermineName(read.Metadata, fileName, extension, options.Renamer);
        }
        catch (TemplateException ex)
        {
            return Row(null, ex.Message, writable, TemplateErrorInfo.From(ex));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Row(null, $"Cannot build the new name: {ex.Message}", writable);
        }

        var target = Renamer.ResolveTarget(path, name, options.Directory, options.Renamer.Move);
        if (target.TargetPath is not null && target.Error is null && ExceedsPathBudget(target.TargetPath))
        {
            // The renamer limits single components; the full destination path has a budget of its own.
            target = target with { TargetPath = null, Error = "The resulting path is too long" };
        }

        return (new RenamePreviewItem(target, null, writable), null);
    }

    private static bool ExceedsPathBudget(string fullPath) =>
        OperatingSystem.IsWindows()
            ? fullPath.Length > MaxFullPathWindows
            : System.Text.Encoding.UTF8.GetByteCount(fullPath) > MaxFullPathPosix;

    private async Task<FileResult> RenameOneAsync(string path, RenamePreviewItem row, RenameBatchOptions options, CancellationToken cancellationToken)
    {
        if (row.ReadError is not null)
        {
            return FileResult.Fail(path, OperationStatus.ReadFailed, row.ReadError);
        }

        if (row.Target.Error is not null)
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' cannot be renamed: {row.Target.Error}", "target-error");
        }

        if (!row.Writable)
        {
            return OfflineBatchRunner.Skipped(path, $"'{path}' cannot be renamed (not writable)", "read-only"); // GD-33
        }

        if (row.Target.Unchanged || row.Target.TargetPath is null)
        {
            return FileResult.Ok(path, $"The name of '{path}' is already good") with { Detail = "unchanged" };
        }

        var desired = row.Target.TargetPath;
        if (options.Context.DryRun)
        {
            var planned = row.Target.CaseOnly ? desired : FileOperations.GetUniquePath(desired); // CLI-3: the real destination
            return OfflineBatchRunner.Skipped(path, $"Dry run: '{path}' would be renamed to '{planned}'", "dry-run") with { NewPath = planned };
        }

        await using var _ = await Locks.AcquireAsync(Path.GetFullPath(path), cancellationToken).ConfigureAwait(false);
        if (OfflineBatchRunner.IsMissing(path))
        {
            return OfflineBatchRunner.Missing(path);
        }

        // The target is claimed atomically by the move; a taken name becomes " (n)" (never overwrites).
        return await ChangeLog.RecordMoveAsync(path, History.ChangeAction.Rename, async () =>
        {
            var moved = await FileOperations.MoveAsync(path, desired, ConflictPolicy.CreateUnique, cancellationToken).ConfigureAwait(false);
            if (moved.Unchanged)
            {
                return FileResult.Ok(path, $"The name of '{path}' is already good") with { Detail = "unchanged" };
            }

            Events.Publish(new FileEvent(FileEventKind.Moved, path, moved.FinalPath));
            var detail = moved.CaseOnly ? "case-only" : !string.Equals(moved.FinalPath, desired, StringComparison.Ordinal) ? "conflict-renamed" : null;
            return FileResult.Ok(path, $"Renamed '{path}' to '{moved.FinalPath}'") with { NewPath = moved.FinalPath, Detail = detail };
        }, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Default <see cref="IConvertOperation"/> (module tagging-services).</summary>
public sealed class ConvertOperation(IArchiveConverter converter) : IConvertOperation
{
    /// <summary>Converter.</summary>
    public IArchiveConverter Converter { get; } = converter;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.Convert;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ConvertBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        return OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Converting", async path =>
        {
            if (options.Context.DryRun)
            {
                var target = Converter.GetTargetPath(path, options.Conversion);
                return OfflineBatchRunner.Skipped(path, $"Dry run: '{path}' would be converted to '{target}'", "dry-run") with { NewPath = target };
            }

            var result = await Converter.ConvertAsync(path, options.Conversion, cancellationToken).ConfigureAwait(false);
            return result with { Path = path };
        });
    }
}

/// <summary>Default <see cref="IRemoveTagsOperation"/> (module tagging-services).</summary>
public sealed class RemoveTagsOperation(ITaggingService tagging) : IRemoveTagsOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.RemoveTags;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, RemoveTagsBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        // Copy of the list: the configured write formats are never modified (GM-06).
        IReadOnlyList<string> formats = [.. options.Formats ?? options.Context.WriteFormats];
        return OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Removing tags",
            async path => (await Tagging.RemoveTagsAsync(path, formats, options.Context, cancellationToken).ConfigureAwait(false)) with { Path = path });
    }
}

/// <summary>Default <see cref="ICopyTagsOperation"/> (module tagging-services).</summary>
public sealed class CopyTagsOperation(ITaggingService tagging) : ICopyTagsOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.CopyTags;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, CopyTagsBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Copy);
        return OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Copying tags",
            async path => (await Tagging.CopyTagsAsync(path, options.Copy, options.Context, cancellationToken).ConfigureAwait(false)) with { Path = path });
    }
}

/// <summary>Default <see cref="IParseFilenamesOperation"/> (module tagging-services).</summary>
public sealed class ParseFilenamesOperation(ITaggingService tagging, IFilenameParser parser) : IParseFilenamesOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <summary>Filename parser.</summary>
    public IFilenameParser Parser { get; } = parser;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.ParseFilenames;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ParseFilenamesBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var parserOptions = options.Parser ?? options.Context.Settings.FilenameParsing.ToOptions();
        return OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Parsing file name", async path =>
        {
            var read = await Tagging.ReadLocalMetadataAsync(path, options.Context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
            var problem = OfflineBatchRunner.ReadProblem(path, read);
            if (problem is not null)
            {
                return problem;
            }

            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var parsed = Parser.ExtractMetadata(name, parserOptions);
            if (parsed.IsEmpty)
            {
                return OfflineBatchRunner.Skipped(path, $"Nothing could be parsed from the file name of '{path}'", "no-filename-data");
            }

            // KI-REQ-01: explicit values win. Without PreferFilename the file name only fills gaps; with it, it overlays the tags.
            var merged = MetadataMerger.Compose(new MetadataMergeInput
            {
                TagsInReadOrder = [read.Metadata],
                FromFilename = parsed,
                PreferFilename = options.PreferFilename,
            });
            using var _ = History.ChangeLogContext.Push(new History.ChangeLogScope { ActionOverride = History.ChangeAction.ParseFilename });
            var saved = await Tagging.SaveMetadataAsync(path, merged, options.Context, cancellationToken).ConfigureAwait(false);
            return saved with { Path = path };
        });
    }
}

/// <summary>Default <see cref="IApplyCblOperation"/> (module tagging-services).</summary>
public sealed class ApplyCblOperation(ITaggingService tagging) : IApplyCblOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.ApplyCbl;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ApplyCblBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var cbl = options.Cbl ?? options.Context.Settings.MetadataOptions.ToCblOptions();
        if (cbl.IsNoOp)
        {
            return Task.FromResult(OfflineBatchRunner.Rejected(Kind, paths, "No CBL transform switch is enabled", "no-transform"));
        }

        return OfflineBatchRunner.RunAsync(Kind, paths, progress, cancellationToken, "Applying CBL transform", async path =>
        {
            var read = await Tagging.ReadLocalMetadataAsync(path, options.Context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
            var problem = OfflineBatchRunner.ReadProblem(path, read);
            if (problem is not null)
            {
                return problem;
            }

            if (read.FormatsRead.Count == 0)
            {
                return OfflineBatchRunner.Skipped(path, $"'{path}' has no tags to transform", "no-tags");
            }

            // Applied exactly once (C-1) to a copy; the transform is idempotent (C-3).
            var transformed = CblTransformer.Apply(read.Metadata, cbl);
            using var _ = History.ChangeLogContext.Push(new History.ChangeLogScope { ActionOverride = History.ChangeAction.ApplyCbl });
            var saved = await Tagging.SaveMetadataAsync(path, transformed, options.Context, cancellationToken).ConfigureAwait(false);
            return saved with { Path = path };
        });
    }
}
