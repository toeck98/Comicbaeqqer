using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Web.Services.Projects;

/// <summary>What the quality dashboard (docs/plans/07 section 7.4) looks at.</summary>
public enum QualityScopeKind
{
    /// <summary>All shares ("Bestand").</summary>
    All,

    /// <summary>One folder of a share, including sub folders.</summary>
    Folder,

    /// <summary>The files of a project (manual or smart).</summary>
    Project,

    /// <summary>The files currently selected in the explorer.</summary>
    Selection,
}

/// <summary>Scope of a quality report.</summary>
/// <param name="Kind">Kind of scope.</param>
/// <param name="RootName">Share name (folder scope).</param>
/// <param name="FolderPath">Root-relative folder (folder scope; empty = whole share).</param>
/// <param name="ProjectId">Project (project scope).</param>
/// <param name="Files">Explicit files (selection scope).</param>
public sealed record QualityScope(QualityScopeKind Kind, string? RootName = null, string FolderPath = "", Guid? ProjectId = null, IReadOnlyList<FileLocation>? Files = null)
{
    /// <summary>All shares.</summary>
    public static QualityScope Everything { get; } = new(QualityScopeKind.All);
}

/// <summary>One quality tile.</summary>
/// <param name="Check">The check (a smart project filter preset).</param>
/// <param name="Count">Affected files.</param>
/// <param name="Percent">Share of the indexed files, 0..100.</param>
public sealed record QualityTile(FilterPreset Check, int Count, double Percent);

/// <summary>Result of a dashboard run.</summary>
/// <param name="Tiles">Tiles of the enabled checks.</param>
/// <param name="Indexed">Files of the scope that are in the index.</param>
/// <param name="NotIndexed">Files of the scope that are not (yet) indexed or whose row is being upgraded.</param>
public sealed record QualityReport(IReadOnlyList<QualityTile> Tiles, int Indexed, int NotIndexed)
{
    /// <summary>All files of the scope (indexed + not yet indexed).</summary>
    public int TotalFiles => Indexed + NotIndexed;

    /// <summary>German "X von Y Dateien indiziert" text so the numbers do not look complete while indexing is running.</summary>
    public string IndexedText => $"{Indexed} von {TotalFiles} Dateien indiziert";

    /// <summary>True while the index does not cover all files.</summary>
    public bool Incomplete => NotIndexed > 0;
}

/// <summary>
/// Quality dashboard queries (docs/plans/07 section 7.4): pure queries on the metadata index built from the smart project filters
/// (<see cref="FilterPresets"/>, 7.5). Module web-dialogs-projects.
/// </summary>
public sealed class QualityDashboard(ISmartProjectEvaluator evaluator, IMetadataIndex index, IFileAccessPolicy policy, IProjectStore store, ISmartProjectService smart, IQualitySnapshotStore? snapshots = null)
{
    /// <summary>
    /// Stores this week's numbers of the whole library for the history chart ("Verlauf"; the latest measurement of a week wins).
    /// Does nothing without a snapshot store. Returns false when nothing was recorded.
    /// </summary>
    public async Task<bool> RecordSnapshotAsync(DateTimeOffset moment, CancellationToken cancellationToken)
    {
        if (snapshots is null)
        {
            return false;
        }

        var everything = new SmartProjectDefinition { Scope = [] };
        var total = await evaluator.CountAsync(everything, null, cancellationToken).ConfigureAwait(false);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var check in FilterPresets.All)
        {
            counts[check.Id] = await evaluator.CountAsync(new SmartProjectDefinition { Filter = check.Filter, Scope = [] }, null, cancellationToken).ConfigureAwait(false);
        }

