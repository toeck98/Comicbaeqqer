using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.BulkEdit;

/// <summary>Default <see cref="IUndoJournal"/> (module bulk-edit).</summary>
/// <remarks>
/// On-disk layout, all below <c>IAppPaths.UndoDirectory</c> (= <c>&lt;DataDirectory&gt;/undo</c>):
/// <list type="bullet">
/// <item><c>&lt;jobId&gt;/journal.jsonl</c>: append-only log. Line kind "e" = recorded entry (id, path, format, bin file, time), kind "v" =
/// version after the edit of an entry (id, length, mtime ticks). Appending keeps recording O(1) per file for jobs with thousands of files.</item>
/// <item><c>&lt;jobId&gt;/NNNNNN.bin</c>: byte-exact original tag entry (e.g. ComicInfo.xml incl. foreign elements). Written and flushed
/// BEFORE the journal line that references it.</item>
/// <item><c>moves.jsonl</c>: global log of <see cref="FileEventKind.Moved"/> events (only while a journal exists). Undo resolves the current
/// path of an entry by replaying the moves that happened after the entry was recorded (files and folders).</item>
/// </list>
/// </remarks>
public sealed class UndoJournal : IUndoJournal
{
    private const string JournalFileName = "journal.jsonl";
    private const string MovesFileName = "moves.jsonl";

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly ConcurrentDictionary<Guid, JobCache> _jobs = new();
    private readonly Lock _movesLock = new();
    private readonly IDisposable _subscription;
    private int _hasJobs = -1; // -1 unknown, 0 none, 1 some

    /// <summary>Creates the journal and subscribes to file events (no I/O).</summary>
    public UndoJournal(IAppPaths paths, IComicArchiveFactory archives, ISettingsStore settings, IFileEventBus events, TimeProvider timeProvider)
    {
        Paths = paths;
        Archives = archives;
        Settings = settings;
        Events = events;
        TimeProvider = timeProvider;
        _subscription = events.Subscribe(OnFileEvent);
    }

    /// <summary>File events (follow moves of journaled files).</summary>
    public IFileEventBus Events { get; }

    /// <summary>Paths (undo directory).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Settings (retention days / size limit, AppSettings.BulkEdit).</summary>
    public ISettingsStore Settings { get; }

