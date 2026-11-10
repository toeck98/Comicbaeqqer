using ComicBaeqqer.Core.Diagnostics;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Tagging.Duplicates;

/// <summary>
/// Duplicate finder (docs/plans/07 section 7.11): finds groups of duplicate comics on four levels, recommends the file to keep and
/// executes the follow-up actions (move to the trash, take over tags, "not a duplicate", project, CSV). Every removal is a job logged in
/// the change log; files are only ever moved to the trash, never deleted for good.
/// </summary>
public interface IDuplicateFinder
{
    /// <summary>Comic archives in <paramref name="folders"/> (scope "folder"/"all shares"); the UI passes project items or a selection directly as paths.</summary>
    IReadOnlyList<string> EnumerateFiles(IEnumerable<string> folders, bool recursive = true);

    /// <summary>Searches the given files. Cancellation returns the groups found so far (<see cref="DuplicateSearchResult.Cancelled"/>).</summary>
    Task<DuplicateSearchResult> FindAsync(IReadOnlyList<string> paths, DuplicateOptions options, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Confirmation list for "keep one and move the others to the trash" (writable roots only, counts against the trash limit).</summary>
    Task<DuplicateRemovalPlan> PlanRemovalAsync(string keepPath, IReadOnlyList<string> removePaths, CancellationToken cancellationToken);

    /// <summary>Fields that are empty in the kept file but filled in removed files, with the possible sources (preview, per field).</summary>
    Task<TagTakeOverPreview> PreviewTagTakeOverAsync(string keepPath, IReadOnlyList<string> removePaths, CancellationToken cancellationToken);

    /// <summary>Executes the removal of one or more groups as one job: optional tag take-over, then the trash move per file.</summary>
    Task<DuplicateRemovalResult> RemoveAsync(IReadOnlyList<DuplicateRemovalRequest> requests, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Marks all pairs of the given files "not a duplicate" (change log job); returns the job id and per file results.</summary>
    Task<DuplicateRemovalResult> MarkNotDuplicateAsync(IReadOnlyList<string> paths, string user, CancellationToken cancellationToken);

    /// <summary>Creates a project with the members of the groups (group by group).</summary>
    Task<Projects.Project> CreateProjectAsync(IReadOnlyList<DuplicateGroup> groups, string name, string? owner, CancellationToken cancellationToken);

    /// <summary>Writes the groups as CSV (UTF-8 with BOM, ';' separated, spreadsheet formulas neutralised).</summary>
    Task ExportCsvAsync(IReadOnlyList<DuplicateGroup> groups, Stream target, CancellationToken cancellationToken);
}

public sealed partial class DuplicateFinder(
    IMetadataIndex index,
    IImageCleanupService fingerprints,
    IComicArchiveFactory archives,
    IFileAccessPolicy policy,
    IDuplicateIgnoreStore ignores,
    Projects.IProjectStore projects,
    Services.ITaggingService tagging,
    Settings.ISettingsStore settings,
    IFileEventBus events,
    History.IChangeLog? changeLog = null) : IDuplicateFinder
{
    private static readonly string[] ComicExtensions = [".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar"];

    private sealed record Candidate(int Id, string Path, FileLocation Location, FileVersion Version, IndexEntry? Entry)
    {
        public string Key { get; } = DuplicateIgnoreKeys.FileKey(Location);
    }

    public IReadOnlyList<string> EnumerateFiles(IEnumerable<string> folders, bool recursive = true)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var result = new List<string>();
        foreach (var folder in folders)
        {
            var allowed = policy.Check(folder, FileAccessKind.List);
            if (!allowed.Allowed || allowed.FullPath is null || !Directory.Exists(allowed.FullPath))
            {
                continue;
            }

            result.AddRange(Directory.EnumerateFiles(allowed.FullPath, "*", options).Where(f => ComicExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)));
        }

        return [.. result.Distinct(PathComparer).Order(PathComparer)];
    }

    public Task<DuplicateSearchResult> FindAsync(IReadOnlyList<string> paths, DuplicateOptions options, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken)
        => OperationScope.TraceAsync(
            "duplicates find",
            scope =>
            {
                scope.Tag("files.requested", paths?.Count ?? 0);
                scope.Tag("duplicates.levels", options?.Levels.ToString());
                return FindCoreAsync(paths!, options!, progress, cancellationToken);
            },
            (scope, result) =>
            {
                scope.Tag("files.examined", result.FilesExamined);
                scope.Tag("files.failed", result.Failures.Count);
                scope.Tag("duplicates.groups", result.Groups.Count);
                scope.Complete(result.Cancelled ? OperationScope.Cancelled : result.FilesExamined == 0 && result.Failures.Count > 0 ? OperationScope.Failed : OperationScope.Ok, "files-failed");
            });

