#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these file system tests

using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Tests.FileSystem;

public sealed class ComicFileScannerTests
{
    private static async Task<List<ScanItem>> Scan(TempRoot t, IEnumerable<string> paths, ScanOptions? options = null, CancellationToken ct = default)
    {
        var scanner = new ComicFileScanner(t.Policy);
        var result = new List<ScanItem>();
        await foreach (var item in scanner.ScanAsync(paths, options ?? new ScanOptions(), ct))
        {
            result.Add(item);
        }

        return result;
    }

    private static readonly ScanOptions AllFiles = new() { Extensions = [] };

    private static string[] Hits(IEnumerable<ScanItem> items, string root) =>
        [.. items.Where(i => i.Error is null).Select(i => Path.GetRelativePath(root, i.Path).Replace('\\', '/'))];

    /// <summary>Vector utils-recursive-filelist.json (test_recursive_list_with_file).</summary>
    [Fact]
    public async Task RecursiveFileListVector()
    {
        using var doc = TestData.ReadJson("utils-recursive-filelist.json");
        foreach (var vector in doc.RootElement.EnumerateArray())
        {
            using var t = new TempRoot();
            foreach (var dir in vector.GetProperty("createDirs").EnumerateArray())
            {
                Directory.CreateDirectory(t.P(dir.GetString()!));
            }

            foreach (var file in vector.GetProperty("createFiles").EnumerateArray())
            {
                t.Touch(file.GetString()!);
            }

            var inputs = vector.GetProperty("inputPaths").EnumerateArray()
                .Select(p => p.GetString() == "." ? t.Root : t.P(p.GetString()!)).ToList();
            var expected = vector.GetProperty("expectedSet").EnumerateArray().Select(e => e.GetString()!).ToHashSet();

            var items = await Scan(t, inputs, AllFiles);
            Assert.All(items, i => Assert.Null(i.Error));
            var hits = Hits(items, t.Root);
            Assert.Equal(expected.Count, hits.Length); // de-duplicated: info2.txt only once
            Assert.Equal(expected, hits.ToHashSet());
        }
    }

    [Fact]
    public async Task DefaultExtensionsFilterAndAreCaseInsensitive()
    {
        using var t = new TempRoot();
        foreach (var name in new[] { "a.cbz", "b.CBR", "c.zip", "d.rar", "e.cb7", "f.7z", "g.cbt", "h.tar", "i.txt", "j.jpg", "noext" })
        {
            t.Touch(name);
        }

        var hits = Hits(await Scan(t, [t.Root]), t.Root);
        Assert.Equal(["a.cbz", "b.CBR", "c.zip", "d.rar", "e.cb7", "f.7z", "g.cbt", "h.tar"], hits);
    }

    [Fact]
    public async Task CustomExtensionsAcceptMissingDot()
    {
        using var t = new TempRoot();
        t.Touch("a.cbz");
        t.Touch("b.txt");
        var hits = Hits(await Scan(t, [t.Root], new ScanOptions { Extensions = ["txt"] }), t.Root);
        Assert.Equal(["b.txt"], hits);
    }

    [Fact]
    public async Task NonRecursiveListsOnlyTopLevel()
    {
        using var t = new TempRoot();
        t.Touch("a.cbz");
        t.Touch("sub/b.cbz");
        var hits = Hits(await Scan(t, [t.Root], new ScanOptions { Recursive = false }), t.Root);
        Assert.Equal(["a.cbz"], hits);
    }

    [Fact]
    public async Task OrderIsNaturalPerDirectoryFilesBeforeSubfolders()
    {
        using var t = new TempRoot();
        t.Touch("Batman 10.cbz");
        t.Touch("Batman 2.cbz");
        t.Touch("Batman 1.cbz");
        t.Touch("b/y 2.cbz");
        t.Touch("b/y 10.cbz");
        t.Touch("a/z.cbz");
        var hits = Hits(await Scan(t, [t.Root]), t.Root);
        Assert.Equal(["Batman 1.cbz", "Batman 2.cbz", "Batman 10.cbz", "a/z.cbz", "b/y 2.cbz", "b/y 10.cbz"], hits);
    }

    [Fact]
    public async Task HiddenFilesAreIncluded()
    {
        using var t = new TempRoot();
        t.Touch(".hidden.cbz");
        t.Touch(".dot/a.cbz");
        var hits = Hits(await Scan(t, [t.Root]), t.Root);
        Assert.Equal([".hidden.cbz", ".dot/a.cbz"], hits);
    }

    [Fact]
    public async Task GlobCharactersAreLiteral()
    {
        using var t = new TempRoot();
        t.Touch("[e-b]/x.cbz");
        t.Touch("e/y.cbz");
        t.Touch("a[1-2].cbz");
        t.Touch("a1.cbz");
        var hits = Hits(await Scan(t, [t.P("[e-b]"), t.P("a[1-2].cbz")]), t.Root);
        Assert.Equal(["[e-b]/x.cbz", "a[1-2].cbz"], hits);
    }

