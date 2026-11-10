using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Tagging.Volumes;

/// <summary>Which part of the collection a gap report covers (docs/plans/07 section 7.3).</summary>
public sealed record GapReportRequest
{
    /// <summary>Explicit Comic Vine volume ids (ids or URLs); null or empty = every volume found in the metadata index (restricted by the scope).</summary>
    public IReadOnlyList<string>? VolumeIds { get; init; }

    /// <summary>Restricts the owned files to this root (null = all roots).</summary>
    public string? RootName { get; init; }

    /// <summary>Restricts the owned files to this folder inside <see cref="RootName"/> ('/' separated, empty = whole root).</summary>
    public string? FolderPath { get; init; }

    /// <summary>
    /// Restricts the owned files to the files of this manual project (placeholders are ignored). Takes precedence over
    /// <see cref="RootName"/> / <see cref="FolderPath"/>.
    /// </summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Reload the issue lists from the source instead of the cache.</summary>
    public bool RefreshFromSource { get; init; }

    /// <summary>Source id, default Comic Vine.</summary>
    public string SourceId { get; init; } = "comicvine";
}

/// <summary>Coverage state of one series.</summary>
public enum GapSeriesStatus
{
    /// <summary>Every known (not ignored) issue is owned.</summary>
    Complete,

    /// <summary>Issues are missing.</summary>
    Gaps,

    /// <summary>The user marked the series as completed; missing issues are not reported.</summary>
    MarkedComplete,

    /// <summary>The issue list could not be loaded.</summary>
    Error,
}

/// <summary>A known issue of a volume that is not in the collection.</summary>
/// <param name="Number">Normalised issue number.</param>
/// <param name="Title">Issue title.</param>
/// <param name="CoverDate">Cover date as yyyy, yyyy-MM or yyyy-MM-dd (null if unknown).</param>
/// <param name="IssueId">Source issue id.</param>
public sealed record GapIssue(string Number, string? Title, string? CoverDate, string? IssueId);

/// <summary>Gap report row of one volume.</summary>
public sealed record GapSeries
{
    /// <summary>Source volume id.</summary>
    public required string VolumeId { get; init; }

    /// <summary>Series name (from the owned files or the source).</summary>
    public required string Name { get; init; }

    /// <summary>Number of issues the source knows.</summary>
    public int Known { get; init; }

    /// <summary>Number of known issues that are in the collection.</summary>
    public int Owned { get; init; }

    /// <summary>Number of known issues marked as deliberately not collected (not counted as missing).</summary>
    public int Ignored { get; init; }

    /// <summary>Number of missing issues (known, not owned, not ignored; 0 when the series is marked complete).</summary>
    public int Missing => MissingIssues.Count;

    /// <summary>The missing issues in source order.</summary>
    public IReadOnlyList<GapIssue> MissingIssues { get; init; } = [];

    /// <summary>Owned numbers that the source does not list.</summary>
    public IReadOnlyList<string> UnknownOwned { get; init; } = [];

    /// <summary>State.</summary>
    public GapSeriesStatus Status { get; init; }

    /// <summary>Error text if the list could not be loaded (English).</summary>
    public string? Error { get; init; }

    /// <summary>The series is marked as completed.</summary>
    public bool MarkedComplete { get; init; }
}

/// <summary>An owned file that has no volume id and so cannot be compared.</summary>
/// <param name="Location">File.</param>
/// <param name="Series">Series tag.</param>
/// <param name="Issue">Issue tag.</param>
/// <param name="Year">Year tag.</param>
public sealed record GapUnassignedFile(FileLocation Location, string? Series, string? Issue, int? Year);

/// <summary>Result of <see cref="IGapReportService.BuildAsync"/>.</summary>
/// <param name="Series">One row per volume.</param>
/// <param name="Unassigned">Files without a volume id.</param>
public sealed record GapReport(IReadOnlyList<GapSeries> Series, IReadOnlyList<GapUnassignedFile> Unassigned)
{
    /// <summary>Sum of all missing issues.</summary>
    public int TotalMissing => Series.Sum(s => s.Missing);
}

/// <summary>Progress of a report run.</summary>
/// <param name="Done">Volumes processed.</param>
/// <param name="Total">Volumes in total.</param>
/// <param name="VolumeId">Volume being loaded.</param>
public sealed record GapProgress(int Done, int Total, string VolumeId);

/// <summary>A stored exception ("deliberately not collected" issue or "series completed").</summary>
/// <param name="SourceId">Source id.</param>
/// <param name="VolumeId">Volume id.</param>
/// <param name="Issue">Normalised issue number; null = the whole series is marked complete.</param>
public sealed record GapIgnore(string SourceId, string VolumeId, string? Issue);

/// <summary>
/// Gap report per series (docs/plans/07 section 7.3): compares the issue list of a Comic Vine volume with the owned issues of the
/// metadata index (issue numbers normalised through <c>IssueString</c>). Module tagging-data.
/// </summary>
public interface IGapReportService
{
    /// <summary>Builds the report. Failures of one volume are reported in its row (<see cref="GapSeriesStatus.Error"/>), not thrown.</summary>
    Task<GapReport> BuildAsync(GapReportRequest request, IProgress<GapProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Marks one issue as deliberately not collected (variants, annuals) or removes the mark.</summary>
    Task SetIssueIgnoredAsync(string sourceId, string volumeId, string issueNumber, bool ignored, CancellationToken cancellationToken);

    /// <summary>Marks a series as completed (no gaps are reported) or removes the mark.</summary>
    Task SetSeriesCompleteAsync(string sourceId, string volumeId, bool complete, CancellationToken cancellationToken);

    /// <summary>All stored exceptions.</summary>
    Task<IReadOnlyList<GapIgnore>> GetIgnoresAsync(CancellationToken cancellationToken);

    /// <summary>Writes the missing issues as CSV (UTF-8 with BOM, ';' separated: series, volume id, number, title, cover date, issue id).</summary>
    Task ExportCsvAsync(GapReport report, Stream target, CancellationToken cancellationToken);

    /// <summary>Plain text list ("Series (n missing): #1, #5") of the missing issues.</summary>
    string ExportText(GapReport report);

    /// <summary>Creates a project that holds a placeholder per missing issue (they can be assigned when the files are added later).</summary>
    Task<Project> CreateProjectAsync(GapReport report, string name, string? owner, CancellationToken cancellationToken);
}

/// <summary>DI registration of the gap report (docs/plans/07 section 7.3). Called from <c>AddComicBaeqqerTagging</c>.</summary>
public static class GapReportServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IGapReportService"/> (idempotent).</summary>
    public static IServiceCollection AddComicBaeqqerGapReport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGapReportService, GapReportService>();
        return services;
    }
}
