using System.Runtime.CompilerServices;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Explorer;

/// <summary>Temp directory with a configured root (shared by the explorer tests).</summary>
internal sealed class TempRoot : IDisposable
{
    public TempRoot(bool readOnly = false, bool showHidden = false, string name = "Test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cbq-explorer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Name = name;
        Policy = new FileAccessPolicy(
            Options.Create(new FileAccessOptions { ShowHiddenFiles = showHidden, Roots = [new FileRootOptions { Name = name, Path = Path, ReadOnly = readOnly }] }),
            NullLogger<FileAccessPolicy>.Instance);
        Browser = new FileBrowserService(Policy);
    }

    public string Path { get; }

    public string Name { get; }

    public FileAccessPolicy Policy { get; }

    public FileBrowserService Browser { get; }

    public FileLocation Root => new(Name, "");

    public string Touch(string relative, int length = 4)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, new byte[length]);
        return full;
    }

    public string Dir(string relative)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}

public sealed class FileBrowserServiceTests
{
    [Fact]
    public async Task ListsFoldersFirstAndComicFilesOnlyInNaturalOrder()
    {
        using var t = new TempRoot();
        t.Touch("Batman 10.cbz");
        t.Touch("Batman 2.cbz");
        t.Touch("notes.txt");
        t.Touch("cover.jpg");
        t.Touch("Old.CBR");
        t.Dir("Marvel 10");
        t.Dir("Marvel 2");

        var listing = await t.Browser.ListAsync(t.Root, false, Xunit.TestContext.Current.CancellationToken);

        Assert.Null(listing.Error);
        Assert.Equal(["Marvel 2", "Marvel 10"], listing.Directories.Select(d => d.Name));
        Assert.Equal(["Batman 2.cbz", "Batman 10.cbz", "Old.CBR"], listing.Files.Select(f => f.Name));
        Assert.All(listing.Files, f => Assert.True(f.IsComicCandidate));
        Assert.Equal(new FileLocation("Test", "Batman 2.cbz"), listing.Files[0].Location);
        Assert.Equal(4, listing.Files[0].Size);
        Assert.False(listing.Root!.ReadOnly);
    }

