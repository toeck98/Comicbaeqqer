#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Tests.FileSystem;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Real ZIP/folder (and 7-Zip) stack with the real ComicInfo format.</summary>
internal sealed class PageRig : IDisposable
{
    public PageRig(bool readOnlyRoot = false, IEnumerable<IArchiverFactory>? extra = null)
    {
        Root = new TempRoot(readOnly: readOnlyRoot);
        Events = new FileEventBus();
        var ops = new SafeFileOperations(Root.Policy);
        Subscription = Events.Subscribe(Published.Add);
        var factories = new List<IArchiverFactory> { new ZipArchiverFactory(ops) };
        if (extra is not null)
        {
            factories.AddRange(extra);
        }

        factories.Add(new FolderArchiverFactory());
        Factory = new ComicArchiveFactory(new ArchiveDetector(), factories, new MetadataFormatRegistry([new ComicInfoFormat()]), Root.Policy, new PathLockProvider(), ops, Events);
    }

    public TempRoot Root { get; }

    public FileEventBus Events { get; }

    public List<FileEvent> Published { get; } = [];

    public IDisposable Subscription { get; }

    public ComicArchiveFactory Factory { get; }

    public string P(string name) => Root.P(name);

    public void Dispose()
    {
        Subscription.Dispose();
        Root.Dispose();
    }

    public static byte[] Page(int i) => ZipFixtures.Png(100 + i, 150 + i, 200 * i);

    public static string Info(int pageCount, string? pagesXml = null) =>
        $"<?xml version=\"1.0\"?><ComicInfo><Series>Saga</Series><Number>1</Number><PageCount>{pageCount}</PageCount>{(pagesXml is null ? "" : "<Pages>" + pagesXml + "</Pages>")}</ComicInfo>";

    /// <summary>A CBZ with <paramref name="count"/> pages (001.png ...) and a ComicInfo with an explicit page list.</summary>
    public string Cbz(string name, int count, bool withPages = true, string? infoXml = null)
    {
        var entries = Enumerable.Range(1, count).Select(i => ($"{i:000}.png", Page(i))).ToList();
        var pages = withPages
            ? string.Concat(Enumerable.Range(0, count).Select(i => i == 0 ? $"<Page Image=\"{i}\" Type=\"FrontCover\"/>" : $"<Page Image=\"{i}\" Type=\"Story\" Bookmark=\"b{i}\"/>"))
            : null;
        entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes(infoXml ?? Info(count, pages))));
        return ZipFixtures.Build(P(name), entries);
    }

    public static Dictionary<string, byte[]> Read(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        return z.Entries.Where(e => e.Length > 0 || !e.FullName.EndsWith('/')).ToDictionary(e => e.FullName, e =>
        {
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        });
    }

    public static List<string> PageNames(string zip) => [.. PageList.FromEntries(Read(zip).Keys)];

    public async Task<GenericMetadata> TagsAsync(string path)
    {
        using var archive = Factory.Open(path);
        var read = await archive.ReadTagsAsync("cr", CancellationToken.None);
        Assert.True(read.Success, read.Error);
        return read.Metadata;
    }
}

public sealed class PageOperationsTests : IDisposable
{
    private readonly PageRig _rig = new();

    private static readonly PageOperationOptions Opts = new();

    public void Dispose() => _rig.Dispose();

    private async Task<FileResult> RemoveAsync(string path, params int[] indices)
    {
        using var archive = _rig.Factory.Open(path);
        return await archive.RemovePagesAsync(indices, Opts, CancellationToken.None);
    }

    [Fact]
    public async Task RemoveMiddlePageShiftsNamesAndPageList()
    {
        var path = _rig.Cbz("a.cbz", 5);
        var before = PageRig.Read(path);
        var result = await RemoveAsync(path, 2);

        Assert.Equal(OperationStatus.Success, result.Status);
        var after = PageRig.Read(path);
        Assert.Equal(["001.png", "002.png", "003.png", "004.png"], PageRig.PageNames(path));
        Assert.Equal(before["001.png"], after["001.png"]);
        Assert.Equal(before["002.png"], after["002.png"]);
        Assert.Equal(before["004.png"], after["003.png"]);
        Assert.Equal(before["005.png"], after["004.png"]);

        var meta = await _rig.TagsAsync(path);
        Assert.Equal(4, meta.PageCount);
        Assert.Equal(4, meta.Pages.Count);
        Assert.Equal([0, 1, 2, 3], meta.Pages.Select(p => p.ArchiveIndex));
        Assert.Equal("FrontCover", meta.Pages[0].Type);
        Assert.Equal(["", "b1", "b3", "b4"], meta.Pages.Select(p => p.Bookmark));
        Assert.Empty(Directory.GetFiles(_rig.Root.Root, ".*.tmp"));
        Assert.Contains(_rig.Published, e => e.Kind == FileEventKind.Changed && e.Path == path);
    }

