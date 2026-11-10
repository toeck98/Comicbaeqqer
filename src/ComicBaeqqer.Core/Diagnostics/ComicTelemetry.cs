using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;

namespace ComicBaeqqer.Core.Diagnostics;

/// <summary>
/// Shared <see cref="ActivitySource"/> and <see cref="Meter"/> named "ComicBaeqqer" (plan 10 "Inhalt der Telemetrie").
/// Core, Online and Tagging use it without any ASP.NET or OpenTelemetry dependency. Without a listener (telemetry off) every
/// call is a cheap no-op: <see cref="ActivitySource.StartActivity(string, ActivityKind)"/> returns null and instruments do nothing.
/// Privacy (plan 10 "Datenschutz"): spans and metrics never contain comic content, API keys or absolute server paths; files
/// appear as "share:relative/path" via <see cref="DescribePath"/> and as a hash when <see cref="IncludeFileNames"/> is false.
/// </summary>
public static class ComicTelemetry
{
    /// <summary>Name of the activity source and the meter.</summary>
    public const string Name = "ComicBaeqqer";

    private static readonly string Version = typeof(ComicTelemetry).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>The shared activity source.</summary>
    public static readonly ActivitySource Source = new(Name, Version);

    /// <summary>The shared meter.</summary>
    public static readonly Meter Meter = new(Name, Version);

    /// <summary>Files processed by action and status (tags: action, status).</summary>
    public static readonly Counter<long> FilesProcessed = Meter.CreateCounter<long>("comicbaeqqer.files.processed", "{file}", "Files processed by action and status");

    /// <summary>Job duration in seconds (tags: action, status).</summary>
    public static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>("comicbaeqqer.job.duration", "s", "Duration of jobs");

    /// <summary>File duration in seconds (tags: action, status).</summary>
    public static readonly Histogram<double> FileDuration = Meter.CreateHistogram<double>("comicbaeqqer.file.duration", "s", "Duration of the processing of one file");

    /// <summary>Service operations that are not jobs (tags: operation, status = ok|failed|cancelled), see <see cref="OperationScope"/>.</summary>
    public static readonly Counter<long> Operations = Meter.CreateCounter<long>("comicbaeqqer.operations", "{operation}", "Service operations by name and status");

    /// <summary>Duration of service operations in seconds (tags: operation, status).</summary>
    public static readonly Histogram<double> OperationDuration = Meter.CreateHistogram<double>("comicbaeqqer.operation.duration", "s", "Duration of service operations");

    /// <summary>Comic Vine requests (tags: endpoint, outcome).</summary>
    public static readonly Counter<long> ComicVineRequests = Meter.CreateCounter<long>("comicbaeqqer.comicvine.requests", "{request}", "Comic Vine requests");

    /// <summary>Comic Vine response time in seconds (tags: endpoint, outcome).</summary>
    public static readonly Histogram<double> ComicVineLatency = Meter.CreateHistogram<double>("comicbaeqqer.comicvine.duration", "s", "Comic Vine response time");

    /// <summary>Time spent waiting for the Comic Vine rate limit, in seconds.</summary>
    public static readonly Histogram<double> RateLimitWait = Meter.CreateHistogram<double>("comicbaeqqer.comicvine.ratelimit.wait", "s", "Time waited for the rate limit");

    /// <summary>Cache accesses (tags: cache, result = hit|miss).</summary>
    public static readonly Counter<long> CacheAccesses = Meter.CreateCounter<long>("comicbaeqqer.cache.requests", "{request}", "Cache accesses");

    /// <summary>7-Zip calls (tags: command, outcome).</summary>
    public static readonly Counter<long> SevenZipCalls = Meter.CreateCounter<long>("comicbaeqqer.sevenzip.calls", "{call}", "7-Zip calls");

    /// <summary>7-Zip call duration in seconds (tags: command, outcome).</summary>
    public static readonly Histogram<double> SevenZipDuration = Meter.CreateHistogram<double>("comicbaeqqer.sevenzip.duration", "s", "7-Zip call duration");

    private static long _cacheHits;
    private static long _cacheMisses;

    static ComicTelemetry()
    {
        Meter.CreateObservableGauge("comicbaeqqer.cache.hit_ratio", () => CacheHitRatio is { } r ? [new Measurement<double>(r)] : Array.Empty<Measurement<double>>(), "1", "Share of cache accesses that were hits (all caches)");
        Meter.CreateObservableGauge("comicbaeqqer.index.queue.length", () => Observe(IndexQueueLength), "{file}", "Files waiting for indexing");
        Meter.CreateObservableGauge("comicbaeqqer.changelog.size", () => Observe(ChangeLogBytes), "By", "Bytes used by the change log");
        Meter.CreateObservableGauge("comicbaeqqer.trash.size", () => Observe(TrashBytes), "By", "Bytes used by the trash");
    }

