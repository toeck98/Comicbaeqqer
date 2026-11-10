using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class ReadingListMatcherTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeIndex _index = new();
    private ReadingListMatcher Matcher => new(_index);

    private static ReadingList List(params ReadingListBook[] books) => new("L", books, []);

    private static ReadingListBook Book(string? series, string? number, string? year = null, string? volume = null, string? issueId = null) =>
        new(series, number, volume, year, issueId is null ? [] : [new ReadingListDatabaseRef("cv", "1", issueId)]);

    [Fact]
    public async Task IssueIdWinsAndIsUnique()
    {
        _index.Add("Comics", "a/x.cbz", "Other", "9", 1999, issueId: "491733");
        _index.Add("Comics", "a/y.cbz", "Secret Wars", "1", 2015);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Secret Wars", "1", "2015", issueId: "491733")), null, Ct));

        Assert.Equal(ReadingListMatchKind.IssueId, m.Kind);
        Assert.Equal("a/x.cbz", Assert.Single(m.Candidates).Location.RelativePath);
        Assert.Equal(0, m.Position);
    }

    [Fact]
    public async Task ForeignDatabaseIdsAreIgnored()
    {
        _index.Add("Comics", "x.cbz", "S", "1", 2000, issueId: "55");
        var book = new ReadingListBook("Nope", "1", null, null, [new ReadingListDatabaseRef("metron", "1", "55")]);

        var m = Assert.Single(await Matcher.MatchAsync(List(book), null, Ct));

        Assert.Equal(ReadingListMatchKind.NotFound, m.Kind);
    }

    [Fact]
    public async Task DuplicateIssueIdIsMultipleNeverAutoChosen()
    {
        _index.Add("Comics", "a.cbz", "S", "1", 2000, issueId: "7");
        _index.Add("Comics", "b.cbz", "S", "1", 2000, issueId: "7");

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("S", "1", issueId: "7")), null, Ct));

        Assert.Equal(ReadingListMatchKind.Multiple, m.Kind);
        Assert.Equal(2, m.Candidates.Count);
    }

    [Fact]
    public async Task IssueIdOutsideSelectedRootsIsIgnored()
    {
        _index.Add("Archiv", "a.cbz", "Z", "1", 2000, issueId: "7");

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("S", "1", "2000", issueId: "7")), ["Comics"], Ct));

        Assert.Equal(ReadingListMatchKind.NotFound, m.Kind);
    }

    [Fact]
    public async Task SeriesNumberYearMatches()
    {
        _index.Add("Comics", "s1.cbz", "Secret Wars", "1", 2015);
        _index.Add("Comics", "s2.cbz", "Secret Wars", "2", 2015);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Secret Wars", "2", "2015")), null, Ct));

        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, m.Kind);
        Assert.Equal("s2.cbz", m.Candidates[0].Location.RelativePath);
    }

    [Fact]
    public async Task YearToleranceIsPlusMinusOne()
    {
        _index.Add("Comics", "a.cbz", "Series", "1", 2016);
        _index.Add("Comics", "b.cbz", "Series", "2", 2018);

        var matches = await Matcher.MatchAsync(List(Book("Series", "1", "2015"), Book("Series", "2", "2015")), null, Ct);

        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, matches[0].Kind);
        // 2018 is outside 2015 +-1, a single candidate without year is still offered as uncertain.
        Assert.Equal(ReadingListMatchKind.Uncertain, matches[1].Kind);
    }

    [Fact]
    public async Task VolumeAttributeIsUsedAsYearWhenYearIsMissing()
    {
        _index.Add("Comics", "old.cbz", "Spider-Man", "5", 1963);
        _index.Add("Comics", "new.cbz", "Spider-Man", "5", 2015);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Spider-Man", "5", volume: "1963")), null, Ct));

        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, m.Kind);
        Assert.Equal("old.cbz", m.Candidates[0].Location.RelativePath);
    }

    [Fact]
    public async Task SmallVolumeNumbersAreNotYears()
    {
        _index.Add("Comics", "a.cbz", "S", "1", 2000);
        _index.Add("Comics", "b.cbz", "S", "1", 2010);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("S", "1", volume: "2")), null, Ct));

        Assert.Equal(ReadingListMatchKind.Multiple, m.Kind);
    }

    [Fact]
    public async Task SeriesNumberWithoutYearSingleIsUncertain()
    {
        _index.Add("Comics", "a.cbz", "Hawkeye", "3", 2012);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Hawkeye", "3")), null, Ct));

        Assert.Equal(ReadingListMatchKind.Uncertain, m.Kind);
    }

    [Fact]
    public async Task AmbiguousIsNeverChosenAutomatically()
    {
        _index.Add("Comics", "a.cbz", "Hawkeye", "3", 2012);
        _index.Add("Comics", "b.cbz", "Hawkeye", "3", 2017);
        _index.Add("Archiv", "c.cbz", "Hawkeye", "3", null);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Hawkeye", "3")), null, Ct));

        Assert.Equal(ReadingListMatchKind.Multiple, m.Kind);
        Assert.Equal(3, m.Candidates.Count);
    }

    [Fact]
    public async Task AmbiguousWithYearIsMultiple()
    {
        _index.Add("Comics", "a.cbz", "Hawkeye", "3", 2012);
        _index.Add("Archiv", "b.cbz", "Hawkeye", "3", 2012);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Hawkeye", "3", "2012")), null, Ct));

        Assert.Equal(ReadingListMatchKind.Multiple, m.Kind);
    }

    [Fact]
    public async Task NotFoundHasNoCandidates()
    {
        _index.Add("Comics", "a.cbz", "Hawkeye", "3", 2012);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("Hawkeye", "4", "2012")), null, Ct));

        Assert.Equal(ReadingListMatchKind.NotFound, m.Kind);
        Assert.Empty(m.Candidates);
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData("S", null)]
    [InlineData("  ", "1")]
    [InlineData("S", " ")]
    public async Task EntriesWithoutSeriesOrNumberAreNotFound(string? series, string? number)
    {
        _index.Add("Comics", "a.cbz", "S", "1", 2000);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book(series, number)), null, Ct));

        Assert.Equal(ReadingListMatchKind.NotFound, m.Kind);
    }

    [Theory]
    [InlineData("The Amazing Spider-Man", "Amazing Spider-Man")]
    [InlineData("Amazing Spider-Man", "The Amazing Spider-Man")]
    [InlineData("Käpt'n Blaubär", "Kapt'n Blaubar")]
    [InlineData("Spider-Man: Blue", "Spider Man Blue")]
    [InlineData("SECRET   WARS!", "secret wars")]
    public async Task SeriesNamesAreNormalised(string inList, string inIndex)
    {
        _index.Add("Comics", "a.cbz", inIndex, "1", 2000);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book(inList, "1", "2000")), null, Ct));

        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, m.Kind);
    }

    [Fact]
    public async Task TheVariantsDoNotProduceDuplicateCandidates()
    {
        _index.Add("Comics", "a.cbz", "The Flash", "1", 2000);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("The Flash", "1", "2000")), null, Ct));

        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, m.Kind);
        Assert.Single(m.Candidates);
    }

    [Theory]
    [InlineData("01", "1")]
    [InlineData("1", "001")]
    public async Task IssueNumbersAreCompared(string inList, string inIndex)
    {
        _index.Add("Comics", "a.cbz", "S", inIndex, 2000);

        var m = Assert.Single(await Matcher.MatchAsync(List(Book("S", inList, "2000")), null, Ct));

        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, m.Kind);
    }

    [Fact]
    public async Task RootRestrictionIsAppliedToSeriesSearch()
    {
        _index.Add("Archiv", "a.cbz", "S", "1", 2000);

        var restricted = await Matcher.MatchAsync(List(Book("S", "1", "2000")), ["Comics"], Ct);
        var all = await Matcher.MatchAsync(List(Book("S", "1", "2000")), null, Ct);

        Assert.Equal(ReadingListMatchKind.NotFound, restricted[0].Kind);
        Assert.Equal(ReadingListMatchKind.SeriesNumberYear, all[0].Kind);
    }

    [Fact]
    public async Task PositionsFollowListOrderAndRepeatedEntriesAreAllMatched()
    {
        _index.Add("Comics", "a.cbz", "S", "1", 2000);

        var matches = await Matcher.MatchAsync(List(Book("S", "1", "2000"), Book("X", "1"), Book("S", "1", "2000")), null, Ct);

        Assert.Equal([0, 1, 2], matches.Select(m => m.Position));
        Assert.Equal([ReadingListMatchKind.SeriesNumberYear, ReadingListMatchKind.NotFound, ReadingListMatchKind.SeriesNumberYear], matches.Select(m => m.Kind));
    }

    [Fact]
    public async Task EmptyListAndCancellation()
    {
        Assert.Empty(await Matcher.MatchAsync(List(), null, Ct));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Matcher.MatchAsync(List(Book("S", "1")), null, cts.Token));
    }

    [Fact]
    public async Task IdenticalLookupsAreQueriedOnce()
    {
        _index.Add("Comics", "a.cbz", "S", "1", 2000);

        await Matcher.MatchAsync(List(Book("S", "1", "2000"), Book("S", "1", "2000"), Book("S", "1", "2000")), null, Ct);

        Assert.Equal(2, _index.SeriesQueries); // "S" and "The S", once each
    }

    /// <summary>In-memory index that mimics the normalisation of the SQLite implementation.</summary>
    private sealed class FakeIndex : IMetadataIndex
    {
        private readonly List<IndexEntry> _rows = [];

        public int SeriesQueries { get; private set; }

        public void Add(string root, string path, string series, string issue, int? year, string? issueId = null) =>
            _rows.Add(new IndexEntry
            {
                Location = new FileLocation(root, path),
                Version = new FileVersion(1, DateTime.UnixEpoch),
                HasTags = true,
                Series = series,
                Issue = issue,
                Year = year,
                SourceIssueId = issueId,
            });

        public Task<IReadOnlyList<IndexEntry>> FindByIssueIdAsync(string sourceIssueId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IndexEntry>>(_rows.Where(r => r.SourceIssueId == sourceIssueId).ToList());

        public Task<IReadOnlyList<IndexEntry>> FindBySeriesAsync(string series, string issue, int? year, int yearTolerance, IReadOnlyCollection<string>? rootNames, CancellationToken cancellationToken)
        {
            SeriesQueries++;
            cancellationToken.ThrowIfCancellationRequested();
            var s = UnicodeText.NormalizeForSearch(series);
            var i = IssueString.Normalize(issue);
            var rows = _rows.Where(r => UnicodeText.NormalizeForSearch(r.Series ?? "") == s
                && IssueString.Normalize(r.Issue) == i
                && (year is null || (r.Year is { } ry && Math.Abs(ry - year.Value) <= yearTolerance))
                && (rootNames is null || rootNames.Contains(r.Location.RootName, StringComparer.OrdinalIgnoreCase))).ToList();
            return Task.FromResult<IReadOnlyList<IndexEntry>>(rows);
        }

        public Task<(int NotIndexed, int WithoutTags)> CountCoverageAsync(IReadOnlyCollection<string> rootNames, CancellationToken cancellationToken) => Task.FromResult((0, 0));

        public Task<IReadOnlyDictionary<FileLocation, IndexEntry>> GetAsync(IReadOnlyCollection<(FileLocation Location, FileVersion Version)> files, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IndexEntry> IndexFileAsync(string fullPath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task InvalidateAsync(FileLocation location, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IndexEntry?> RefreshTagKindsAsync(string fullPath, IReadOnlyCollection<string> presentFormatIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IndexPruneResult> PruneMissingAsync(FileLocation? scope, bool recursive, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
