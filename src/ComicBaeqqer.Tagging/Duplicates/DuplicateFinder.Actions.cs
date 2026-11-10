using ComicBaeqqer.Core.Diagnostics;
using System.Globalization;
using System.Text;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Templates;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.Duplicates;

public sealed partial class DuplicateFinder
{
    private static readonly HashSet<MetadataField> NotTakenOver =
    [
        MetadataField.DataOrigin,
        MetadataField.OriginalHash,
        MetadataField.PageCount,
        MetadataField.CoverImage,
        MetadataField.AlternateImages,
        MetadataField.LastMark,
    ];

    private static readonly HashSet<MetadataFieldKind> NotTakenOverKinds = [MetadataFieldKind.Pages, MetadataFieldKind.PageAttribute, MetadataFieldKind.CreditAttribute, MetadataFieldKind.Internal];

    // ---- removal ----------------------------------------------------------------------------------------------------

    public Task<DuplicateRemovalResult> RemoveAsync(IReadOnlyList<DuplicateRemovalRequest> requests, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "duplicates remove",
            scope =>
            {
                scope.Tag("groups.requested", requests?.Count ?? 0);
                return RemoveCoreAsync(requests!, progress, cancellationToken);
            },
            DescribeRemoval);

    public Task<DuplicateRemovalResult> MarkNotDuplicateAsync(IReadOnlyList<string> paths, string user, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "duplicates mark",
            scope =>
            {
                scope.Tag("files.requested", paths?.Count ?? 0);
                return MarkNotDuplicateCoreAsync(paths!, user, cancellationToken);
            },
            DescribeRemoval);

    private static void DescribeRemoval(OperationScope scope, DuplicateRemovalResult result)
    {
        var failed = result.Files.Count(f => f.Status.IsFailure());
        scope.Tag("job.id", result.JobId.ToString());
        scope.Tag("files.processed", result.Files.Count);
        scope.Tag("files.failed", failed);
        scope.Tag("files.removed", result.Removed);
        scope.Complete(result.Cancelled ? OperationScope.Cancelled : result.Files.Count > 0 && failed == result.Files.Count ? OperationScope.Failed : OperationScope.Ok, "files-failed");
    }

    public async Task<DuplicateRemovalPlan> PlanRemovalAsync(string keepPath, IReadOnlyList<string> removePaths, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(keepPath);
        ArgumentNullException.ThrowIfNull(removePaths);
        var items = new List<DuplicateRemovalItem>();
        string? problem = null;
        if (!File.Exists(keepPath))
        {
            problem = $"The file to keep '{keepPath}' does not exist any more.";
        }
        else if (removePaths.Count == 0)
        {
            problem = "No file was chosen for removal.";
        }

        foreach (var path in removePaths.Distinct(PathComparer))
        {
            items.Add(CheckRemovable(keepPath, path));
        }

        var bytes = items.Where(i => i.Allowed).Sum(i => i.SizeBytes);
        var fits = true;
        if (changeLog is null)
        {
            problem ??= "The change log (trash) is not available, nothing can be removed.";
        }
        else if (bytes > 0)
        {
            fits = (await changeLog.CheckJobFitAsync(0, bytes, cancellationToken).ConfigureAwait(false)).TrashFits;
        }

        return new DuplicateRemovalPlan(keepPath, items, bytes, fits, problem);
    }

