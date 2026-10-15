using System.Globalization;
using System.Text;
using Serilog.Events;

namespace ComicBaeqqer.Web.Logging;

/// <summary>Filtering and formatting of log entries for the log page (pure, unit tested).</summary>
public static class LogFilter
{
    /// <summary>Levels offered by the filter, most verbose first.</summary>
    public static IReadOnlyList<LogEventLevel> Levels { get; } =
        [LogEventLevel.Verbose, LogEventLevel.Debug, LogEventLevel.Information, LogEventLevel.Warning, LogEventLevel.Error, LogEventLevel.Fatal];

    /// <summary>German label of a level.</summary>
    public static string LevelLabel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "Ausführlich",
        LogEventLevel.Debug => "Debug",
        LogEventLevel.Information => "Information",
        LogEventLevel.Warning => "Warnung",
        LogEventLevel.Error => "Fehler",
        LogEventLevel.Fatal => "Kritisch",
        _ => level.ToString(),
    };

    /// <summary>Short level tag ("INF") used in the text export.</summary>
    public static string LevelTag(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "VRB",
        LogEventLevel.Debug => "DBG",
        LogEventLevel.Information => "INF",
        LogEventLevel.Warning => "WRN",
        LogEventLevel.Error => "ERR",
        LogEventLevel.Fatal => "FTL",
        _ => "???",
    };

    /// <summary>
    /// Entries at or above <paramref name="minimum"/> that contain <paramref name="search"/> (case-insensitive, in message, source or
    /// exception), oldest first, at most the last <paramref name="max"/> matches.
    /// </summary>
    public static IReadOnlyList<LogEntry> Apply(IEnumerable<LogEntry> entries, LogEventLevel minimum, string? search, int max = 2000)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var term = search?.Trim();
        var query = entries.Where(e => e.Level >= minimum);
        if (!string.IsNullOrEmpty(term))
        {
            query = query.Where(e =>
                e.Message.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (e.Source?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.Exception?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var list = query.ToList();
        return max > 0 && list.Count > max ? list.GetRange(list.Count - max, max) : list;
    }

    /// <summary>One line of the text export: "2026-10-15 12:00:00.123 INF [Source] message" plus the exception on following lines (UTC, invariant).</summary>
    public static string FormatLine(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = new StringBuilder();
        text.Append(entry.TimestampUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(LevelTag(entry.Level)).Append(' ');
        if (!string.IsNullOrEmpty(entry.Source))
        {
            text.Append('[').Append(entry.Source).Append("] ");
        }

        text.Append(entry.Message);
        if (!string.IsNullOrEmpty(entry.Exception))
        {
            text.Append('\n').Append(entry.Exception);
        }

        return text.ToString();
    }

    /// <summary>The text export of the given entries (one per line, newline separated).</summary>
    public static string FormatText(IEnumerable<LogEntry> entries) => string.Join("\n", entries.Select(FormatLine));
}
