#pragma warning disable xUnit1051 // NSubstitute arg matchers use default tokens
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Web.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class ProjectLogicTests
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private static FileEntry Entry(string root, string path, string? series = null, string? issue = null, FileEntryState state = FileEntryState.Listed, OperationStatus? status = null)
    {
        var location = new FileLocation(root, path);
        return new FileEntry
        {
            Name = location.Name,
            Location = location,
            State = state,
            LastStatus = status,
            Index = series is null ? null : new IndexEntry { Location = location, Version = new FileVersion(1, DateTime.UtcNow), Series = series, Issue = issue },
            ProjectItem = new ProjectItem { ItemId = Guid.NewGuid(), ProjectId = Guid.Empty, Location = location },
        };
    }

    [Theory]
    [InlineData("Comics", "Marvel/X-Men/a.cbz", "Comics › Marvel › X-Men")]
    [InlineData("Comics", "a.cbz", "Comics")]
    [InlineData("Archiv", "Scans/a.cbz", "Archiv › Scans")]
    public void FolderTextShowsShareAndRelativeFolder(string root, string path, string expected) =>
        Assert.Equal(expected, ProjectViewLogic.FolderText(new FileLocation(root, path)));

    [Fact]
    public void FolderTextOfAPlaceholderIsTheNoFolderText() =>
        Assert.Equal(ProjectViewLogic.NoFolderText, ProjectViewLogic.FolderText(null));

    [Fact]
    public void FolderLocationIsTheParentFolder()
    {
        Assert.Equal(new FileLocation("Comics", "Marvel/X-Men"), ProjectViewLogic.FolderLocation(new FileLocation("Comics", "Marvel/X-Men/a.cbz")));
        Assert.Equal(new FileLocation("Comics", ""), ProjectViewLogic.FolderLocation(new FileLocation("Comics", "a.cbz")));
    }

    [Theory]
    [InlineData(FileEntryState.Missing, null, true)]
    [InlineData(FileEntryState.RootUnavailable, null, true)]
    [InlineData(FileEntryState.Error, null, true)]
    [InlineData(FileEntryState.Indexed, OperationStatus.Success, false)]
    [InlineData(FileEntryState.Indexed, OperationStatus.NoMatch, true)]
    [InlineData(FileEntryState.Indexed, OperationStatus.LowConfidence, true)]
    [InlineData(FileEntryState.Indexed, OperationStatus.WriteFailed, true)]
    [InlineData(FileEntryState.Indexed, OperationStatus.Skipped, true)]
    [InlineData(FileEntryState.Listed, null, false)]
    public void IsProblemCoversFailuresReviewsAndMissingFiles(FileEntryState state, OperationStatus? status, bool expected) =>
        Assert.Equal(expected, ProjectViewLogic.IsProblem(Entry("Comics", "a.cbz", state: state, status: status)));

    [Fact]
    public void StatusFilterSelectsTheRightEntries()
    {
        var ok = Entry("Comics", "ok.cbz", status: OperationStatus.Success);
        var bad = Entry("Comics", "bad.cbz", status: OperationStatus.NoMatch);
        var gone = Entry("Comics", "gone.cbz", state: FileEntryState.Missing);
        var fresh = Entry("Comics", "fresh.cbz");
        FileEntry[] all = [ok, bad, gone, fresh];

        Assert.Equal(4, ProjectViewLogic.Arrange(all, ProjectViewMode.CustomOrder, ProjectStatusFilter.All).Count);
        Assert.Equal([bad, gone], ProjectViewLogic.Arrange(all, ProjectViewMode.CustomOrder, ProjectStatusFilter.Problems));
        Assert.Equal([ok], ProjectViewLogic.Arrange(all, ProjectViewMode.CustomOrder, ProjectStatusFilter.Succeeded));
        Assert.Equal([gone], ProjectViewLogic.Arrange(all, ProjectViewMode.CustomOrder, ProjectStatusFilter.Missing));
    }

    [Fact]
    public void StatusTextIsGerman()
    {
        Assert.Equal("fehlt", ProjectViewLogic.StatusText(Entry("Comics", "a.cbz", state: FileEntryState.Missing)));
        Assert.Equal("Freigabe nicht verfügbar", ProjectViewLogic.StatusText(Entry("Comics", "a.cbz", state: FileEntryState.RootUnavailable)));
        Assert.Equal("–", ProjectViewLogic.StatusText(Entry("Comics", "a.cbz")));
        Assert.NotEqual("–", ProjectViewLogic.StatusText(Entry("Comics", "a.cbz", status: OperationStatus.NoMatch)));
    }

    [Fact]
    public void CustomOrderKeepsTheStoreOrder()
    {
        FileEntry[] all = [Entry("Comics", "z.cbz"), Entry("Comics", "a.cbz"), Entry("Archiv", "m.cbz")];
        Assert.Equal(all, ProjectViewLogic.Arrange(all, ProjectViewMode.CustomOrder, ProjectStatusFilter.All));
    }

    [Fact]
    public void FlatOrdersBySeriesThenNumberNaturally()
    {
        var a10 = Entry("Comics", "x/10.cbz", "X-Men", "10");
        var a2 = Entry("Comics", "y/2.cbz", "X-Men", "2");
        var b1 = Entry("Archiv", "b.cbz", "Avengers", "1");
        var untagged = Entry("Comics", "aaa.cbz");

        var result = ProjectViewLogic.Arrange([untagged, a10, a2, b1], ProjectViewMode.Flat, ProjectStatusFilter.All);

        Assert.Equal([b1, a2, a10, untagged], result);
    }

    [Fact]
    public void ByFolderGroupsFoldersNaturallyAndOrdersInsideByNumber()
    {
        var f10 = Entry("Comics", "Folder 10/a.cbz", "S", "1");
        var f2b = Entry("Comics", "Folder 2/b.cbz", "S", "2");
        var f2a = Entry("Comics", "Folder 2/a.cbz", "S", "1");
        var archive = Entry("Archiv", "z.cbz", "S", "1");

        var result = ProjectViewLogic.Arrange([f10, f2b, f2a, archive], ProjectViewMode.ByFolder, ProjectStatusFilter.All);

        Assert.Equal([archive, f2a, f2b, f10], result);
    }

    [Fact]
    public void ArrangeIsStableForEqualKeys()
    {
        var first = Entry("Comics", "same.cbz");
        var second = Entry("Comics", "same.cbz");
        var result = ProjectViewLogic.Arrange([second, first], ProjectViewMode.Flat, ProjectStatusFilter.All);
        Assert.Same(second, result[0]);
        Assert.Same(first, result[1]);
    }

    [Fact]
    public void ReorderMovesTheBlockBeforeTheTarget()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();

        var result = ProjectViewLogic.Reorder(ids, [ids[4], ids[1]], ids[0]);

        Assert.Equal([ids[1], ids[4], ids[0], ids[2], ids[3], ids[5]], result);
    }

    [Fact]
    public void ReorderWithoutTargetMovesToTheEnd()
    {
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        Assert.Equal([ids[1], ids[2], ids[3], ids[0]], ProjectViewLogic.Reorder(ids, [ids[0]], null));
    }

    [Fact]
    public void ReorderOntoAMovedItemOrWithUnknownIdsChangesNothing()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        Assert.Equal(ids, ProjectViewLogic.Reorder(ids, [ids[1]], ids[1]));
        Assert.Equal(ids, ProjectViewLogic.Reorder(ids, [Guid.NewGuid()], ids[0]));
        Assert.Equal(ids, ProjectViewLogic.Reorder(ids, [], ids[0]));
    }

    [Fact]
    public void ReorderWithUnknownTargetAppends()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        Assert.Equal([ids[1], ids[2], ids[0]], ProjectViewLogic.Reorder(ids, [ids[0]], Guid.NewGuid()));
    }

    [Fact]
    public void LocationsOfDeduplicatesAndSkipsPlaceholders()
    {
        var a = Entry("Comics", "a.cbz");
        var aAgain = Entry("comics", "a.cbz");
        var placeholder = new FileEntry { Name = "x", State = FileEntryState.Placeholder };
        var noLocation = new FileEntry { Name = "y" };

        var result = ProjectAddLogic.LocationsOf([a, aAgain, placeholder, noLocation, Entry("Archiv", "b.cbz")]);

        Assert.Equal([new FileLocation("Comics", "a.cbz"), new FileLocation("Archiv", "b.cbz")], result);
    }

    [Fact]
    public async Task AddAsyncReturnsNullForAnEmptySelectionWithoutCallingTheStore()
    {
        var store = Substitute.For<IProjectStore>();

        Assert.Null(await ProjectAddLogic.AddAsync(store, Guid.NewGuid(), [], Ct));

        await store.DidNotReceiveWithAnyArgs().AddFilesAsync(default, default!, default);
    }

    [Fact]
    public async Task AddAsyncPassesTheDistinctLocations()
    {
        var store = Substitute.For<IProjectStore>();
        var id = Guid.NewGuid();
        store.AddFilesAsync(id, Arg.Any<IReadOnlyList<FileLocation>>(), Arg.Any<CancellationToken>()).Returns(new ProjectAddResult(2, 0));

        var result = await ProjectAddLogic.AddAsync(store, id, [Entry("Comics", "a.cbz"), Entry("Comics", "a.cbz"), Entry("Comics", "b.cbz")], Ct);

        Assert.Equal(new ProjectAddResult(2, 0), result);
        await store.Received(1).AddFilesAsync(id, Arg.Is<IReadOnlyList<FileLocation>>(l => l.Count == 2), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(2, 0, "X", "2 Dateien zu „X“ hinzugefügt.")]
    [InlineData(1, 0, "X", "1 Datei zu „X“ hinzugefügt.")]
    [InlineData(0, 3, "X", "3 Dateien waren bereits im Projekt.")]
    [InlineData(0, 1, "X", "1 Datei war bereits im Projekt.")]
    [InlineData(2, 3, "X", "2 Dateien zu „X“ hinzugefügt. 3 Dateien waren bereits im Projekt.")]
    [InlineData(1, 0, null, "1 Datei zu dem Projekt hinzugefügt.")]
    [InlineData(0, 0, "X", "Keine Dateien hinzugefügt.")]
    public void ResultTextIsGerman(int added, int present, string? name, string expected) =>
        Assert.Equal(expected, ProjectAddLogic.ResultText(new ProjectAddResult(added, present), name));

    [Theory]
    [InlineData("X-Men Crossover 1991", "X-Men Crossover 1991.csv")]
    [InlineData("a/b", "a_b.csv")]
    [InlineData("", "Projekt.csv")]
    [InlineData(null, "Projekt.csv")]
    [InlineData("  ", "Projekt.csv")]
    public void CsvFileNameIsSanitised(string? name, string expected) => Assert.Equal(expected, ProjectCsv.FileName(name));
}
