using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Index;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class MetadataIndexTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _f.Dispose();

    private string Spidey(string name = "a.cbz", string issue = "1", string year = "1999") => _f.BuildZip(
        name, 3, ("Series", "Amazing Spider-Man"), ("Number", issue), ("Year", year), ("Publisher", "Marvel"), ("Volume", "2"), ("Title", "Hello"),
        ("Notes", "Tagged [Issue ID 1234] [Volume ID 4050]"));

    [Fact]
    public async Task IndexFileStoresTheComicInfoCount()
    {
        _f.BuildZip("c.cbz", 3, ("Series", "S"), ("Number", "1"), ("Count", "12"));
        var entry = await _f.Index.IndexFileAsync(_f.P("c.cbz"), Ct);
        Assert.Equal(12, entry.IssueCount);
        var row = Assert.Single(await _f.Index.GetAsync([_f.Stamp("c.cbz")], Ct)).Value;
        Assert.Equal(12, row.IssueCount);

        Spidey("d.cbz");
        Assert.Null((await _f.Index.IndexFileAsync(_f.P("d.cbz"), Ct)).IssueCount);
    }

    [Fact]
    public void ConstructorDoesNoIo()
    {
        Assert.False(File.Exists(Path.Combine(_f.Base, "comicbaeqqer.db")));
    }

    [Fact]
    public async Task IndexFileStoresRowAndGetReturnsIt()
    {
        var path = Spidey();
        var entry = await _f.Index.IndexFileAsync(path, Ct);

        Assert.Equal(_f.Loc("a.cbz"), entry.Location);
        Assert.Equal(ArchiveFormat.Zip, entry.Format);
        Assert.True(entry.HasTags);
        Assert.Equal("Amazing Spider-Man", entry.Series);
        Assert.Equal("1", entry.Issue);
        Assert.Equal(1999, entry.Year);
        Assert.Equal("Marvel", entry.Publisher);
        Assert.Equal(2, entry.Volume);
        Assert.Equal("Hello", entry.Title);
        Assert.Equal(3, entry.PageCount);
        Assert.Equal("1234", entry.SourceIssueId);
        Assert.Equal("4050", entry.SourceSeriesId);
        Assert.Null(entry.ReadError);
        Assert.NotNull(entry.CoverHash);
        Assert.True(entry.Capabilities!.CanRead);

        var rows = await _f.Index.GetAsync([_f.Stamp("a.cbz")], Ct);
        var row = Assert.Single(rows).Value;
        Assert.Equal(entry.Series, row.Series);
        Assert.Equal(entry.CoverHash, row.CoverHash);
        Assert.Equal(entry.Version, row.Version);
        Assert.True(row.Capabilities!.CanRead);
    }

    [Fact]
    public async Task GetUsesCaseInsensitiveDictionaryOnWindows()
    {
        Spidey();
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        var rows = await _f.Index.GetAsync([_f.Stamp("a.cbz")], Ct);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(rows.ContainsKey(new FileLocation("LIB", "A.CBZ")));
        }
    }

    [Fact]
    public async Task ChangedSizeOrMtimeInvalidatesRow()
    {
        var path = Spidey();
        await _f.Index.IndexFileAsync(path, Ct);
        var (location, version) = _f.Stamp("a.cbz");

        Assert.Single(await _f.Index.GetAsync([(location, version)], Ct));
        Assert.Empty(await _f.Index.GetAsync([(location, version with { Length = version.Length + 1 })], Ct));
        Assert.Empty(await _f.Index.GetAsync([(location, version with { LastWriteUtc = version.LastWriteUtc.AddSeconds(2) })], Ct));
        Assert.Empty(await _f.Index.GetAsync([(_f.Loc("missing.cbz"), version)], Ct));
    }

    [Fact]
    public async Task GetWithEmptyListDoesNotTouchDatabase()
    {
        Assert.Empty(await _f.Index.GetAsync([], Ct));
    }

    [Fact]
    public async Task FileWithoutTagsHasNoTags()
    {
        _f.BuildZip("plain.cbz");
        var entry = await _f.Index.IndexFileAsync(_f.P("plain.cbz"), Ct);
        Assert.False(entry.HasTags);
        Assert.Null(entry.Series);
        Assert.Null(entry.ReadError);
        Assert.Equal(2, entry.PageCount);
    }

    [Fact]
    public async Task ReadErrorIsStoredAndNotRetriedUntilInvalidated()
    {
        var path = _f.P("broken.cbz");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4, 5, 6, 7, 8], Ct);
        var entry = await _f.Index.IndexFileAsync(path, Ct);

        Assert.NotNull(entry.ReadError);
        Assert.Contains("broken.cbz", entry.ReadError);
        Assert.DoesNotContain(_f.Base, entry.ReadError, StringComparison.OrdinalIgnoreCase);

        // The stored row is valid for the unchanged file, so callers do not read it again ...
        var rows = await _f.Index.GetAsync([_f.Stamp("broken.cbz")], Ct);
        Assert.Equal(entry.ReadError, Assert.Single(rows).Value.ReadError);

        // ... "Erneut prüfen" removes the row and the next lookup misses.
        await _f.Index.InvalidateAsync(_f.Loc("broken.cbz"), Ct);
        Assert.Empty(await _f.Index.GetAsync([_f.Stamp("broken.cbz")], Ct));
    }

    [Fact]
    public async Task ReindexAfterFixClearsError()
    {
        var path = _f.P("x.cbz");
        await File.WriteAllBytesAsync(path, [9, 9, 9, 9], Ct);
        Assert.NotNull((await _f.Index.IndexFileAsync(path, Ct)).ReadError);
        File.Delete(path);
        Spidey("x.cbz");
        var entry = await _f.Index.IndexFileAsync(path, Ct);
        Assert.Null(entry.ReadError);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task MissingFileThrowsAndOutsideRootIsDenied()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => _f.Index.IndexFileAsync(_f.P("nope.cbz"), Ct));
        var outside = Path.Combine(_f.Base, "outside.cbz");
        await File.WriteAllBytesAsync(outside, [1], Ct);
        await Assert.ThrowsAsync<FileAccessDeniedException>(() => _f.Index.IndexFileAsync(outside, Ct));
    }

    [Fact]
    public async Task CancellationIsHonoured()
    {
        Spidey();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _f.Index.IndexFileAsync(_f.P("a.cbz"), cts.Token));
    }

    [Fact]
    public async Task SeriesNormIsStoredNormalised()
    {
        Spidey();
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        Assert.Equal("amazing spider man", await _f.ScalarAsync("SELECT series_norm FROM metadata_index"));
        Assert.Equal("1", await _f.ScalarAsync("SELECT issue_norm FROM metadata_index"));
    }

    [Fact]
    public async Task PruneRemovesRowsOfMissingFilesOnly()
    {
        Spidey("keep.cbz");
        Spidey("gone.cbz");
        Spidey("sub/gone2.cbz");
        Spidey("sub/keep2.cbz");
        foreach (var name in new[] { "keep.cbz", "gone.cbz", "sub/gone2.cbz", "sub/keep2.cbz" })
        {
            await _f.Index.IndexFileAsync(_f.P(name), Ct);
        }

        File.Delete(_f.P("gone.cbz"));
        File.Delete(_f.P("sub/gone2.cbz"));
        var changed = 0;
        _f.Index.IndexChanged += () => changed++;

        var result = await _f.Index.PruneMissingAsync(null, true, Ct);

        Assert.Equal(2, result.Removed);
        Assert.DoesNotContain("Lib", result.SkippedRoots);
        Assert.Equal("2", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
        Assert.Equal(1, changed);
        Assert.Empty(await _f.Index.GetAsync([(_f.Loc("gone.cbz"), new FileVersion(1, DateTime.UtcNow))], Ct));
        Assert.Equal(0, (await _f.Index.PruneMissingAsync(null, true, Ct)).Removed);
    }

    [Fact]
    public async Task PruneFolderScopeRespectsRecursion()
    {
        Spidey("sub/a.cbz");
        Spidey("sub/deep/b.cbz");
        Spidey("other/c.cbz");
        foreach (var name in new[] { "sub/a.cbz", "sub/deep/b.cbz", "other/c.cbz" })
        {
            await _f.Index.IndexFileAsync(_f.P(name), Ct);
        }

        File.Delete(_f.P("sub/a.cbz"));
        File.Delete(_f.P("sub/deep/b.cbz"));
        File.Delete(_f.P("other/c.cbz"));

        Assert.Equal(1, (await _f.Index.PruneMissingAsync(_f.Loc("sub"), false, Ct)).Removed); // direct children only
        Assert.Equal("2", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
        Assert.Equal(1, (await _f.Index.PruneMissingAsync(_f.Loc("sub"), true, Ct)).Removed);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index")); // other/ untouched
    }

    [Fact]
    public async Task PruneKeepsRowsOfAnUnreachableOrEmptyShare()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        _f.BuildZip("keep.cbz");
        await _f.Index.IndexFileAsync(_f.P("keep.cbz"), Ct);

        // share looks unmounted: the directory is there but empty
        File.Delete(_f.P("a.cbz"));
        File.Delete(_f.P("keep.cbz"));
        var empty = await _f.Index.PruneMissingAsync(null, true, Ct);
        Assert.Equal(0, empty.Removed);
        Assert.Contains("Lib", empty.SkippedRoots);

        // share directory vanished completely
        Directory.Delete(_f.Root, true);
        var missing = await _f.Index.PruneMissingAsync(_f.Loc(""), true, Ct);
        Assert.Equal(0, missing.Removed);
        Assert.Equal(["Lib"], missing.SkippedRoots);
        Assert.Equal("2", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task PruneSkipsAFolderThatDoesNotExist()
    {
        Spidey("sub/a.cbz");
        Spidey("keep.cbz");
        await _f.Index.IndexFileAsync(_f.P("sub/a.cbz"), Ct);
        Directory.Delete(Path.GetDirectoryName(_f.P("sub/a.cbz"))!, true);

        var result = await _f.Index.PruneMissingAsync(_f.Loc("sub"), true, Ct);

        Assert.Equal(0, result.Removed);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task RefreshTagKindsUpdatesTheRowWithoutReindexingAndReportsIt()
    {
        var path = Spidey();
        var original = await _f.Index.IndexFileAsync(path, Ct);
        Assert.Equal(IndexTagKinds.ComicInfo, original.TagKinds);
        var refreshed = new List<IndexEntry>();
        _f.Index.RowRefreshed += refreshed.Add;
        var changed = 0;
        _f.Index.IndexChanged += () => changed++;

        var entry = await _f.Index.RefreshTagKindsAsync(path, ["cr", "cbl"], Ct);

        Assert.NotNull(entry);
        Assert.Equal(IndexTagKinds.ComicInfo | IndexTagKinds.ComicBookLover, entry.TagKinds);
        Assert.Equal("CR/CIX, CBL", IndexTagKinds.Label(entry.TagKinds));
        Assert.Equal(original.IndexedUtc, entry.IndexedUtc); // not read again
        Assert.Equal(original.CoverHash, entry.CoverHash);
        Assert.Equal(entry, Assert.Single(refreshed));
        Assert.Equal(1, changed);
        var row = Assert.Single(await _f.Index.GetAsync([_f.Stamp("a.cbz")], Ct)).Value;
        Assert.Equal(3, row.TagKinds);
    }

    [Fact]
    public async Task RefreshTagKindsLeavesCorrectStaleAndUnknownRowsAlone()
    {
        var path = Spidey();
        await _f.Index.IndexFileAsync(path, Ct);

        Assert.Null(await _f.Index.RefreshTagKindsAsync(path, ["cr"], Ct)); // already correct
        Assert.Null(await _f.Index.RefreshTagKindsAsync(_f.P("unknown.cbz"), ["cbl"], Ct)); // no row (and no file)
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-3)); // the row is stale now
        Assert.Null(await _f.Index.RefreshTagKindsAsync(path, ["cbl"], Ct));
        Assert.Equal("1", await _f.ScalarAsync("SELECT has_tags FROM metadata_index"));
    }

    [Fact]
    public async Task RefreshTagKindsWithoutAnyBlockClearsHasTags()
    {
        var path = Spidey();
        await _f.Index.IndexFileAsync(path, Ct);

        var entry = await _f.Index.RefreshTagKindsAsync(path, [], Ct);

        Assert.NotNull(entry);
        Assert.False(entry.HasTags);
        Assert.Equal(0, entry.TagKinds);
    }

    [Fact]
    public async Task FindByIssueId()
    {
        Spidey("a.cbz");
        _f.BuildZip("b.cbz", 2, ("Series", "Other"), ("Notes", "[Issue ID 999]"));
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        await _f.Index.IndexFileAsync(_f.P("b.cbz"), Ct);

        Assert.Equal(_f.Loc("a.cbz"), Assert.Single(await _f.Index.FindByIssueIdAsync("1234", Ct)).Location);
        Assert.Empty(await _f.Index.FindByIssueIdAsync("5", Ct));
        Assert.Empty(await _f.Index.FindByIssueIdAsync("  ", Ct));
    }

    [Fact]
    public async Task FindBySeriesNormalisesSeriesAndIssue()
    {
        Spidey("a.cbz", "1");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);

        Assert.Single(await _f.Index.FindBySeriesAsync("AMAZING  spider-man!", "01", null, 0, null, Ct));
        Assert.Empty(await _f.Index.FindBySeriesAsync("Amazing Spider-Man", "2", null, 0, null, Ct));
        Assert.Empty(await _f.Index.FindBySeriesAsync("", "1", null, 0, null, Ct));
        Assert.Empty(await _f.Index.FindBySeriesAsync("Amazing Spider-Man", "", null, 0, null, Ct));
    }

    [Theory]
    [InlineData(1999, 0, true)]
    [InlineData(2000, 1, true)]
    [InlineData(1998, 1, true)]
    [InlineData(2001, 1, false)]
    [InlineData(1996, 1, false)]
    public async Task FindBySeriesYearTolerance(int year, int tolerance, bool expected)
    {
        Spidey("a.cbz", "1", "1999");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        var found = await _f.Index.FindBySeriesAsync("Amazing Spider-Man", "1", year, tolerance, null, Ct);
        Assert.Equal(expected, found.Count == 1);
    }

    [Fact]
    public async Task FindBySeriesRestrictedToRoots()
    {
        Spidey("a.cbz");
        var other = Path.Combine(_f.Root2, "b.cbz");
        File.Copy(_f.P("a.cbz"), other);
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        await _f.Index.IndexFileAsync(other, Ct);

        Assert.Equal(2, (await _f.Index.FindBySeriesAsync("Amazing Spider-Man", "1", null, 0, null, Ct)).Count);
        Assert.Equal("Lib2", Assert.Single(await _f.Index.FindBySeriesAsync("Amazing Spider-Man", "1", null, 0, ["lib2"], Ct)).Location.RootName);
        Assert.Empty(await _f.Index.FindBySeriesAsync("Amazing Spider-Man", "1", null, 0, [], Ct));
    }

    [Fact]
    public async Task CountCoverage()
    {
        Spidey("tagged.cbz");
        _f.BuildZip("plain.cbz");
        _f.BuildZip("sub/new.cbz", 2, ("Series", "S"));
        File.WriteAllText(_f.P("notes.txt"), "not a comic");
        await _f.Index.IndexFileAsync(_f.P("tagged.cbz"), Ct);
        await _f.Index.IndexFileAsync(_f.P("plain.cbz"), Ct);

        var (notIndexed, withoutTags) = await _f.Index.CountCoverageAsync(["Lib"], Ct);
        Assert.Equal(1, notIndexed);
        Assert.Equal(1, withoutTags);

        // A changed file counts as not indexed again; unknown roots are ignored.
        File.AppendAllText(_f.P("tagged.cbz"), "x");
        Assert.Equal(2, (await _f.Index.CountCoverageAsync(["Lib", "Unknown"], Ct)).NotIndexed);
        Assert.Equal((0, 0), await _f.Index.CountCoverageAsync([], Ct));
    }

    [Fact]
    public async Task MovedEventMovesRow()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        var target = _f.P("renamed.cbz");
        File.Move(_f.P("a.cbz"), target);

        _f.Events.Publish(new FileEvent(FileEventKind.Moved, _f.P("a.cbz"), target));
        await _f.Index.WaitForPendingEventsAsync();

        var row = Assert.Single(await _f.Index.GetAsync([_f.Stamp("renamed.cbz")], Ct)).Value;
        Assert.Equal("Amazing Spider-Man", row.Series);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task MovedEventReplacesRowAtTarget()
    {
        Spidey("a.cbz");
        _f.BuildZip("b.cbz", 2, ("Series", "Stale"));
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        await _f.Index.IndexFileAsync(_f.P("b.cbz"), Ct);
        File.Move(_f.P("a.cbz"), _f.P("b.cbz"), overwrite: true);

        _f.Events.Publish(new FileEvent(FileEventKind.Moved, _f.P("a.cbz"), _f.P("b.cbz")));
        await _f.Index.WaitForPendingEventsAsync();

        Assert.Equal("Amazing Spider-Man", Assert.Single(await _f.Index.GetAsync([_f.Stamp("b.cbz")], Ct)).Value.Series);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task CaseOnlyRenameKeepsRow()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        File.Move(_f.P("a.cbz"), _f.P("A.cbz"));
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, _f.P("a.cbz"), _f.P("A.cbz")));
        await _f.Index.WaitForPendingEventsAsync();

        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
        Assert.Equal("A.cbz", await _f.ScalarAsync("SELECT relative_path FROM metadata_index"));
    }

    [Fact]
    public async Task FolderMoveMovesAllRowsBelow()
    {
        Spidey("old/x.cbz");
        Spidey("old/deep/y.cbz");
        Spidey("older/z.cbz");
        foreach (var f in new[] { "old/x.cbz", "old/deep/y.cbz", "older/z.cbz" })
        {
            await _f.Index.IndexFileAsync(_f.P(f), Ct);
        }

        Directory.Move(_f.P("old"), _f.P("new"));
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, _f.P("old"), _f.P("new")));
        await _f.Index.WaitForPendingEventsAsync();

        Assert.Equal(3, (await _f.Index.GetAsync([_f.Stamp("new/x.cbz"), _f.Stamp("new/deep/y.cbz"), _f.Stamp("older/z.cbz")], Ct)).Count);
        Assert.Equal("0", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index WHERE relative_path LIKE 'old/%'"));
    }

    [Fact]
    public async Task MovedOutsideRootsDeletesRow()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        var outside = Path.Combine(_f.Base, "out.cbz");
        File.Move(_f.P("a.cbz"), outside);
        _f.Events.Publish(new FileEvent(FileEventKind.Moved, _f.P("a.cbz"), outside));
        await _f.Index.WaitForPendingEventsAsync();
        Assert.Equal("0", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task DeletedEventDeletesRowAndFolderRows()
    {
        Spidey("d/a.cbz");
        Spidey("keep.cbz");
        await _f.Index.IndexFileAsync(_f.P("d/a.cbz"), Ct);
        await _f.Index.IndexFileAsync(_f.P("keep.cbz"), Ct);
        Directory.Delete(_f.P("d"), recursive: true);

        _f.Events.Publish(new FileEvent(FileEventKind.Deleted, _f.P("d")));
        await _f.Index.WaitForPendingEventsAsync();

        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
        Assert.Equal("keep.cbz", await _f.ScalarAsync("SELECT relative_path FROM metadata_index"));
    }

    [Fact]
    public async Task ChangedEventReindexes()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        _f.BuildZip("a.cbz", 5, ("Series", "Renamed Series"), ("Number", "7"));

        _f.Events.Publish(new FileEvent(FileEventKind.Changed, _f.P("a.cbz")));
        await _f.Index.WaitForPendingEventsAsync();

        var row = Assert.Single(await _f.Index.GetAsync([_f.Stamp("a.cbz")], Ct)).Value;
        Assert.Equal("Renamed Series", row.Series);
        Assert.Equal("7", row.Issue);
        Assert.Equal(5, row.PageCount);
        Assert.Null(row.SourceIssueId);
    }

    [Fact]
    public async Task ChangedEventForVanishedFileDeletesRow()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        File.Delete(_f.P("a.cbz"));
        _f.Events.Publish(new FileEvent(FileEventKind.Changed, _f.P("a.cbz")));
        await _f.Index.WaitForPendingEventsAsync();
        Assert.Equal("0", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task EventsOutsideRootsAreIgnored()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        _f.Events.Publish(new FileEvent(FileEventKind.Deleted, Path.Combine(_f.Base, "elsewhere.cbz")));
        _f.Events.Publish(new FileEvent(FileEventKind.Created, _f.P("a.cbz")));
        await _f.Index.WaitForPendingEventsAsync();
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task DisposeUnsubscribesFromEvents()
    {
        Spidey("a.cbz");
        await _f.Index.IndexFileAsync(_f.P("a.cbz"), Ct);
        _f.Index.Dispose();
        _f.Events.Publish(new FileEvent(FileEventKind.Deleted, _f.P("a.cbz")));
        await Task.Delay(100, Ct);
        Assert.Equal("1", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }

    [Fact]
    public async Task ConcurrentIndexingOfManyFilesIsSafe()
    {
        for (var i = 0; i < 12; i++)
        {
            Spidey($"f{i}.cbz", i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => _f.Index.IndexFileAsync(_f.P($"f{i}.cbz"), Ct)));
        Assert.Equal("12", await _f.ScalarAsync("SELECT COUNT(*) FROM metadata_index"));
    }
}
