using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.History;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>Local (offline) part of <see cref="TaggingService"/>: read, save, remove and copy tags (module tagging-services, part 1).</summary>
public sealed partial class TaggingService
{
    /// <summary>Format id of ComicBookLover tags; the only destination of the CBL transform on copy (spec 07 §6.8).</summary>
    private const string CblFormatId = "cbl";

    /// <inheritdoc />
    public async Task<LocalMetadataResult> ReadLocalMetadataAsync(string path, TaggingContext context, ReadMetadataOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        _logger.LogTrace("Read local metadata {Path}", path);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return ReadFailed(path, $"'{path}' does not exist or is not accessible");
            }

            using var archive = Archives.Open(path);
            var caps = archive.GetCapabilities();
            if (!caps.CanRead)
            {
                return ReadFailed(path, $"Cannot read '{path}': {caps.UnsupportedReason ?? "unsupported archive"}");
            }

            if (!archive.SeemsToBeAComicArchive())
            {
                return ReadFailed(path, $"'{path}' is not a comic archive (no page images found)");
            }

            var warnings = new List<string>();
            var errors = new Dictionary<string, string>(StringComparer.Ordinal);
            var tags = new List<GenericMetadata>();
            var used = new List<string>();
            var hasTags = false;
            foreach (var formatId in context.ReadFormats.Distinct(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!archive.HasTags(formatId))
                {
                    continue;
                }

                hasTags = true; // an entry exists, independent of emptiness (B-09)
                var read = await archive.ReadTagsAsync(formatId, cancellationToken).ConfigureAwait(false);
                if (!read.Success)
                {
                    // Per-format errors are collected, never abort (spec 06 §5.2); writing needs confirmation (SRC-14).
                    errors[formatId] = $"Cannot read '{formatId}' tags of '{path}': {read.Error}";
                    _logger.LogWarning("Failed to read {Format} tags of {Path}: {Error}", formatId, path, read.Error);
                    continue;
                }

                warnings.AddRange(read.Warnings);
                if (HasContent(read.Metadata))
                {
                    tags.Add(read.Metadata);
                    used.Add(formatId);
                }
            }

            GenericMetadata? fromFilename = null;
            var wantFilename = options.UseFilename switch
            {
                FilenameUse.Always => true,
                FilenameUse.WhenNoTags => used.Count == 0,
                _ => false,
            };
            if (wantFilename)
            {
                fromFilename = ParseFilename(path, context, options, warnings);
            }

