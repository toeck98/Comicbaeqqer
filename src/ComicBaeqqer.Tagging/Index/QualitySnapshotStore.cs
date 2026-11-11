using System.Globalization;
using ComicBaeqqer.Tagging.Data;

namespace ComicBaeqqer.Tagging.Index;

/// <summary>One week of the quality history: counts per check at the last measurement of that week.</summary>
/// <param name="WeekStart">Monday of the week (UTC).</param>
/// <param name="Counts">Affected files per check id; <see cref="QualitySnapshots.AnyProblem"/> is the number of files with at least one problem.</param>
/// <param name="Total">Indexed files at that time.</param>
public sealed record QualityWeek(DateOnly WeekStart, IReadOnlyDictionary<string, int> Counts, int Total);

/// <summary>Weekly snapshots of the quality dashboard numbers for the whole library (plan 15 15.8, "Verlauf").</summary>
public interface IQualitySnapshotStore
{
    /// <summary>Stores the numbers for the week of <paramref name="moment"/>; an earlier measurement of the same week is replaced.</summary>
    Task RecordAsync(DateTimeOffset moment, IReadOnlyDictionary<string, int> counts, int total, CancellationToken cancellationToken);

    /// <summary>The last <paramref name="weeks"/> weeks that have a measurement, oldest first.</summary>
    Task<IReadOnlyList<QualityWeek>> GetHistoryAsync(int weeks, CancellationToken cancellationToken);
}

/// <summary>Helpers of the quality history.</summary>
public static class QualitySnapshots
{
    /// <summary>Pseudo check id holding the number of files with at least one problem.</summary>
    public const string AnyProblem = "_any";

    /// <summary>Monday of the week (UTC) a moment belongs to.</summary>
    public static DateOnly WeekStart(DateTimeOffset moment)
    {
        var day = DateOnly.FromDateTime(moment.UtcDateTime);
        var back = ((int)day.DayOfWeek + 6) % 7; // Monday = 0
        return day.AddDays(-back);
    }
}

/// <summary>Default <see cref="IQualitySnapshotStore"/> (component "quality-snapshots" of <c>comicbaeqqer.db</c>).</summary>
public sealed class QualitySnapshotStore(IAppDatabase database) : IQualitySnapshotStore
{
    /// <summary>Component name.</summary>
    public const string Component = "quality-snapshots";

    /// <summary>Migrations of the weekly snapshots.</summary>
    public static readonly IReadOnlyList<SchemaMigration> Migrations =
    [
        new(Component, 1, """
            CREATE TABLE quality_snapshots (
              week_start TEXT NOT NULL,
              check_id TEXT NOT NULL,
              problem_count INTEGER NOT NULL,
              total_files INTEGER NOT NULL,
              recorded_utc TEXT NOT NULL,
              PRIMARY KEY (week_start, check_id)
            );
            """),
    ];

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <inheritdoc />
    public async Task RecordAsync(DateTimeOffset moment, IReadOnlyDictionary<string, int> counts, int total, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(counts);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var week = QualitySnapshots.WeekStart(moment).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (Microsoft.Data.Sqlite.SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM quality_snapshots WHERE week_start = $w";
            delete.Parameters.AddWithValue("$w", week);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var (check, count) in counts)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO quality_snapshots(week_start, check_id, problem_count, total_files, recorded_utc) VALUES($w, $c, $n, $t, $r)";
            insert.Parameters.AddWithValue("$w", week);
            insert.Parameters.AddWithValue("$c", check);
            insert.Parameters.AddWithValue("$n", count);
            insert.Parameters.AddWithValue("$t", total);
            insert.Parameters.AddWithValue("$r", moment.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<QualityWeek>> GetHistoryAsync(int weeks, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var byWeek = new SortedDictionary<DateOnly, (Dictionary<string, int> Counts, int Total)>();
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT week_start, check_id, problem_count, total_files FROM quality_snapshots ORDER BY week_start";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!DateOnly.TryParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var week))
            {
                continue;
            }

            if (!byWeek.TryGetValue(week, out var entry))
            {
                entry = ([], 0);
            }

            entry.Counts[reader.GetString(1)] = reader.GetInt32(2);
            byWeek[week] = (entry.Counts, reader.GetInt32(3));
        }

        return [.. byWeek.TakeLast(Math.Max(1, weeks)).Select(p => new QualityWeek(p.Key, p.Value.Counts, p.Value.Total))];
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_schemaReady)
            {
                await database.EnsureSchemaAsync(Migrations, cancellationToken).ConfigureAwait(false);
                _schemaReady = true;
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