    private async Task<DuplicateSearchResult> FindCoreAsync(IReadOnlyList<string> paths, DuplicateOptions options, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        var failures = new ConcurrentBag<FileResult>();
        var prints = new ConcurrentDictionary<int, IReadOnlyList<PageFingerprint>?>();
        var candidates = new List<Candidate>();
        DuplicateGrouper? grouper = null;
        var parallelism = Math.Clamp(options.MaxParallelism, 1, 16);
        try
        {
            progress?.Report(new DuplicateProgress("Collecting", 0, paths.Count));
            candidates = await CollectAsync(paths, parallelism, failures, progress, cancellationToken).ConfigureAwait(false);
            grouper = new DuplicateGrouper(candidates.Count);
            var ignored = options.IncludeIgnored ? new HashSet<string>() : (HashSet<string>)[.. await ignores.GetPairKeysAsync(cancellationToken).ConfigureAwait(false)];

            void Link(int a, int b, DuplicateLevel level, double confidence)
            {
                var ka = candidates[a].Key;
                var kb = candidates[b].Key;
                var pair = string.CompareOrdinal(ka, kb) <= 0 ? ka + "\u001f" + kb : kb + "\u001f" + ka;
                if (!ignored.Contains(pair))
                {
                    grouper.Link(a, b, level, confidence);
                }
            }

            void Snapshot(string phase, int done, int total) =>
                progress?.Report(new DuplicateProgress(phase, done, total, BuildGroups(candidates, grouper, options, null)));

            if (options.Levels.HasFlag(DuplicateLevel.IdenticalFile))
            {
                await FindIdenticalAsync(candidates, parallelism, failures, progress, Link, cancellationToken).ConfigureAwait(false);
                Snapshot("IdenticalFile", 1, 1);
            }

            if (options.Levels.HasFlag(DuplicateLevel.SameIssue))
            {
                FindSameIssue(candidates, Link);
                Snapshot("SameIssue", 1, 1);
            }

            if (options.Levels.HasFlag(DuplicateLevel.SamePages))
            {
                await FindSamePagesAsync(candidates, prints, parallelism, failures, progress, Link, cancellationToken).ConfigureAwait(false);
                Snapshot("SamePages", 1, 1);
            }

            if (options.Levels.HasFlag(DuplicateLevel.SameCover))
            {
                await FindSameCoverAsync(candidates, prints, options.CoverDistance, parallelism, failures, progress, Link, cancellationToken).ConfigureAwait(false);
                Snapshot("SameCover", 1, 1);
            }
        }
        catch (OperationCanceledException)
        {
            var partial = grouper is null ? [] : BuildGroups(candidates, grouper, options, null);
            return new DuplicateSearchResult(partial, [.. failures], candidates.Count, true);
        }

        // The final groups get the cover resolution (cheap: one page header per member, fingerprints are reused).
        IReadOnlyList<DuplicateGroup> groups;
        try
        {
            progress?.Report(new DuplicateProgress("Describing", 0, 1));
            var sizes = await ReadResolutionsAsync(candidates, grouper!, prints, parallelism, cancellationToken).ConfigureAwait(false);
            groups = BuildGroups(candidates, grouper!, options, sizes);
        }
        catch (OperationCanceledException)
        {
            return new DuplicateSearchResult(BuildGroups(candidates, grouper!, options, null), [.. failures], candidates.Count, true);
        }

        progress?.Report(new DuplicateProgress("Done", 1, 1, groups));
        return new DuplicateSearchResult(groups, [.. failures], candidates.Count, false);
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private async Task<List<Candidate>> CollectAsync(IReadOnlyList<string> paths, int parallelism, ConcurrentBag<FileResult> failures, IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken)
    {
        var accepted = new List<(string Path, FileLocation Location, FileVersion Version)>();
        foreach (var path in paths.Distinct(PathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var check = policy.Check(path, FileAccessKind.Read);
            if (!check.Allowed || check.FullPath is null)
            {
                failures.Add(FileResult.Fail(path, OperationStatus.ReadFailed, $"'{path}' is not accessible: {check.DenialReason}"));
                continue;
            }

            if (policy.ToLocation(check.FullPath) is not { } location || FileVersion.Of(check.FullPath) is not { } version || !File.Exists(check.FullPath))
            {
                failures.Add(FileResult.Fail(path, OperationStatus.ReadFailed, $"'{path}' does not exist or is not inside a share."));
                continue;
            }

            accepted.Add((check.FullPath, location, version));
        }

        var known = await index.GetAsync([.. accepted.Select(a => (a.Location, a.Version))], cancellationToken).ConfigureAwait(false);
        var entries = new ConcurrentDictionary<FileLocation, IndexEntry>(FileLocation.Comparer);
        foreach (var (location, entry) in known)
        {
            entries[location] = entry;
        }

        var missing = accepted.Where(a => !entries.ContainsKey(a.Location)).ToList();
        var done = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken }, async (item, token) =>
        {
            try
            {
                entries[item.Location] = await index.IndexFileAsync(item.Path, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(FileResult.Fail(item.Path, OperationStatus.ReadFailed, $"Cannot index '{item.Path}': {ex.Message}"));
            }

            progress?.Report(new DuplicateProgress("Indexing", Interlocked.Increment(ref done), missing.Count));
        }).ConfigureAwait(false);

        var result = new List<Candidate>();
        foreach (var (path, location, version) in accepted)
        {
            // Files that could not be indexed still take part in level 1 (byte comparison).
            result.Add(new Candidate(result.Count, path, location, version, entries.GetValueOrDefault(location)));
        }

        return result;
    }

    // ---- level 1: identical files -----------------------------------------------------------------------------------

    private async Task FindIdenticalAsync(List<Candidate> candidates, int parallelism, ConcurrentBag<FileResult> failures, IProgress<DuplicateProgress>? progress, Action<int, int, DuplicateLevel, double> link, CancellationToken cancellationToken)
    {
        var sameSize = candidates.GroupBy(c => c.Version.Length).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        var hashes = new ConcurrentDictionary<int, string>();
        var done = 0;
        await Parallel.ForEachAsync(sameSize, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken }, async (candidate, token) =>
        {
            try
            {
                await using var stream = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                hashes[candidate.Id] = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(FileResult.Fail(candidate.Path, OperationStatus.ReadFailed, $"Cannot hash '{candidate.Path}': {ex.Message}"));
            }

            progress?.Report(new DuplicateProgress("IdenticalFile", Interlocked.Increment(ref done), sameSize.Count));
        }).ConfigureAwait(false);

        foreach (var bucket in sameSize.Where(c => hashes.ContainsKey(c.Id)).GroupBy(c => c.Version.Length + ":" + hashes[c.Id]))
        {
            LinkAll([.. bucket.Select(c => c.Id)], DuplicateLevel.IdenticalFile, 1.0, link, _ => true);
        }
    }