            var merge = context.Settings.MetadataOptions;
            var result = MetadataMerger.Compose(new MetadataMergeInput
            {
                TagsInReadOrder = tags,
                TagMergeMode = merge.TagMerge,
                TagMergeLists = merge.TagMergeLists,
                FromFilename = fromFilename,
                PreferFilename = options.PreferFilename,
                UserEdits = options.UserEdits,
            });
            warnings.AddRange(result.ApplyDefaultPageList(archive.GetPageNames()));
            await RefreshIndexAsync(path, archive, cancellationToken).ConfigureAwait(false);
            return new LocalMetadataResult
            {
                Path = path,
                Metadata = result,
                Status = OperationStatus.Success,
                FormatsRead = used,
                FormatErrors = errors,
                UsedFilename = fromFilename is not null,
                HasTags = hasTags,
                Warnings = warnings,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading local metadata of {Path} failed", path);
            return ReadFailed(path, $"Cannot read '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// Updates the tag-kind column of the index row of an archive that was just read, so the file list shows CR/CIX and CBL without
    /// indexing the file again (plan 15 item 20). Best effort: never fails the read.
    /// </summary>
    private async Task RefreshIndexAsync(string path, IComicArchive archive, CancellationToken cancellationToken)
    {
        if (MetadataIndex is null)
        {
            return;
        }

        try
        {
            await MetadataIndex.RefreshTagKindsAsync(path, archive.GetPresentFormats(), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Refreshing the index row of {Path} failed", Path.GetFileName(path));
        }
    }

    /// <inheritdoc />
    public async Task<FileResult> SaveMetadataAsync(string path, GenericMetadata metadata, TaggingContext context, CancellationToken cancellationToken, FileVersion? expectedVersion = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(context);
        return await IsolatedAsync(path, "write tags to", () => WriteCoreAsync(path, metadata, context.WriteFormats, context, expectedVersion, ChangeAction.SaveTags, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<FileResult> RemoveTagsAsync(string path, IReadOnlyList<string> formatIds, TaggingContext context, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(formatIds);
        ArgumentNullException.ThrowIfNull(context);
        return await IsolatedAsync(path, "remove tags from", async () =>
        {
            var ids = formatIds.Distinct(StringComparer.Ordinal).ToList();
            if (ids.Count == 0)
            {
                return Skip(path, $"No tag formats selected for '{path}'", "no-format");
            }

            using (var archive = Archives.Open(path))
            {
                var caps = archive.GetCapabilities();
                if (caps.CanRead && !ids.Any(archive.HasTags))
                {
                    return FileResult.Ok(path, $"'{path}' has none of the selected tags") with { Detail = "unchanged" };
                }

                var blocked = Policy.GetWriteBlockReason(path);
                if (blocked is not null)
                {
                    return Skip(path, $"Cannot remove tags from '{path}': {blocked}", "read-only"); // GM-17: reported, never silent
                }

                if (caps.NeedsConversionToWrite || (caps.CanRead && !caps.CanWriteTags))
                {
                    return Skip(path, $"Cannot remove tags from '{path}': {caps.ReadOnlyReason ?? "archive is read-only"}", "read-only");
                }

                if (context.DryRun)
                {
                    return Skip(path, $"Dry run: tags of '{path}' were not removed", "dry-run");
                }
            }

            // The change log entry (original tags byte-exact) is created before the archive is rewritten.
            return await ChangeLog.RecordTagWriteAsync(Archives, path, ChangeAction.RemoveTags, ids, async () =>
            {
                using var target = Archives.Open(path);
                return await target.RemoveTagsAsync(ids, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<FileResult> CopyTagsAsync(string path, CopyTagsOptions options, TaggingContext context, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(context);
        return await IsolatedAsync(path, "copy tags of", async () =>
        {
            // Copies of the lists: the user's configured lists are never modified (GM-06).
            var sources = options.SourceFormats.Distinct(StringComparer.Ordinal).ToList();
            var destinations = options.DestinationFormats.Where(d => !sources.Contains(d, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
            if (sources.Count == 0)
            {
                return Skip(path, $"No source tag formats selected for '{path}'", "no-format");
            }

            if (destinations.Count == 0)
            {
                return Skip(path, $"Destination and source formats are the same for '{path}'; nothing to copy", "same-format");
            }

            GenericMetadata composed;
            string sourceNames;
            using (var archive = Archives.Open(path))
            {
                if (options.SkipExisting)
                {
                    destinations = [.. destinations.Where(d => !archive.HasTags(d))];
                    if (destinations.Count == 0)
                    {
                        return Skip(path, $"'{path}' already has tags in the destination format(s); not overwriting", "existing-tags");
                    }
                }

                var present = sources.Where(archive.HasTags).ToList();
                if (present.Count == 0)
                {
                    return FileResult.Fail(path, OperationStatus.ReadFailed, $"'{path}' does not have any {string.Join(", ", sources)} tags to copy");
                }

                var read = new List<GenericMetadata>();
                foreach (var id in present)
                {
                    var tags = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
                    if (!tags.Success)
                    {
                        // CLI-10: an unreadable source is a ReadFailed, never "success, nothing written".
                        return FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot read '{id}' tags of '{path}': {tags.Error}");
                    }

                    if (HasContent(tags.Metadata))
                    {
                        read.Add(tags.Metadata);
                    }
                }

                if (read.Count == 0)
                {
                    return Skip(path, $"The source tags of '{path}' are empty; nothing to copy", "empty-source");
                }

                var merge = context.Settings.MetadataOptions;
                composed = MetadataMerger.Compose(new MetadataMergeInput
                {
                    TagsInReadOrder = read,
                    TagMergeMode = merge.TagMerge,
                    TagMergeLists = merge.TagMergeLists,
                });
                composed.ApplyDefaultPageList(archive.GetPageNames());
                sourceNames = string.Join(", ", present);
            }

            // The CBL transform applies to the ComicBookLover destination only (spec 07 §6.8).
            var plain = options.ApplyCblTransform ? destinations.Where(d => ComicBookInfoFormat.NormalizeId(d) != CblFormatId).ToList() : destinations;
            var cbl = options.ApplyCblTransform ? destinations.Where(d => ComicBookInfoFormat.NormalizeId(d) == CblFormatId).ToList() : [];
            var groups = new List<(List<string> Formats, GenericMetadata Data)> { (plain, composed) };
            if (cbl.Count > 0)
            {
                groups.Add((cbl, CblTransformer.Apply(composed, context.Settings.MetadataOptions.ToCblOptions())));
            }

            FileResult? last = null;
            var warnings = new List<string>();
            foreach (var destination in destinations)
            {
                // Copy hint: values the destination format cannot store are lost in the copy (plan 09 9.3).
                if (Formats?.Find(destination) is { } target && FormatCompatibility.FieldsNotStoredBy(target, composed) is { Count: > 0 } lost)
                {
                    warnings.Add($"{target.ShortName} cannot store: {string.Join(", ", lost)}");
                }
            }

            var current = path;
            foreach (var (formats, data) in groups)
            {
                if (formats.Count == 0)
                {
                    continue;
                }

                var written = await WriteCoreAsync(current, data, formats, context, null, ChangeAction.CopyTags, cancellationToken).ConfigureAwait(false);
                warnings.AddRange(written.Warnings);
                last = written;
                if (written.Status != OperationStatus.Success)
                {
                    return written with { Path = path, Warnings = warnings };
                }

                current = written.NewPath ?? current;
            }

            return last is null
                ? Skip(path, $"Nothing to copy for '{path}'", "same-format")
                : last with { Path = path, Message = $"Copied {sourceNames} tags to {string.Join(", ", destinations)}", Warnings = warnings };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Shared write path of save and copy: format check, writability, confirmed conversion of RAR (plan 01), one verified
    /// atomic rewrite (all formats together, CLI-11/KI-REQ-02). Works on a copy of <paramref name="metadata"/>.
    /// </summary>
    private async Task<FileResult> WriteCoreAsync(string path, GenericMetadata metadata, IReadOnlyList<string> formats, TaggingContext context, FileVersion? expectedVersion, ChangeAction action, CancellationToken cancellationToken)
    {
        var ids = formats.Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return Skip(path, "No write formats selected", "no-format");
        }

        var blocked = Policy.GetWriteBlockReason(path);
        if (blocked is not null)
        {
            return Skip(path, $"Cannot write tags to '{path}': {blocked}", "read-only");
        }

        var copy = metadata.Clone();
        var archiveSettings = context.Settings.Archives;
        var writeOptions = new WriteTagsOptions
        {
            ApplyArchiveInfo = true,
            HashAlgorithm = archiveSettings.EnableEmbeddingHashes ? archiveSettings.PreferredHash : "",
            PreserveLastWriteTime = archiveSettings.PreserveLastWriteTime,
            ExpectedVersion = expectedVersion,
            DryRun = context.DryRun,
            OverwriteForeignComment = context.OverwriteForeignComment,
        };

        ArchiveCapabilities caps;
        using (var archive = Archives.Open(path))
        {
            caps = archive.GetCapabilities();
        }

        if (!(caps.CanRead && caps.NeedsConversionToWrite))
        {
            if (context.DryRun)
            {
                using var dry = Archives.Open(path);
                return await dry.WriteTagsAsync(copy, ids, writeOptions, cancellationToken).ConfigureAwait(false);
            }

            // The change log entry (original tags byte-exact, fields before) is created before the verified rewrite.
            return await ChangeLog.RecordTagWriteAsync(Archives, path, action, ids, async () =>
            {
                using var target = Archives.Open(path);
                return await target.WriteTagsAsync(copy, ids, writeOptions, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }

        if (!context.AllowConversion)
        {
            return FileResult.Fail(path, OperationStatus.Unsupported, $"Cannot write tags to '{path}': {caps.ReadOnlyReason ?? "format is read-only"}; convert the file first") with { Detail = "needs-conversion" };
        }

        if (context.DryRun)
        {
            return Skip(path, $"Dry run: '{path}' would be converted and tagged", "dry-run");
        }

        if (expectedVersion is not null && !Equals(FileVersion.Of(path), expectedVersion))
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"'{path}' was modified since it was loaded; nothing was written") with { Detail = "modified-externally" };
        }

        // Confirmed conversion: the converter verifies the new file, publishes Created/Moved and deletes the original only if asked.
        var conversion = await Converter.ConvertAsync(path, new ArchiveConversionOptions
        {
            TargetFormat = context.EffectiveConversionTarget,
            Conflict = ConflictPolicy.CreateUnique,
            DeleteOriginal = context.EffectiveDeleteOriginalAfterConversion,
        }, cancellationToken).ConfigureAwait(false);
        if (conversion.Status != OperationStatus.Success)
        {
            return conversion with { Path = path };
        }

        if (string.IsNullOrEmpty(conversion.NewPath))
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Conversion of '{path}' returned no target file");
        }

        var newPath = conversion.NewPath;
        var written = await ChangeLog.RecordTagWriteAsync(Archives, newPath, action, ids, async () =>
        {
            using var converted = Archives.Open(newPath);
            return await converted.WriteTagsAsync(copy, ids, writeOptions with { ExpectedVersion = null }, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return written.Status == OperationStatus.Success
            ? written with { Path = path, NewPath = newPath, Detail = "converted" }
            : written with { Path = path, NewPath = newPath, Message = $"{written.Message} ('{path}' was converted to '{newPath}' before the write failed)" };
    }

    private GenericMetadata? ParseFilename(string path, TaggingContext context, ReadMetadataOptions options, List<string> warnings)
    {
        try
        {
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var parsed = FilenameParser.ExtractMetadata(name, context.Settings.FilenameParsing.ToOptions(options.SplitWords));
            return parsed.IsEmpty ? null : parsed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"Cannot parse the file name of '{path}': {ex.Message}");
            _logger.LogWarning(ex, "Filename parsing failed for {Path}", path);
            return null;
        }
    }

    /// <summary>Per-file error isolation (KI-REQ-03): every failure becomes a result naming the file and the reason (KI-REQ-11).</summary>
    private async Task<FileResult> IsolatedAsync(string path, string verb, Func<Task<FileResult>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FileResult.Fail(path, OperationStatus.Cancelled, $"The operation was cancelled before '{path}' was completed");
        }
        catch (FileAccessDeniedException ex)
        {
            return FileResult.Fail(path, OperationStatus.Skipped, ex.Message) with { Detail = "read-only" };
        }
        catch (ComicBaeqqerException ex)
        {
            return FileResult.Fail(path, ex.Status, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot {Verb} {Path}", verb, path);
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot {verb} '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// True if a parsed tag entry carries data. The archive layer fills the default page list into every read result, which must not
    /// make an empty ComicInfo count as content (B-09), so pages are ignored here.
    /// </summary>
    private static bool HasContent(GenericMetadata metadata)
    {
        var probe = metadata.Clone();
        probe.Pages.Clear();
        probe.PageCount = null;
        return !probe.IsEmpty;
    }

    private static LocalMetadataResult ReadFailed(string path, string message) => new()
    {
        Path = path,
        Metadata = new GenericMetadata(),
        Status = OperationStatus.ReadFailed,
        Message = message,
    };

    private static FileResult Skip(string path, string message, string detail) =>
        FileResult.Fail(path, OperationStatus.Skipped, message) with { Detail = detail };
}
