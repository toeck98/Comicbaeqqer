#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using System.Text;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Volumes;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Data;

// Plan 07 7.3: gap report per series (known/owned/missing, ignores, unassigned files, export, placeholder project).
public sealed class GapReportServiceTests : IDisposable
{
    private readonly string _base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-gap-" + Guid.NewGuid().ToString("N")));
    private readonly AppDatabase _database;
    private readonly IMetadataSource _source = Substitute.For<IMetadataSource>();
    private readonly IProjectStore _projects = Substitute.For<IProjectStore>();
    private readonly GapReportService _service;
    private int _row;

    public GapReportServiceTests()
    {
        Directory.CreateDirectory(_base);
        var paths = new AppPaths(_base, _base);
        paths.EnsureCreated();
        _database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        _database.EnsureSchemaAsync(AppDatabaseSchema.MetadataIndex, CancellationToken.None).GetAwaiter().GetResult();
        _source.Id.Returns("comicvine");
        var registry = Substitute.For<IMetadataSourceRegistry>();
        registry.Find("comicvine").Returns(_source);
        _service = new GapReportService(_database, registry, _projects, NullLogger<GapReportService>.Instance);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_base, true);
        }
        catch (IOException)
        {
        }
    }

    private void Own(string? volumeId, string series, string? issue, string root = "Lib", string folder = "A", int? year = null, string? readError = null)
    {
        using var connection = _database.OpenConnectionAsync(CancellationToken.None).GetAwaiter().GetResult();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO metadata_index (root_name, relative_path, path_key, file_size, mtime_utc, format, series, issue, year, source_series_id, read_error, indexed_utc)
            VALUES ($r, $p, $p, 1, '2026-01-01', 'Zip', $s, $i, $y, $v, $e, '2026-01-01')
            """;
        command.Parameters.AddWithValue("$r", root);
        command.Parameters.AddWithValue("$p", $"{folder}/f{_row++}.cbz");
        command.Parameters.AddWithValue("$s", series);
        command.Parameters.AddWithValue("$i", (object?)issue ?? DBNull.Value);
        command.Parameters.AddWithValue("$y", (object?)year ?? DBNull.Value);
        command.Parameters.AddWithValue("$v", (object?)volumeId ?? DBNull.Value);
        command.Parameters.AddWithValue("$e", (object?)readError ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static GenericMetadata CvIssue(string number, string? title = null, int? year = null, int? month = null, int? day = null, string? id = null)
        => new() { Issue = number, Title = title, Year = year, Month = month, Day = day, IssueId = id ?? "9" + number };

    private void Cv(string volume, params GenericMetadata[] issues)
        => _source.FetchIssuesInSeriesAsync(volume, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(issues);

    [Theory]
    [InlineData("4050-123", "123")]
    [InlineData("123", "123")]
    [InlineData("https://comicvine.gamespot.com/batman/4050-123/", "123")]
    [InlineData("https://comicvine.gamespot.com/api/volume/4050-123", "123")]
    [InlineData(" 0045 ", "45")]
    [InlineData("abc", null)]
    [InlineData("0", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseVolumeIdAcceptsIdsAndUrls(string? text, string? expected) => Assert.Equal(expected, GapReportService.ParseVolumeId(text));

    [Fact]
    public async Task CountsKnownOwnedAndMissingWithNormalisedNumbers()
    {
        Cv("10", CvIssue("1"), CvIssue("2"), CvIssue("3", "Third", 2020, 5, 17), CvIssue("4", null, 2020, 6), CvIssue("5", null, 2021));
        Own("10", "Batman", "001");
        Own("10", "Batman", "2.0");
        Own("10", "Batman", "5");

        var report = await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None);

        var series = Assert.Single(report.Series);
        Assert.Equal("Batman", series.Name);
        Assert.Equal((5, 3, 0, 2), (series.Known, series.Owned, series.Ignored, series.Missing));
        Assert.Equal(["3", "4"], series.MissingIssues.Select(i => i.Number));
        Assert.Equal(("Third", "2020-05-17", "93"), (series.MissingIssues[0].Title, series.MissingIssues[0].CoverDate, series.MissingIssues[0].IssueId));
        Assert.Equal("2020-06", series.MissingIssues[1].CoverDate);
        Assert.Equal(GapSeriesStatus.Gaps, series.Status);
        Assert.Equal(2, report.TotalMissing);
    }

    [Fact]
    public async Task CompleteSeriesHasNoGaps()
    {
        Cv("10", CvIssue("1"), CvIssue("2"));
        Own("10", "X", "1");
        Own("10", "X", "02");
        Own("10", "X", "2");

        var series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);

        Assert.Equal(GapSeriesStatus.Complete, series.Status);
        Assert.Equal((2, 2, 0), (series.Known, series.Owned, series.Missing));
    }

    [Fact]
    public async Task OwnedNumbersUnknownToTheSourceAreListed()
    {
        Cv("10", CvIssue("1"));
        Own("10", "X", "1");
        Own("10", "X", "7");

        var series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);

        Assert.Equal(["7"], series.UnknownOwned);
        Assert.Equal(1, series.Owned);
    }

    [Fact]
    public async Task IgnoredIssuesAreNotMissingAndRestoreWhenUnmarked()
    {
        Cv("10", CvIssue("1"), CvIssue("2"), CvIssue("3"));
        Own("10", "X", "1");
        await _service.SetIssueIgnoredAsync("comicvine", "4050-10", "02", true, CancellationToken.None);

        var series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);
        Assert.Equal((3, 1, 1), (series.Known, series.Owned, series.Ignored));
        Assert.Equal(["3"], series.MissingIssues.Select(i => i.Number));
        Assert.Equal([new GapIgnore("comicvine", "10", "2")], await _service.GetIgnoresAsync(CancellationToken.None));

        await _service.SetIssueIgnoredAsync("comicvine", "10", "2.0", false, CancellationToken.None);
        series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);
        Assert.Equal(2, series.Missing);
        Assert.Empty(await _service.GetIgnoresAsync(CancellationToken.None));
    }

    [Fact]
    public async Task OwningAnIgnoredIssueCountsAsOwned()
    {
        Cv("10", CvIssue("1"));
        Own("10", "X", "1");
        await _service.SetIssueIgnoredAsync("comicvine", "10", "1", true, CancellationToken.None);

        var series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);

        Assert.Equal((1, 0), (series.Owned, series.Ignored));
    }

    [Fact]
    public async Task SeriesMarkedCompleteReportsNoMissingIssues()
    {
        Cv("10", CvIssue("1"), CvIssue("2"));
        Own("10", "X", "1");
        await _service.SetSeriesCompleteAsync("comicvine", "10", true, CancellationToken.None);
        await _service.SetSeriesCompleteAsync("comicvine", "10", true, CancellationToken.None); // idempotent

        var series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);
        Assert.Equal(GapSeriesStatus.MarkedComplete, series.Status);
        Assert.True(series.MarkedComplete);
        Assert.Equal(0, series.Missing);
        Assert.Equal([new GapIgnore("comicvine", "10", null)], await _service.GetIgnoresAsync(CancellationToken.None));

        await _service.SetSeriesCompleteAsync("comicvine", "10", false, CancellationToken.None);
        Assert.Equal(1, Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series).Missing);
    }

    [Fact]
    public async Task FilesWithoutVolumeIdAreListedAsNotAssignable()
    {
        Cv("10", CvIssue("1"));
        Own("10", "X", "1");
        Own(null, "Loose", "4", "Lib", "B", 1999);
        Own("", "Blank", "5", "Lib2", "A");
        Own("not-a-number", "Junk", "6", "Lib", "A");

        var report = await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None);

        Assert.Single(report.Series);
        Assert.Equal(3, report.Unassigned.Count);
        Assert.Equal(["Junk", "Loose", "Blank"], report.Unassigned.Select(u => u.Series));
        Assert.Equal(1999, report.Unassigned.Single(u => u.Series == "Loose").Year);
    }

    [Fact]
    public async Task FilesWithReadErrorsAreNotCounted()
    {
        Cv("10", CvIssue("1"));
        Own("10", "X", "1", readError: "corrupt");

        var report = await _service.BuildAsync(new GapReportRequest { VolumeIds = ["10"] }, null, CancellationToken.None);

        Assert.Equal(0, Assert.Single(report.Series).Owned);
        Assert.Empty(report.Unassigned);
    }

    [Fact]
    public async Task ManualVolumeIdWithoutOwnedFilesListsEverythingAndUsesSourceName()
    {
        Cv("77", CvIssue("1"), CvIssue("2"));
        _source.FetchSeriesAsync("77", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new ComicSeries { Id = "77", Name = "Sandman" });

        var report = await _service.BuildAsync(new GapReportRequest { VolumeIds = ["https://comicvine.gamespot.com/sandman/4050-77/"] }, null, CancellationToken.None);

        var series = Assert.Single(report.Series);
        Assert.Equal(("Sandman", 2, 0, 2), (series.Name, series.Known, series.Owned, series.Missing));
    }

    [Fact]
    public async Task ExplicitVolumeRestrictsTheReport()
    {
        Cv("10", CvIssue("1"));
        Cv("11", CvIssue("1"));
        Own("10", "A", "1");
        Own("11", "B", "1");

        var report = await _service.BuildAsync(new GapReportRequest { VolumeIds = ["11", "4050-11", "x"] }, null, CancellationToken.None);

        Assert.Equal("B", Assert.Single(report.Series).Name);
    }

    [Fact]
    public async Task ScopeRestrictsToRootAndFolder()
    {
        Cv("10", CvIssue("1"), CvIssue("2"));
        Cv("11", CvIssue("1"));
        Own("10", "A", "1", "Lib", "Marvel");
        Own("10", "A", "2", "Lib", "Marvel2"); // prefix must be followed by '/'
        Own("11", "B", "1", "Lib2", "Marvel");
        Own(null, "C", "9", "Lib", "Marvel/Sub");

        var report = await _service.BuildAsync(new GapReportRequest { RootName = "Lib", FolderPath = "Marvel" }, null, CancellationToken.None);

        var series = Assert.Single(report.Series);
        Assert.Equal((1, 1), (series.Owned, series.Missing));
        Assert.Equal("C", Assert.Single(report.Unassigned).Series);

        var root = await _service.BuildAsync(new GapReportRequest { RootName = "Lib2" }, null, CancellationToken.None);
        Assert.Equal("B", Assert.Single(root.Series).Name);
    }

    [Fact]
    public async Task ProjectScopeOnlyCountsTheFilesOfThatProject()
    {
        Cv("10", CvIssue("1"), CvIssue("2"), CvIssue("3"));
        Own("10", "A", "1", folder: "P"); // f0 (in the project)
        Own("10", "A", "2", folder: "P"); // f1 (in the project)
        Own("10", "A", "3", folder: "Q"); // f2 (not in the project)
        Own(null, "Loose", "7", folder: "Q"); // f3 (not in the project)
        var projectId = Guid.NewGuid();
        await _database.EnsureSchemaAsync(ProjectStore.Migrations, CancellationToken.None);
        using (var connection = await _database.OpenConnectionAsync(CancellationToken.None))
        {
            using var project = connection.CreateCommand();
            project.CommandText = "INSERT INTO projects (id, name, shared, created_utc, modified_utc) VALUES ($id, 'P', 1, '2026-01-01', '2026-01-01')";
            project.Parameters.AddWithValue("$id", projectId.ToString("D"));
            project.ExecuteNonQuery();
            foreach (var file in new[] { "P/f0.cbz", "P/f1.cbz" })
            {
                using var item = connection.CreateCommand();
                item.CommandText = "INSERT INTO project_items (item_id, project_id, root_name, relative_path, path_key, sort_order, added_utc) VALUES ($i, $p, 'lib', $f, $f, 0, '2026-01-01')";
                item.Parameters.AddWithValue("$i", Guid.NewGuid().ToString("D"));
                item.Parameters.AddWithValue("$p", projectId.ToString("D"));
                item.Parameters.AddWithValue("$f", file);
                item.ExecuteNonQuery();
            }
        }

        var report = await _service.BuildAsync(new GapReportRequest { ProjectId = projectId }, null, CancellationToken.None);

        var series = Assert.Single(report.Series);
        Assert.Equal((3, 2, 1), (series.Known, series.Owned, series.Missing));
        Assert.Equal("3", Assert.Single(series.MissingIssues).Number);
        Assert.Empty(report.Unassigned);
    }

    [Fact]
    public async Task RefreshOptionIsPassedToTheSource()
    {
        Cv("10", CvIssue("1"));
        Own("10", "A", "1");

        await _service.BuildAsync(new GapReportRequest { RefreshFromSource = true }, null, CancellationToken.None);
        await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None);

        await _source.Received(1).FetchIssuesInSeriesAsync("10", Arg.Is<MetadataRequestOptions>(o => o.RefreshCache), Arg.Any<CancellationToken>());
        await _source.Received(1).FetchIssuesInSeriesAsync("10", Arg.Is<MetadataRequestOptions>(o => !o.RefreshCache), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SourceFailureIsIsolatedPerVolume()
    {
        Own("10", "Bad", "1");
        Own("11", "Good", "1");
        _source.FetchIssuesInSeriesAsync("10", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns<Task<IReadOnlyList<GenericMetadata>>>(_ => throw new InvalidOperationException("boom"));
        Cv("11", CvIssue("1"));

        var report = await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None);

        var bad = report.Series.Single(s => s.Name == "Bad");
        Assert.Equal(GapSeriesStatus.Error, bad.Status);
        Assert.Contains("boom", bad.Error);
        Assert.Equal(GapSeriesStatus.Complete, report.Series.Single(s => s.Name == "Good").Status);
    }

    [Fact]
    public async Task MissingSourceYieldsErrorRows()
    {
        Own("10", "A", "1");
        var registry = Substitute.For<IMetadataSourceRegistry>();
        registry.Find(Arg.Any<string>()).Returns((IMetadataSource?)null);
        var service = new GapReportService(_database, registry, _projects);

        var series = Assert.Single((await service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);

        Assert.Equal(GapSeriesStatus.Error, series.Status);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        Own("10", "A", "1");
        Cv("10", CvIssue("1"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.BuildAsync(new GapReportRequest(), null, cts.Token));
    }

    [Fact]
    public async Task ProgressIsReported()
    {
        Cv("10", CvIssue("1"));
        Cv("11", CvIssue("1"));
        Own("10", "A", "1");
        Own("11", "B", "1");
        var reports = new List<GapProgress>();

        await _service.BuildAsync(new GapReportRequest(), new Progress0(reports.Add), CancellationToken.None);

        Assert.Equal(2, reports[^1].Done);
        Assert.Equal(2, reports[^1].Total);
    }

    [Fact]
    public async Task DuplicateSourceNumbersCountOnce()
    {
        Cv("10", CvIssue("1"), CvIssue("1", "Variant"), CvIssue("2"));
        Own("10", "A", "1");

        var series = Assert.Single((await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None)).Series);

        Assert.Equal((2, 1, 1), (series.Known, series.Owned, series.Missing));
    }

    [Fact]
    public async Task ExportsCsvAndText()
    {
        Cv("10", CvIssue("1", "One; \"quoted\"", 2020), CvIssue("2", "=cmd", 2021, 3), CvIssue("3"));
        Own("10", "Bat;man", "3");
        var report = await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None);

        using var stream = new MemoryStream();
        await _service.ExportCsvAsync(report, stream, CancellationToken.None);
        var bytes = stream.ToArray();

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Series;VolumeId;Number;Title;CoverDate;IssueId", lines[0]);
        Assert.Equal("\"Bat;man\";10;1;\"One; \"\"quoted\"\"\";2020;91", lines[1]);
        Assert.Equal("\"Bat;man\";10;2;'=cmd;2021-03;92", lines[2]);
        Assert.Equal(3, lines.Length);
        Assert.Equal("Bat;man (2 missing): #1, #2\n", _service.ExportText(report));
    }

    [Fact]
    public async Task EmptyReportExportsOnlyTheHeader()
    {
        using var stream = new MemoryStream();
        await _service.ExportCsvAsync(new GapReport([], []), stream, CancellationToken.None);

        Assert.Equal("Series;VolumeId;Number;Title;CoverDate;IssueId\r\n", Encoding.UTF8.GetString(stream.ToArray()).TrimStart('﻿'));
        Assert.Equal(string.Empty, _service.ExportText(new GapReport([], [])));
    }

    [Fact]
    public async Task CreatesProjectWithPlaceholdersForMissingIssues()
    {
        Cv("10", CvIssue("1", null, 2020, 1), CvIssue("2", null, 2021), CvIssue("3"));
        Own("10", "Batman", "1");
        var report = await _service.BuildAsync(new GapReportRequest(), null, CancellationToken.None);
        var project = new Project { Id = Guid.NewGuid(), Name = "Lücken" };
        _projects.CreateAsync("Lücken", Arg.Any<string?>(), "tim", false, Arg.Any<CancellationToken>()).Returns(project);
        IReadOnlyList<(ProjectPlaceholder Placeholder, int SortOrder)>? captured = null;
        await _projects.AddPlaceholdersAsync(project.Id, Arg.Do<IReadOnlyList<(ProjectPlaceholder, int)>>(p => captured = p), Arg.Any<CancellationToken>());

        var created = await _service.CreateProjectAsync(report, " Lücken ", "tim", CancellationToken.None);

        Assert.Equal(project.Id, created.Id);
        Assert.NotNull(captured);
        Assert.Equal([0, 1], captured.Select(c => c.SortOrder));
        var first = captured[0].Placeholder;
        Assert.Equal(("Batman", "2", null, "2021"), (first.Series, first.Number, first.Volume, first.Year));
        Assert.Equal(new ReadingListDatabaseRef("CV", "10", "92"), Assert.Single(first.Databases));
        Assert.Equal(("3", null), (captured[1].Placeholder.Number, captured[1].Placeholder.Year));
    }

    [Fact]
    public async Task CreatingAProjectWithoutMissingIssuesFails()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateProjectAsync(new GapReport([], []), "x", null, CancellationToken.None));
        await _projects.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default, default, default);
    }

    [Fact]
    public async Task InvalidArgumentsAreRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SetIssueIgnoredAsync("comicvine", "10", " ", true, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SetSeriesCompleteAsync("comicvine", "abc", true, CancellationToken.None));
    }

    private sealed class Progress0(Action<GapProgress> action) : IProgress<GapProgress>
    {
        public void Report(GapProgress value) => action(value);
    }
}
