using System.Globalization;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.History;
using ComicBaeqqer.Web.Services;

namespace ComicBaeqqer.Web.Components.Settings;

/// <summary>German formatting helpers of the storage settings tab and the footer indicator (plan 07 section 7.1).</summary>
public static class StorageText
{
    private const double Kb = 1024d;
    private const double Mb = Kb * 1024;
    private const double Gb = Mb * 1024;

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Formats a byte count with the fitting unit ("3,2 GB", "512 MB", "0 B").</summary>
    public static string Bytes(long bytes)
    {
        var b = Math.Max(0, bytes);
        return b switch
        {
            >= (long)Gb => Number(b / Gb) + " GB",
            >= (long)Mb => Number(b / Mb) + " MB",
            >= (long)Kb => Number(b / Kb) + " KB",
            _ => b.ToString(German) + " B",
        };
    }

    /// <summary>"3,2 von 5 GB belegt"; unlimited limits read "3,2 GB belegt (unbegrenzt)".</summary>
    public static string Usage(long used, long limit)
    {
        if (limit <= 0)
        {
            return Bytes(used) + " belegt (unbegrenzt)";
        }

        var (divisor, unit) = limit switch
        {
            >= (long)Gb => (Gb, "GB"),
            >= (long)Mb => (Mb, "MB"),
            _ => (Kb, "KB"),
        };
        return $"{Number(Math.Max(0, used) / divisor)} von {Number(limit / divisor)} {unit} belegt";
    }

    /// <summary>Usage in percent (0 for unlimited), can exceed 100.</summary>
    public static double Percent(long used, long limit) => limit <= 0 ? 0 : used * 100d / limit;

    /// <summary>Bar width (0..100) for a usage.</summary>
    public static int BarPercent(long used, long limit) => (int)Math.Clamp(Math.Round(Percent(used, limit)), 0, 100);

    /// <summary>MB to the GB text of the input field ("5", "2,5").</summary>
    public static string MbToGbText(int mb) => (mb / 1024d).ToString("0.##", German);

    /// <summary>Parses a GB text ("5", "2,5", "2.5") to MB; null for invalid or negative input. 0 = unlimited.</summary>
    public static int? GbTextToMb(string? text)
    {
        var s = text?.Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(s) || !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var gb) || gb < 0 || double.IsInfinity(gb) || double.IsNaN(gb))
        {
            return null;
        }

        var mb = Math.Round(gb * 1024);
        return mb > int.MaxValue ? null : (int)mb;
    }

    /// <summary>German label of a usage row.</summary>
    public static string ActionLabel(HistoryArea area, ChangeAction action) => area == HistoryArea.Trash
        ? action == ChangeAction.Convert ? "Originale vor Konvertierung" : "Bilder und Dateien (" + HistoryText.Action(action) + ")"
        : HistoryText.Action(action);

    /// <summary>German summary of "Index aufräumen" ("3 Einträge entfernt. Übersprungen (nicht erreichbar): NAS.").</summary>
    public static string PruneSummary(IndexPruneResult result)
    {
        var text = result.Removed switch
        {
            0 => "Es gab nichts zu entfernen.",
            1 => "1 Eintrag einer fehlenden Datei entfernt.",
            var n => n.ToString(German) + " Einträge fehlender Dateien entfernt.",
        };
        return result.SkippedRoots.Count == 0
            ? text
            : text + " Übersprungen (nicht erreichbar): " + string.Join(", ", result.SkippedRoots) + ".";
    }

    /// <summary>Compact footer text, e.g. "Protokoll 3,2 von 5 GB belegt · Papierkorb 1 von 10 GB belegt".</summary>
    public static string Footer(ChangeLogUsage usage) =>
        $"Protokoll {Usage(usage.LogBytes, usage.LogLimitBytes)} · Papierkorb {Usage(usage.TrashBytes, usage.TrashLimitBytes)}";

    private static string Number(double value) => value.ToString("0.#", German);
}

/// <summary>File-system measuring and clearing of the cache directories shown in the storage tab.</summary>
public static class CacheStorage
{
    /// <summary>Total size of all files below a directory (0 if missing); unreadable entries are skipped.</summary>
    public static long DirectorySize(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        try
        {
            return new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Size of a SQLite database including its -wal and -shm companions (0 if missing).</summary>
    public static long DatabaseSize(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                var info = new FileInfo(file);
                total += info.Exists ? info.Length : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // measuring only
            }
        }

        return total;
    }

    /// <summary>Deletes everything inside a directory (the directory stays); entries still in use are skipped. Returns the number of entries not removed.</summary>
    public static int ClearDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        var failed = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory).ToList())
        {
            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.SetAttributes(entry, FileAttributes.Normal);
                    File.Delete(entry);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return failed;
    }
}

/// <summary>Asks for confirmation when saved settings would shrink the history limits (plan 07 section 7.1).</summary>
public static class StorageLimitGuard
{
    /// <summary>The limits as effective in a settings object (same rule as <see cref="IChangeLog.GetLimits"/>).</summary>
    public static ChangeLogLimits LimitsOf(HistorySettings h) => new(
        Math.Max(0, h.MaxLogSizeMb) * 1024L * 1024L,
        Math.Max(0, h.MaxTrashSizeMb) * 1024L * 1024L,
        h.DeleteOldEntries && h.MaxAgeDays > 0 ? TimeSpan.FromDays(h.MaxAgeDays) : null);

    /// <summary>True if the new limits are stricter than the old ones in any respect.</summary>
    public static bool IsReduction(ChangeLogLimits old, ChangeLogLimits next)
    {
        static bool Smaller(long a, long b) => a > 0 && (b == 0 || a < b); // 0 = unlimited
        return Smaller(next.MaxLogBytes, old.MaxLogBytes)
            || Smaller(next.MaxTrashBytes, old.MaxTrashBytes)
            || (next.MaxAge is { } n && (old.MaxAge is not { } o || n < o));
    }

    /// <summary>German confirmation text with the amount that would be deleted.</summary>
    public static string Message(ChangeLogCleanupResult preview) =>
        $"Mit den neuen Grenzen werden beim Aufräumen {preview.EntriesRemoved} Protokolleinträge ({StorageText.Bytes(preview.LogBytesFreed)}) und {preview.TrashEntriesEmptied} Papierkorb-Einträge ({StorageText.Bytes(preview.TrashBytesFreed)}) endgültig gelöscht, die ältesten zuerst. Fortfahren?";

    /// <summary>
    /// Returns whether saving may proceed (limits not reduced, nothing would be deleted, or the user confirmed) and whether the
    /// caller should run the cleanup after saving.
    /// </summary>
    public static async Task<(bool Proceed, bool CleanupRequired)> ConfirmAsync(IChangeLog log, HistorySettings current, HistorySettings next, IUiDialogService ui, CancellationToken cancellationToken)
    {
        var newLimits = LimitsOf(next);
        if (!IsReduction(LimitsOf(current), newLimits))
        {
            return (true, false);
        }

        var preview = await log.PreviewCleanupAsync(newLimits, cancellationToken).ConfigureAwait(false);
        if (!preview.Any)
        {
            return (true, false);
        }

        var ok = await ui.ConfirmAsync("Grenzen verkleinern", Message(preview), "Übernehmen und löschen", "Abbrechen", destructive: true).ConfigureAwait(false);
        return (ok, ok);
    }
}