        counts[QualitySnapshots.AnyProblem] = await evaluator.CountAsync(
            new SmartProjectDefinition { Filter = FilterExpression.Or([.. FilterPresets.All.Select(c => c.Filter)]), Scope = [] }, null, cancellationToken).ConfigureAwait(false);
        await snapshots.RecordAsync(moment, counts, total, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The recorded weekly numbers, oldest first (empty without a snapshot store).</summary>
    public async Task<IReadOnlyList<QualityWeek>> GetHistoryAsync(int weeks, CancellationToken cancellationToken) =>
        snapshots is null ? [] : await snapshots.GetHistoryAsync(weeks, cancellationToken).ConfigureAwait(false);

    private const int MaxScopeFolders = 200;

    private static readonly FilterExpression Nothing = FilterExpression.Condition(FilterField.FileSize, FilterOperator.LessThan, "0");

    /// <summary>The available checks (all quality presets).</summary>
    public static IReadOnlyList<FilterPreset> Checks => FilterPresets.All;

    /// <summary>Computes the tiles for the enabled checks (null = all).</summary>
    public async Task<QualityReport> ComputeAsync(QualityScope scope, IReadOnlyCollection<string>? enabledChecks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var checks = Selected(enabledChecks);
        var files = await FileSetAsync(scope, cancellationToken).ConfigureAwait(false);
        if (files is null)
        {
            return await ComputeByCountAsync(scope, checks, cancellationToken).ConfigureAwait(false);
        }

        var result = await EvaluateSetAsync(files, FilterExpression.Everything, cancellationToken).ConfigureAwait(false);
        var tiles = new List<QualityTile>();
        var now = DateTimeOffset.UtcNow;
        var items = result.Hits.Select(h => FilterItemMapper.From(h)).ToList();
        foreach (var check in checks)
        {
            var compiled = FilterEvaluator.Compile(check.Filter);
            tiles.Add(Tile(check, items.Count(i => compiled.Matches(i, now)), items.Count));
        }

        return new QualityReport(tiles, items.Count, Math.Max(0, files.Count - items.Count));
    }

    /// <summary>The files affected by one check, in the default smart project order.</summary>
    public async Task<IReadOnlyList<IndexEntry>> GetHitsAsync(QualityScope scope, string checkId, CancellationToken cancellationToken)
    {
        var check = FilterPresets.Find(checkId) ?? throw new ArgumentException("Unknown quality check: " + checkId, nameof(checkId));
        return await QueryAsync(scope, check.Filter, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the reader compatibility rules (Komga/Kavita, plan 15 15.8) over the scope.</summary>
    public async Task<CompatibilityReport> ComputeCompatibilityAsync(QualityScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var entries = await QueryAsync(scope, FilterExpression.Everything, cancellationToken).ConfigureAwait(false);
        return ReaderCompatibility.Evaluate(entries);
    }

    /// <summary>The files affected by one reader compatibility rule.</summary>
    public async Task<IReadOnlyList<IndexEntry>> GetCompatibilityHitsAsync(QualityScope scope, string ruleId, CancellationToken cancellationToken)
    {
        _ = ReaderCompatibility.Find(ruleId) ?? throw new ArgumentException("Unknown compatibility rule: " + ruleId, nameof(ruleId));
        var report = await ComputeCompatibilityAsync(scope, cancellationToken).ConfigureAwait(false);
        return report.Results.First(r => r.Rule.Id == ruleId).Hits;
    }

    /// <summary>Like <see cref="CreateProjectForCheckAsync"/> for the hits of one reader compatibility rule.</summary>
    public async Task<Project?> CreateProjectForCompatibilityAsync(QualityScope scope, string ruleId, string name, string? owner, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hits = await GetCompatibilityHitsAsync(scope, ruleId, cancellationToken).ConfigureAwait(false);
        return await CreateFromAsync(hits, name, owner, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The files affected by at least one of the enabled checks (null = all).</summary>
    public Task<IReadOnlyList<IndexEntry>> GetProblemFilesAsync(QualityScope scope, IReadOnlyCollection<string>? enabledChecks, CancellationToken cancellationToken)
    {
        var checks = Selected(enabledChecks);
        return QueryAsync(scope, checks.Count == 0 ? Nothing : FilterExpression.Or([.. checks.Select(c => c.Filter)]), cancellationToken);
    }

    /// <summary>"Problemdateien als Projekt anlegen": a normal project holding the problem files; null when there are none.</summary>
    public async Task<Project?> CreateProjectAsync(QualityScope scope, IReadOnlyCollection<string>? enabledChecks, string name, string? owner, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hits = await GetProblemFilesAsync(scope, enabledChecks, cancellationToken).ConfigureAwait(false);
        return await CreateFromAsync(hits, name, owner, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Like <see cref="CreateProjectAsync"/> for the hits of one check.</summary>
    public async Task<Project?> CreateProjectForCheckAsync(QualityScope scope, string checkId, string name, string? owner, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hits = await GetHitsAsync(scope, checkId, cancellationToken).ConfigureAwait(false);
        return await CreateFromAsync(hits, name, owner, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates a self-updating smart project for a check (only for the scopes "all" and "folder", which a filter can express).</summary>
    public async Task<Project?> CreateSmartProjectForCheckAsync(QualityScope scope, string checkId, string? owner, CancellationToken cancellationToken)
    {
        var check = FilterPresets.Find(checkId) ?? throw new ArgumentException("Unknown quality check: " + checkId, nameof(checkId));
        if (scope.Kind is QualityScopeKind.Project or QualityScopeKind.Selection)
        {
            return null;
        }

        var definition = new SmartProjectDefinition { Filter = check.Filter, Scope = ScopeEntries(scope) };
        return await smart.CreateSmartAsync(check.Name, check.Description, owner, false, definition, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Project?> CreateFromAsync(IReadOnlyList<IndexEntry> hits, string name, string? owner, CancellationToken cancellationToken)
    {
        if (hits.Count == 0)
        {
            return null;
        }

        var project = await store.CreateAsync(name.Trim(), null, owner, false, cancellationToken).ConfigureAwait(false);
        await store.AddFilesAsync(project.Id, [.. hits.Select(h => h.Location)], cancellationToken).ConfigureAwait(false);
        return project;
    }

    private async Task<QualityReport> ComputeByCountAsync(QualityScope scope, List<FilterPreset> checks, CancellationToken cancellationToken)
    {
        var entries = ScopeEntries(scope);
        var total = await evaluator.CountAsync(new SmartProjectDefinition { Scope = entries }, null, cancellationToken).ConfigureAwait(false);
        var tiles = new List<QualityTile>();
        foreach (var check in checks)
        {
            var count = await evaluator.CountAsync(new SmartProjectDefinition { Filter = check.Filter, Scope = entries }, null, cancellationToken).ConfigureAwait(false);
            tiles.Add(Tile(check, count, total));
        }

        var rootNames = scope.Kind == QualityScopeKind.Folder && !string.IsNullOrEmpty(scope.RootName)
            ? [scope.RootName]
            : policy.Roots.Where(r => r.Available).Select(r => r.Name).ToList();
        var notIndexed = rootNames.Count == 0 ? 0 : (await index.CountCoverageAsync(rootNames, cancellationToken).ConfigureAwait(false)).NotIndexed;

        // Rows that are still being upgraded in the background are not part of the counts either.
        var pending = (await evaluator.EvaluateAsync(new SmartProjectDefinition { Filter = Nothing, Scope = entries }, null, cancellationToken).ConfigureAwait(false)).PendingReindex;
        return new QualityReport(tiles, total, notIndexed + pending);
    }

    private async Task<IReadOnlyList<IndexEntry>> QueryAsync(QualityScope scope, FilterExpression filter, CancellationToken cancellationToken)
    {
        var files = await FileSetAsync(scope, cancellationToken).ConfigureAwait(false);
        if (files is null)
        {
            var result = await evaluator.EvaluateAsync(new SmartProjectDefinition { Filter = filter, Scope = ScopeEntries(scope) }, null, cancellationToken).ConfigureAwait(false);
            return result.Hits;
        }

        return (await EvaluateSetAsync(files, filter, cancellationToken).ConfigureAwait(false)).Hits;
    }

    private async Task<SmartProjectResult> EvaluateSetAsync(IReadOnlyList<FileLocation> files, FilterExpression filter, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return new SmartProjectResult([], [], 0);
        }

        var wanted = new HashSet<FileLocation>(files, FileLocation.Comparer);
        var folders = files.Select(f => (f.RootName, Folder: ParentOf(f.RelativePath))).Distinct().ToList();
        IReadOnlyList<SmartScopeEntry> entries = folders.Count <= MaxScopeFolders
            ? [.. folders.Select(f => new SmartScopeEntry(f.RootName, f.Folder, false))]
            : [.. files.Select(f => f.RootName).Distinct(StringComparer.OrdinalIgnoreCase).Select(r => new SmartScopeEntry(r))];
        var result = await evaluator.EvaluateAsync(new SmartProjectDefinition { Filter = filter, Scope = entries }, null, cancellationToken).ConfigureAwait(false);
        return result with { Hits = [.. result.Hits.Where(h => wanted.Contains(h.Location))] };
    }

    private async Task<IReadOnlyList<FileLocation>?> FileSetAsync(QualityScope scope, CancellationToken cancellationToken)
    {
        switch (scope.Kind)
        {
            case QualityScopeKind.Selection:
                return [.. (scope.Files ?? []).Distinct(FileLocation.Comparer)];
            case QualityScopeKind.Project:
                var items = await store.GetItemsAsync(scope.ProjectId ?? throw new ArgumentException("A project scope needs a project id.", nameof(scope)), cancellationToken).ConfigureAwait(false);
                return [.. items.Where(i => i.Location is not null).Select(i => i.Location!).Distinct(FileLocation.Comparer)];
            default:
                return null;
        }
    }

    private static IReadOnlyList<SmartScopeEntry> ScopeEntries(QualityScope scope) =>
        scope.Kind == QualityScopeKind.Folder && !string.IsNullOrEmpty(scope.RootName)
            ? [new SmartScopeEntry(scope.RootName, (scope.FolderPath ?? string.Empty).Trim('/'), true)]
            : [];

    private static string ParentOf(string relativePath)
    {
        var slash = relativePath.LastIndexOf('/');
        return slash < 0 ? string.Empty : relativePath[..slash];
    }

    private static List<FilterPreset> Selected(IReadOnlyCollection<string>? enabled) =>
        enabled is null ? [.. FilterPresets.All] : [.. FilterPresets.All.Where(p => enabled.Contains(p.Id, StringComparer.OrdinalIgnoreCase))];

    private static QualityTile Tile(FilterPreset check, int count, int total) =>
        new(check, count, total <= 0 ? 0 : Math.Round(100.0 * count / total, 1));
}