    /// <summary>Archive factory (restore writes).</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc />
    public async Task RecordAsync(Guid jobId, UndoEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        var dir = JobDirectory(jobId);
        Directory.CreateDirectory(dir);
        Volatile.Write(ref _hasJobs, 1);
        var job = GetCache(jobId);
        await job.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var id = job.NextId++;
            string? bin = null;
            if (entry.OriginalEntryBytes is { } bytes)
            {
                bin = id.ToString("D6", CultureInfo.InvariantCulture) + ".bin";
                await WriteDurableAsync(Path.Combine(dir, bin), bytes, cancellationToken).ConfigureAwait(false);
            }

            var line = new JournalLine { Kind = "e", Id = id, Path = entry.Path, Format = entry.FormatId, Bin = bin, Ts = TimeProvider.GetUtcNow().UtcDateTime };
            await AppendLineAsync(Path.Combine(dir, JournalFileName), line, cancellationToken).ConfigureAwait(false);
            job.Entries.Add(new JournalEntry(id, entry.Path, entry.FormatId, bin, line.Ts!.Value));
            if (entry.VersionAfterEdit is { } version)
            {
                await WriteVersionAsync(dir, job.Entries[^1], version, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            job.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SetVersionAfterEditAsync(Guid jobId, string path, FileVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(version);
        var dir = JobDirectory(jobId);
        if (!Directory.Exists(dir))
        {
            return;
        }

        var job = GetCache(jobId);
        await job.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var moves = ReadMoves();
            foreach (var entry in job.Entries.ToList())
            {
                if (string.Equals(entry.Path, path, PathComparison) || string.Equals(Resolve(entry, moves), path, PathComparison))
                {
                    await WriteVersionAsync(dir, entry, version, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            job.Gate.Release();
        }
    }

    /// <inheritdoc />
    public bool CanUndo(Guid jobId) => File.Exists(Path.Combine(JobDirectory(jobId), JournalFileName));

    /// <inheritdoc />
    public async Task<UndoResult> UndoAsync(Guid jobId, Func<IReadOnlyList<string>, Task<bool>> confirmChanged, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmChanged);
        if (!CanUndo(jobId))
        {
            return new UndoResult([new FileResult(jobId.ToString(), OperationStatus.Skipped, $"No undo journal exists for job {jobId}.") { Detail = "no-journal" }]);
        }

        var dir = JobDirectory(jobId);
        var entries = LoadEntries(dir);
        var moves = ReadMoves();
        var groups = new List<(string Path, List<JournalEntry> Entries)>();
        foreach (var entry in entries)
        {
            var current = Resolve(entry, moves);
            var group = groups.FindIndex(g => string.Equals(g.Path, current, PathComparison));
            if (group < 0)
            {
                groups.Add((current, [entry]));
            }
            else
            {
                groups[group].Entries.Add(entry);
            }
        }

        // Phase 1: classify every file (missing / not edited / changed since / clean).
        var results = new Dictionary<string, FileResult>(StringComparer.Ordinal);
        var plans = new List<RestorePlan>();
        var changed = new List<string>();
        foreach (var (path, group) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentVersion = FileVersion.Of(path);
            if (currentVersion is null)
            {
                results[path] = FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot undo '{path}': the file no longer exists.");
                continue;
            }

            var recorded = group.Select(e => e.Version).FirstOrDefault(v => v is not null);
            bool isChanged;
            if (recorded is not null)
            {
                isChanged = !currentVersion.Equals(recorded);
            }
            else
            {
                // The edit never completed (write failed, crash) or the file was not rewritten: only ask if the tags really differ.
                var differs = await DiffersFromOriginalAsync(path, group, dir, cancellationToken).ConfigureAwait(false);
                if (differs is null)
                {
                    results[path] = FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot undo '{path}': the file could not be read.");
                    continue;
                }

                if (!differs.Value)
                {
                    results[path] = new FileResult(path, OperationStatus.Skipped, $"'{path}' was not changed by the edit; nothing to restore.") { Detail = "not-edited" };
                    continue;
                }

                isChanged = true;
            }

            if (isChanged)
            {
                changed.Add(path);
            }

            plans.Add(new RestorePlan(path, group, currentVersion, isChanged));
        }

        var confirmed = true;
        if (changed.Count > 0)
        {
            confirmed = await confirmChanged(changed).ConfigureAwait(false);
        }

        // Phase 2: restore.
        var total = groups.Count;
        var done = results.Count;
        foreach (var path in results.Keys)
        {
            Report(progress, done, total, path, results[path]);
        }

        var cancelled = false;
        foreach (var plan in plans)
        {
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results[plan.Path] = new FileResult(plan.Path, OperationStatus.Cancelled, $"Undo of '{plan.Path}' was cancelled.");
                continue;
            }

            FileResult result;
            if (plan.Changed && !confirmed)
            {
                result = new FileResult(plan.Path, OperationStatus.Skipped, $"'{plan.Path}' was changed since the edit and was not restored.") { Detail = "changed-since" };
            }
            else
            {
                result = await RestoreAsync(plan, dir, cancellationToken).ConfigureAwait(false);
            }

            results[plan.Path] = result;
            done++;
            Report(progress, done, total, plan.Path, result);
        }

        var ordered = groups.Select(g => results[g.Path]).ToList();
        if (!cancelled && ordered.All(r => r.Status == OperationStatus.Success || r.Detail == "not-edited"))
        {
            DeleteJob(jobId);
        }

        return new UndoResult(ordered);
    }

    /// <inheritdoc />
    public Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        var root = Paths.UndoDirectory;
        if (!Directory.Exists(root))
        {
            return Task.FromResult(0);
        }

        var options = Settings.Current.BulkEdit;
        var now = TimeProvider.GetUtcNow().UtcDateTime;
        var jobs = new List<(string Dir, DateTime LastWrite, long Size)>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var journal = Path.Combine(dir, JournalFileName);
            var lastWrite = File.Exists(journal) ? File.GetLastWriteTimeUtc(journal) : Directory.GetLastWriteTimeUtc(dir);
            jobs.Add((dir, lastWrite, DirectorySize(dir)));
        }

        var removed = 0;
        var remaining = new List<(string Dir, DateTime LastWrite, long Size)>();
        foreach (var job in jobs)
        {
            if (options.UndoRetentionDays > 0 && now - job.LastWrite > TimeSpan.FromDays(options.UndoRetentionDays) && TryDelete(job.Dir))
            {
                removed++;
            }
            else
            {
                remaining.Add(job);
            }
        }

        if (options.UndoMaxSizeMb > 0)
        {
            var limit = options.UndoMaxSizeMb * 1024L * 1024L;
            var total = remaining.Sum(j => j.Size);
            foreach (var job in remaining.OrderBy(j => j.LastWrite).ToList())
            {
                if (total <= limit)
                {
                    break;
                }

                if (TryDelete(job.Dir))
                {
                    total -= job.Size;
                    removed++;
                    remaining.Remove(job);
                }
            }
        }

        foreach (var job in jobs)
        {
            if (!Directory.Exists(job.Dir) && Guid.TryParse(Path.GetFileName(job.Dir), out var id))
            {
                _jobs.TryRemove(id, out _);
            }
        }

        TrimMoves(remaining.Select(j => j.Dir).ToList());
        return Task.FromResult(removed);
    }

    // ------------------------------------------------------------------ restore

    private async Task<FileResult> RestoreAsync(RestorePlan plan, string dir, CancellationToken cancellationToken)
    {
        var path = plan.Path;
        try
        {
            using var archive = Archives.Open(path);
            var first = true;
            foreach (var entry in plan.Entries)
            {
                byte[]? original = null;
                if (entry.Bin is not null)
                {
                    var binPath = Path.Combine(dir, entry.Bin);
                    if (!File.Exists(binPath))
                    {
                        return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot undo '{path}': the journal file '{entry.Bin}' is missing.");
                    }

                    original = await File.ReadAllBytesAsync(binPath, cancellationToken).ConfigureAwait(false);
                }

                var options = new WriteTagsOptions { ApplyArchiveInfo = false, ExpectedVersion = first ? plan.Version : FileVersion.Of(path) };
                first = false;
                var written = await archive.WriteRawTagsAsync(entry.Format, original, options, cancellationToken).ConfigureAwait(false);
                if (written.Status != OperationStatus.Success)
                {
                    return FileResult.Fail(path, written.Status == OperationStatus.Skipped ? OperationStatus.WriteFailed : written.Status, written.Message ?? $"Cannot undo '{path}': writing the original tags failed.");
                }
            }

            return FileResult.Ok(path, $"Restored the original tags of '{path}'.");
        }
        catch (OperationCanceledException)
        {
            return new FileResult(path, OperationStatus.Cancelled, $"Undo of '{path}' was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or FileAccessDeniedException or ComicBaeqqerException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Cannot undo '{path}': {ex.Message}");
        }
    }

    private async Task<bool?> DiffersFromOriginalAsync(string path, List<JournalEntry> group, string dir, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = Archives.Open(path);
            foreach (var entry in group)
            {
                var current = await archive.ReadRawTagBytesAsync(entry.Format, cancellationToken).ConfigureAwait(false);
                byte[]? original = entry.Bin is null ? null : await File.ReadAllBytesAsync(Path.Combine(dir, entry.Bin), cancellationToken).ConfigureAwait(false);
                var same = current is null || original is null ? current is null && original is null : current.AsSpan().SequenceEqual(original);
                if (!same)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or FileAccessDeniedException or ComicBaeqqerException)
        {
            return null;
        }
    }

    private static void Report(IProgress<BatchProgress>? progress, int done, int total, string path, FileResult result) =>
        progress?.Report(new BatchProgress { Index = done, Total = total, CurrentPath = path, Completed = result });

    // ------------------------------------------------------------------ storage

    private string JobDirectory(Guid jobId) => Path.Combine(Paths.UndoDirectory, jobId.ToString("D"));

    private string MovesFile => Path.Combine(Paths.UndoDirectory, MovesFileName);

    private JobCache GetCache(Guid jobId) => _jobs.GetOrAdd(jobId, id =>
    {
        var cache = new JobCache();
        var dir = JobDirectory(id);
        if (Directory.Exists(dir))
        {
            cache.Entries.AddRange(LoadEntries(dir));
            cache.NextId = cache.Entries.Count == 0 ? 1 : cache.Entries.Max(e => e.Id) + 1;
        }

        return cache;
    });

    private static List<JournalEntry> LoadEntries(string dir)
    {
        var entries = new Dictionary<int, JournalEntry>();
        var order = new List<int>();
        var file = Path.Combine(dir, JournalFileName);
        if (!File.Exists(file))
        {
            return [];
        }

        foreach (var raw in File.ReadLines(file, Utf8NoBom))
        {
            var line = TryParse<JournalLine>(raw);
            if (line is null)
            {
                continue; // torn last line after a crash
            }

            if (line.Kind == "e" && line.Path is not null && line.Format is not null && line.Ts is { } ts)
            {
                entries[line.Id] = new JournalEntry(line.Id, line.Path, line.Format, line.Bin, ts);
                order.Add(line.Id);
            }
            else if (line.Kind == "v" && entries.TryGetValue(line.Id, out var entry) && line.Length is { } length && line.MTimeTicks is { } ticks)
            {
                entry.Version = new FileVersion(length, new DateTime(ticks, DateTimeKind.Utc));
            }
        }

        return [.. order.Where(entries.ContainsKey).Distinct().Select(id => entries[id])];
    }

    private async Task WriteVersionAsync(string dir, JournalEntry entry, FileVersion version, CancellationToken cancellationToken)
    {
        var line = new JournalLine { Kind = "v", Id = entry.Id, Length = version.Length, MTimeTicks = version.LastWriteUtc.Ticks };
        await AppendLineAsync(Path.Combine(dir, JournalFileName), line, cancellationToken).ConfigureAwait(false);
        entry.Version = version;
    }

    private static async Task AppendLineAsync<T>(string file, T value, CancellationToken cancellationToken)
    {
        var bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(value, LineOptions) + "\n");
        await using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(true);
    }

