using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Core.Archives;

namespace ComicBaeqqer.Tagging.Tests.Data;

/// <summary>A clock that always returns the same instant.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Deterministic synthetic metadata index rows for smart project tests.</summary>
internal static class SmartData
{
    public static readonly DateTimeOffset Now = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);

    private static readonly string?[] SeriesPool =
        ["Batman", "Superman", "X-Men", "Spider-Man", "Ünïcode Tales", "100% Bullets", "Under_Score", "The Walking Dead", null, "batman beyond"];

    private static readonly string?[] PublisherPool = ["DC Comics", "Marvel", "Image", null, "Vertigo"];
    private static readonly string[] GenrePool = ["Superhero", "Crime", "Horror", "Sci-Fi", "Western", "Fantasy"];
    private static readonly string[] PeoplePool = ["Jeph Loeb", "Tim Sale", "Stan Lee", "Jack Kirby", "Alan Moore", "Zoë Quinn"];
    private static readonly string[] RolePool = ["Writer", "Penciller", "Colorist", "Editor"];
    private static readonly string?[] LanguagePool = ["en", "de", "fr", null];
    private static readonly string[] Folders = ["DC", "DC/Batman", "DC/Batman/Annuals", "Marvel", "Marvel/X-Men", "Misc", ""];

    public static List<IndexEntry> Build(int count, string root = "Lib", int seed = 42)
    {
        var random = new Random(seed);
        var list = new List<IndexEntry>(count);
        for (var i = 0; i < count; i++)
        {
            string? Pick(string?[] pool) => pool[random.Next(pool.Length)];
            string[] Some(string[] pool, int max) => [.. Enumerable.Range(0, random.Next(0, max + 1)).Select(_ => pool[random.Next(pool.Length)]).Distinct()];
            var number = random.Next(0, 4) == 0 ? (int?)null : random.Next(1, 400);
            var folder = Folders[random.Next(Folders.Length)];
            var name = $"file {i:000000}.{(random.Next(5) == 0 ? "cbr" : "cbz")}";
            var path = folder.Length == 0 ? name : folder + "/" + name;
            var hasTags = random.Next(6) != 0;
            var error = random.Next(40) == 0 ? (random.Next(2) == 0 ? "Cannot read file: broken" : "Archive is password protected") : null;
            var credits = Some(PeoplePool, 3).Select(p => new FilterCredit(p, RolePool[random.Next(RolePool.Length)])).ToList();
            list.Add(new IndexEntry
            {
                Location = new FileLocation(root, path),
                Version = new FileVersion(random.Next(1_000, 200_000_000), Now.UtcDateTime.AddDays(-random.Next(0, 400)).AddMinutes(random.Next(0, 1440))),
                Format = path.EndsWith("cbr", StringComparison.Ordinal) ? ArchiveFormat.Rar : ArchiveFormat.Zip,
                ExtensionMismatch = random.Next(30) == 0,
                HasTags = hasTags,
                Series = hasTags ? Pick(SeriesPool) : null,
                Issue = number?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                IssueNumber = number,
                Year = hasTags && random.Next(5) != 0 ? random.Next(1960, 2026) : null,
                Month = random.Next(4) == 0 ? null : random.Next(1, 13),
                Publisher = hasTags ? Pick(PublisherPool) : null,
                Imprint = random.Next(5) == 0 ? "Vertigo" : null,
                Title = random.Next(3) == 0 ? "Title " + random.Next(100) : null,
                PageCount = random.Next(8) == 0 ? null : random.Next(2, 800),
                SourceIssueId = random.Next(3) == 0 ? random.Next(1000, 999999).ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                ReadError = error,
                Genres = Some(GenrePool, 3),
                Tags = random.Next(4) == 0 ? ["classic", "must read"] : [],
                Characters = random.Next(3) == 0 ? ["Batman", "Joker"] : random.Next(3) == 0 ? ["Superman"] : [],
                Teams = random.Next(6) == 0 ? ["Justice League"] : [],
                Locations = random.Next(6) == 0 ? ["Gotham", "Metropolis"] : [],
                StoryArcs = random.Next(6) == 0 ? ["Hush"] : [],
                Credits = credits,
                Language = Pick(LanguagePool),
                AgeRating = random.Next(3) == 0 ? "Teen" : null,
                ComicFormat = random.Next(4) == 0 ? "Trade Paperback" : null,
                HasFrontCover = random.Next(2) == 0,
                ReadOnly = path.EndsWith("cbr", StringComparison.Ordinal),
                CreatedUtc = random.Next(10) == 0 ? null : Now.AddDays(-random.Next(0, 800)),
                IndexedUtc = Now,
            });
        }

        return list;
    }
}
