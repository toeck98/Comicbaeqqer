using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.BulkEdit;

/// <summary>Default <see cref="IBulkEditService"/> (module bulk-edit).</summary>
public sealed class BulkEditService(ITaggingService tagging, IFilenameParser filenameParser, IComicArchiveFactory archives, IFileAccessPolicy policy, IUndoJournal undo, History.IChangeLog? changeLog = null) : IBulkEditService
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <summary>Filename parser ({fn.*}).</summary>
    public IFilenameParser FilenameParser { get; } = filenameParser;

    /// <summary>Archive factory (capabilities).</summary>
    public IComicArchiveFactory Archives { get; } = archives;

    /// <summary>Policy (locations).</summary>
    public IFileAccessPolicy Policy { get; } = policy;

    /// <summary>Change log (every write of the job is recorded with the job id; null = not recorded).</summary>
    public History.IChangeLog? ChangeLog { get; } = changeLog;

    /// <summary>Undo journal (a view on the change log).</summary>
    public IUndoJournal Undo { get; } = undo;

    /// <inheritdoc />
    public async Task<BulkEditPreview> PreviewAsync(IReadOnlyList<BulkEditTarget> files, BulkEditSpec spec, TaggingContext context, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(files, spec, context, cancellationToken).ConfigureAwait(false);
        return prepared.ToPreview();
    }

    /// <inheritdoc />
    public async Task<BatchResult> ApplyAsync(Guid jobId, IReadOnlyList<BulkEditTarget> files, BulkEditSpec spec, IReadOnlyCollection<string> excludedPaths, TaggingContext context, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(excludedPaths);
        var started = DateTimeOffset.UtcNow;
        var prepared = await PrepareAsync(files, spec, context, cancellationToken).ConfigureAwait(false);
        if (prepared.SpecErrors.Count > 0)
        {
            return new BatchResult
            {
                Kind = BatchKind.BulkEdit,
                Files = [],
                Outcome = BatchOutcome.Failed,
                StartedUtc = started,
                FinishedUtc = DateTimeOffset.UtcNow,
                Message = "The bulk edit specification is invalid: " + string.Join(" ", prepared.SpecErrors),
            };
        }

        // Everything written inside is recorded in the change log under this job id (the undo journal is a view on it).
        using var logScope = ChangeLog?.BeginScope(new History.ChangeLogScope { JobId = jobId, ActionOverride = History.ChangeAction.BulkEdit })
            ?? History.ChangeLogContext.Push(new History.ChangeLogScope { JobId = jobId, ActionOverride = History.ChangeAction.BulkEdit });
        var excluded = new HashSet<string>(excludedPaths, PathComparer);
        var results = new List<FileResult>();
        var total = files.Count;
        var index = 0;
        using var job = ComicBaeqqer.Core.Diagnostics.JobScope.Start("bulkedit", files.Count);

        void Complete(FileResult result, bool recorded = false)
        {
            results.Add(result);
            index++;
            if (!recorded)
            {
                job.RecordFile(result.Path, index, result.Status);
            }

            progress?.Report(new BatchProgress { Index = index, Total = total, CurrentPath = result.Path, Completed = result });
        }

        // Files that are not written at all are reported first (blocked, excluded by the user).
        foreach (var target in files)
        {
            if (prepared.Blocked.TryGetValue(target.Path, out var blocked))
            {
                Complete(blocked.ToResult(target.Path));
            }
        }

        var cancelled = false;
        foreach (var row in prepared.Rows)
        {
            if (excluded.Contains(row.Path))
            {
                Complete(new FileResult(row.Path, OperationStatus.Skipped, $"'{row.Path}' was excluded from the bulk edit.") { Detail = "excluded" });
                continue;
            }

            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                Complete(new FileResult(row.Path, OperationStatus.Cancelled, $"The bulk edit of '{row.Path}' was cancelled."));
                continue;
            }

            if (!row.IsValid)
            {
                Complete(new FileResult(row.Path, OperationStatus.Skipped, $"'{row.Path}' was not written: {string.Join(" ", row.Errors)}") { Detail = "invalid" });
                continue;
            }

            if (row.Changes.Count == 0)
            {
                Complete(new FileResult(row.Path, OperationStatus.Skipped, $"'{row.Path}' needs no change.") { Detail = "unchanged" });
                continue;
            }

            progress?.Report(new BatchProgress { Index = index, Total = total, CurrentPath = row.Path });
            FileResult written;
            using (var fileScope = job.StartFile(row.Path, index + 1))
            {
                written = await WriteRowAsync(jobId, row, prepared.Versions[row.Path], context, cancellationToken).ConfigureAwait(false);
                fileScope.Complete(written.Status);
            }

            Complete(written, recorded: true);
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
            }
        }

        var outcome = cancelled
            ? BatchOutcome.Cancelled
            : results.Any(r => r.Status.IsFailure()) ? BatchOutcome.CompletedWithErrors : BatchOutcome.Succeeded;
        job.Finish(outcome.ToString());
        return new BatchResult
        {
            Kind = BatchKind.BulkEdit,
            Files = results,
            Outcome = outcome,
            StartedUtc = started,
            FinishedUtc = DateTimeOffset.UtcNow,
        };
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private async Task<FileResult> WriteRowAsync(Guid jobId, BulkEditFileResult row, FileVersion? version, TaggingContext context, CancellationToken cancellationToken)
    {
        var path = row.Path;
        try
        {
            // The change log entry (original tags byte-exact, created BEFORE the write, KI-REQ-02) is made by SaveMetadataAsync under the job scope.
            var saved = await Tagging.SaveMetadataAsync(path, row.Result, context, cancellationToken, version).ConfigureAwait(false);
            if (saved.Status == OperationStatus.Success && !context.DryRun)
            {
                var finalPath = saved.NewPath ?? path;
                if (FileVersion.Of(finalPath) is { } after)
                {
                    await Undo.SetVersionAfterEditAsync(jobId, finalPath, after, cancellationToken).ConfigureAwait(false);
                }
            }

            return saved;
        }
        catch (OperationCanceledException)
        {
            return new FileResult(path, OperationStatus.Cancelled, $"The bulk edit of '{path}' was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or ComicBaeqqerException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot apply the bulk edit to '{path}': {ex.Message}");
        }
    }

    private async Task<Prepared> PrepareAsync(IReadOnlyList<BulkEditTarget> files, BulkEditSpec spec, TaggingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);
        var specErrors = BulkEditEvaluator.Validate(spec);
        var blocked = new Dictionary<string, BlockReason>(PathComparer);
        var versions = new Dictionary<string, FileVersion?>(PathComparer);
        var inputs = new List<BulkEditFile>();
        var parserOptions = context.Settings.FilenameParsing.ToOptions();
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = files[i];
            if (blocked.ContainsKey(target.Path) || versions.ContainsKey(target.Path))
            {
                continue; // duplicate in the request
            }

            var reason = CheckWritable(target.Path, context);
            if (reason is not null)
            {
                blocked[target.Path] = reason;
                continue;
            }

            var version = FileVersion.Of(target.Path);
            LocalMetadataResult read;
            try
            {
                read = await Tagging.ReadLocalMetadataAsync(target.Path, context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                blocked[target.Path] = new BlockReason(OperationStatus.ReadFailed, $"Cannot read '{target.Path}': {ex.Message}", "read-failed");
                continue;
            }

            if (read.Status != OperationStatus.Success)
            {
                blocked[target.Path] = new BlockReason(read.Status, read.Message ?? $"Cannot read the metadata of '{target.Path}'.", "read-failed");
                continue;
            }

            FilenameInfo? parsed = null;
            try
            {
                var result = FilenameParser.Parse(Path.GetFileName(target.Path), parserOptions);
                parsed = result.Error is null ? result.Info : null;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // {fn.*} stays unavailable for this file
            }

            versions[target.Path] = version;
            inputs.Add(new BulkEditFile(target.Path, Policy.ToLocation(target.Path), read.Metadata.Clone(), parsed, i, target.ProjectOrder));
        }

        var rows = BulkEditEvaluator.Evaluate(inputs, spec);
        return new Prepared(rows, specErrors, blocked, inputs, versions);
    }

    private BlockReason? CheckWritable(string path, TaggingContext context)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return new BlockReason(OperationStatus.ReadFailed, $"'{path}' does not exist.", "missing");
        }

        var check = Policy.Check(path, FileAccessKind.Read);
        if (!check.Allowed)
        {
            return new BlockReason(OperationStatus.ReadFailed, $"Access to '{path}' is denied: {check.DenialReason}", "denied");
        }

        if (!context.DryRun && Policy.GetWriteBlockReason(path) is { } writeBlock)
        {
            return new BlockReason(OperationStatus.Skipped, $"'{path}' is read-only: {writeBlock}", "read-only");
        }

        try
        {
            using var archive = Archives.Open(path);
            var capabilities = archive.GetCapabilities();
            if (!capabilities.CanRead)
            {
                return new BlockReason(OperationStatus.Unsupported, capabilities.UnsupportedReason ?? $"'{path}' is not a supported archive.", "unsupported");
            }

            if (!capabilities.CanWriteTags && !context.DryRun)
            {
                if (capabilities.NeedsConversionToWrite)
                {
                    return context.AllowConversion
                        ? null
                        : new BlockReason(OperationStatus.Unsupported, $"'{path}' must be converted to CBZ before tags can be written.", "needs-conversion");
                }

                return new BlockReason(OperationStatus.Skipped, capabilities.ReadOnlyReason ?? $"'{path}' cannot be written.", "read-only");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ComicBaeqqerException)
        {
            return new BlockReason(OperationStatus.ReadFailed, $"Cannot open '{path}': {ex.Message}", "read-failed");
        }

        return null;
    }

    private sealed record BlockReason(OperationStatus Status, string Message, string Detail)
    {
        public string MessageFor(string path) => Message.Contains(path, StringComparison.Ordinal) ? Message : $"'{path}': {Message}";

        public FileResult ToResult(string path) => new(path, Status, MessageFor(path)) { Detail = Detail };
    }

    private sealed record Prepared(
        IReadOnlyList<BulkEditFileResult> Rows,
        IReadOnlyList<string> SpecErrors,
        Dictionary<string, BlockReason> Blocked,
        List<BulkEditFile> Inputs,
        Dictionary<string, FileVersion?> Versions)
    {
        public BulkEditPreview ToPreview() => new(
            Rows,
            SpecErrors,
            Blocked.ToDictionary(pair => pair.Key, pair => pair.Value.MessageFor(pair.Key), PathComparer),
            Inputs);
    }
}