    [Fact]
    public async Task DuplicatesAreRemovedAcrossInputs()
    {
        using var t = new TempRoot();
        var file = t.Touch("a/b.cbz");
        var hits = await Scan(t, [file, t.P("a"), t.Root, file]);
        Assert.Single(hits);
        if (OperatingSystem.IsWindows())
        {
            Assert.Single(await Scan(t, [file, file.ToUpperInvariant().Replace(t.Root.ToUpperInvariant(), t.Root)]));
        }
    }

    [Fact]
    public async Task DirectoriesAsComicsReturnsTheFolderItself()
    {
        using var t = new TempRoot();
        t.Touch("f.cbz/1.jpg");
        var items = await Scan(t, [t.P("f.cbz")], new ScanOptions { DirectoriesAsComics = true });
        var item = Assert.Single(items);
        Assert.Equal(t.P("f.cbz"), item.Path);
        Assert.Null(item.Error);
    }

    [Fact]
    public async Task MissingOrOutsidePathsReportErrorsAndDoNotAbort()
    {
        using var t = new TempRoot();
        t.Touch("ok.cbz");
        var outsideFile = Path.Combine(t.Outside, "o.cbz");
        File.WriteAllText(outsideFile, "x");
        var items = await Scan(t, [t.P("missing.cbz"), outsideFile, Path.Combine(t.Outside), "", t.Root]);
        Assert.Equal(4, items.Count(i => i.Error is not null));
        Assert.Contains(items, i => i.Error == "path does not exist");
        Assert.Contains(items, i => i.Path == outsideFile && i.Error!.Contains("outside"));
        Assert.Equal(["ok.cbz"], Hits(items, t.Root));
    }

    [Fact]
    public async Task ParentTraversalInputIsRejected()
    {
        using var t = new TempRoot();
        t.Touch("a.cbz");
        var items = await Scan(t, [Path.Combine(t.Root, "..", "outside")]);
        var item = Assert.Single(items);
        Assert.NotNull(item.Error);
    }

    [Fact]
    public async Task DirectoryLinksAreNotFollowedWhileWalking()
    {
        using var t = new TempRoot();
        t.Touch("real/a.cbz");
        File.WriteAllText(Path.Combine(t.Outside, "secret.cbz"), "x");
        if (!TempRoot.TryCreateDirectoryLink(t.P("escape"), t.Outside) || !TempRoot.TryCreateDirectoryLink(t.P("alias"), t.P("real")))
        {
            Assert.Skip("cannot create directory links here");
        }

        var items = await Scan(t, [t.Root]);
        Assert.Equal(["real/a.cbz"], Hits(items, t.Root));
        Assert.DoesNotContain(items, i => i.Path.Contains("secret"));
    }

    [Fact]
    public async Task LinkedInputOutsideRootsIsDenied()
    {
        using var t = new TempRoot();
        File.WriteAllText(Path.Combine(t.Outside, "secret.cbz"), "x");
        if (!TempRoot.TryCreateDirectoryLink(t.P("escape"), t.Outside))
        {
            Assert.Skip("cannot create directory links here");
        }

        var items = await Scan(t, [t.P("escape")]);
        var item = Assert.Single(items);
        Assert.NotNull(item.Error);
    }

    [Fact]
    public async Task FileLinkPointingOutsideIsReportedNotReturned()
    {
        using var t = new TempRoot();
        var outsideFile = Path.Combine(t.Outside, "o.cbz");
        File.WriteAllText(outsideFile, "x");
        t.Touch("ok.cbz");
        if (!TempRoot.TryCreateFileLink(t.P("leak.cbz"), outsideFile))
        {
            Assert.Skip("cannot create file links here");
        }

        var items = await Scan(t, [t.Root]);
        Assert.Equal(["ok.cbz"], Hits(items, t.Root));
        Assert.Contains(items, i => i.Error is not null && i.Path.EndsWith("leak.cbz"));
    }

    [Fact]
    public async Task ReadOnlyRootCanBeScanned()
    {
        using var t = new TempRoot(readOnly: true);
        t.Touch("a.cbz");
        Assert.Equal(["a.cbz"], Hits(await Scan(t, [t.Root]), t.Root));
    }

    [Fact]
    public async Task CancellationStopsPromptly()
    {
        using var t = new TempRoot();
        for (var i = 0; i < 50; i++)
        {
            t.Touch($"d{i}/f.cbz");
        }

        using var cts = new CancellationTokenSource();
        var scanner = new ComicFileScanner(t.Policy);
        var count = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in scanner.ScanAsync([t.Root], new ScanOptions(), cts.Token))
            {
                if (++count == 3)
                {
                    cts.Cancel();
                }
            }
        });
        Assert.True(count < 50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Scan(t, [t.Root], null, new CancellationToken(true)));
    }

    [Fact]
    public async Task ManyFilesAreEnumeratedLazily()
    {
        using var t = new TempRoot();
        for (var i = 0; i < 200; i++)
        {
            t.Touch($"f{i:D3}.cbz");
        }

        var hits = Hits(await Scan(t, [t.Root]), t.Root);
        Assert.Equal(200, hits.Length);
        Assert.Equal("f000.cbz", hits[0]);
        Assert.Equal("f199.cbz", hits[^1]);
    }
}