    [Fact]
    public async Task IncludeAllFilesAlsoListsNonComicsMarkedAsSuch()
    {
        using var t = new TempRoot();
        t.Touch("a.cbz");
        t.Touch("notes.txt");

        var listing = await t.Browser.ListAsync(t.Root, true, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(["a.cbz", "notes.txt"], listing.Files.Select(f => f.Name));
        Assert.False(listing.Files.Single(f => f.Name == "notes.txt").IsComicCandidate);
    }

    [Fact]
    public async Task SubFolderLocationsAreRelativeAndNeverShowServerPaths()
    {
        using var t = new TempRoot();
        t.Touch("Marvel/X-Men/001.cbz");

        var listing = await t.Browser.ListAsync(new FileLocation("Test", "Marvel/X-Men"), false, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(new FileLocation("Test", "Marvel/X-Men/001.cbz"), listing.Files.Single().Location);
        Assert.DoesNotContain(t.Path, listing.Files.Single().Location.ToString());
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/../..")]
    [InlineData("../other")]
    [InlineData("a//b")]
    [InlineData("C:/Windows")]
    [InlineData("file.cbz:stream")]
    [InlineData("a\\b")]
    public async Task RejectsTraversalAbsolutePathsAndStreamsWithoutThrowing(string relative)
    {
        using var t = new TempRoot();
        t.Dir("a");

        var listing = await t.Browser.ListAsync(new FileLocation("Test", relative), false, Xunit.TestContext.Current.CancellationToken);

        Assert.NotNull(listing.Error);
        Assert.StartsWith("Access denied", listing.Error);
        Assert.Empty(listing.Directories);
        Assert.Empty(listing.Files);
    }

    [Fact]
    public async Task UnknownRootIsAnErrorNotAnException()
    {
        using var t = new TempRoot();

        var listing = await t.Browser.ListAsync(new FileLocation("Nope", ""), false, Xunit.TestContext.Current.CancellationToken);

        Assert.Contains("unknown root", listing.Error);
        Assert.Null(listing.Root);
    }

    [Fact]
    public async Task VanishedFolderReportsNotFound()
    {
        using var t = new TempRoot();

        var listing = await t.Browser.ListAsync(new FileLocation("Test", "gone"), false, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal("Folder not found", listing.Error);
    }

    [Fact]
    public async Task ReadOnlyRootIsFlagged()
    {
        using var t = new TempRoot(readOnly: true);
        t.Touch("a.cbz");

        var listing = await t.Browser.ListAsync(t.Root, false, Xunit.TestContext.Current.CancellationToken);

        Assert.True(listing.Root!.ReadOnly);
        Assert.Single(listing.Files);
    }

    [Fact]
    public async Task HiddenEntriesAreSkippedUnlessConfigured()
    {
        using var t = new TempRoot();
        var hidden = t.Touch(".secret.cbz");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        t.Touch("visible.cbz");

        var listing = await t.Browser.ListAsync(t.Root, false, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(["visible.cbz"], listing.Files.Select(f => f.Name));

        using var shown = new TempRoot(showHidden: true);
        File.SetAttributes(shown.Touch(".secret.cbz"), FileAttributes.Hidden);
        var all = await shown.Browser.ListAsync(shown.Root, false, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal([".secret.cbz"], all.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task FolderOfImagesIsAFolderComicAndStaysBrowsable()
    {
        using var t = new TempRoot();
        t.Touch("Scan/001.jpg");
        t.Touch("Scan/002.jpg");
        t.Dir("Plain");
        t.Touch("Plain/readme.txt");

        var listing = await t.Browser.ListAsync(t.Root, false, Xunit.TestContext.Current.CancellationToken);

        Assert.True(listing.Directories.Single(d => d.Name == "Scan").IsComicCandidate);
        Assert.False(listing.Directories.Single(d => d.Name == "Plain").IsComicCandidate);
    }

    [Fact]
    public async Task FolderComicsCanBeSwitchedOffInTheSettings()
    {
        using var t = new TempRoot();
        t.Touch("Scan/001.jpg");
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings { Explorer = new ExplorerSettings { ShowFolderComics = false } });
        var browser = new FileBrowserService(t.Policy, settings);

        var listing = await browser.ListAsync(t.Root, false, Xunit.TestContext.Current.CancellationToken);

        Assert.False(listing.Directories.Single().IsComicCandidate);
    }

    [Fact]
    public async Task ListFoldersReturnsOnlyFoldersAndEmptyOnErrors()
    {
        using var t = new TempRoot();
        t.Dir("b");
        t.Dir("a");
        t.Touch("x.cbz");

        var folders = await t.Browser.ListFoldersAsync(t.Root, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(["a", "b"], folders.Select(f => f.Name));

        Assert.Empty(await t.Browser.ListFoldersAsync(new FileLocation("Test", "../x"), Xunit.TestContext.Current.CancellationToken));
        Assert.Empty(await t.Browser.ListFoldersAsync(new FileLocation("Nope", ""), Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LinkPointingOutsideTheRootIsShownLockedAndTheListingContinues()
    {
        using var t = new TempRoot();
        using var outside = new TempRoot(name: "Outside");
        outside.Touch("secret.cbz");
        t.Touch("ok.cbz");
        t.Dir("normal");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(t.Path, "escape"), outside.Path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return; // symlink privilege missing on this machine
        }

        var listing = await t.Browser.ListAsync(t.Root, false, Xunit.TestContext.Current.CancellationToken);

        Assert.Null(listing.Error);
        Assert.True(listing.Directories.Single(d => d.Name == "escape").AccessDenied);
        Assert.False(listing.Directories.Single(d => d.Name == "normal").AccessDenied);
        Assert.Equal(["ok.cbz"], listing.Files.Select(f => f.Name));

        // and the link cannot be entered either
        var inside = await t.Browser.ListAsync(new FileLocation("Test", "escape"), false, Xunit.TestContext.Current.CancellationToken);
        Assert.StartsWith("Access denied", inside.Error);
    }

    [Fact]
    public async Task RecursiveEnumerationFlattensComicsBelowTheFolder()
    {
        using var t = new TempRoot();
        t.Touch("a.cbz");
        t.Touch("Marvel/b.cbz");
        t.Touch("Marvel/X-Men/c.cbr");
        t.Touch("Marvel/X-Men/readme.txt");

        var flag = new StrongBox<bool>();
        var result = await Collect(t.Browser.EnumerateComicsRecursiveAsync(t.Root, 10, 100, flag, Xunit.TestContext.Current.CancellationToken));

        Assert.Equal(["a.cbz", "Marvel/b.cbz", "Marvel/X-Men/c.cbr"], result.Select(r => r.Location.RelativePath));
        Assert.False(flag.Value);
    }

    [Fact]
    public async Task RecursiveEnumerationStopsAtMaxResultsAndFlagsTruncation()
    {
        using var t = new TempRoot();
        for (var i = 0; i < 5; i++)
        {
            t.Touch($"f{i}.cbz");
        }

        var flag = new StrongBox<bool>();
        var result = await Collect(t.Browser.EnumerateComicsRecursiveAsync(t.Root, 10, 3, flag, Xunit.TestContext.Current.CancellationToken));

        Assert.Equal(3, result.Count);
        Assert.True(flag.Value);
    }

    [Fact]
    public async Task RecursiveEnumerationExactlyAtTheLimitIsNotTruncated()
    {
        using var t = new TempRoot();
        t.Touch("a.cbz");
        t.Touch("b.cbz");

        var flag = new StrongBox<bool>();
        var result = await Collect(t.Browser.EnumerateComicsRecursiveAsync(t.Root, 10, 2, flag, Xunit.TestContext.Current.CancellationToken));

        Assert.Equal(2, result.Count);
        Assert.False(flag.Value);
    }

    [Fact]
    public async Task RecursiveEnumerationRespectsTheDepthLimit()
    {
        using var t = new TempRoot();
        t.Touch("top.cbz");
        t.Touch("l1/one.cbz");
        t.Touch("l1/l2/two.cbz");

        var flag = new StrongBox<bool>();
        var result = await Collect(t.Browser.EnumerateComicsRecursiveAsync(t.Root, 1, 100, flag, Xunit.TestContext.Current.CancellationToken));

        Assert.Equal(["l1/one.cbz", "top.cbz"], result.Select(r => r.Location.RelativePath).Order(StringComparer.Ordinal));
        Assert.True(flag.Value);
    }

    [Fact]
    public async Task RecursiveEnumerationOfADeniedOrUnknownFolderYieldsNothing()
    {
        using var t = new TempRoot();
        var flag = new StrongBox<bool>();

        Assert.Empty(await Collect(t.Browser.EnumerateComicsRecursiveAsync(new FileLocation("Test", ".."), 5, 5, flag, Xunit.TestContext.Current.CancellationToken)));
        Assert.Empty(await Collect(t.Browser.EnumerateComicsRecursiveAsync(new FileLocation("Nope", ""), 5, 5, flag, Xunit.TestContext.Current.CancellationToken)));
        Assert.Empty(await Collect(t.Browser.EnumerateComicsRecursiveAsync(new FileLocation("Test", "missing"), 5, 5, flag, Xunit.TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task RecursiveEnumerationStopsWhenCancelled()
    {
        using var t = new TempRoot();
        for (var i = 0; i < 20; i++)
        {
            t.Touch($"d{i}/f.cbz");
        }

        using var cts = new CancellationTokenSource();
        var seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in t.Browser.EnumerateComicsRecursiveAsync(t.Root, 5, 100, new StrongBox<bool>(), cts.Token))
            {
                if (++seen == 2)
                {
                    cts.Cancel();
                }
            }
        });
        Assert.Equal(2, seen);
    }

    [Fact]
    public async Task RecursiveEnumerationDoesNotFollowLinksOutOfTheRoot()
    {
        using var t = new TempRoot();
        using var outside = new TempRoot(name: "Outside");
        outside.Touch("secret.cbz");
        t.Touch("ok.cbz");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(t.Path, "escape"), outside.Path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return;
        }

        var result = await Collect(t.Browser.EnumerateComicsRecursiveAsync(t.Root, 5, 100, new StrongBox<bool>(), Xunit.TestContext.Current.CancellationToken));

        Assert.Equal(["ok.cbz"], result.Select(r => r.Name));
    }

    [Fact]
    public void RootsAreExposedByNameOnly()
    {
        using var t = new TempRoot(readOnly: true);

        var root = Assert.Single(t.Browser.GetRoots());

        Assert.Equal("Test", root.Name);
        Assert.True(root.ReadOnly);
    }

    private static async Task<List<BrowserEntry>> Collect(IAsyncEnumerable<BrowserEntry> source)
    {
        var list = new List<BrowserEntry>();
        await foreach (var e in source)
        {
            list.Add(e);
        }

        return list;
    }
}
