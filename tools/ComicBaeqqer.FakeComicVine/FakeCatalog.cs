namespace ComicBaeqqer.FakeComicVine;

/// <summary>One hand-built issue of the fake catalog. <see cref="CoverSeed"/> selects the cover image (see <see cref="PatternImage"/>).</summary>
public sealed record FakeIssue(int Id, string Number, string Name, string CoverDate, int CoverSeed);

/// <summary>One hand-built volume (series) of the fake catalog.</summary>
public sealed record FakeVolume(int Id, string Name, int StartYear, string Publisher, string Description, IReadOnlyList<FakeIssue> Issues);

/// <summary>
/// One sample archive of the matching sample set: which file name to use, which cover its first page shows and what the
/// identification is expected to do with it (documentation for the tester; not asserted by the server).
/// </summary>
public sealed record SampleArchive(string FileName, int CoverSeed, string Scenario, int PageCount = 4);

/// <summary>
/// The fake Comic Vine data: hand-built volumes/issues plus the sample archives that match them. A sample whose cover seed equals
/// an issue's cover seed is a cover match; another seed is a cover mismatch (low confidence).
/// </summary>
public static class FakeCatalog
{
    /// <summary>Seed of a cover that appears nowhere in the catalog.</summary>
    public const int UnknownCoverSeed = 99;

    /// <summary>All volumes.</summary>
    public static IReadOnlyList<FakeVolume> Volumes { get; } =
    [
        new(1001, "Night Owl", 2015, "Skyline Comics", "<p>A night-shift nurse discovers what hunts above the city.</p>",
        [
            new(10011, "1", "Dusk", "2015-03-01", 11),
            new(10012, "2", "Moonrise", "2015-04-01", 12),
            new(10013, "3", "Feathers", "2015-05-01", 13),
        ]),
        new(1002, "Star Pilots", 2012, "Orbit Press", "<p>Rookie pilots on the edge of the map.</p>",
        [
            new(10021, "1", "Launch", "2012-06-01", 21),
            new(10022, "2", "Drift", "2012-07-01", 22),
        ]),
        new(1003, "Star Pilots", 2013, "Orbit Press", "<p>The reboot: same crew, new ship.</p>",
        [
            new(10031, "1", "Launch (Reboot)", "2013-06-01", 21), // same cover as 10021 on purpose: two good matches
            new(10032, "2", "Course Correction", "2013-07-01", 32),
        ]),
        new(1004, "Quiet Harbor", 2017, "Tidewater Books", "<p>A fishing town keeps a secret.</p>",
        [
            new(10041, "1", "Low Tide", "2017-09-01", 41),
            new(10042, "2", "High Tide", "2017-10-01", 42),
        ]),
        new(1005, "Iron Tide", 2018, "Anvil Comics", "<p>Collects the first story arc.</p>",
        [
            new(10051, "1", "Vol. 1 TPB", "2018-11-01", 52),
        ]),
        new(1006, "Night Owl Annual", 2016, "Skyline Comics", "<p>Yearly special.</p>",
        [
            new(10061, "1", "Annual 2016", "2016-12-01", 62),
        ]),
        new(1007, "Lone Lantern", 2019, "Glowworm Studio", "<p>A one-shot.</p>",
        [
            new(10071, "1", "The Last Light", "2019-05-01", 71),
        ]),
    ];

    /// <summary>The sample archives that go with <see cref="Volumes"/>.</summary>
    public static IReadOnlyList<SampleArchive> Samples { get; } =
    [
        new("Night Owl 001 (2015).cbz", 11, "Unique match: one volume, cover matches issue 1 (good match)"),
        new("Star Pilots 001.cbz", 21, "Multiple matches: two volumes with issue 1 and the same cover (no year in the name)"),
        new("Quiet Harbor 001 (2017).cbz", UnknownCoverSeed, "Low confidence: volume and issue found, the cover does not match"),
        new("Zzyzx Unknown Chronicle 001 (2020).cbz", UnknownCoverSeed, "No match: the series does not exist at Comic Vine"),
        new("Iron Tide Vol. 1 TPB (2018).cbz", 52, "TPB: trade paperback in the file name"),
        new("Night Owl Annual 001 (2016).cbz", 62, "Annual: separate Annual volume"),
        new("Lone Lantern (2019).cbz", 71, "One-Shot: volume with exactly one issue, no issue number in the name"),
        new("Night Owl 002 (2015) (Digital).cbz", 12, "Digital: file name with the (Digital) suffix, unique match for issue 2"),
    ];

    /// <summary>Finds a volume by id.</summary>
    public static FakeVolume? FindVolume(int id) => Volumes.FirstOrDefault(v => v.Id == id);

    /// <summary>Finds an issue and its volume by issue id.</summary>
    public static (FakeVolume Volume, FakeIssue Issue)? FindIssue(int id)
    {
        foreach (var volume in Volumes)
        {
            if (volume.Issues.FirstOrDefault(i => i.Id == id) is { } issue)
            {
                return (volume, issue);
            }
        }

        return null;
    }

    /// <summary>Series search: every word of the query occurs as a word of the volume name (case-insensitive).</summary>
    public static IEnumerable<FakeVolume> Search(string query)
    {
        var words = Words(query);
        if (words.Count == 0)
        {
            return [];
        }

        return Volumes.Where(v =>
        {
            var name = Words(v.Name);
            return words.All(name.Contains);
        });
    }

    private static HashSet<string> Words(string text) =>
        text.Split([' ', '-', '.', ',', ':', '\'', '_'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
}
