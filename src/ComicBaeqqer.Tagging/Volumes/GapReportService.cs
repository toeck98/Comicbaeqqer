using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Volumes;

/// <summary>Default <see cref="IGapReportService"/>; exceptions live in table <c>gap_ignores</c> of <c>comicbaeqqer.db</c>.</summary>
public sealed partial class GapReportService : IGapReportService
{
    /// <summary>Component name in <c>schema_versions</c>.</summary>
    public const string Component = "gap-report";

    /// <summary>Migrations of the gap report component.</summary>
    public static IReadOnlyList<SchemaMigration> Migrations { get; } =
    [
        new(Component, 1, """
            CREATE TABLE gap_ignores (
              source_id TEXT NOT NULL,
              volume_id TEXT NOT NULL,
              kind TEXT NOT NULL,
              issue_norm TEXT NOT NULL,
              created_utc TEXT NOT NULL,
              PRIMARY KEY (source_id, volume_id, kind, issue_norm)
            );
            """),
    ];

    private const string KindIssue = "issue";
    private const string KindComplete = "complete";

    private readonly IAppDatabase _database;
    private readonly IMetadataSourceRegistry _sources;
    private readonly IProjectStore _projects;
    private readonly ILogger<GapReportService>? _logger;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    /// <summary>Creates the service (no I/O).</summary>
    public GapReportService(IAppDatabase database, IMetadataSourceRegistry sources, IProjectStore projects, ILogger<GapReportService>? logger = null)
    {
        _database = database;
        _sources = sources;
        _projects = projects;
        _logger = logger;
    }