    // ---- level 3: same issue ----------------------------------------------------------------------------------------

    private static void FindSameIssue(List<Candidate> candidates, Action<int, int, DuplicateLevel, double> link)
    {
        var usable = candidates.Where(c => c.Entry is { ReadError: null }).ToList();
        bool Compatible(int a, int b)
        {
            // Two different explicit Comic Vine ids are two different issues (variants, reprints), whatever the series says.
            var ia = candidates[a].Entry!.SourceIssueId;
            var ib = candidates[b].Entry!.SourceIssueId;
            return string.IsNullOrWhiteSpace(ia) || string.IsNullOrWhiteSpace(ib) || string.Equals(ia.Trim(), ib.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        foreach (var bucket in usable.Where(c => !string.IsNullOrWhiteSpace(c.Entry!.SourceIssueId)).GroupBy(c => c.Entry!.SourceIssueId!.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            LinkAll([.. bucket.Select(c => c.Id)], DuplicateLevel.SameIssue, 0.9, link, _ => true);
        }

        foreach (var bucket in usable.Select(c => (Candidate: c, Key: DuplicateRecommender.IssueKey(c.Entry!))).Where(t => t.Key is not null).GroupBy(t => t.Key!, StringComparer.Ordinal))
        {
            LinkAll([.. bucket.Select(t => t.Candidate.Id)], DuplicateLevel.SameIssue, 0.7, link, pair => Compatible(pair.A, pair.B));
        }
    }

    // ---- level 2: same pages in another container ---------------------------------------------------------------------

    private async Task FindSamePagesAsync(List<Candidate> candidates, ConcurrentDictionary<int, IReadOnlyList<PageFingerprint>?> prints, int parallelism, ConcurrentBag<FileResult> failures, IProgress<DuplicateProgress>? progress, Action<int, int, DuplicateLevel, double> link, CancellationToken cancellationToken)
    {
        var sameCount = candidates.Where(c => c.Entry is { ReadError: null, PageCount: > 0 }).GroupBy(c => c.Entry!.PageCount!.Value).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        await EnsureFingerprintsAsync(sameCount, prints, parallelism, failures, progress, "SamePages", cancellationToken).ConfigureAwait(false);
        foreach (var bucket in sameCount.Where(c => prints.GetValueOrDefault(c.Id) is { Count: > 0 }).GroupBy(c => string.Join('|', prints[c.Id]!.Select(p => p.Hashes.ByteHash)), StringComparer.OrdinalIgnoreCase))
        {
            LinkAll([.. bucket.Select(c => c.Id)], DuplicateLevel.SamePages, 0.99, link, _ => true);
        }
    }

    // ---- level 4: same cover ----------------------------------------------------------------------------------------

    private async Task FindSameCoverAsync(List<Candidate> candidates, ConcurrentDictionary<int, IReadOnlyList<PageFingerprint>?> prints, int threshold, int parallelism, ConcurrentBag<FileResult> failures, IProgress<DuplicateProgress>? progress, Action<int, int, DuplicateLevel, double> link, CancellationToken cancellationToken)
    {
        threshold = Math.Clamp(threshold, 0, 16);
        var usable = candidates.Where(c => c.Entry is { ReadError: null }).ToList();
        await EnsureFingerprintsAsync(usable, prints, parallelism, failures, progress, "SameCover", cancellationToken).ConfigureAwait(false);
        var tree = new BkTree<int>();
        var hashes = new Dictionary<int, ImageHashSet>();
        foreach (var candidate in usable)
        {
            if (prints.GetValueOrDefault(candidate.Id) is { Count: > 0 } pages && pages[0].Hashes is { HasPerceptual: true } cover)
            {
                hashes[candidate.Id] = cover;
                tree.Add(cover.PHash!.Value, candidate.Id);
            }
        }

        foreach (var (id, cover) in hashes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (other, _) in tree.Query(cover.PHash!.Value, threshold))
            {
                if (other <= id)
                {
                    continue;
                }

                var o = hashes[other];
                var distance = Math.Max(Math.Max(Hamming(cover.PHash!.Value, o.PHash!.Value), Hamming(cover.DHash!.Value, o.DHash!.Value)), Hamming(cover.AHash!.Value, o.AHash!.Value));
                if (distance <= threshold)
                {
                    link(id, other, DuplicateLevel.SameCover, CoverConfidence(distance));
                }
            }
        }
    }

    /// <summary>Certainty of a cover match: 0.95 for identical hashes, falling by 0.05 per bit of distance, never below 0.5.</summary>
    public static double CoverConfidence(int distance) => Math.Max(0.5, 0.95 - (0.05 * Math.Max(0, distance)));

    private static int Hamming(ulong a, ulong b) => System.Numerics.BitOperations.PopCount(a ^ b);

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static void LinkAll(IReadOnlyList<int> ids, DuplicateLevel level, double confidence, Action<int, int, DuplicateLevel, double> link, Func<(int A, int B), bool> allowed)
    {
        if (ids.Count < 2)
        {
            return;
        }

        if (ids.Count > 200)
        {
            // Huge buckets: link everything to the first member (still one group).
            for (var i = 1; i < ids.Count; i++)
            {
                if (allowed((ids[0], ids[i])))
                {
                    link(ids[0], ids[i], level, confidence);
                }
            }

            return;
        }

        for (var i = 0; i < ids.Count; i++)
        {
            for (var j = i + 1; j < ids.Count; j++)
            {
                if (allowed((ids[i], ids[j])))
                {
                    link(ids[i], ids[j], level, confidence);
                }
            }
        }
    }

    private async Task EnsureFingerprintsAsync(List<Candidate> items, ConcurrentDictionary<int, IReadOnlyList<PageFingerprint>?> prints, int parallelism, ConcurrentBag<FileResult> failures, IProgress<DuplicateProgress>? progress, string phase, CancellationToken cancellationToken)
    {
        var todo = items.Where(c => !prints.ContainsKey(c.Id)).ToList();
        var done = 0;
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken }, async (candidate, token) =>
        {
            try
            {
                prints[candidate.Id] = await fingerprints.GetFingerprintsAsync(candidate.Path, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                prints[candidate.Id] = null;
                failures.Add(FileResult.Fail(candidate.Path, OperationStatus.ReadFailed, $"Cannot fingerprint '{candidate.Path}': {ex.Message}"));
            }

            progress?.Report(new DuplicateProgress(phase, Interlocked.Increment(ref done), todo.Count));
        }).ConfigureAwait(false);
    }

    /// <summary>Image size from the header only (no full decode).</summary>
    internal static bool TryGetSize(byte[] data, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var codec = SkiaSharp.SKCodec.Create(SkiaSharp.SKData.CreateCopy(data));
            if (codec is null)
            {
                return false;
            }

            width = codec.Info.Width;
            height = codec.Info.Height;
            return width > 0 && height > 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private async Task<ConcurrentDictionary<int, (int Width, int Height)>> ReadResolutionsAsync(List<Candidate> candidates, DuplicateGrouper grouper, ConcurrentDictionary<int, IReadOnlyList<PageFingerprint>?> prints, int parallelism, CancellationToken cancellationToken)
    {
        var sizes = new ConcurrentDictionary<int, (int, int)>();
        var members = grouper.Build().SelectMany(g => g.Members).ToList();
        await Parallel.ForEachAsync(members, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken }, async (id, token) =>
        {
            if (prints.GetValueOrDefault(id) is { Count: > 0 } pages && pages[0].Width > 0 && pages[0].Height > 0)
            {
                sizes[id] = (pages[0].Width, pages[0].Height);
                return;
            }

            try
            {
                using var archive = archives.Open(candidates[id].Path);
                if (archive.PageCount > 0 && await archive.ReadPageAsync(0, token).ConfigureAwait(false) is { Data: { } data } && TryGetSize(data, out var w, out var h))
                {
                    sizes[id] = (w, h);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The resolution is informational only; an unreadable archive simply has none.
            }
        }).ConfigureAwait(false);
        return sizes;
    }

    private IReadOnlyList<DuplicateGroup> BuildGroups(List<Candidate> candidates, DuplicateGrouper grouper, DuplicateOptions options, IReadOnlyDictionary<int, (int Width, int Height)>? sizes)
    {
        var groups = new List<DuplicateGroup>();
        foreach (var (ids, levels, confidence) in grouper.Build())
        {
            var members = new List<DuplicateMember>();
            foreach (var id in ids)
            {
                var c = candidates[id];
                var entry = c.Entry;
                var writeBlock = policy.GetWriteBlockReason(c.Path);
                var capabilitiesReadOnly = entry?.Capabilities is { CanWriteTags: false };
                members.Add(new DuplicateMember
                {
                    Location = c.Location,
                    FullPath = c.Path,
                    Format = entry?.Format ?? ArchiveFormat.Unknown,
                    FormatName = FormatName(c.Path, entry),
                    SizeBytes = c.Version.Length,
                    PageCount = entry?.PageCount,
                    Width = sizes is not null && sizes.TryGetValue(id, out var s) ? s.Width : null,
                    Height = sizes is not null && sizes.TryGetValue(id, out var s2) ? s2.Height : null,
                    TagCompleteness = entry is null ? 0 : DuplicateRecommender.TagCompleteness(entry),
                    HasIssueId = !string.IsNullOrWhiteSpace(entry?.SourceIssueId),
                    ModifiedUtc = new DateTimeOffset(DateTime.SpecifyKind(c.Version.LastWriteUtc, DateTimeKind.Utc)),
                    ReadOnly = writeBlock is not null || capabilitiesReadOnly || entry?.ReadOnly == true,
                    CanRemove = policy.Check(c.Path, FileAccessKind.Delete).Allowed,
                    Series = entry?.Series,
                    Issue = entry?.Issue,
                    Year = entry?.Year,
                });
            }

            var scored = DuplicateRecommender.Recommend(members, options.Weights);
            groups.Add(new DuplicateGroup
            {
                Key = GroupKey(scored),
                Members = scored,
                Levels = levels,
                Confidence = Math.Round(confidence, 4),
                Differences = DuplicateRecommender.Differences(scored),
            });
        }

        return [.. groups.OrderByDescending(g => g.Confidence).ThenBy(g => g.Members[0].FullPath, PathComparer)];
    }

    private static string FormatName(string path, IndexEntry? entry) =>
        entry is not null && entry.Format != ArchiveFormat.Unknown ? entry.Format.ToString().ToUpperInvariant() : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    /// <summary>Stable key of a group: hash of its sorted member paths.</summary>
    public static string GroupKey(IEnumerable<DuplicateMember> members)
    {
        var text = string.Join('\n', members.Select(m => DuplicateIgnoreKeys.FileKey(m.Location)).Order(StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