    /// <summary>false: file names are replaced by a hash (<c>IncludeFileNames = false</c>).</summary>
    public static volatile bool IncludeFileNames = true;

    /// <summary>Maps an absolute path to "share:relative/path" (null = outside every share). Set by the host.</summary>
    public static volatile Func<string, string?>? PathMapper;

    /// <summary>Provider of the indexing queue length (gauge). Set by the host.</summary>
    public static volatile Func<long>? IndexQueueLength;

    /// <summary>Provider of the change log size in bytes (gauge). Set by the host.</summary>
    public static volatile Func<long>? ChangeLogBytes;

    /// <summary>Provider of the trash size in bytes (gauge). Set by the host.</summary>
    public static volatile Func<long>? TrashBytes;

    /// <summary>Hit ratio of all cache accesses so far; null before the first access.</summary>
    public static double? CacheHitRatio
    {
        get
        {
            var hits = Interlocked.Read(ref _cacheHits);
            var total = hits + Interlocked.Read(ref _cacheMisses);
            return total == 0 ? null : (double)hits / total;
        }
    }

    /// <summary>Starts a span (null without listener).</summary>
    public static Activity? Start(string name, ActivityKind kind = ActivityKind.Internal) => Source.StartActivity(name, kind);

    /// <summary>Records a cache access in the metrics and on the current span (event).</summary>
    public static void RecordCache(string cache, bool hit)
    {
        if (hit)
        {
            Interlocked.Increment(ref _cacheHits);
        }
        else
        {
            Interlocked.Increment(ref _cacheMisses);
        }

        CacheAccesses.Add(1, new KeyValuePair<string, object?>("cache", cache), new KeyValuePair<string, object?>("result", hit ? "hit" : "miss"));
        Activity.Current?.AddEvent(new ActivityEvent("cache." + (hit ? "hit" : "miss"), tags: new ActivityTagsCollection { ["cache.name"] = cache }));
    }

    /// <summary>Records time spent waiting for the rate limit.</summary>
    public static void RecordRateLimitWait(TimeSpan waited) => RateLimitWait.Record(waited.TotalSeconds);

    /// <summary>
    /// Describes a path for telemetry: "share:relative/path" (or just the file name when no share is known), never an absolute
    /// path. With <see cref="IncludeFileNames"/> = false only a short hash is returned.
    /// </summary>
    public static string DescribePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "";
        }

        string? described = null;
        try
        {
            described = PathMapper?.Invoke(path);
        }
        catch (Exception)
        {
            // a failing mapper must never break the work; fall through to the file name
        }

        described ??= FileNameOnly(path);
        return IncludeFileNames ? described : "file-" + Hash(described);
    }

    /// <summary>Short stable hash (12 hex characters of SHA-256) of a text.</summary>
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace('\\', '/')))).ToLowerInvariant()[..12];

    /// <summary>Marks a span as failed (status Error, exception type only: messages may contain paths).</summary>
    public static void SetError(Activity? activity, Exception exception)
    {
        if (activity is null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
        activity.SetTag("exception.type", exception.GetType().FullName);
    }

    /// <summary>Sets the file tag of a span (described path, see <see cref="DescribePath"/>).</summary>
    public static void SetFile(Activity? activity, string? path)
    {
        if (activity is not null && !string.IsNullOrEmpty(path))
        {
            activity.SetTag("comic.file", DescribePath(path));
        }
    }

    /// <summary>Resets the process-wide state (tests only).</summary>
    public static void ResetForTests()
    {
        IncludeFileNames = true;
        PathMapper = null;
        IndexQueueLength = null;
        ChangeLogBytes = null;
        TrashBytes = null;
        Interlocked.Exchange(ref _cacheHits, 0);
        Interlocked.Exchange(ref _cacheMisses, 0);
    }

    private static string FileNameOnly(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var index = trimmed.LastIndexOfAny(['/', '\\']);
        return index < 0 ? trimmed : trimmed[(index + 1)..];
    }

    private static IEnumerable<Measurement<long>> Observe(Func<long>? provider)
    {
        long value;
        try
        {
            if (provider is null)
            {
                return [];
            }

            value = provider();
        }
        catch (Exception)
        {
            return [];
        }

        return [new Measurement<long>(value)];
    }
}