    private DuplicateRemovalItem CheckRemovable(string keepPath, string path)
    {
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(keepPath), PathComparison))
        {
            return new DuplicateRemovalItem(path, false, "This is the file to keep.", 0);
        }

        if (!File.Exists(path))
        {
            return new DuplicateRemovalItem(path, false, "The file does not exist any more.", 0);
        }

        var check = policy.Check(path, FileAccessKind.Delete);
        var size = new FileInfo(path).Length;
        return check.Allowed
            ? new DuplicateRemovalItem(path, true, null, size)
            : new DuplicateRemovalItem(path, false, check.DenialReason ?? "Removal is not allowed here.", size);
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private async Task<DuplicateRemovalResult> RemoveCoreAsync(IReadOnlyList<DuplicateRemovalRequest> requests, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var jobId = ChangeLogContext.Current?.JobId ?? Guid.NewGuid(); // inside a job of the job list the change log entries carry that job id (whole-job undo)
        var results = new List<FileResult>();
        if (changeLog is null)
        {
            foreach (var path in requests.SelectMany(r => r.RemovePaths))
            {
                results.Add(FileResult.Fail(path, OperationStatus.WriteFailed, $"'{path}' was not removed: the change log (trash) is not available."));
            }

            return new DuplicateRemovalResult(jobId, results, false);
        }

        var total = requests.Sum(r => r.RemovePaths.Count);
        var done = 0;
        var cancelled = false;
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        foreach (var request in requests)
        {
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results.AddRange(request.RemovePaths.Select(p => new FileResult(p, OperationStatus.Cancelled, $"Cancelled before '{p}' was processed.")));
                continue;
            }

            // A file that is the file to keep of any group of this job is never removed by another group (overlapping groups).
            var protectedPaths = requests.Where(r => !ReferenceEquals(r, request)).Select(r => Path.GetFullPath(r.KeepPath)).ToHashSet(PathComparer);
            var group = await RemoveGroupAsync(request, jobId, protectedPaths, cancellationToken).ConfigureAwait(false);
            results.AddRange(group.Files);
            cancelled = group.Cancelled;
            done += request.RemovePaths.Count;
            progress?.Report(new DuplicateProgress("Removing", done, total));
        }

        return new DuplicateRemovalResult(jobId, results, cancelled);
    }

    private async Task<(List<FileResult> Files, bool Cancelled)> RemoveGroupAsync(DuplicateRemovalRequest request, Guid jobId, IReadOnlySet<string> protectedPaths, CancellationToken cancellationToken)
    {
        var files = new List<FileResult>();
        var removePaths = new List<string>();
        foreach (var candidate in request.RemovePaths.Distinct(PathComparer))
        {
            if (protectedPaths.Contains(Path.GetFullPath(candidate)))
            {
                files.Add(FileResult.Fail(candidate, OperationStatus.Skipped, $"'{candidate}' was kept because it is the file to keep of another group."));
            }
            else
            {
                removePaths.Add(candidate);
            }
        }
        if (!File.Exists(request.KeepPath))
        {
            files.AddRange(removePaths.Select(p => FileResult.Fail(p, OperationStatus.Skipped, $"'{p}' was kept because the file to keep '{request.KeepPath}' does not exist any more.")));
            return (files, false);
        }

        if (request.TagTakeOver is { Count: > 0 } selections)
        {
            try
            {
                var saved = await ApplyTakeOverAsync(request.KeepPath, selections, cancellationToken).ConfigureAwait(false);
                if (saved.Status != OperationStatus.Success)
                {
                    files.AddRange(removePaths.Select(p => FileResult.Fail(p, OperationStatus.Skipped, $"'{p}' was kept because the tags could not be taken over into '{request.KeepPath}': {saved.Message}")));
                    return (files, false);
                }
            }
            catch (OperationCanceledException)
            {
                files.AddRange(removePaths.Select(p => new FileResult(p, OperationStatus.Cancelled, $"Cancelled before '{p}' was processed.")));
                return (files, true);
            }
        }

        foreach (var path in removePaths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                files.Add(new FileResult(path, OperationStatus.Cancelled, $"Cancelled before '{path}' was processed."));
                continue;
            }

            files.Add(await MoveToTrashAsync(request.KeepPath, path, jobId, cancellationToken).ConfigureAwait(false));
        }

        return (files, files.Any(f => f.Status == OperationStatus.Cancelled));
    }

    private async Task<FileResult> MoveToTrashAsync(string keepPath, string path, Guid jobId, CancellationToken cancellationToken)
    {
        var item = CheckRemovable(keepPath, path);
        if (!item.Allowed)
        {
            return FileResult.Fail(path, OperationStatus.Skipped, $"'{path}' was kept: {item.Reason}");
        }

        ChangeLogHandle? handle = null;
        try
        {
            handle = await changeLog!.BeginAsync(new ChangeLogRequest
            {
                Action = ChangeAction.Other,
                PathBefore = path,
                JobId = jobId,
                Message = $"Duplicate of '{keepPath}' moved to the trash",
            }, cancellationToken).ConfigureAwait(false);
            var name = Path.GetFileName(path);
            var blob = await changeLog.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashFile, null, name, SourcePath: path, MoveSource: true), cancellationToken).ConfigureAwait(false);
            if (blob is null)
            {
                await changeLog.DiscardAsync(handle, CancellationToken.None).ConfigureAwait(false);
                return FileResult.Fail(path, OperationStatus.Skipped, $"'{path}' was kept because the trash is disabled; duplicates are never deleted for good.");
            }

            await changeLog.CompleteAsync(handle, new ChangeLogCompletion { Message = $"Duplicate of '{keepPath}' moved to the trash" }, CancellationToken.None).ConfigureAwait(false);
            events.Publish(new FileEvent(FileEventKind.Deleted, path));
            return new FileResult(path, OperationStatus.Success, $"'{path}' was moved to the trash (duplicate of '{keepPath}').") { Detail = "trashed" };
        }
        catch (OperationCanceledException)
        {
            if (handle is not null)
            {
                await changeLog!.FailAsync(handle, "cancelled", CancellationToken.None).ConfigureAwait(false);
            }

            return new FileResult(path, OperationStatus.Cancelled, $"Cancelled while moving '{path}' to the trash.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ComicBaeqqerException)
        {
            if (handle is not null)
            {
                await changeLog!.FailAsync(handle, ex.Message, CancellationToken.None).ConfigureAwait(false);
            }

            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot move '{path}' to the trash: {ex.Message}");
        }
    }

    // ---- tag take-over ----------------------------------------------------------------------------------------------

    public async Task<TagTakeOverPreview> PreviewTagTakeOverAsync(string keepPath, IReadOnlyList<string> removePaths, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(keepPath);
        ArgumentNullException.ThrowIfNull(removePaths);
        var failures = new List<FileResult>();
        var context = TaggingContext.FromSettings(settings.Current);
        var keep = await ReadTagsAsync(keepPath, context, cancellationToken).ConfigureAwait(false);
        if (keep.Status != OperationStatus.Success)
        {
            failures.Add(FileResult.Fail(keepPath, keep.Status, keep.Message ?? $"Cannot read the tags of '{keepPath}'."));
            return new TagTakeOverPreview(keepPath, [], failures);
        }

        var keepValues = TemplateEngine.BuildMetadataFields(keep.Metadata, 0, "");
        var sources = new List<(string Path, IReadOnlyDictionary<string, object?> Values)>();
        foreach (var path in removePaths.Distinct(PathComparer).Where(p => !string.Equals(Path.GetFullPath(p), Path.GetFullPath(keepPath), PathComparison)))
        {
            var read = await ReadTagsAsync(path, context, cancellationToken).ConfigureAwait(false);
            if (read.Status != OperationStatus.Success)
            {
                failures.Add(FileResult.Fail(path, read.Status, read.Message ?? $"Cannot read the tags of '{path}'."));
                continue;
            }

            sources.Add((path, TemplateEngine.BuildMetadataFields(read.Metadata, 0, "")));
        }

        var fields = new List<TagTakeOverField>();
        foreach (var descriptor in TakeableFields())
        {
            if (!MetadataMerger.IsEmptyValue(keepValues.GetValueOrDefault(descriptor.TemplateName)))
            {
                continue;
            }

            var candidates = new List<TagTakeOverCandidate>();
            foreach (var (path, values) in sources)
            {
                var value = values.GetValueOrDefault(descriptor.TemplateName);
                if (!MetadataMerger.IsEmptyValue(value))
                {
                    candidates.Add(new TagTakeOverCandidate(path, Render(value)));
                }
            }

            if (candidates.Count > 0)
            {
                fields.Add(new TagTakeOverField(descriptor.Field, descriptor.Label, candidates));
            }
        }

        return new TagTakeOverPreview(keepPath, fields, failures);
    }

    private static IEnumerable<MetadataFieldDescriptor> TakeableFields() =>
        MetadataFieldInfo.All.Where(d => d.TemplateName.Length > 0 && !NotTakenOver.Contains(d.Field) && !NotTakenOverKinds.Contains(d.Kind));

    /// <summary>Reads the tags; unreadable tag data (a format error) counts as a failure so broken tags are never overwritten or mixed in.</summary>
    private async Task<LocalMetadataResult> ReadTagsAsync(string path, TaggingContext context, CancellationToken cancellationToken)
    {
        var result = await tagging.ReadLocalMetadataAsync(path, context, new ReadMetadataOptions { UseFilename = FilenameUse.Never }, cancellationToken).ConfigureAwait(false);
        if (result.Status == OperationStatus.Success && result.FormatErrors.Count > 0)
        {
            return result with
            {
                Status = OperationStatus.ReadFailed,
                Message = $"The tags of '{path}' are not readable: {string.Join("; ", result.FormatErrors.Select(e => e.Key + ": " + e.Value))}",
            };
        }

        return result;
    }

    private async Task<FileResult> ApplyTakeOverAsync(string keepPath, IReadOnlyList<TagTakeOverSelection> selections, CancellationToken cancellationToken)
    {
        var context = TaggingContext.FromSettings(settings.Current);
        var version = FileVersion.Of(keepPath);
        var keep = await ReadTagsAsync(keepPath, context, cancellationToken).ConfigureAwait(false);
        if (keep.Status != OperationStatus.Success)
        {
            return FileResult.Fail(keepPath, keep.Status, keep.Message ?? $"Cannot read the tags of '{keepPath}'.");
        }

        var merged = keep.Metadata.Clone();
        var cache = new Dictionary<string, GenericMetadata>(PathComparer);
        var allowed = TakeableFields().Select(d => d.Field).ToHashSet();
        var applied = 0;
        foreach (var selection in selections)
        {
            if (!allowed.Contains(selection.Field))
            {
                continue;
            }

            if (!cache.TryGetValue(selection.SourcePath, out var source))
            {
                var read = await ReadTagsAsync(selection.SourcePath, context, cancellationToken).ConfigureAwait(false);
                if (read.Status != OperationStatus.Success)
                {
                    return FileResult.Fail(keepPath, read.Status, read.Message ?? $"Cannot read the tags of '{selection.SourcePath}'.");
                }

                cache[selection.SourcePath] = source = read.Metadata;
            }

            var patch = new MetadataPatch { Values = source, FieldsToSet = [selection.Field] };
            merged = MetadataMerger.ApplyPatch(merged, patch);
            applied++;
        }

        if (applied == 0)
        {
            return FileResult.Ok(keepPath, "Nothing to take over.");
        }

        return await tagging.SaveMetadataAsync(keepPath, merged, context, cancellationToken, version).ConfigureAwait(false);
    }

    internal static string Render(object? value) => value switch
    {
        null => "",
        string s => s,
        Credit credit => credit.Role.Length == 0 ? credit.Person : $"{credit.Person} ({credit.Role})",
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        System.Collections.IEnumerable list => string.Join("; ", list.Cast<object?>().Select(Render).Where(t => t.Length > 0)),
        _ => value.ToString() ?? "",
    };

    // ---- not a duplicate --------------------------------------------------------------------------------------------

    private async Task<DuplicateRemovalResult> MarkNotDuplicateCoreAsync(IReadOnlyList<string> paths, string user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var jobId = Guid.NewGuid();
        var results = new List<FileResult>();
        var locations = new List<FileLocation>();
        foreach (var path in paths.Distinct(PathComparer))
        {
            if (policy.ToLocation(path) is { } location)
            {
                locations.Add(location);
            }
            else
            {
                results.Add(FileResult.Fail(path, OperationStatus.Skipped, $"'{path}' is not inside a share."));
            }
        }

        var pairs = await ignores.AddAsync(locations, user, cancellationToken).ConfigureAwait(false);
        foreach (var location in locations)
        {
            var full = policy.Resolve(location, FileAccessKind.Read).FullPath ?? location.ToString();
            await LogAsync(full, jobId, $"Marked as not a duplicate of {locations.Count - 1} other file(s)", cancellationToken).ConfigureAwait(false);
            results.Add(new FileResult(full, OperationStatus.Success, $"'{full}' was marked as not a duplicate ({pairs} new pair(s) in the group).") { Detail = "ignored" });
        }

        return new DuplicateRemovalResult(jobId, results, false);
    }

    private async Task LogAsync(string path, Guid jobId, string message, CancellationToken cancellationToken)
    {
        if (changeLog is null)
        {
            return;
        }

        try
        {
            var handle = await changeLog.BeginAsync(new ChangeLogRequest { Action = ChangeAction.Other, PathBefore = path, JobId = jobId, Message = message }, cancellationToken).ConfigureAwait(false);
            await changeLog.CompleteAsync(handle, new ChangeLogCompletion { Message = message }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Change log entry for '{path}' failed: {ex.Message}");
        }
    }

    // ---- project and CSV --------------------------------------------------------------------------------------------

    public async Task<Projects.Project> CreateProjectAsync(IReadOnlyList<DuplicateGroup> groups, string name, string? owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var project = await projects.CreateAsync(name, "Created by the duplicate finder", owner, false, cancellationToken).ConfigureAwait(false);
        var files = groups.SelectMany(g => g.Members).Select(m => m.Location).Distinct(FileLocation.Comparer).ToList();
        if (files.Count > 0)
        {
            await projects.AddFilesAsync(project.Id, files, cancellationToken).ConfigureAwait(false);
        }

        return await projects.GetProjectAsync(project.Id, cancellationToken).ConfigureAwait(false) ?? project;
    }

    public async Task ExportCsvAsync(IReadOnlyList<DuplicateGroup> groups, Stream target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(target);
        var text = new StringBuilder();
        text.Append("Group;Levels;Confidence;Recommended;Share;Path;Format;SizeBytes;Pages;Width;Height;TagCompleteness;ReadOnly;ModifiedUtc\r\n");
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            foreach (var member in group.Members)
            {
                text.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(';')
                    .Append(Csv(group.Levels.ToString())).Append(';')
                    .Append(group.Confidence.ToString("0.00", CultureInfo.InvariantCulture)).Append(';')
                    .Append(member.Recommended ? "keep" : "").Append(';')
                    .Append(Csv(member.Location.RootName)).Append(';')
                    .Append(Csv(member.Location.RelativePath)).Append(';')
                    .Append(Csv(member.FormatName)).Append(';')
                    .Append(member.SizeBytes.ToString(CultureInfo.InvariantCulture)).Append(';')
                    .Append(member.PageCount?.ToString(CultureInfo.InvariantCulture)).Append(';')
                    .Append(member.Width?.ToString(CultureInfo.InvariantCulture)).Append(';')
                    .Append(member.Height?.ToString(CultureInfo.InvariantCulture)).Append(';')
                    .Append((member.TagCompleteness * 100).ToString("0", CultureInfo.InvariantCulture)).Append(';')
                    .Append(member.ReadOnly ? "yes" : "no").Append(';')
                    .Append(member.ModifiedUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\r\n");
            }
        }

        var encoding = new UTF8Encoding(true);
        await target.WriteAsync(encoding.GetPreamble().Concat(encoding.GetBytes(text.ToString())).ToArray(), cancellationToken).ConfigureAwait(false);
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Neutralise spreadsheet formulas, then quote when needed.
        if (value[0] is '=' or '+' or '@' or '\t' or '\r' || (value[0] == '-' && value.Length > 1 && !char.IsAsciiDigit(value[1])))
        {
            value = "'" + value;
        }

        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