    [Fact]
    public async Task RemoveSeveralPagesAtOnce()
    {
        var path = _rig.Cbz("a.cbz", 6);
        var before = PageRig.Read(path);
        Assert.Equal(OperationStatus.Success, (await RemoveAsync(path, 1, 4, 1)).Status);
        var after = PageRig.Read(path);
        Assert.Equal(["001.png", "002.png", "003.png", "004.png"], PageRig.PageNames(path));
        Assert.Equal(before["003.png"], after["002.png"]);
        Assert.Equal(before["004.png"], after["003.png"]);
        Assert.Equal(before["006.png"], after["004.png"]);
    }

    [Fact]
    public async Task RemoveLastPageTouchesNoOtherPage()
    {
        var path = _rig.Cbz("a.cbz", 4);
        var before = PageRig.Read(path);
        Assert.Equal(OperationStatus.Success, (await RemoveAsync(path, 3)).Status);
        var after = PageRig.Read(path);
        Assert.Equal(before["002.png"], after["002.png"]);
        Assert.False(after.ContainsKey("004.png"));
    }

    [Theory]
    [InlineData(new[] { 0 }, "front cover")]
    [InlineData(new[] { 0, 1, 2 }, "minimum")]
    [InlineData(new[] { 7 }, "does not exist")]
    [InlineData(new[] { -1 }, "does not exist")]
    public async Task InvalidRemovalsAreRejectedAndNothingChanges(int[] indices, string reason)
    {
        var path = _rig.Cbz("a.cbz", 4);
        var bytes = File.ReadAllBytes(path);
        var result = await RemoveAsync(path, indices);

        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("rejected", result.Detail);
        Assert.Contains(reason, result.Message);
        Assert.Contains(path, result.Message);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task RemovingEveryPageIsRejected()
    {
        var path = _rig.Cbz("a.cbz", 3);
        var result = await RemoveAsync(path, 0, 1, 2);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Contains("no pages", result.Message);
    }

    [Fact]
    public async Task MinimumPagesIsConfigurableAndCoverCanBeAllowed()
    {
        var path = _rig.Cbz("a.cbz", 3);
        using var archive = _rig.Factory.Open(path);
        var tooFew = await archive.RemovePagesAsync([2], new PageOperationOptions { MinimumPages = 3 }, CancellationToken.None);
        Assert.Equal("rejected", tooFew.Detail);

        var ok = await archive.RemovePagesAsync([2], new PageOperationOptions { MinimumPages = 2 }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, ok.Status);
        Assert.Equal(2, archive.PageCount);

        var cover = await archive.RemovePagesAsync([0], new PageOperationOptions { MinimumPages = 1, AllowRemovingCover = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, cover.Status);
        var meta = await _rig.TagsAsync(path);
        Assert.Single(meta.Pages);
        Assert.Equal("FrontCover", meta.Pages[0].Type); // the new first page becomes the cover
    }

    [Fact]
    public async Task CoverWithoutExplicitPageListIsStillProtected()
    {
        var path = _rig.Cbz("a.cbz", 5, withPages: false);
        var result = await RemoveAsync(path, 0);
        Assert.Equal("rejected", result.Detail);
        Assert.Contains("front cover", result.Message);
    }

    [Fact]
    public async Task RemovingOneOfTwoFrontCoverPagesIsRejected()
    {
        // Regression R6: the cover safeguard only triggered when ALL cover pages were removed.
        var pages = "<Page Image=\"0\" Type=\"FrontCover\"/><Page Image=\"1\" Type=\"FrontCover\"/>"
            + string.Concat(Enumerable.Range(2, 4).Select(i => $"<Page Image=\"{i}\" Type=\"Story\"/>"));
        var path = _rig.Cbz("two-covers.cbz", 6, infoXml: PageRig.Info(6, pages));
        var result = await RemoveAsync(path, 1);
        Assert.Equal("rejected", result.Detail);
        Assert.Equal(6, PageRig.PageNames(path).Count);
    }

    [Fact]
    public async Task ComicInfoWithoutPageListGetsNoInventedListButANewCount()
    {
        var path = _rig.Cbz("a.cbz", 5, withPages: false);
        Assert.Equal(OperationStatus.Success, (await RemoveAsync(path, 3)).Status);
        var xml = Encoding.UTF8.GetString(PageRig.Read(path)["ComicInfo.xml"]);
        Assert.DoesNotContain("<Pages>", xml);
        Assert.Contains("<PageCount>4</PageCount>", xml);
    }

    [Fact]
    public async Task ArchiveWithoutComicInfoGetsNone()
    {
        var path = ZipFixtures.BuildPages(_rig.P("plain.cbz"), 5);
        Assert.Equal(OperationStatus.Success, (await RemoveAsync(path, 4)).Status);
        Assert.False(PageRig.Read(path).ContainsKey("ComicInfo.xml"));
        Assert.Equal(4, PageRig.PageNames(path).Count);
    }

    [Fact]
    public async Task AddAtEndOnlyAppendsOneEntry()
    {
        var path = _rig.Cbz("a.cbz", 3);
        var before = PageRig.Read(path);
        var data = ZipFixtures.Png(300, 200, 50);
        using var archive = _rig.Factory.Open(path);
        var result = await archive.AddPageAsync(data, "scan.PNG", 3, Opts, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        var after = PageRig.Read(path);
        Assert.Equal(["001.png", "002.png", "003.png", "004.png"], PageRig.PageNames(path));
        Assert.Equal(data, after["004.png"]);
        Assert.Equal(before["003.png"], after["003.png"]);
        var meta = await _rig.TagsAsync(path);
        Assert.Equal(4, meta.PageCount);
        Assert.Equal(3, meta.Pages[3].ArchiveIndex);
        Assert.Equal(data.Length, meta.Pages[3].ByteSize);
        Assert.Equal(300, meta.Pages[3].Width);
        Assert.True(meta.Pages[3].DoublePage);
    }

    [Fact]
    public async Task AddAtFrontShiftsEverythingAndKeepsTheCoverTypeWithItsPage()
    {
        var path = _rig.Cbz("a.cbz", 3);
        var before = PageRig.Read(path);
        var data = ZipFixtures.Png(80, 160, 10);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.AddPageAsync(data, "new.png", 0, Opts, CancellationToken.None)).Status);

        var after = PageRig.Read(path);
        Assert.Equal(["001.png", "002.png", "003.png", "004.png"], PageRig.PageNames(path));
        Assert.Equal(data, after["001.png"]);
        Assert.Equal(before["001.png"], after["002.png"]);
        Assert.Equal(before["003.png"], after["004.png"]);
        var meta = await _rig.TagsAsync(path);
        Assert.Equal(["", "FrontCover", "Story", "Story"], meta.Pages.Select(p => p.Type));
        Assert.Equal([0, 1, 2, 3], meta.Pages.Select(p => p.ArchiveIndex));
        Assert.False(meta.Pages[0].DoublePage);
    }

    [Fact]
    public async Task AddedImageWithOtherExtensionKeepsNaturalOrder()
    {
        var path = _rig.Cbz("a.cbz", 3);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.AddPageAsync([0xFF, 0xD8, 0xFF, 0xD9], "x.jpg", 1, Opts, CancellationToken.None)).Status);
        Assert.Equal(["001.png", "002.jpg", "003.png", "004.png"], PageRig.PageNames(path));
        Assert.Equal([0xFF, 0xD8, 0xFF, 0xD9], PageRig.Read(path)["002.jpg"]);
    }

    [Fact]
    public async Task AddedPageNamesFollowNumberingWithoutPaddingAndSubfolders()
    {
        var path = ZipFixtures.Build(_rig.P("n.cbz"), Enumerable.Range(1, 10).Select(i => ($"vol/page_{i}.png", PageRig.Page(i))).ToList());
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.AddPageAsync(PageRig.Page(11), "z.png", 10, Opts, CancellationToken.None)).Status);
        Assert.Equal("vol/page_11.png", PageRig.PageNames(path)[^1]);
        Assert.Equal(PageRig.Page(11), PageRig.Read(path)["vol/page_11.png"]);
    }

    [Theory]
    [InlineData("doc.txt")]
    [InlineData("noext")]
    [InlineData("")]
    public async Task AddingANonImageNameIsRejected(string name)
    {
        var path = _rig.Cbz("a.cbz", 3);
        using var archive = _rig.Factory.Open(path);
        var result = await archive.AddPageAsync([1, 2, 3], name, 0, Opts, CancellationToken.None);
        Assert.Equal("rejected", result.Detail);
    }

    [Fact]
    public async Task AddWithBadPositionOrEmptyDataIsRejected()
    {
        var path = _rig.Cbz("a.cbz", 3);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal("rejected", (await archive.AddPageAsync([1], "a.png", 4, Opts, CancellationToken.None)).Detail);
        Assert.Equal("rejected", (await archive.AddPageAsync([1], "a.png", -1, Opts, CancellationToken.None)).Detail);
        Assert.Equal("rejected", (await archive.AddPageAsync([], "a.png", 0, Opts, CancellationToken.None)).Detail);
    }

    [Fact]
    public async Task ReplaceKeepsTypeAndBookmarkAndUpdatesMeasures()
    {
        var path = _rig.Cbz("a.cbz", 4);
        var before = PageRig.Read(path);
        var data = ZipFixtures.Png(500, 300, 99);
        using var archive = _rig.Factory.Open(path);
        var result = await archive.ReplacePageAsync(1, data, "other.png", Opts, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        var after = PageRig.Read(path);
        Assert.Equal(data, after["002.png"]);
        Assert.Equal(before["001.png"], after["001.png"]);
        Assert.Equal(before["003.png"], after["003.png"]);
        var meta = await _rig.TagsAsync(path);
        Assert.Equal("Story", meta.Pages[1].Type);
        Assert.Equal("b1", meta.Pages[1].Bookmark);
        Assert.Equal(500, meta.Pages[1].Width);
        Assert.Equal(300, meta.Pages[1].Height);
        Assert.True(meta.Pages[1].DoublePage);
        Assert.Equal(data.Length, meta.Pages[1].ByteSize);
    }

    [Fact]
    public async Task ReplaceWithOtherExtensionRenamesTheEntry()
    {
        var path = _rig.Cbz("a.cbz", 3);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.ReplacePageAsync(0, [0xFF, 0xD8, 0xFF, 0xD9], "x.jpg", Opts, CancellationToken.None)).Status);
        var names = PageRig.PageNames(path);
        Assert.Equal(["001.jpg", "002.png", "003.png"], names);
        Assert.False(PageRig.Read(path).ContainsKey("001.png"));
        Assert.Equal("FrontCover", (await _rig.TagsAsync(path)).Pages[0].Type);
    }

    [Fact]
    public async Task ReplaceWithBadIndexIsRejected()
    {
        var path = _rig.Cbz("a.cbz", 3);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal("rejected", (await archive.ReplacePageAsync(3, [1], "a.png", Opts, CancellationToken.None)).Detail);
    }

    [Fact]
    public async Task MoveForwardRotatesContentThroughStableNames()
    {
        var path = _rig.Cbz("a.cbz", 5);
        var before = PageRig.Read(path);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.MovePageAsync(1, 3, Opts, CancellationToken.None)).Status);

        var after = PageRig.Read(path);
        Assert.Equal(["001.png", "002.png", "003.png", "004.png", "005.png"], PageRig.PageNames(path));
        Assert.Equal(before["001.png"], after["001.png"]);
        Assert.Equal(before["003.png"], after["002.png"]);
        Assert.Equal(before["004.png"], after["003.png"]);
        Assert.Equal(before["002.png"], after["004.png"]);
        Assert.Equal(before["005.png"], after["005.png"]);
        var meta = await _rig.TagsAsync(path);
        Assert.Equal(["b2", "b3", "b1"], new[] { meta.Pages[1].Bookmark, meta.Pages[2].Bookmark, meta.Pages[3].Bookmark });
        Assert.Equal([0, 1, 2, 3, 4], meta.Pages.Select(p => p.DisplayIndex));
    }

    [Fact]
    public async Task MoveToFrontMovesTheCoverTypeAlong()
    {
        var path = _rig.Cbz("a.cbz", 4);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.MovePageAsync(3, 0, Opts, CancellationToken.None)).Status);
        var meta = await _rig.TagsAsync(path);
        Assert.Equal(["Story", "FrontCover", "Story", "Story"], meta.Pages.Select(p => p.Type));
        Assert.Equal("b3", meta.Pages[0].Bookmark);
    }

    [Fact]
    public async Task MoveInCustomReadingOrderKeepsTheReadingOrder()
    {
        // reading order: archive pages 0, 2, 1, 3
        var xml = PageRig.Info(4, "<Page Image=\"0\" Type=\"FrontCover\"/><Page Image=\"2\"/><Page Image=\"1\"/><Page Image=\"3\"/>");
        var path = _rig.Cbz("a.cbz", 4, infoXml: xml);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.MovePageAsync(3, 1, Opts, CancellationToken.None)).Status);
        var meta = await _rig.TagsAsync(path);

        // old archive 3 is now 1; old 1 -> 2, old 2 -> 3; reading order of the others stays: 0, 3(old 2), 2(old 1), then moved page last
        var reading = meta.Pages.OrderBy(p => p.DisplayIndex).Select(p => p.ArchiveIndex).ToList();
        Assert.Equal([0, 3, 2, 1], reading);
    }

    [Fact]
    public async Task MoveToSamePositionOrOutOfRange()
    {
        var path = _rig.Cbz("a.cbz", 3);
        var bytes = File.ReadAllBytes(path);
        using var archive = _rig.Factory.Open(path);
        var same = await archive.MovePageAsync(1, 1, Opts, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, same.Status);
        Assert.Equal("unchanged", same.Detail);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal("rejected", (await archive.MovePageAsync(0, 3, Opts, CancellationToken.None)).Detail);
        Assert.Equal("rejected", (await archive.MovePageAsync(-1, 0, Opts, CancellationToken.None)).Detail);
    }

    [Fact]
    public async Task DryRunWritesNothing()
    {
        var path = _rig.Cbz("a.cbz", 5);
        var bytes = File.ReadAllBytes(path);
        using var archive = _rig.Factory.Open(path);
        var result = await archive.RemovePagesAsync([1], new PageOperationOptions { DryRun = true }, CancellationToken.None);
        Assert.Equal("dry-run", result.Detail);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ConcurrentModificationIsDetected()
    {
        var path = _rig.Cbz("a.cbz", 5);
        using var archive = _rig.Factory.Open(path);
        var stale = archive.Version;
        File.AppendAllText(path, "x");
        var result = await archive.RemovePagesAsync([1], new PageOperationOptions { ExpectedVersion = stale }, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Equal("modified-externally", result.Detail);
    }

    [Fact]
    public async Task ReadOnlyRootIsSkippedLikeTags()
    {
        using var rig = new PageRig(readOnlyRoot: true);
        var path = rig.Cbz("a.cbz", 5);
        using var archive = rig.Factory.Open(path);
        var result = await archive.RemovePagesAsync([1], Opts, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        Assert.Contains("change pages", result.Message);
    }

    [Fact]
    public async Task FolderArchiveSupportsAllOperations()
    {
        var folder = _rig.P("comic");
        Directory.CreateDirectory(folder);
        for (var i = 1; i <= 5; i++)
        {
            File.WriteAllBytes(Path.Combine(folder, $"{i:000}.png"), PageRig.Page(i));
        }

        using var archive = _rig.Factory.Open(folder);
        Assert.Equal(OperationStatus.Success, (await archive.RemovePagesAsync([1], Opts, CancellationToken.None)).Status);
        Assert.Equal(PageRig.Page(3), File.ReadAllBytes(Path.Combine(folder, "002.png")));
        Assert.False(File.Exists(Path.Combine(folder, "005.png")));

        Assert.Equal(OperationStatus.Success, (await archive.AddPageAsync(PageRig.Page(9), "n.png", 4, Opts, CancellationToken.None)).Status);
        Assert.Equal(PageRig.Page(9), File.ReadAllBytes(Path.Combine(folder, "005.png")));

        Assert.Equal(OperationStatus.Success, (await archive.MovePageAsync(0, 4, Opts, CancellationToken.None)).Status);
        Assert.Equal(PageRig.Page(1), File.ReadAllBytes(Path.Combine(folder, "005.png")));

        Assert.Equal(OperationStatus.Success, (await archive.ReplacePageAsync(0, PageRig.Page(8), "r.png", Opts, CancellationToken.None)).Status);
        Assert.Equal(PageRig.Page(8), File.ReadAllBytes(Path.Combine(folder, "001.png")));
        Assert.Equal(5, archive.PageCount);
    }

    [Fact]
    public async Task ArchiveStaysUsableAfterOperations()
    {
        var path = _rig.Cbz("a.cbz", 6);
        using var archive = _rig.Factory.Open(path);
        Assert.Equal(OperationStatus.Success, (await archive.RemovePagesAsync([5], Opts, CancellationToken.None)).Status);
        Assert.Equal(5, archive.PageCount);
        Assert.Equal(OperationStatus.Success, (await archive.AddPageAsync(PageRig.Page(7), "x.png", 5, Opts, CancellationToken.None)).Status);
        Assert.Equal(6, archive.PageCount);
        var page = await archive.ReadPageAsync(5, CancellationToken.None);
        Assert.Equal(PageRig.Page(7), page.Data);
    }

    [Fact]
    public async Task EncryptedOrUnreadableArchivesFailWithoutChange()
    {
        var path = _rig.P("bad.cbz");
        File.WriteAllText(path, "not a zip at all");
        using var archive = _rig.Factory.Open(path);
        var result = await archive.RemovePagesAsync([0], Opts, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Equal("not a zip at all", File.ReadAllText(path));
    }

    [Fact]
    public void PlannerFallsBackToRenumberingWhenSlotsAreNotNaturallySorted()
    {
        // an unsorted old list cannot occur from PageList.FromEntries, but the planner must still never emit an inconsistent result
        PageEditItem[] items = [new(0, null, null), new(1, null, null)];
        var plan = PageEditPlanner.Plan(["b.png", "a.png"], items, _ => [1]);
        Assert.True(plan.Renumbered);
        Assert.Equal(["001.png", "002.png"], plan.NewNames);
        Assert.True(PageEditPlanner.IsConsistent(plan.NewNames));
    }

    [Theory]
    [InlineData("page_09", "page_10")]
    [InlineData("page9", "page10")]
    [InlineData("a/001", "a/002")]
    [InlineData("cover", "cover_001")]
    [InlineData("x99", "x100")]
    public void IncrementKeepsWidthAndNaturalOrder(string stem, string expected)
    {
        Assert.Equal(expected, PageEditPlanner.Increment(stem));
        Assert.True(PageEditPlanner.IsConsistent([stem + ".png", expected + ".png"]));
    }
}

public sealed class PageListEditorTests
{
    private static GenericMetadata Meta(params (string Type, int Display)[] pages)
    {
        var meta = new GenericMetadata();
        for (var i = 0; i < pages.Length; i++)
        {
            meta.Pages.Add(new PageInfo { ArchiveIndex = i, DisplayIndex = pages[i].Display, Type = pages[i].Type });
        }

        meta.PageCount = pages.Length;
        return meta;
    }

    [Fact]
    public void RemovingTheCoverMarksTheNewFirstPage()
    {
        var meta = Meta(("FrontCover", 0), ("Story", 1), ("Story", 2));
        PageListEditor.Apply(meta, ["a.png", "b.png", "c.png"], ["b.png", "c.png"], [1, 2], new Dictionary<int, PageListEditor.Measure>());
        Assert.Equal(2, meta.PageCount);
        Assert.Equal("FrontCover", meta.Pages[0].Type);
        Assert.Equal(["b.png", "c.png"], meta.Pages.Select(p => p.Filename));
    }

    [Fact]
    public void NewPageIsInsertedBeforeItsArchiveSuccessorInCustomReadingOrder()
    {
        var meta = Meta(("FrontCover", 0), ("Story", 2), ("Story", 1));
        PageListEditor.Apply(
            meta,
            ["a.png", "b.png", "c.png"],
            ["a.png", "n.png", "b.png", "c.png"],
            [0, null, 1, 2],
            new Dictionary<int, PageListEditor.Measure> { [1] = new(10, 20, 10) });

        Assert.Equal([0, 3, 1, 2], meta.Pages.OrderBy(p => p.DisplayIndex).Select(p => p.ArchiveIndex));
        Assert.Equal(true, meta.Pages[1].DoublePage);
        Assert.Equal(10, meta.Pages[1].ByteSize);
        Assert.Null(meta.Pages[1].Key);
    }

    [Fact]
    public void NoPageListOnlyUpdatesTheCount()
    {
        var meta = new GenericMetadata { PageCount = 5 };
        PageListEditor.Apply(meta, ["a", "b", "c", "d", "e"], ["a", "b", "c", "d"], [0, 1, 2, 3], new Dictionary<int, PageListEditor.Measure>());
        Assert.Equal(4, meta.PageCount);
        Assert.Empty(meta.Pages);
    }

    [Fact]
    public void ReplaceDropsStaleKeyAndResetsDoublePage()
    {
        var meta = Meta(("FrontCover", 0), ("Story", 1), ("Story", 2));
        meta.Pages[1].Key = "old";
        meta.Pages[1].DoublePage = true;
        PageListEditor.Apply(meta, ["a", "b", "c"], ["a", "b", "c"], [0, 1, 2], new Dictionary<int, PageListEditor.Measure> { [1] = new(5, 10, 20) });
        Assert.Null(meta.Pages[1].Key);
        Assert.False(meta.Pages[1].DoublePage);
        Assert.Equal("Story", meta.Pages[1].Type);
    }
}

/// <summary>CB7 with the real 7-Zip (skipped when it is missing).</summary>
public sealed class PageOperationsSevenZipTests : IDisposable
{
    private readonly SevenZipHarness _seven;
    private readonly PageRig _rig;

    public PageOperationsSevenZipTests()
    {
        SevenZipTool.Require();
        _seven = new SevenZipHarness();
        _rig = new PageRig(extra: [new SevenZipArchiverFactory(_seven.Runner, _seven.Cache)]);
    }

    public void Dispose()
    {
        _rig.Dispose();
        _seven.Dispose();
    }

    private string BuildCb7(int count)
    {
        var entries = Enumerable.Range(1, count).Select(i => ($"{i:000}.png", PageRig.Page(i))).ToList();
        var pages = string.Concat(Enumerable.Range(0, count).Select(i => i == 0 ? $"<Page Image=\"{i}\" Type=\"FrontCover\"/>" : $"<Page Image=\"{i}\"/>"));
        entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes(PageRig.Info(count, pages))));
        var built = _seven.Build("a.cb7", "7z", entries);
        var target = _rig.P("a.cb7");
        File.Move(built, target);
        return target;
    }

    private static async Task<List<byte[]>> PagesAsync(IComicArchive archive)
    {
        var list = new List<byte[]>();
        for (var i = 0; i < archive.PageCount; i++)
        {
            list.Add((await archive.ReadPageAsync(i, CancellationToken.None)).Data!);
        }

        return list;
    }

    [Fact]
    public async Task AllOperationsWorkOnCb7()
    {
        var path = BuildCb7(5);
        var originals = Enumerable.Range(1, 5).Select(PageRig.Page).ToList();
        var opts = new PageOperationOptions();
        using (var archive = _rig.Factory.Open(path))
        {
            Assert.True(archive.GetCapabilities().CanWriteTags);
            Assert.Equal(OperationStatus.Success, (await archive.RemovePagesAsync([2], opts, CancellationToken.None)).Status);
            Assert.Equal(4, archive.PageCount);
        }

        using (var archive = _rig.Factory.Open(path))
        {
            var pages = await PagesAsync(archive);
            Assert.Equal([originals[0], originals[1], originals[3], originals[4]], pages);
            var extra = PageRig.Page(9);
            Assert.Equal(OperationStatus.Success, (await archive.AddPageAsync(extra, "n.png", 1, opts, CancellationToken.None)).Status);
            Assert.Equal(OperationStatus.Success, (await archive.MovePageAsync(0, 4, opts, CancellationToken.None)).Status);
            Assert.Equal(OperationStatus.Success, (await archive.ReplacePageAsync(0, PageRig.Page(8), "r.png", opts, CancellationToken.None)).Status);
        }

        using (var archive = _rig.Factory.Open(path))
        {
            var pages = await PagesAsync(archive);
            Assert.Equal([PageRig.Page(8), originals[1], originals[3], originals[4], originals[0]], pages);
            var read = await archive.ReadTagsAsync("cr", CancellationToken.None);
            Assert.True(read.Success);
            Assert.Equal(5, read.Metadata.PageCount);
            Assert.Equal("FrontCover", read.Metadata.Pages[4].Type);
        }
    }

    [Fact]
    public async Task Cb7RejectsInvalidResults()
    {
        var path = BuildCb7(3);
        using var archive = _rig.Factory.Open(path);
        var result = await archive.RemovePagesAsync([1], new PageOperationOptions(), CancellationToken.None);
        Assert.Equal("rejected", result.Detail);
    }
}
