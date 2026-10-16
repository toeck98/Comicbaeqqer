using System.Text;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Data;

public sealed class ReadingListImporterTests : IDisposable
{
    private readonly IndexFixture _f = new();
    private readonly ProjectStore _store;

    public ReadingListImporterTests()
    {
        _store = new ProjectStore(_f.Database, _f.Policy, _f.Events, TimeProvider.System, _f.Index, NullLogger<ProjectStore>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _store.Dispose();
        _f.Dispose();
    }

    private FileLocation Touch(string relative)
    {
        var path = Path.Combine(_f.Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return _f.Loc(relative);
    }

    private static ReadingListBook Book(string series, string number, string? cv = null) =>
        new(series, number, "2015", "2015", cv is null ? [] : [new ReadingListDatabaseRef("cv", "9", cv)]);

    [Fact]
    public async Task ProjectFollowsListOrderWithPlaceholdersInBetween()
    {
        var b = Touch("b.cbz");
        var d = Touch("d.cbz");
        var entries = new List<ReadingListImportEntry>
        {
            new(Book("S", "1"), 0, null),
            new(Book("S", "2"), 1, d),
            new(Book("S", "3"), 2, null),
            new(Book("S", "4"), 3, b),
            new(Book("S", "5"), 4, null),
        };

        var project = await ReadingListImporter.CreateProjectAsync(_store, "Secret Wars (2015)", "dom\\tim", entries, Ct);

        Assert.Equal("Secret Wars (2015)", project.Name);
        Assert.Equal(5, project.ItemCount);
        var items = await _store.GetItemsAsync(project.Id, Ct);
        Assert.Equal(["1", "d.cbz", "3", "b.cbz", "5"], items.Select(i => i.Placeholder?.Number ?? i.Location!.RelativePath));
        Assert.Equal("S", items[0].Placeholder!.Series);
        Assert.Equal("2015", items[0].Placeholder!.Year);
    }

    [Fact]
    public async Task PlaceholdersKeepIdsAndDatabases()
    {
        var entries = new[] { new ReadingListImportEntry(Book("S", "1", cv: "491733"), 0, null) };

        var project = await ReadingListImporter.CreateProjectAsync(_store, "P", null, entries, Ct);

        var item = Assert.Single(await _store.GetItemsAsync(project.Id, Ct));
        var database = Assert.Single(item.Placeholder!.Databases);
        Assert.Equal("491733", database.IssueId);
        Assert.Null(item.Location);
    }

    [Fact]
    public async Task PlaceholderCanBeAssignedLater()
    {
        var a = Touch("a.cbz");
        var project = await ReadingListImporter.CreateProjectAsync(_store, "P", null, [new ReadingListImportEntry(Book("S", "1"), 0, null), new ReadingListImportEntry(Book("S", "2"), 1, a)], Ct);
        var placeholder = (await _store.GetItemsAsync(project.Id, Ct)).Single(i => i.Location is null);
        var late = Touch("late.cbz");

        await _store.AssignPlaceholderAsync(placeholder.ItemId, late, Ct);

        var items = await _store.GetItemsAsync(project.Id, Ct);
        Assert.Equal(["late.cbz", "a.cbz"], items.Select(i => i.Location!.RelativePath));
        Assert.All(items, i => Assert.Null(i.Placeholder));
    }

    [Fact]
    public async Task SameFileTwiceIsAddedOnceAndOrderStaysStable()
    {
        var a = Touch("a.cbz");
        var b = Touch("b.cbz");
        var entries = new[]
        {
            new ReadingListImportEntry(Book("S", "1"), 0, a),
            new ReadingListImportEntry(Book("S", "2"), 1, b),
            new ReadingListImportEntry(Book("S", "3"), 2, a),
        };

        var project = await ReadingListImporter.CreateProjectAsync(_store, "P", null, entries, Ct);

        var items = await _store.GetItemsAsync(project.Id, Ct);
        Assert.Equal(["a.cbz", "b.cbz"], items.Select(i => i.Location!.RelativePath));
    }

    [Fact]
    public async Task EntriesAreOrderedByPositionNotByArgumentOrder()
    {
        var a = Touch("a.cbz");
        var b = Touch("b.cbz");

        var project = await ReadingListImporter.CreateProjectAsync(_store, "P", null,
            [new ReadingListImportEntry(Book("S", "2"), 5, b), new ReadingListImportEntry(Book("S", "1"), 2, a)], Ct);

        Assert.Equal(["a.cbz", "b.cbz"], (await _store.GetItemsAsync(project.Id, Ct)).Select(i => i.Location!.RelativePath));
    }

    [Fact]
    public async Task EmptyEntryListCreatesEmptyProject()
    {
        var project = await ReadingListImporter.CreateProjectAsync(_store, "Leer", null, [], Ct);

        Assert.Equal(0, project.ItemCount);
        Assert.Empty(await _store.GetItemsAsync(project.Id, Ct));
    }

    [Fact]
    public async Task FailureRemovesTheHalfCreatedProject()
    {
        var store = Substitute.For<IProjectStore>();
        var id = Guid.NewGuid();
        store.CreateAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new Project { Id = id, Name = "P" });
        store.AddFilesAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<ProjectAddResult>(new IOException("boom")));

        await Assert.ThrowsAsync<IOException>(() => ReadingListImporter.CreateProjectAsync(store, "P", null, [new ReadingListImportEntry(Book("S", "1"), 0, new FileLocation("Lib", "a.cbz"))], Ct));

        await store.Received(1).DeleteAsync(id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MissingCsvListsOnlyTheGivenEntriesWithBomSemicolonAndEscaping()
    {
        var entries = new[]
        {
            new ReadingListImportEntry(new ReadingListBook("Spider-Man; \"Blue\"", "=1+1", "1963", "1963", [new ReadingListDatabaseRef("cv", "1", "42")]), 6, null),
            new ReadingListImportEntry(new ReadingListBook("Hawkeye", "3", null, null, []), 1, null),
        };
        using var stream = new MemoryStream();

        await ReadingListImporter.WriteMissingCsvAsync(entries, stream, Ct);

        var bytes = stream.ToArray();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Nr.;Serie;Heft;Band;Jahr;Comic-Vine-ID", lines[0]);
        Assert.Equal("2;Hawkeye;3;;;", lines[1]);
        Assert.Equal("7;\"Spider-Man; \"\"Blue\"\"\";'=1+1;1963;1963;42", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public async Task MissingCsvOfNothingHasOnlyTheHeader()
    {
        using var stream = new MemoryStream();

        await ReadingListImporter.WriteMissingCsvAsync([], stream, Ct);

        Assert.Single(Encoding.UTF8.GetString(stream.ToArray()[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }
}