    /// <summary>Extracts the numeric volume id from "4050-123", "123" or a Comic Vine volume URL; null if there is none.</summary>
    public static string? ParseVolumeId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = VolumeIdRegex().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var id = match.Groups["id"].Value.TrimStart('0');
        return id.Length > 0 ? id : null;
    }

    [GeneratedRegex(@"^(?:.*/)?(?:4050-)?(?<id>\d+)/?$", RegexOptions.CultureInvariant)]
    private static partial Regex VolumeIdRegex();

    private sealed record OwnedRow(FileLocation Location, string? VolumeId, string? Series, string? Issue, int? Year);

    /// <inheritdoc />
    public async Task<GapReport> BuildAsync(GapReportRequest request, IProgress<GapProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var rows = await ReadOwnedAsync(request, cancellationToken).ConfigureAwait(false);
        var ignores = await GetIgnoresAsync(cancellationToken).ConfigureAwait(false);

        var wanted = request.VolumeIds?.Select(ParseVolumeId).Where(id => id is not null).Select(id => id!).Distinct(StringComparer.Ordinal).ToList();
        var byVolume = rows.Where(r => r.VolumeId is not null).GroupBy(r => r.VolumeId!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var volumeIds = wanted is { Count: > 0 } ? wanted : byVolume.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

        var source = _sources.Find(request.SourceId);
        var series = new List<GapSeries>();
        var done = 0;
        foreach (var volumeId in volumeIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new GapProgress(done, volumeIds.Count, volumeId));
            byVolume.TryGetValue(volumeId, out var owned);
            series.Add(await BuildSeriesAsync(source, request, volumeId, owned ?? [], ignores, cancellationToken).ConfigureAwait(false));
            done++;
        }

        progress?.Report(new GapProgress(done, volumeIds.Count, string.Empty));
        series.Sort((a, b) =>
        {
            var byName = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return byName != 0 ? byName : string.CompareOrdinal(a.VolumeId, b.VolumeId);
        });
        var unassigned = rows.Where(r => r.VolumeId is null)
            .OrderBy(r => r.Location.RootName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Location.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(r => new GapUnassignedFile(r.Location, r.Series, r.Issue, r.Year)).ToList();
        return new GapReport(series, unassigned);
    }

    private async Task<GapSeries> BuildSeriesAsync(IMetadataSource? source, GapReportRequest request, string volumeId, List<OwnedRow> owned, IReadOnlyList<GapIgnore> ignores, CancellationToken ct)
    {
        var name = owned.Select(o => o.Series).Where(s => !string.IsNullOrWhiteSpace(s)).GroupBy(s => s!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var complete = ignores.Any(i => i.Issue is null && i.SourceId == request.SourceId && i.VolumeId == volumeId);
        var ignoredNumbers = ignores.Where(i => i.Issue is not null && i.SourceId == request.SourceId && i.VolumeId == volumeId).Select(i => i.Issue!).ToHashSet(StringComparer.Ordinal);
        var options = new MetadataRequestOptions { RefreshCache = request.RefreshFromSource };

        if (source is null)
        {
            return Failed(volumeId, name, complete, $"Metadata source '{request.SourceId}' is not available.");
        }

        IReadOnlyList<GenericMetadata> issues;
        try
        {
            issues = await source.FetchIssuesInSeriesAsync(volumeId, options, ct).ConfigureAwait(false);
            if (name is null)
            {
                name = (await source.FetchSeriesAsync(volumeId, MetadataRequestOptions.Default, ct).ConfigureAwait(false))?.Name;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Gap report: loading the issues of volume {VolumeId} failed.", volumeId);
            return Failed(volumeId, name, complete, $"Loading the issues of volume {volumeId} failed: {ex.Message}");
        }

        var ownedNumbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in owned)
        {
            if (IssueString.Normalize(row.Issue) is { } number)
            {
                ownedNumbers.Add(number);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var known = 0;
        var ownedCount = 0;
        var ignored = 0;
        var missing = new List<GapIssue>();
        foreach (var issue in issues)
        {
            var number = IssueString.Normalize(issue.Issue) ?? string.Empty;
            if (number.Length > 0 && !seen.Add(number))
            {
                continue; // duplicate number in the source list (variants): count once
            }

            known++;
            if (number.Length > 0 && ownedNumbers.Contains(number))
            {
                ownedCount++;
            }
            else if (number.Length > 0 && ignoredNumbers.Contains(number))
            {
                ignored++;
            }
            else
            {
                missing.Add(new GapIssue(number, string.IsNullOrWhiteSpace(issue.Title) ? null : issue.Title, CoverDate(issue), issue.IssueId));
            }
        }

        var unknown = ownedNumbers.Where(n => !seen.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (complete)
        {
            missing.Clear();
        }

        return new GapSeries
        {
            VolumeId = volumeId,
            Name = name ?? "Volume " + volumeId,
            Known = known,
            Owned = ownedCount,
            Ignored = ignored,
            MissingIssues = missing,
            UnknownOwned = unknown,
            MarkedComplete = complete,
            Status = complete ? GapSeriesStatus.MarkedComplete : missing.Count == 0 ? GapSeriesStatus.Complete : GapSeriesStatus.Gaps,
        };
    }

    private static GapSeries Failed(string volumeId, string? name, bool complete, string error) => new()
    {
        VolumeId = volumeId,
        Name = name ?? "Volume " + volumeId,
        MarkedComplete = complete,
        Status = GapSeriesStatus.Error,
        Error = error,
    };

    private static string? CoverDate(GenericMetadata issue)
    {
        if (issue.Year is not { } year || year <= 0)
        {
            return null;
        }

        var text = year.ToString("D4", CultureInfo.InvariantCulture);
        if (issue.Month is { } month && month is >= 1 and <= 12)
        {
            text += "-" + month.ToString("D2", CultureInfo.InvariantCulture);
            if (issue.Day is { } day && day is >= 1 and <= 31)
            {
                text += "-" + day.ToString("D2", CultureInfo.InvariantCulture);
            }
        }

        return text;
    }

    private async Task<List<OwnedRow>> ReadOwnedAsync(GapReportRequest request, CancellationToken ct)
    {
        if (request.ProjectId is not null)
        {
            // the project tables may not exist yet when no project was ever used (idempotent)
            await _database.EnsureSchemaAsync(ProjectStore.Migrations, ct).ConfigureAwait(false);
        }

        await using var connection = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var sql = new StringBuilder("SELECT root_name, relative_path, source_series_id, series, issue, year FROM metadata_index WHERE read_error IS NULL");
        if (request.ProjectId is { } projectId)
        {
            // files of one project: the item references (root + path key) select the index rows (the key columns use the same normalisation)
            sql.Append(" AND EXISTS (SELECT 1 FROM project_items pi WHERE pi.project_id = $project AND pi.root_name = metadata_index.root_name COLLATE NOCASE AND pi.path_key = metadata_index.path_key)");
            command.Parameters.AddWithValue("$project", projectId.ToString("D"));
        }
        else if (!string.IsNullOrEmpty(request.RootName))
        {
            sql.Append(" AND root_name = $root");
            command.Parameters.AddWithValue("$root", request.RootName);
            var folder = (request.FolderPath ?? string.Empty).Trim('/');
            if (folder.Length > 0)
            {
                sql.Append(" AND substr(relative_path, 1, $len) = $prefix");
                command.Parameters.AddWithValue("$prefix", folder + "/");
                command.Parameters.AddWithValue("$len", folder.Length + 1);
            }
        }

        command.CommandText = sql.ToString();
        var result = new List<OwnedRow>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var volume = ParseVolumeId(reader.IsDBNull(2) ? null : reader.GetString(2));
            result.Add(new OwnedRow(
                new FileLocation(reader.GetString(0), reader.GetString(1)),
                volume,
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task SetIssueIgnoredAsync(string sourceId, string volumeId, string issueNumber, bool ignored, CancellationToken cancellationToken)
    {
        var number = IssueString.Normalize(issueNumber) ?? throw new ArgumentException("The issue number must not be empty.", nameof(issueNumber));
        await SetAsync(sourceId, volumeId, KindIssue, number, ignored, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task SetSeriesCompleteAsync(string sourceId, string volumeId, bool complete, CancellationToken cancellationToken)
        => SetAsync(sourceId, volumeId, KindComplete, string.Empty, complete, cancellationToken);

    private async Task SetAsync(string sourceId, string volumeId, string kind, string issue, bool on, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var volume = ParseVolumeId(volumeId) ?? throw new ArgumentException("Invalid volume id.", nameof(volumeId));
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = on
            ? "INSERT OR IGNORE INTO gap_ignores (source_id, volume_id, kind, issue_norm, created_utc) VALUES ($s, $v, $k, $i, $c)"
            : "DELETE FROM gap_ignores WHERE source_id = $s AND volume_id = $v AND kind = $k AND issue_norm = $i";
        command.Parameters.AddWithValue("$s", sourceId);
        command.Parameters.AddWithValue("$v", volume);
        command.Parameters.AddWithValue("$k", kind);
        command.Parameters.AddWithValue("$i", issue);
        if (on)
        {
            command.Parameters.AddWithValue("$c", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GapIgnore>> GetIgnoresAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id, volume_id, kind, issue_norm FROM gap_ignores ORDER BY source_id, volume_id, kind, issue_norm";
        var result = new List<GapIgnore>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new GapIgnore(reader.GetString(0), reader.GetString(1), reader.GetString(2) == KindComplete ? null : reader.GetString(3)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task ExportCsvAsync(GapReport report, Stream target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(target);
        var text = new StringBuilder();
        text.Append("Series;VolumeId;Number;Title;CoverDate;IssueId\r\n");
        foreach (var series in report.Series)
        {
            foreach (var issue in series.MissingIssues)
            {
                text.Append(Csv(series.Name)).Append(';').Append(Csv(series.VolumeId)).Append(';').Append(Csv(issue.Number)).Append(';')
                    .Append(Csv(issue.Title)).Append(';').Append(Csv(issue.CoverDate)).Append(';').Append(Csv(issue.IssueId)).Append("\r\n");
            }
        }

        var encoding = new UTF8Encoding(true);
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text.ToString())).ToArray();
        await target.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Neutralise spreadsheet formulas, then quote when needed.
        if (value[0] is '=' or '+' or '@' or '\t' or '\r' || (value[0] == '-' && value.Length > 1 && !char.IsAsciiDigit(value[1])))
        {
            value = "'" + value;
        }

        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <inheritdoc />
    public string ExportText(GapReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        foreach (var series in report.Series.Where(s => s.Missing > 0))
        {
            text.Append(series.Name).Append(" (").Append(series.Missing.ToString(CultureInfo.InvariantCulture)).Append(" missing): ")
                .AppendJoin(", ", series.MissingIssues.Select(i => "#" + (i.Number.Length == 0 ? "?" : i.Number))).Append('\n');
        }

        return text.ToString();
    }

    /// <inheritdoc />
    public async Task<Project> CreateProjectAsync(GapReport report, string name, string? owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var placeholders = new List<(ProjectPlaceholder Placeholder, int SortOrder)>();
        foreach (var series in report.Series)
        {
            foreach (var issue in series.MissingIssues)
            {
                var year = issue.CoverDate is { Length: >= 4 } date ? date[..4] : null;
                placeholders.Add((new ProjectPlaceholder(series.Name, issue.Number.Length == 0 ? null : issue.Number, null, year,
                    [new ReadingListDatabaseRef("CV", series.VolumeId, issue.IssueId)]), placeholders.Count));
            }
        }

        if (placeholders.Count == 0)
        {
            throw new InvalidOperationException("There are no missing issues to create placeholders for.");
        }

        var project = await _projects.CreateAsync(name.Trim(), "Gap report", owner, false, cancellationToken).ConfigureAwait(false);
        await _projects.AddPlaceholdersAsync(project.Id, placeholders, cancellationToken).ConfigureAwait(false);
        return project;
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_schemaReady)
            {
                await _database.EnsureSchemaAsync(Migrations, ct).ConfigureAwait(false);
                _schemaReady = true;
            }
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
