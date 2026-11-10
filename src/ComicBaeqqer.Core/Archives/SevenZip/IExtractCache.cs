using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Archives.SevenZip;

/// <summary>
/// Full-extraction cache for RAR / solid 7z archives (plan 01 "Entpack-Cache"): on first page access the archive is extracted
/// once to <c>&lt;ExtractCache&gt;/&lt;hash(path+size+mtime)&gt;/</c>; pages, thumbnails and identification hashes are read
/// from there. Entries become invalid when size/mtime change; LRU bounded by <see cref="SevenZipOptions.ExtractCacheMaxMB"/>;
/// cleaned at startup; concurrent requests for the same archive extract once. Invalidated on IFileEventBus Changed/Moved/Deleted.
/// Thread-safe singleton. Module core-archives.
/// </summary>
public interface IExtractCache
{
    /// <summary>Returns the directory with the fully extracted archive (extracting if needed).</summary>
    Task<string> GetExtractedDirectoryAsync(string archivePath, FileVersion version, CancellationToken cancellationToken);

    /// <summary>Drops the cache entries of an archive.</summary>
    void Invalidate(string archivePath);

    /// <summary>Enforces the size limit / removes orphaned directories. Returns the number of removed entries.</summary>
    Task<int> TrimAsync(CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IExtractCache"/> (module core-archives).</summary>
public sealed class ExtractCache : IExtractCache, IDisposable
{
    private const string TempMarker = ".tmp-";
    private const string MetaExtension = ".json";

    /// <summary>Entries used within this window are never evicted by the size limit (a reader may still be using them).</summary>
    internal static readonly TimeSpan ProtectionWindow = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _byPath;
    private readonly IDisposable _subscription;
    private readonly ILogger<ExtractCache> _logger;

    /// <summary>Creates the cache (no I/O in the constructor).</summary>
    public ExtractCache(ISevenZipRunner runner, IAppPaths paths, IOptions<SevenZipOptions> options, IFileEventBus events, ILogger<ExtractCache>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Runner = runner;
        Paths = paths;
        Options = options.Value;
        Events = events;
        _logger = logger ?? NullLogger<ExtractCache>.Instance;
        _byPath = new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>(PathComparer);
        _subscription = events.Subscribe(OnFileEvent);
    }

    /// <summary>7-Zip runner.</summary>
    public ISevenZipRunner Runner { get; }

    /// <summary>Paths (cache directory).</summary>
    public IAppPaths Paths { get; }

    /// <summary>Options (size limit).</summary>
    public SevenZipOptions Options { get; }

    /// <summary>File events (invalidation).</summary>
    public IFileEventBus Events { get; }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private string Root => Paths.ExtractCacheDirectory;

    /// <inheritdoc />
    public async Task<string> GetExtractedDirectoryAsync(string archivePath, FileVersion version, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(archivePath);
        ArgumentNullException.ThrowIfNull(version);
        var full = Path.GetFullPath(archivePath);
        var key = KeyOf(full, version);
        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var final = Path.Combine(Root, key);
            var meta = final + MetaExtension;
            if (Directory.Exists(final) && File.Exists(meta))
            {
                Touch(meta);
                Register(full, key);
                return final;
            }

            Directory.CreateDirectory(Root);
            var temp = Path.Combine(Root, key + TempMarker + Guid.NewGuid().ToString("N"));
            _inFlight[temp] = 0;
            var moved = false;
            try
            {
                await Runner.ExtractAllAsync(full, temp, cancellationToken).ConfigureAwait(false);
                var now = FileVersion.Of(full);
                if (now is null || now != version)
                {
                    throw new ArchiveReadException(full, "the archive changed while it was being extracted");
                }

                DeleteDirectory(final);
                Directory.Move(temp, final);
                moved = true;
                File.WriteAllText(meta, JsonSerializer.Serialize(new CacheMeta(full, version.Length, version.LastWriteUtc.Ticks)));
                Register(full, key);
                return final;
            }
            finally
            {
                _inFlight.TryRemove(temp, out _);
                if (!moved)
                {
                    DeleteDirectory(temp);
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public void Invalidate(string archivePath)
    {
        if (string.IsNullOrEmpty(archivePath))
        {
            return;
        }

        try
        {
            var full = Path.GetFullPath(archivePath);
            if (!_byPath.TryRemove(full, out var keys))
            {
                return;
            }

            foreach (var key in keys.Keys)
            {
                var dir = Path.Combine(Root, key);
                DeleteDirectory(dir);
                TryDelete(dir + MetaExtension);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogDebug(ex, "Invalidating the extract cache for {Archive} failed", archivePath);
        }
    }

    /// <inheritdoc />
    public Task<int> TrimAsync(CancellationToken cancellationToken) => Task.Run(() => Trim(cancellationToken), cancellationToken);

    /// <summary>Unsubscribes from the file events.</summary>
    public void Dispose() => _subscription.Dispose();

    private int Trim(CancellationToken cancellationToken)
    {
        var root = Root;
        if (!Directory.Exists(root))
        {
            return 0;
        }

        var removed = 0;
        var kept = new List<(string Key, string Dir, string Meta, DateTime Used, long Size)>();
        foreach (var dir in Directory.EnumerateDirectories(root).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            if (name.Contains(TempMarker, StringComparison.Ordinal))
            {
                if (!_inFlight.ContainsKey(dir) && DeleteDirectory(dir))
                {
                    removed++;
                }

                continue;
            }

            if (_locks.TryGetValue(name, out var gate) && gate.CurrentCount == 0)
            {
                continue; // being extracted/registered right now
            }

            var meta = dir + MetaExtension;
            if (!IsValid(meta))
            {
                if (DeleteDirectory(dir))
                {
                    TryDelete(meta);
                    removed++;
                    ForgetKey(name);
                }

                continue;
            }

            kept.Add((name, dir, meta, File.GetLastWriteTimeUtc(meta), DirectorySize(dir)));
        }

        foreach (var meta in Directory.EnumerateFiles(root, "*" + MetaExtension).ToList())
        {
            if (!Directory.Exists(meta[..^MetaExtension.Length]))
            {
                TryDelete(meta);
            }
        }

        var limit = Math.Max(0, Options.ExtractCacheMaxMB) * 1024L * 1024L;
        var total = kept.Sum(e => e.Size);
        var now = DateTime.UtcNow;
        foreach (var entry in kept.OrderBy(e => e.Used))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (total <= limit)
            {
                break;
            }

            if (now - entry.Used < ProtectionWindow)
            {
                continue;
            }

            if (DeleteDirectory(entry.Dir))
            {
                TryDelete(entry.Meta);
                total -= entry.Size;
                removed++;
                ForgetKey(entry.Key);
            }
        }

        if (removed > 0)
        {
            _logger.LogInformation("Extract cache trimmed: {Removed} entries removed, {Remaining} bytes left", removed, total);
        }

        return removed;
    }

    /// <summary>An entry is valid when its meta file exists and the archive it came from still has the same size and mtime.</summary>
    private static bool IsValid(string meta)
    {
        try
        {
            if (!File.Exists(meta))
            {
                return false;
            }

            var info = JsonSerializer.Deserialize<CacheMeta>(File.ReadAllText(meta));
            if (info is null || string.IsNullOrEmpty(info.Path))
            {
                return false;
            }

            var current = FileVersion.Of(info.Path);
            return current is not null && current.Length == info.Length && current.LastWriteUtc.Ticks == info.LastWriteTicks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private void OnFileEvent(FileEvent fileEvent)
    {
        try
        {
            if (fileEvent.Kind is FileEventKind.Changed or FileEventKind.Deleted or FileEventKind.Moved)
            {
                Invalidate(fileEvent.Path);
                if (fileEvent.Kind is FileEventKind.Moved or FileEventKind.Deleted)
                {
                    InvalidateBelow(fileEvent.Path);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Extract cache event handling failed");
        }
    }

    // A renamed/moved/deleted FOLDER: the cached extractions of every archive below it belong to paths that no longer exist (plan 15 15.6).
    private void InvalidateBelow(string folderPath)
    {
        if (string.IsNullOrEmpty(folderPath))
        {
            return;
        }

        var prefix = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var path in _byPath.Keys)
        {
            if (path.StartsWith(prefix, comparison))
            {
                Invalidate(path);
            }
        }
    }

    private void Register(string fullPath, string key) =>
        _byPath.GetOrAdd(fullPath, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[key] = 0;

    private void ForgetKey(string key)
    {
        foreach (var keys in _byPath.Values)
        {
            keys.TryRemove(key, out _);
        }
    }

    private static string KeyOf(string fullPath, FileVersion version)
    {
        var normalized = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? fullPath.ToUpperInvariant() : fullPath;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{normalized}|{version.Length}|{version.LastWriteUtc.Ticks}"));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }

    private static void Touch(string meta)
    {
        try
        {
            File.SetLastWriteTimeUtc(meta, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // LRU order only
        }
    }

    private static long DirectorySize(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static bool DeleteDirectory(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                return true;
            }

            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(dir, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // still in use (Windows); the next trim retries
        }
    }

    private static void TryDelete(string file)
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

    private sealed record CacheMeta(string Path, long Length, long LastWriteTicks);
}
