using System.Text;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>
/// Local telemetry storage (plan 10 "Lokales Speichern"): one file per signal and UTC day
/// (<c>logs-20261017.jsonl</c>, <c>traces-…</c>, <c>metrics-…</c>; an oversized day file continues as
/// <c>logs-20261017.2.jsonl</c>), one OTLP JSON export request per line. Enforces <c>MaxSizeMB</c> (oldest files first) and
/// <c>MaxAgeDays</c> (0 = unlimited for both) and never throws: a full disk or a locked file only drops the line, counts it and
/// remembers the last error (shown in the status).
/// </summary>
public sealed partial class TelemetryFileStore
{
    /// <summary>Default size of a single day file before a new part is started.</summary>
    public const long DefaultMaxFileBytes = 100L * 1024 * 1024;

    [GeneratedRegex(@"^(?<signal>logs|traces|metrics)-(?<date>\d{8})(?:\.(?<part>\d+))?\.jsonl$")]
    private static partial Regex FileNamePattern();

    private readonly object _gate = new();
    private readonly long _maxBytes;
    private readonly int _maxAgeDays;
    private readonly long _maxFileBytes;
    private readonly TimeProvider _time;
    private readonly Dictionary<(TelemetrySignal Signal, string Day), int> _parts = [];
    private long _total = -1;
    private long _dropped;
    private string? _lastError;
    private DateTimeOffset? _lastErrorAt;

    /// <summary>Creates a store. No I/O happens in the constructor.</summary>
    /// <param name="directory">Absolute directory.</param>
    /// <param name="maxBytes">Total size limit in bytes (0 = unlimited).</param>
    /// <param name="maxAgeDays">Retention in days (0 = unlimited).</param>
    /// <param name="time">Clock.</param>
    /// <param name="maxFileBytes">Size of one file before a new part starts (0 = default).</param>
    public TelemetryFileStore(string directory, long maxBytes, int maxAgeDays, TimeProvider? time = null, long maxFileBytes = 0)
    {
        Directory = directory;
        _maxBytes = Math.Max(0, maxBytes);
        _maxAgeDays = Math.Max(0, maxAgeDays);
        _maxFileBytes = maxFileBytes > 0 ? maxFileBytes : DefaultMaxFileBytes;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Absolute storage directory.</summary>
    public string Directory { get; }

    /// <summary>Lines that could not be stored (disk full, size limit reached, locked file).</summary>
    public long DroppedLines => Interlocked.Read(ref _dropped);

    /// <summary>Last storage error (English, no secrets) or null.</summary>
    public string? LastError
    {
        get { lock (_gate) { return _lastError; } }
    }

    /// <summary>Time of <see cref="LastError"/>.</summary>
    public DateTimeOffset? LastErrorAt
    {
        get { lock (_gate) { return _lastErrorAt; } }
    }

    /// <summary>File name of <paramref name="signal"/> for the UTC day of <paramref name="utc"/> (part 1).</summary>
    public static string FileNameFor(TelemetrySignal signal, DateTimeOffset utc, int part = 1) =>
        signal.ToString().ToLowerInvariant() + "-" + utc.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + (part > 1 ? "." + part : "") + ".jsonl";

    /// <summary>Appends one record (a line is added). Returns false when it was dropped.</summary>
    public bool TryAppend(TelemetrySignal signal, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var now = _time.GetUtcNow();
                var day = now.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                var target = ChooseFile(signal, now, day, bytes.Length);

                if (_maxBytes > 0)
                {
                    if (_total < 0)
                    {
                        _total = Scan().Sum(f => f.Length);
                    }

                    if (_total + bytes.Length > _maxBytes)
                    {
                        EnforceSize(bytes.Length, target);
                    }

                    if (_total + bytes.Length > _maxBytes)
                    {
                        Fail("The telemetry size limit is reached and nothing older can be removed");
                        return false;
                    }
                }

                using (var stream = new FileStream(target, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Write(bytes);
                }

                if (_total >= 0)
                {
                    _total += bytes.Length;
                }

                _lastError = null;
                _lastErrorAt = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
            {
                _total = -1;
                Fail("Writing telemetry files failed: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>Total size of all telemetry files in bytes (0 when the directory does not exist).</summary>
    public long GetTotalBytes()
    {
        lock (_gate)
        {
            try
            {
                _total = Scan().Sum(f => f.Length);
                return _total;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    /// <summary>Removes files older than the retention and the oldest files above the size limit. Returns the number removed.</summary>
    public int Cleanup()
    {
        lock (_gate)
        {
            var removed = 0;
            try
            {
                var files = Scan();
                var now = _time.GetUtcNow();
                if (_maxAgeDays > 0)
                {
                    var cutoff = now.UtcDateTime.AddDays(-_maxAgeDays);
                    foreach (var file in files.Where(f => f.LastWriteTimeUtc < cutoff).ToList())
                    {
                        if (TryDelete(file))
                        {
                            removed++;
                        }
                    }
                }

                _total = Scan().Sum(f => f.Length);
                if (_maxBytes > 0 && _total > _maxBytes)
                {
                    removed += EnforceSize(0, null);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _total = -1;
            }

            return removed;
        }
    }

    private string ChooseFile(TelemetrySignal signal, DateTimeOffset now, string day, int incoming)
    {
        var part = _parts.TryGetValue((signal, day), out var known) ? known : 1;
        if (known == 0)
        {
            // First write of this signal/day in this process: continue with the highest existing part.
            part = 1;
            foreach (var file in Scan())
            {
                var match = FileNamePattern().Match(file.Name);
                if (match.Success && match.Groups["signal"].Value == signal.ToString().ToLowerInvariant() && match.Groups["date"].Value == day)
                {
                    part = Math.Max(part, match.Groups["part"].Success ? int.Parse(match.Groups["part"].Value, System.Globalization.CultureInfo.InvariantCulture) : 1);
                }
            }
        }

        var path = Path.Combine(Directory, FileNameFor(signal, now, part));
        var length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (length > 0 && length + incoming > _maxFileBytes)
        {
            part++;
            path = Path.Combine(Directory, FileNameFor(signal, now, part));
        }

        _parts[(signal, day)] = part;
        return path;
    }

    private List<FileInfo> Scan()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }

        return new DirectoryInfo(Directory).EnumerateFiles("*.jsonl").Where(f => FileNamePattern().IsMatch(f.Name)).ToList();
    }

    private int EnforceSize(long incoming, string? protectedFile)
    {
        var removed = 0;
        var files = Scan().OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
        // Keep the newest file of each signal (it is being written).
        var newest = files.GroupBy(f => FileNamePattern().Match(f.Name).Groups["signal"].Value).Select(g => g.Last().FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (_total + incoming <= _maxBytes)
            {
                break;
            }

            if (newest.Contains(file.FullName) || string.Equals(file.FullName, protectedFile, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var length = file.Length;
            if (TryDelete(file))
            {
                _total -= length;
                removed++;
            }
        }

        return removed;
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Records an error that happened before the record reached the store (for example while serialising).</summary>
    public void ReportError(string message)
    {
        lock (_gate)
        {
            Fail(message);
        }
    }

    private void Fail(string message)
    {
        Interlocked.Increment(ref _dropped);
        _lastError = message;
        _lastErrorAt = _time.GetUtcNow();
    }
}
