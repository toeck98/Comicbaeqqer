using ComicBaeqqer.Core.Diagnostics;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using SkiaSharp;

namespace ComicBaeqqer.Tagging.ImageCleanup;

/// <summary>
/// Intelligent image cleanup (plan 07 section 7.10): finds images that do not belong to a comic (frequency across archives and position,
/// unusual shape/size, tiny files, page type "Advertisement", typical file names), queues them for review and removes blacklisted
/// pages automatically with all safeguards (never the front cover, a minimum page count, a consistent page list, trash with
/// restore, writable formats only, CBR only after the conversion question, dry run). Jobs are cancellable and isolate errors per file.
/// </summary>
public interface IImageCleanupService
{
    /// <summary>Archives below a folder (recursive, comic extensions only, sorted), checked against the file access policy.</summary>
    IReadOnlyList<string> EnumerateArchives(string folderPath, bool recursive);

    /// <summary>The fingerprints of all pages of an archive (from the store when the archive version is unchanged, otherwise computed and stored).</summary>
    Task<IReadOnlyList<PageFingerprint>> GetFingerprintsAsync(string path, CancellationToken cancellationToken);

    /// <summary>Finds new candidates in the given archives and puts them into the review queue (already rated images are skipped).</summary>
    Task<DetectionResult> DetectCandidatesAsync(IReadOnlyList<string> paths, DetectionOptions options, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Removes blacklisted pages from the given archives (or plans it with <see cref="CleanupOptions.DryRun"/>); one change log job.</summary>
    Task<CleanupResult> CleanupAsync(IReadOnlyList<string> paths, CleanupOptions options, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Cleans one archive (used by Auto-Tag and the single file view); runs inside the caller's change log scope.</summary>
    Task<CleanupFileResult> CleanupFileAsync(string path, CleanupOptions options, CancellationToken cancellationToken);

    /// <summary>Creates a PNG thumbnail (longest side 160 px) of encoded image bytes; null if the image cannot be decoded.</summary>
    byte[]? CreateThumbnail(ReadOnlySpan<byte> image);
}

/// <summary>Default <see cref="IImageCleanupService"/>.</summary>
public sealed partial class ImageCleanupService(
    IComicArchiveFactory archives,
    IImageHasher hasher,
    IPageFingerprintStore fingerprints,
    IImageListStore lists,
    IPageOperationService pageOperations,
    IArchiveConverter converter,
    IFileAccessPolicy policy) : IImageCleanupService
{
    private const int ThumbnailSize = 160;
    private const int MaxExamples = 8;

    private static readonly string[] ComicExtensions = [".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar"];

    [GeneratedRegex(@"^(zzz|zz[_\-])|(^|[^a-z])(credits?|scan(s|ner|ners)?|ads?|advert\w*|ripped|promo)([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuspiciousName();

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateArchives(string folderPath, bool recursive)
    {
        ArgumentException.ThrowIfNullOrEmpty(folderPath);
        var folder = policy.EnsureAllowed(folderPath, FileAccessKind.List);
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var files = Directory.EnumerateFiles(folder, "*", options)
            .Where(f => ComicExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return files;
    }

    /// <inheritdoc />
    public byte[]? CreateThumbnail(ReadOnlySpan<byte> image)
    {
        try
        {
            using var bitmap = SKBitmap.Decode(image);
            if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return null;
            }

            var scale = Math.Min(1.0, (double)ThumbnailSize / Math.Max(bitmap.Width, bitmap.Height));
            var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
            using var resized = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var encoded = (resized ?? bitmap).Encode(SKEncodedImageFormat.Png, 90);
            return encoded?.ToArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PageFingerprint>> GetFingerprintsAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var archive = archives.Open(path);
        return await FingerprintsAsync(archive, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<DetectionResult> DetectCandidatesAsync(IReadOnlyList<string> paths, DetectionOptions options, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "imagecleanup detect",
            scope =>
            {
                scope.Tag("files.requested", paths?.Count ?? 0);
                return DetectCandidatesCoreAsync(paths!, options, progress, cancellationToken);
            },
            (scope, result) =>
            {
                scope.Tag("files.scanned", result.FilesScanned);
                scope.Tag("files.failed", result.FilesFailed.Count);
                scope.Tag("candidates.added", result.CandidatesAdded);
                scope.Tag("candidates.skipped_as_rated", result.SkippedAsRated);
                scope.Complete(result.Cancelled ? OperationScope.Cancelled : result.FilesScanned == 0 && result.FilesFailed.Count > 0 ? OperationScope.Failed : OperationScope.Ok, "files-failed");
            });

    /// <inheritdoc />
    public Task<CleanupResult> CleanupAsync(IReadOnlyList<string> paths, CleanupOptions options, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "imagecleanup run",
            scope =>
            {
                scope.Tag("files.requested", paths?.Count ?? 0);
                scope.Tag("cleanup.dry_run", options?.DryRun ?? false);
                return CleanupRunAsync(paths!, options!, progress, cancellationToken);
            },
            (scope, result) =>
            {
                var failed = result.Files.Count(f => f.FileResult is { Status: var s } && s.IsFailure());
                scope.Tag("job.id", result.JobId.ToString());
                scope.Tag("files.processed", result.Files.Count);
                scope.Tag("files.failed", failed);
                scope.Tag("pages.removed", result.PageCount);
                scope.Complete(result.Cancelled ? OperationScope.Cancelled : result.Files.Count > 0 && failed == result.Files.Count ? OperationScope.Failed : OperationScope.Ok, "files-failed");
            });

    private async Task<DetectionResult> DetectCandidatesCoreAsync(IReadOnlyList<string> paths, DetectionOptions options, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var distinct = paths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();
        var analyses = new ConcurrentDictionary<string, FileAnalysis>(StringComparer.OrdinalIgnoreCase);
        var failures = new ConcurrentBag<FileResult>();
        var done = 0;
        var cancelled = false;
        try
        {
            await Parallel.ForEachAsync(
                distinct,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(options.MaxParallelism, 1, 16), CancellationToken = cancellationToken },
                async (path, token) =>
                {
                    try
                    {
                        analyses[path] = await AnalyzeAsync(path, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot fingerprint '{path}': {ex.Message}"));
                    }

                    progress?.Report(new CleanupProgress(Interlocked.Increment(ref done), distinct.Count, path));
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        if (cancelled)
        {
            return new DetectionResult(analyses.Count, [.. failures], 0, 0, true);
        }

        var ordered = distinct.Where(analyses.ContainsKey).Select(p => analyses[p]).ToList();
        var (added, skipped) = await BuildCandidatesAsync(ordered, options, cancellationToken).ConfigureAwait(false);
        return new DetectionResult(ordered.Count, [.. failures], added, skipped, false);
    }

    private async Task<CleanupResult> CleanupRunAsync(IReadOnlyList<string> paths, CleanupOptions options, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var jobId = ChangeLogContext.Current?.JobId ?? Guid.NewGuid(); // inside a job of the job list the change log entries carry that job id (whole-job undo)
        var results = new List<CleanupFileResult>();
        IReadOnlyList<ImageListEntry> black;
        IReadOnlyList<ImageListEntry> white;
        try
        {
            black = await lists.ListAsync(ImageListKind.Blacklist, cancellationToken).ConfigureAwait(false);
            white = await lists.ListAsync(ImageListKind.Whitelist, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new CleanupResult(jobId, [.. paths.Select(p => new CleanupFileResult(p, CleanupOutcome.Cancelled, [], $"Cancelled before '{p}' was processed."))], true);
        }

        var cancelled = false;
        using var scope = ChangeLogContext.Push(new ChangeLogScope { JobId = jobId });
        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results.Add(new CleanupFileResult(path, CleanupOutcome.Cancelled, [], $"Cancelled before '{path}' was processed."));
                continue;
            }

            progress?.Report(new CleanupProgress(i, paths.Count, path));
            try
            {
                var fileResult = await CleanupCoreAsync(path, options, black, white, cancellationToken).ConfigureAwait(false);
                results.Add(fileResult);
                progress?.Report(new CleanupProgress(i + 1, paths.Count, path, fileResult));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                results.Add(new CleanupFileResult(path, CleanupOutcome.Cancelled, [], $"Cancelled while processing '{path}'."));
            }
        }

        progress?.Report(new CleanupProgress(paths.Count, paths.Count, ""));
        return new CleanupResult(jobId, results, cancelled);
    }

    /// <inheritdoc />
    public async Task<CleanupFileResult> CleanupFileAsync(string path, CleanupOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        var black = await lists.ListAsync(ImageListKind.Blacklist, cancellationToken).ConfigureAwait(false);
        var white = await lists.ListAsync(ImageListKind.Whitelist, cancellationToken).ConfigureAwait(false);
        return await CleanupCoreAsync(path, options, black, white, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CleanupFileResult> CleanupCoreAsync(string path, CleanupOptions options, IReadOnlyList<ImageListEntry> black, IReadOnlyList<ImageListEntry> white, CancellationToken cancellationToken)
    {
        try
        {
            IComicArchive archive;
            try
            {
                archive = archives.Open(path);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new CleanupFileResult(path, CleanupOutcome.Failed, [], $"Cannot open '{path}': {ex.Message}");
            }

            using (archive)
            {
                var caps = archive.GetCapabilities();
                if (!caps.CanRead)
                {
                    return new CleanupFileResult(path, CleanupOutcome.Failed, [], $"Cannot read '{path}': {caps.UnsupportedReason}");
                }

                if (black.Count == 0)
                {
                    return new CleanupFileResult(path, CleanupOutcome.NoMatch, [], $"'{path}': the blacklist is empty.");
                }

                var prints = await FingerprintsAsync(archive, cancellationToken).ConfigureAwait(false);
                var matches = new List<CleanupMatch>();
                foreach (var print in prints)
                {
                    if (ImageMatcher.FindMatch(white, print.Hashes) is not null)
                    {
                        continue; // explicitly rated "belongs to the comic"
                    }

                    if (ImageMatcher.FindMatch(black, print.Hashes) is { } hit)
                    {
                        matches.Add(new CleanupMatch(print.Index, print.EntryName, hit.Id));
                    }
                }

                if (matches.Count == 0)
                {
                    return new CleanupFileResult(path, CleanupOutcome.NoMatch, [], $"'{path}': no blacklisted page.");
                }

                var coverIndex = await CoverIndexAsync(archive, cancellationToken).ConfigureAwait(false);
                if (matches.Any(m => m.Index == coverIndex))
                {
                    return new CleanupFileResult(path, CleanupOutcome.CoverProtected, matches, $"'{path}': the front cover (page {coverIndex + 1}) matches the blacklist, nothing was removed; please check the file.");
                }

                var remaining = archive.PageCount - matches.Count;
                if (remaining < Math.Max(1, options.MinimumPages))
                {
                    return new CleanupFileResult(path, CleanupOutcome.TooFewPages, matches, $"'{path}': removing {matches.Count} page(s) would leave {remaining} (minimum {options.MinimumPages}), nothing was removed; please check the file.");
                }

                if (caps.NeedsConversionToWrite)
                {
                    return await HandleConversionAsync(path, options, matches, black, white, cancellationToken).ConfigureAwait(false);
                }

                if (!caps.CanWriteTags)
                {
                    return new CleanupFileResult(path, CleanupOutcome.ReadOnly, matches, $"'{path}' is read-only ({caps.ReadOnlyReason}), nothing was removed.");
                }

                if (!options.AutoRemove)
                {
                    return new CleanupFileResult(path, CleanupOutcome.Marked, matches, $"'{path}': {matches.Count} blacklisted page(s) marked for approval.");
                }

                if (options.DryRun)
                {
                    return new CleanupFileResult(path, CleanupOutcome.WouldRemove, matches, $"'{path}': would remove {matches.Count} page(s).");
                }

                if (archive.Version is { } opened && FileVersion.Of(path) is { } now && opened != now)
                {
                    return new CleanupFileResult(path, CleanupOutcome.Failed, matches, $"'{path}' changed while the job was running, nothing was removed.");
                }

                // The archive handle must not be held open while the page operation rewrites the file.
                return await RemoveAsync(path, matches, coverIndex, cancellationToken, archive).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CleanupFileResult(path, CleanupOutcome.Failed, [], $"Cannot clean '{path}': {ex.Message}");
        }
    }

    private async Task<CleanupFileResult> RemoveAsync(string path, List<CleanupMatch> matches, int coverIndex, CancellationToken cancellationToken, IComicArchive held)
    {
        held.Dispose();
        var result = await pageOperations.RemovePagesAsync(path, [.. matches.Select(m => m.Index)], cancellationToken).ConfigureAwait(false);
        if (result.Status == OperationStatus.Success)
        {
            await fingerprints.RemoveAsync(path, CancellationToken.None).ConfigureAwait(false);
            return new CleanupFileResult(path, CleanupOutcome.Removed, matches, $"'{path}': removed {matches.Count} page(s) (kept in the trash).", result);
        }

        var outcome = result.Detail switch
        {
            "rejected" => matches.Any(m => m.Index == coverIndex) ? CleanupOutcome.CoverProtected : CleanupOutcome.TooFewPages,
            "read-only" => CleanupOutcome.ReadOnly,
            "needs-conversion" => CleanupOutcome.NeedsConversion,
            _ => CleanupOutcome.Failed,
        };
        return new CleanupFileResult(path, outcome, matches, result.Message ?? $"'{path}': the page operation failed ({result.Status}).", result);
    }

    private async Task<CleanupFileResult> HandleConversionAsync(string path, CleanupOptions options, List<CleanupMatch> matches, IReadOnlyList<ImageListEntry> black, IReadOnlyList<ImageListEntry> white, CancellationToken cancellationToken)
    {
        if (!options.AllowConversion)
        {
            return new CleanupFileResult(path, CleanupOutcome.NeedsConversion, matches, $"'{path}' must be converted to CBZ before pages can be removed; the conversion was not confirmed, nothing was changed.");
        }

        if (options.DryRun || !options.AutoRemove)
        {
            return new CleanupFileResult(path, options.DryRun ? CleanupOutcome.WouldRemove : CleanupOutcome.Marked, matches, $"'{path}': would be converted to CBZ and {matches.Count} page(s) removed.");
        }

        var converted = await converter.ConvertAsync(path, new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cbz, Conflict = ConflictPolicy.CreateUnique, DeleteOriginal = false }, cancellationToken).ConfigureAwait(false);
        if (converted.Status != OperationStatus.Success || string.IsNullOrEmpty(converted.NewPath))
        {
            return new CleanupFileResult(path, CleanupOutcome.Failed, matches, converted.Message ?? $"Cannot convert '{path}' to CBZ.", converted);
        }

        var inner = await CleanupCoreAsync(converted.NewPath, options with { AllowConversion = false }, black, white, cancellationToken).ConfigureAwait(false);
        return inner with { Message = $"'{path}' was converted to '{converted.NewPath}'. {inner.Message}" };
    }

    private static async Task<int> CoverIndexAsync(IComicArchive archive, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var id in archive.GetPresentFormats())
            {
                var tags = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
                if (tags.Metadata.Pages.FirstOrDefault(p => string.Equals(p.Type, PageType.FrontCover, StringComparison.OrdinalIgnoreCase)) is { } cover)
                {
                    return cover.ArchiveIndex;
                }
            }
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException)
        {
            // unreadable tags: fall back to the first page
        }

        return 0;
    }

    private async Task<IReadOnlyList<PageFingerprint>> FingerprintsAsync(IComicArchive archive, CancellationToken cancellationToken)
    {
        var version = archive.Version ?? FileVersion.Of(archive.Path);
        if (version is not null && await fingerprints.GetAsync(archive.Path, version, cancellationToken).ConfigureAwait(false) is { } cached && cached.Count > 0)
        {
            return cached;
        }

        var names = archive.GetPageNames();
        var result = new List<PageFingerprint>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await archive.ReadPageAsync(i, cancellationToken).ConfigureAwait(false);
            if (!page.Success)
            {
                continue; // an unreadable page can never match a list entry
            }

            result.Add(Fingerprint(i, names[i], page.Data!));
        }

        if (version is not null && result.Count > 0)
        {
            await fingerprints.SaveAsync(archive.Path, version, result, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private PageFingerprint Fingerprint(int index, string entryName, byte[] data)
    {
        var byteHash = Convert.ToHexStringLower(SHA256.HashData(data));
        var decoded = hasher.Decode(data);
        if (decoded is null)
        {
            return new PageFingerprint(index, entryName, data.Length, 0, 0, new ImageHashSet(byteHash, null, null, null));
        }

        var hashes = new ImageHashSet(
            byteHash,
            hasher.ComputeHash(decoded, HashKind.AHash),
            hasher.ComputeHash(decoded, HashKind.DHash),
            hasher.ComputeHash(decoded, HashKind.PHash));
        return new PageFingerprint(index, entryName, data.Length, decoded.Width, decoded.Height, hashes);
    }

    private async Task<FileAnalysis> AnalyzeAsync(string path, CancellationToken cancellationToken)
    {
        using var archive = archives.Open(path);
        var caps = archive.GetCapabilities();
        if (!caps.CanRead)
        {
            throw new IOException(caps.UnsupportedReason ?? "unreadable archive");
        }

        var prints = await FingerprintsAsync(archive, cancellationToken).ConfigureAwait(false);
        var advertisements = new HashSet<int>();
        try
        {
            foreach (var id in archive.GetPresentFormats())
            {
                var tags = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
                foreach (var page in tags.Metadata.Pages.Where(p => IsAdvertisement(p.Type)))
                {
                    advertisements.Add(page.ArchiveIndex);
                }
            }
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException)
        {
            // tags are optional evidence
        }

        return new FileAnalysis(path, archive.PageCount, prints, advertisements);
    }

    private static bool IsAdvertisement(string? type) =>
        string.Equals(type, PageType.Advertisement, StringComparison.OrdinalIgnoreCase)
        || string.Equals(type, PageType.AdvertisementSchemaSpelling, StringComparison.OrdinalIgnoreCase);

    private async Task<(int Added, int Skipped)> BuildCandidatesAsync(IReadOnlyList<FileAnalysis> files, DetectionOptions options, CancellationToken cancellationToken)
    {
        var black = await lists.ListAsync(ImageListKind.Blacklist, cancellationToken).ConfigureAwait(false);
        var white = await lists.ListAsync(ImageListKind.Whitelist, cancellationToken).ConfigureAwait(false);
        var pages = new List<(FileAnalysis File, PageFingerprint Print)>();
        foreach (var file in files)
        {
            pages.AddRange(file.Prints.Select(p => (file, p)));
        }

        var distance = Math.Clamp(options.ClusterDistance, 0, ImageMatcher.MaxGroupingDistance);
        var groups = ImageMatcher.Group([.. pages.Select(p => p.Print.Hashes)], distance);
        var added = 0;
        var skipped = 0;
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var members = group.Select(i => pages[i]).ToList();
            var representative = members[0];
            if (members.Any(m => ImageMatcher.FindMatch(black, m.Print.Hashes) is not null || ImageMatcher.FindMatch(white, m.Print.Hashes) is not null))
            {
                skipped++;
                continue;
            }

            var archivesWith = members.Select(m => m.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var reasons = CandidateReason.None;
            if (archivesWith >= Math.Max(1, options.MinArchives))
            {
                reasons |= CandidateReason.Frequency;
            }

            if (options.IncludeAnomalies)
            {
                foreach (var member in members)
                {
                    reasons |= AnomalyReasons(member.File, member.Print, options);
                }
            }

            if (reasons == CandidateReason.None)
            {
                continue;
            }

            var perFile = members
                .GroupBy(m => m.File.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(m => m.Print.Index).First())
                .OrderBy(m => m.File.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var positions = perFile
                .GroupBy(m => ImageMatcher.PositionLabel(m.Print.Index, m.File.PageCount), StringComparer.Ordinal)
                .Select(g => new ImagePosition(g.Key, g.Count()))
                .OrderBy(p => p.Label, StringComparer.Ordinal)
                .ToList();
            var examples = perFile.Take(MaxExamples).ToList();
            byte[]? thumbnail = null;
            try
            {
                using var source = archives.Open(representative.File.Path);
                var page = await source.ReadPageAsync(representative.Print.Index, cancellationToken).ConfigureAwait(false);
                thumbnail = page.Success ? CreateThumbnail(page.Data!) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                thumbnail = null; // the candidate is still useful without a thumbnail
            }

            await lists.UpsertCandidateAsync(
                new NewReviewCandidate(representative.Print.Hashes, thumbnail, archivesWith, positions, [.. examples.Select(e => e.File.Path)], [.. examples.Select(e => e.Print.Index)], reasons),
                distance,
                cancellationToken).ConfigureAwait(false);
            added++;
        }

        return (added, skipped);
    }

    private static CandidateReason AnomalyReasons(FileAnalysis file, PageFingerprint print, DetectionOptions options)
    {
        var reasons = CandidateReason.None;
        if (print.SizeBytes <= options.TinyFileBytes)
        {
            reasons |= CandidateReason.TinyFile;
        }

        if (file.Advertisements.Contains(print.Index))
        {
            reasons |= CandidateReason.AdvertisementType;
        }

        var name = print.EntryName.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        if (SuspiciousName().IsMatch(Path.GetFileNameWithoutExtension(name)))
        {
            reasons |= CandidateReason.FileName;
        }

        var atEnds = print.Index == 0 || file.PageCount - 1 - print.Index <= 1;
        if (atEnds && file.PageCount >= 4 && print.AspectRatio > 0 && file.MedianAspect > 0)
        {
            var deviation = Math.Abs(print.AspectRatio - file.MedianAspect) / file.MedianAspect;
            if (deviation > options.AspectTolerance)
            {
                reasons |= CandidateReason.AspectAnomaly;
            }
        }

        return reasons;
    }

    private sealed class FileAnalysis(string path, int pageCount, IReadOnlyList<PageFingerprint> prints, HashSet<int> advertisements)
    {
        public string Path { get; } = path;

        public int PageCount { get; } = pageCount;

        public IReadOnlyList<PageFingerprint> Prints { get; } = prints;

        public HashSet<int> Advertisements { get; } = advertisements;

        public double MedianAspect { get; } = Median(prints.Select(p => p.AspectRatio).Where(a => a > 0).Order().ToList());

        private static double Median(List<double> sorted) =>
            sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[(sorted.Count / 2) - 1] + sorted[sorted.Count / 2]) / 2;
    }
}
