using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Web.Services.Projects;

/// <summary>One rule of the reader compatibility check (Komga/Kavita; plan 15 15.8).</summary>
/// <param name="Id">Stable English id.</param>
/// <param name="Name">German display name.</param>
/// <param name="Explanation">Short German explanation why the readers care.</param>
public sealed record CompatibilityRule(string Id, string Name, string Explanation);

/// <summary>Result of one rule.</summary>
/// <param name="Rule">The rule.</param>
/// <param name="Hits">The affected files.</param>
public sealed record CompatibilityResult(CompatibilityRule Rule, IReadOnlyList<IndexEntry> Hits)
{
    /// <summary>Number of affected files.</summary>
    public int Count => Hits.Count;
}

/// <summary>Result of the whole check.</summary>
/// <param name="Results">One result per rule in display order.</param>
/// <param name="Checked">Readable files the rules were applied to.</param>
public sealed record CompatibilityReport(IReadOnlyList<CompatibilityResult> Results, int Checked);

/// <summary>
/// Reader compatibility rules for Komga/Kavita (plan 15 15.8). Pure functions over index rows: the rules need to look at several
/// files of a folder at once (series grouping), so they are not expressible as smart project filters. Unreadable files are skipped
/// (the quality checks already report them); all rules except "ComicInfo fehlt" only look at files that have tags.
/// </summary>
public static class ReaderCompatibility
{
    /// <summary>Id of the rule "no ComicInfo.xml".</summary>
    public const string NoComicInfo = "reader-no-comicinfo";

    /// <summary>Id of the rule "no series".</summary>
    public const string NoSeries = "reader-no-series";

    /// <summary>Id of the rule "no Count".</summary>
    public const string NoCount = "reader-no-count";

    /// <summary>Id of the rule "no volume".</summary>
    public const string NoVolume = "reader-no-volume";

    /// <summary>Id of the rule "no year".</summary>
    public const string NoYear = "reader-no-year";

    /// <summary>Id of the rule "series spelled differently within a folder".</summary>
    public const string SeriesSpelling = "reader-series-spelling";

    /// <summary>Id of the rule "volume differs within a series of a folder".</summary>
    public const string VolumeMixed = "reader-volume-mixed";

    /// <summary>All rules in display order.</summary>
    public static IReadOnlyList<CompatibilityRule> Rules { get; } =
    [
        new(NoComicInfo, "ComicInfo.xml fehlt", "Komga und Kavita lesen die Metadaten aus ComicInfo.xml; ohne diese Datei werden nur Dateinamen und Ordner ausgewertet."),
        new(NoSeries, "Serienname fehlt", "Ohne Serienname (Series) landet das Heft als einzelnes Werk statt in einer Serie."),
        new(NoCount, "Count nicht gesetzt", "Ohne Count (Gesamtzahl der Hefte) können die Reader eine Serie nicht als vollständig oder abgeschlossen markieren."),
        new(NoVolume, "Volume fehlt", "Ohne Volume lassen sich Neustarts einer Serie (zum Beispiel „Batman 2011“ und „Batman 2016“) nicht trennen."),
        new(NoYear, "Jahr fehlt", "Ohne Jahr stimmen Sortierung nach Erscheinung und die Anzeige des Startjahrs nicht."),
        new(SeriesSpelling, "Serienname uneinheitlich geschrieben", "Im selben Ordner stehen Hefte derselben Serie mit abweichender Schreibweise; die Reader legen daraus mehrere Serien an."),
        new(VolumeMixed, "Volume uneinheitlich innerhalb einer Serie", "Im selben Ordner haben Hefte einer Serie verschiedene oder teils fehlende Volume-Angaben; die Reader trennen sie in mehrere Serien."),
    ];

    /// <summary>Looks a rule up by id.</summary>
    public static CompatibilityRule? Find(string id) => Rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));

    /// <summary>Applies all rules to the given index rows.</summary>
    public static CompatibilityReport Evaluate(IEnumerable<IndexEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var readable = entries.Where(e => string.IsNullOrEmpty(e.ReadError)).ToList();
        var withTags = readable.Where(HasComicInfo).ToList();
        var hits = new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal)
        {
            [NoComicInfo] = [.. readable.Where(e => !HasComicInfo(e))],
            [NoSeries] = [.. withTags.Where(e => string.IsNullOrWhiteSpace(e.Series))],
            [NoCount] = [.. withTags.Where(e => e.IssueCount is null or <= 0)],
            [NoVolume] = [.. withTags.Where(e => e.Volume is null)],
            [NoYear] = [.. withTags.Where(e => e.Year is null)],
        };

        var spelling = new List<IndexEntry>();
        var volumes = new List<IndexEntry>();
        var groups = withTags
            .Where(e => !string.IsNullOrWhiteSpace(e.Series))
            .GroupBy(e => (Root: e.Location.RootName.ToUpperInvariant(), Folder: FolderOf(e), Series: UnicodeText.NormalizeForSearch(e.Series!)));
        foreach (var group in groups)
        {
            var members = group.ToList();
            if (members.Select(m => m.Series!.Trim()).Distinct(StringComparer.Ordinal).Count() > 1)
            {
                spelling.AddRange(members);
            }

            if (members.Select(m => m.Volume).Distinct().Count() > 1)
            {
                volumes.AddRange(members);
            }
        }

        hits[SeriesSpelling] = spelling;
        hits[VolumeMixed] = volumes;
        return new CompatibilityReport([.. Rules.Select(r => new CompatibilityResult(r, hits[r.Id]))], readable.Count);
    }

    private static bool HasComicInfo(IndexEntry entry) =>
        entry.HasTags && (entry.TagKinds == 0 || (entry.TagKinds & IndexTagKinds.ComicInfo) != 0);

    private static string FolderOf(IndexEntry entry)
    {
        var path = entry.Location.RelativePath;
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash].ToUpperInvariant();
    }
}