    private static async Task WriteDurableAsync(string file, byte[] bytes, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(true);
    }

    private static T? TryParse<T>(string raw)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(raw, LineOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void DeleteJob(Guid jobId)
    {
        _jobs.TryRemove(jobId, out _);
        TryDelete(JobDirectory(jobId));
    }

    private static bool TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static long DirectorySize(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // ------------------------------------------------------------------ moves

    private void OnFileEvent(FileEvent fileEvent)
    {
        if (fileEvent.Kind != FileEventKind.Moved || string.IsNullOrEmpty(fileEvent.NewPath) || !HasJobs())
        {
            return;
        }

        var bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(new MoveLine { From = fileEvent.Path, To = fileEvent.NewPath, Ts = TimeProvider.GetUtcNow().UtcDateTime }, LineOptions) + "\n");
        lock (_movesLock)
        {
            Directory.CreateDirectory(Paths.UndoDirectory);
            using var stream = new FileStream(MovesFile, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
        }
    }

    private bool HasJobs()
    {
        var state = Volatile.Read(ref _hasJobs);
        if (state >= 0)
        {
            return state == 1;
        }

        var any = Directory.Exists(Paths.UndoDirectory) && Directory.EnumerateDirectories(Paths.UndoDirectory).Any();
        Volatile.Write(ref _hasJobs, any ? 1 : 0);
        return any;
    }

    private List<MoveLine> ReadMoves()
    {
        lock (_movesLock)
        {
            if (!File.Exists(MovesFile))
            {
                return [];
            }

            using var stream = new FileStream(MovesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Utf8NoBom);
            var list = new List<MoveLine>();
            while (reader.ReadLine() is { } raw)
            {
                if (TryParse<MoveLine>(raw) is { From: not null, To: not null, Ts: not null } move)
                {
                    list.Add(move);
                }
            }

            return list;
        }
    }

    private static string Resolve(JournalEntry entry, List<MoveLine> moves)
    {
        var current = entry.Path;
        foreach (var move in moves)
        {
            if (move.Ts < entry.RecordedUtc)
            {
                continue;
            }

            if (string.Equals(current, move.From, PathComparison))
            {
                current = move.To!;
            }
            else if (current.Length > move.From!.Length
                && current.StartsWith(move.From, PathComparison)
                && (current[move.From.Length] == Path.DirectorySeparatorChar || current[move.From.Length] == Path.AltDirectorySeparatorChar))
            {
                current = move.To!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + current[move.From.Length..];
            }
        }

        return current;
    }

    private void TrimMoves(List<string> remainingJobDirs)
    {
        lock (_movesLock)
        {
            if (!File.Exists(MovesFile))
            {
                return;
            }

            if (remainingJobDirs.Count == 0)
            {
                TryDeleteFile(MovesFile);
                Volatile.Write(ref _hasJobs, 0);
                return;
            }

            var oldest = DateTime.MaxValue;
            foreach (var dir in remainingJobDirs)
            {
                var journal = Path.Combine(dir, JournalFileName);
                var first = File.Exists(journal) ? File.ReadLines(journal, Utf8NoBom).Select(TryParse<JournalLine>).FirstOrDefault(l => l?.Ts is not null) : null;
                if (first?.Ts is { } ts && ts < oldest)
                {
                    oldest = ts;
                }
            }

            var keep = new List<string>();
            foreach (var raw in File.ReadLines(MovesFile, Utf8NoBom))
            {
                if (TryParse<MoveLine>(raw) is { Ts: { } ts } && ts >= oldest)
                {
                    keep.Add(raw);
                }
            }

            try
            {
                File.WriteAllText(MovesFile, keep.Count == 0 ? "" : string.Join("\n", keep) + "\n", Utf8NoBom);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best effort: the moves log is only a hint for undo
            }
        }
    }

    private static void TryDeleteFile(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    // ------------------------------------------------------------------ types

    private static readonly JsonSerializerOptions LineOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class JobCache
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public List<JournalEntry> Entries { get; } = [];

        public int NextId { get; set; } = 1;
    }

    private sealed class JournalEntry(int id, string path, string format, string? bin, DateTime recordedUtc)
    {
        public int Id { get; } = id;

        public string Path { get; } = path;

        public string Format { get; } = format;

        public string? Bin { get; } = bin;

        public DateTime RecordedUtc { get; } = recordedUtc;

        public FileVersion? Version { get; set; }
    }

    private sealed record RestorePlan(string Path, List<JournalEntry> Entries, FileVersion Version, bool Changed);

    private sealed class JournalLine
    {
        [JsonPropertyName("k")]
        public string Kind { get; set; } = "";

        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("fmt")]
        public string? Format { get; set; }

        [JsonPropertyName("bin")]
        public string? Bin { get; set; }

        [JsonPropertyName("ts")]
        public DateTime? Ts { get; set; }

        [JsonPropertyName("len")]
        public long? Length { get; set; }

        [JsonPropertyName("mtime")]
        public long? MTimeTicks { get; set; }
    }

    private sealed class MoveLine
    {
        [JsonPropertyName("from")]
        public string? From { get; set; }

        [JsonPropertyName("to")]
        public string? To { get; set; }

        [JsonPropertyName("ts")]
        public DateTime? Ts { get; set; }
    }
}
