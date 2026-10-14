using Serilog.Core;
using Serilog.Events;

namespace Comicbaecker.Web.Logging;

/// <summary>One captured log event (for the log page, spec 08 §10.2 port).</summary>
/// <param name="Sequence">Monotonic sequence number.</param>
/// <param name="TimestampUtc">Time.</param>
/// <param name="Level">Level.</param>
/// <param name="Source">SourceContext (logger name).</param>
/// <param name="Message">Rendered message (API keys must already be redacted by the logging code, T16).</param>
/// <param name="Exception">Exception text or null.</param>
public sealed record LogEntry(long Sequence, DateTimeOffset TimestampUtc, LogEventLevel Level, string? Source, string Message, string? Exception);

/// <summary>
/// Bounded ring buffer of recent log events (no unbounded growth, GM-40). Thread-safe singleton; complete implementation
/// (owned by web-explorer-editor, which may extend it).
/// </summary>
public interface ILogBuffer
{
    /// <summary>Capacity.</summary>
    int Capacity { get; }

    /// <summary>Snapshot of the buffered entries, oldest first.</summary>
    IReadOnlyList<LogEntry> GetEntries();

    /// <summary>Raised after an entry was added (on the logging thread; UI must InvokeAsync and throttle).</summary>
    event Action<LogEntry>? EntryAdded;

    /// <summary>Adds an entry.</summary>
    void Add(LogEntry entry);

    /// <summary>Next sequence number.</summary>
    long NextSequence();
}

/// <summary>Default <see cref="ILogBuffer"/>.</summary>
public sealed class InMemoryLogBuffer : ILogBuffer
{
    private readonly LogEntry?[] _items;
    private readonly Lock _lock = new();
    private int _start;
    private int _count;
    private long _sequence;

    /// <summary>Creates a buffer with the given capacity (default 10 000).</summary>
    public InMemoryLogBuffer(int capacity = 10_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _items = new LogEntry?[capacity];
    }

    /// <inheritdoc />
    public int Capacity { get; }

    /// <inheritdoc />
    public event Action<LogEntry>? EntryAdded;

    /// <inheritdoc />
    public long NextSequence() => Interlocked.Increment(ref _sequence);

    /// <inheritdoc />
    public void Add(LogEntry entry)
    {
        lock (_lock)
        {
            var index = (_start + _count) % Capacity;
            _items[index] = entry;
            if (_count < Capacity)
            {
                _count++;
            }
            else
            {
                _start = (_start + 1) % Capacity;
            }
        }

        EntryAdded?.Invoke(entry);
    }

    /// <inheritdoc />
    public IReadOnlyList<LogEntry> GetEntries()
    {
        lock (_lock)
        {
            var result = new List<LogEntry>(_count);
            for (var i = 0; i < _count; i++)
            {
                result.Add(_items[(_start + i) % Capacity]!);
            }

            return result;
        }
    }
}

/// <summary>Serilog sink writing into an <see cref="ILogBuffer"/>.</summary>
public sealed class InMemoryLogSink : ILogEventSink
{
    private readonly ILogBuffer _buffer;

    /// <summary>Creates the sink.</summary>
    public InMemoryLogSink(ILogBuffer buffer)
    {
        _buffer = buffer;
    }

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        var source = logEvent.Properties.TryGetValue("SourceContext", out var value) && value is ScalarValue { Value: string s } ? s : null;
        _buffer.Add(new LogEntry(
            _buffer.NextSequence(),
            logEvent.Timestamp,
            logEvent.Level,
            source,
            logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture),
            logEvent.Exception?.ToString()));
    }
}
