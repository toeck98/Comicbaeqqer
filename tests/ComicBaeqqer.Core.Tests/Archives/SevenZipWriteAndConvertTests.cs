#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Decorator that cancels the token right before the verification of an atomic create (cancellation test).</summary>
internal sealed class CancelBeforeVerifyOps(ISafeFileOperations inner, CancellationTokenSource source) : ISafeFileOperations
{
    public Task<MoveResult> MoveAsync(string sourcePath, string targetPath, ConflictPolicy conflict, CancellationToken cancellationToken) =>
        inner.MoveAsync(sourcePath, targetPath, conflict, cancellationToken);

    public Task<string> CreateFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, ConflictPolicy conflict, CancellationToken cancellationToken) =>
        inner.CreateFileAtomicAsync(
            targetPath,
            write,
            verify is null ? null : async (temp, ct) =>
            {
                await source.CancelAsync();
                return await verify(temp, ct);
            },
            conflict,
            cancellationToken);

    public Task ReplaceFileAtomicAsync(string targetPath, Func<Stream, CancellationToken, Task> write, Func<string, CancellationToken, Task<bool>>? verify, bool preserveLastWriteTime, CancellationToken cancellationToken) =>
        inner.ReplaceFileAtomicAsync(targetPath, write, verify, preserveLastWriteTime, cancellationToken);

    public string GetUniquePath(string desiredPath) => inner.GetUniquePath(desiredPath);

    public Task DeleteAsync(string path, bool recursiveDirectory, CancellationToken cancellationToken) => inner.DeleteAsync(path, recursiveDirectory, cancellationToken);
}

/// <summary>Write side of <see cref="SevenZipArchiver"/> with the real 7-Zip (skipped when it is missing).</summary>
public sealed class SevenZipArchiverWriteTests : IDisposable
{
    private readonly SevenZipHarness _h;

    public SevenZipArchiverWriteTests()
    {
        SevenZipTool.Require();
        _h = new SevenZipHarness();
    }

    public void Dispose() => _h.Dispose();

    private static List<(string, byte[])> Pages(int count) =>
        [.. Enumerable.Range(1, count).Select(i => ($"{i:000}.png", ZipFixtures.Png(100 + i, 150 + i, 300 * i)))];

    private static string[] Hidden(string directory) =>
        [.. Directory.GetFileSystemEntries(directory).Where(e => System.IO.Path.GetFileName(e).StartsWith('.'))];

    private static void AssertPages(SevenZipArchiver archive, List<(string, byte[])> pages)
    {
        var names = archive.GetEntryNames().Where(n => n.EndsWith(".png", StringComparison.Ordinal)).ToList();
        Assert.Equal(pages.Select(p => p.Item1), names);
        foreach (var (name, data) in pages)
        {
            Assert.Equal(data, archive.ReadEntry(name));
        }
    }

    [Theory]
    [InlineData("7z", ArchiveFormat.SevenZip, "x.cb7")]
    [InlineData("tar", ArchiveFormat.Tar, "x.cbt")]
    public void WriteReplaceAndDeleteTagsKeepsAllPagesIdentical(string type, ArchiveFormat format, string fileName)
    {
        var pages = Pages(4);
        var path = _h.Build(fileName, type, pages);

        using (var archive = _h.Open(path, format))
        {
            Assert.True(archive.IsWritable);
            var write = new ArchiveChangeSet();
            write.Entries["ComicInfo.xml"] = Encoding.UTF8.GetBytes("<ComicInfo><Series>A</Series></ComicInfo>");
            archive.WriteChanges(write);
        }

        using (var archive = _h.Open(path, format))
        {
            Assert.Equal("<ComicInfo><Series>A</Series></ComicInfo>", Encoding.UTF8.GetString(archive.ReadEntry("ComicInfo.xml")));
            AssertPages(archive, pages);

            // replace through a differently cased name (case-insensitive match, no duplicate)
            var replace = new ArchiveChangeSet();
            replace.Entries["comicinfo.XML"] = Encoding.UTF8.GetBytes("<ComicInfo><Series>B</Series></ComicInfo>");
            archive.WriteChanges(replace);
            Assert.Equal(1, archive.GetEntryNames().Count(n => n.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)));
            Assert.Equal("<ComicInfo><Series>B</Series></ComicInfo>", Encoding.UTF8.GetString(archive.ReadEntry("comicinfo.XML")));
            AssertPages(archive, pages);

            var delete = new ArchiveChangeSet();
            delete.Entries["ComicInfo.xml"] = null;
            archive.WriteChanges(delete);
            Assert.DoesNotContain(archive.GetEntryNames(), n => n.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
            AssertPages(archive, pages);
        }

        Assert.Empty(Hidden(_h.Temp.Path));
    }

    [Fact]
    public void DeletingAMissingEntryDoesNotTouchTheFile()
    {
        var path = _h.Build("x.cb7", "7z", Pages(2));
        var before = File.ReadAllBytes(path);
        using var archive = _h.Open(path, ArchiveFormat.SevenZip);
        var delete = new ArchiveChangeSet();
        delete.Entries["ComicInfo.xml"] = null;
        archive.WriteChanges(delete);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void EntryNamesWithWildcardsAndBracketsAreTakenLiterally()
    {
        var pages = Pages(2);
        pages.Add(("Extra [1] (a).txt", [1, 2, 3]));
        pages.Add(("Other.txt", [9]));
        var path = _h.Build("x.cb7", "7z", pages);
        using var archive = _h.Open(path, ArchiveFormat.SevenZip);
        var changes = new ArchiveChangeSet();
        changes.Entries["Extra [1] (a).txt"] = null;
        changes.Entries["*.txt"] = null; // must NOT match Other.txt
        archive.WriteChanges(changes);
        Assert.DoesNotContain("Extra [1] (a).txt", archive.GetEntryNames());
        Assert.Contains("Other.txt", archive.GetEntryNames());
    }

    [Fact]
    public void FailedCallerVerificationLeavesTheOriginalUntouchedAndNoTempFile()
    {
        var path = _h.Build("x.cb7", "7z", Pages(3));
        var before = File.ReadAllBytes(path);
        using var archive = _h.Open(path, ArchiveFormat.SevenZip);
        var changes = new ArchiveChangeSet { Verify = _ => false };
        changes.Entries["ComicInfo.xml"] = [1, 2, 3];
        var ex = Assert.Throws<ArchiveWriteException>(() => archive.WriteChanges(changes));
        Assert.Contains(path, ex.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Hidden(_h.Temp.Path));
    }

    [Fact]
    public void CancellationLeavesNoTempFileAndTheOriginalUntouched()
    {
        var path = _h.Build("x.cb7", "7z", Pages(3));
        var before = File.ReadAllBytes(path);
        using var cts = new CancellationTokenSource();
        using var archive = _h.Open(path, ArchiveFormat.SevenZip);
        var changes = new ArchiveChangeSet { Verify = _ => { cts.Cancel(); return true; } };
        changes.Entries["ComicInfo.xml"] = [1, 2, 3];
        Assert.ThrowsAny<OperationCanceledException>(() => archive.WriteChanges(changes, cts.Token));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Hidden(_h.Temp.Path));
    }

    [Fact]
    public void PreservesLastWriteTimeOnRequest()
    {
        var path = _h.Build("x.cb7", "7z", Pages(2));
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);
        using var archive = _h.Open(path, ArchiveFormat.SevenZip);
        var changes = new ArchiveChangeSet { PreserveLastWriteTime = true };
        changes.Entries["ComicInfo.xml"] = [1];
        archive.WriteChanges(changes);
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void InvalidEntryNamesAreRejectedBeforeAnythingIsWritten()
    {
        var path = _h.Build("x.cb7", "7z", Pages(2));
        var before = File.ReadAllBytes(path);
        using var archive = _h.Open(path, ArchiveFormat.SevenZip);
        foreach (var name in new[] { "../evil.xml", "@list", "/abs.xml" })
        {
            var changes = new ArchiveChangeSet();
            changes.Entries[name] = [1];
            Assert.Throws<ArchiveWriteException>(() => archive.WriteChanges(changes));
        }

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ComicArchiveWritesReadsAndRemovesTagsInACb7()
    {
        var pages = Pages(3);
        var sh = _h;
        using var h = new Harness(extraFactories: [new SevenZipArchiverFactory(sh.Runner, sh.Cache)]);
        var path = h.Root.P("x.cb7");
        File.Copy(sh.Build("src.cb7", "7z", pages), path);

        using (var archive = h.Open(path))
        {
            Assert.True(archive.GetCapabilities().CanWriteTags);
            var result = await archive.WriteTagsAsync(new Core.Metadata.GenericMetadata { Series = "Saga" }, ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false }, CancellationToken.None);
            Assert.Equal(OperationStatus.Success, result.Status);
        }

        using (var archive = h.Open(path))
        {
            Assert.True(archive.HasTags("cr"));
            Assert.Contains("Saga", await archive.ReadRawTagsAsync("cr", CancellationToken.None));
            var removed = await archive.RemoveTagsAsync(["cr"], CancellationToken.None);
            Assert.Equal(OperationStatus.Success, removed.Status);
        }

        using (var archive = h.Open(path))
        {
            Assert.False(archive.HasTags("cr"));
            Assert.Equal(3, archive.PageCount);
        }

        using var raw = _h.Open(path, ArchiveFormat.SevenZip);
        AssertPages(raw, pages);
        Assert.Empty(Hidden(h.Root.Root));
    }
}

/// <summary>Conversion, extension fix and safety checks of <see cref="ArchiveConverter"/>.</summary>
public sealed class ArchiveConverterTests : IDisposable
{
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }
    }

    private sealed class Rig(Harness h, ArchiveConverter converter, SevenZipRunner runner, ExtractCache? cache)
    {
        public Harness H { get; } = h;

        public ArchiveConverter Converter { get; } = converter;

        public SevenZipRunner Runner { get; } = runner;

        public ExtractCache? Cache { get; } = cache;
    }

    /// <summary>Converter with the real 7-Zip (skips when missing).</summary>
    private Rig WithSevenZip(CancellationTokenSource? cancelBeforeVerify = null)
    {
        var sh = new SevenZipHarness();
        _disposables.Add(sh);
        var h = new Harness(extraFactories: [new SevenZipArchiverFactory(sh.Runner, sh.Cache)]);
        _disposables.Add(h);
        ISafeFileOperations ops = cancelBeforeVerify is null ? h.Ops : new CancelBeforeVerifyOps(h.Ops, cancelBeforeVerify);
        return new Rig(h, new ArchiveConverter(h.Factory, sh.Runner, ops, h.Locks, h.Events), sh.Runner, sh.Cache);
    }

    /// <summary>Converter without 7-Zip (in-process formats only).</summary>
    private Rig Plain()
    {
        var runner = new SevenZipRunner(Microsoft.Extensions.Options.Options.Create(new SevenZipOptions()), NullLogger<SevenZipRunner>.Instance);
        var h = new Harness();
        _disposables.Add(h);
        return new Rig(h, new ArchiveConverter(h.Factory, runner, h.Ops, h.Locks, h.Events), runner, null);
    }

    private static string[] Hidden(string directory) =>
        [.. Directory.GetFileSystemEntries(directory).Where(e => System.IO.Path.GetFileName(e).StartsWith('.'))];

    private static List<(string Name, byte[] Data)> ReadAll(IArchiver archiver) =>
        [.. archiver.GetEntryNames().Select(n => (n, archiver.ReadEntry(n)))];

    private static List<(string, byte[])> Pages(int count) =>
        [.. Enumerable.Range(1, count).Select(i => ($"{i:000}.png", ZipFixtures.Png(100 + i, 150 + i, 300 * i)))];

    // ---- GetTargetPath (GM-10, CLI-12) ----------------------------------------------------------------------------

    [Theory]
    [InlineData("a.cbr", "a.cbz")]
    [InlineData("a.RAR", "a.cbz")]
    [InlineData("a.cb7", "a.cbz")]
    [InlineData("a.7z", "a.cbz")]
    [InlineData("a.cbt", "a.cbz")]
    [InlineData("a.tar", "a.cbz")]
    [InlineData("a.zip", "a.cbz")]
    [InlineData("Batman v1.5.cbr", "Batman v1.5.cbz")]
    [InlineData("Batman v1.5", "Batman v1.5.cbz")]
    [InlineData("x.foo", "x.foo.cbz")]
    public void TargetNameReplacesOnlyKnownExtensions(string name, string expected)
    {
        var rig = Plain();
        var source = rig.H.Root.P(name);
        var target = rig.Converter.GetTargetPath(source, new ArchiveConversionOptions { Conflict = ConflictPolicy.Fail });
        Assert.Equal(rig.H.Root.P(expected), target);
    }

    [Fact]
    public void FoldersGetTheExtensionAppendedAndTwoFoldersDoNotCollide()
    {
        var rig = Plain();
        Directory.CreateDirectory(rig.H.Root.P("X v1.5"));
        Directory.CreateDirectory(rig.H.Root.P("X v1.6"));
        var options = new ArchiveConversionOptions { Conflict = ConflictPolicy.Fail };
        Assert.Equal(rig.H.Root.P("X v1.5.cbz"), rig.Converter.GetTargetPath(rig.H.Root.P("X v1.5"), options));
        Assert.Equal(rig.H.Root.P("X v1.6.cbz"), rig.Converter.GetTargetPath(rig.H.Root.P("X v1.6"), options));
    }

    [Fact]
    public void TargetPathHonorsFormatDirectoryAndUniqueSuffix()
    {
        var rig = Plain();
        Directory.CreateDirectory(rig.H.Root.P("out"));
        var options = new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cb7, TargetDirectory = rig.H.Root.P("out") };
        Assert.Equal(rig.H.Root.P("out/a.cb7"), rig.Converter.GetTargetPath(rig.H.Root.P("a.cbr"), options));
        File.WriteAllBytes(rig.H.Root.P("out/a.cb7"), [1]);
        Assert.Equal(rig.H.Root.P("out/a (1).cb7"), rig.Converter.GetTargetPath(rig.H.Root.P("a.cbr"), options));
        Assert.Equal(rig.H.Root.P("out/a.cb7"), rig.Converter.GetTargetPath(rig.H.Root.P("a.cbr"), options with { Conflict = ConflictPolicy.Fail }));
    }

    // ---- extension fix and skips (#820), no 7-Zip needed ----------------------------------------------------------

    [Fact]
    public async Task ZipWithWrongExtensionIsRenamedNotRepackedAndAMovedEventIsPublished()
    {
        var rig = Plain();
        var zip = ZipFixtures.BuildPages(rig.H.Root.P("x.cbr"), 3);
        var before = File.ReadAllBytes(zip);

        var result = await rig.Converter.ConvertAsync(zip, new ArchiveConversionOptions(), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(rig.H.Root.P("x.cbz"), result.NewPath);
        Assert.Equal("extension-fixed", result.Detail);
        Assert.False(File.Exists(zip));
        Assert.Equal(before, File.ReadAllBytes(rig.H.Root.P("x.cbz")));
        Assert.Contains(rig.H.Published, e => e.Kind == FileEventKind.Moved && e.Path == zip && e.NewPath == rig.H.Root.P("x.cbz"));
    }

    [Fact]
    public async Task CorrectCbzIsSkippedAndNothingChanges()
    {
        var rig = Plain();
        var zip = ZipFixtures.BuildPages(rig.H.Root.P("x.cbz"), 2);
        var before = File.ReadAllBytes(zip);
        var result = await rig.Converter.ConvertAsync(zip, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("already-target-format", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(zip));
        Assert.Empty(rig.H.Published);
    }

    [Fact]
    public async Task WrongExtensionIsSkippedWhenFixingIsDisabled()
    {
        var rig = Plain();
        var zip = ZipFixtures.BuildPages(rig.H.Root.P("x.zip"), 2);
        var result = await rig.Converter.ConvertAsync(zip, new ArchiveConversionOptions { FixExtensionOnly = false }, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.True(File.Exists(zip));
        Assert.False(File.Exists(rig.H.Root.P("x.cbz")));
    }

    [Fact]
    public async Task MissingSourceIsAReadFailureNamingTheFile()
    {
        var rig = Plain();
        var path = rig.H.Root.P("missing.cbr");
        var result = await rig.Converter.ConvertAsync(path, new ArchiveConversionOptions(), CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains(path, result.Message);
    }

    [Fact]
    public async Task ZipSlipArchiveIsRejectedAndNothingIsCreated()
    {
        var rig = Plain();
        var zip = ZipFixtures.Build(rig.H.Root.P("evil.cbz"), [("001.png", ZipFixtures.Png(10, 10)), ("../../evil.png", ZipFixtures.Png(11, 11))]);
        var result = await rig.Converter.ConvertAsync(zip, new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cb7, DeleteOriginal = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains("suspicious", result.Message);
        Assert.True(File.Exists(zip));
        Assert.Empty(Hidden(rig.H.Root.Root));
        Assert.False(File.Exists(rig.H.Root.P("evil.cb7")));
    }

    // ---- folder -> CBZ, no 7-Zip needed ---------------------------------------------------------------------------

    [Fact]
    public async Task FolderIsConvertedToCbzWithNaturalOrderAndOriginalDeletedOnRequest()
    {
        var rig = Plain();
        var folder = rig.H.Root.P("Batman v1.5");
        Directory.CreateDirectory(folder);
        var pages = new List<(string, byte[])> { ("10.png", ZipFixtures.Png(10, 10)), ("2.png", ZipFixtures.Png(20, 20)), ("1.png", ZipFixtures.Png(30, 30)) };
        foreach (var (name, data) in pages)
        {
            File.WriteAllBytes(System.IO.Path.Combine(folder, name), data);
        }

        File.WriteAllText(System.IO.Path.Combine(folder, "ComicInfo.xml"), "<ComicInfo/>");

        var result = await rig.Converter.ConvertAsync(folder, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(rig.H.Root.P("Batman v1.5.cbz"), result.NewPath);
        Assert.False(Directory.Exists(folder));
        using var zip = new ZipArchiver(result.NewPath!);
        Assert.Equal(["1.png", "2.png", "10.png", "ComicInfo.xml"], zip.GetEntryNames());
        Assert.Equal(pages[2].Item2, zip.ReadEntry("1.png"));
        Assert.Equal("<ComicInfo/>", Encoding.UTF8.GetString(zip.ReadEntry("ComicInfo.xml")));
        Assert.Contains(rig.H.Published, e => e.Kind == FileEventKind.Moved && e.Path == folder && e.NewPath == result.NewPath);
        Assert.Empty(Hidden(rig.H.Root.Root));
    }

    [Fact]
    public async Task ExistingTargetIsSkippedWithFailPolicyAndNeverOverwritten()
    {
        var rig = Plain();
        var folder = rig.H.Root.P("Series");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(System.IO.Path.Combine(folder, "1.png"), ZipFixtures.Png(10, 10));
        File.WriteAllBytes(rig.H.Root.P("Series.cbz"), [7, 7, 7]);

        var skipped = await rig.Converter.ConvertAsync(folder, new ArchiveConversionOptions { Conflict = ConflictPolicy.Fail, DeleteOriginal = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, skipped.Status);
        Assert.Equal("target-exists", skipped.Detail);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(rig.H.Root.P("Series.cbz")));
        Assert.True(Directory.Exists(folder));

        var unique = await rig.Converter.ConvertAsync(folder, new ArchiveConversionOptions { Conflict = ConflictPolicy.CreateUnique }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, unique.Status);
        Assert.Equal(rig.H.Root.P("Series (1).cbz"), unique.NewPath);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(rig.H.Root.P("Series.cbz")));
        Assert.Contains(rig.H.Published, e => e.Kind == FileEventKind.Created && e.Path == unique.NewPath);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task ZipToCb7WithoutSevenZipFailsCleanly()
    {
        var rig = Plain();
        var zip = ZipFixtures.BuildPages(rig.H.Root.P("x.cbz"), 2);
        var result = await rig.Converter.ConvertAsync(zip, new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cb7, DeleteOriginal = true }, CancellationToken.None);
        Assert.True(result.Status.IsFailure() || result.Status == OperationStatus.Unsupported, result.Message);
        Assert.Contains("7-Zip", result.Message ?? "");
        Assert.True(File.Exists(zip));
        Assert.False(File.Exists(rig.H.Root.P("x.cb7")));
        Assert.Empty(Hidden(rig.H.Root.Root));
    }

    [Fact]
    public async Task PreCancelledConversionThrowsAndTouchesNothing()
    {
        var rig = Plain();
        var folder = rig.H.Root.P("F");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(System.IO.Path.Combine(folder, "1.png"), ZipFixtures.Png(10, 10));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Converter.ConvertAsync(folder, new ArchiveConversionOptions(), cts.Token));
        Assert.Empty(Hidden(rig.H.Root.Root));
        Assert.False(File.Exists(rig.H.Root.P("F.cbz")));
    }

    // ---- real 7-Zip -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task CbrConvertsToCbzWithIdenticalPagesAndOrder()
    {
        SevenZipTool.Require();
        var rig = WithSevenZip();
        var cbr = rig.H.Root.P("fake.cbr");
        File.Copy(SevenZipTool.SampleRar, cbr);

        var result = await rig.Converter.ConvertAsync(cbr, new ArchiveConversionOptions(), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(rig.H.Root.P("fake.cbz"), result.NewPath);
        Assert.True(File.Exists(cbr), "the original stays unless DeleteOriginal is set");
        Assert.Contains(rig.H.Published, e => e.Kind == FileEventKind.Created && e.Path == result.NewPath);

        using var source = new SevenZipArchiver(cbr, ArchiveFormat.Rar, rig.Runner, rig.Cache!);
        using var target = new ZipArchiver(result.NewPath!);
        var sourcePages = PageList.FromEntries(source.GetEntryNames());
        Assert.NotEmpty(sourcePages);
        Assert.Equal(sourcePages, PageList.FromEntries(target.GetEntryNames()));
        foreach (var page in sourcePages)
        {
            Assert.Equal(source.ReadEntry(page), target.ReadEntry(page));
        }

        Assert.Empty(Hidden(rig.H.Root.Root));
    }

    [Fact]
    public async Task CbrConvertsToCb7WithIdenticalPagesAndOrder()
    {
        SevenZipTool.Require();
        var rig = WithSevenZip();
        var cbr = rig.H.Root.P("fake.cbr");
        File.Copy(SevenZipTool.SampleRar, cbr);

        var result = await rig.Converter.ConvertAsync(cbr, new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cb7, DeleteOriginal = true }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(rig.H.Root.P("fake.cb7"), result.NewPath);
        Assert.False(File.Exists(cbr));
        Assert.Contains(rig.H.Published, e => e.Kind == FileEventKind.Moved && e.Path == cbr && e.NewPath == result.NewPath);

        using var target = new SevenZipArchiver(result.NewPath!, ArchiveFormat.SevenZip, rig.Runner, rig.Cache!);
        var pages = PageList.FromEntries(target.GetEntryNames());
        Assert.NotEmpty(pages);

        // compare with a second conversion of the same source to CBZ (the source is gone now, so re-create it)
        var again = rig.H.Root.P("again.cbr");
        File.Copy(SevenZipTool.SampleRar, again);
        using var source = new SevenZipArchiver(again, ArchiveFormat.Rar, rig.Runner, rig.Cache!);
        Assert.Equal(PageList.FromEntries(source.GetEntryNames()), pages);
        foreach (var page in pages)
        {
            Assert.Equal(source.ReadEntry(page), target.ReadEntry(page));
        }

        Assert.Empty(Hidden(rig.H.Root.Root));
    }

    [Fact]
    public async Task ZipConvertsToCb7KeepingComicInfoAndNaturalOrder()
    {
        SevenZipTool.Require();
        var rig = WithSevenZip();
        var entries = new List<(string, byte[])>
        {
            ("page10.png", ZipFixtures.Png(10, 10)),
            ("page2.png", ZipFixtures.Png(20, 20, 99)),
            ("page1.png", ZipFixtures.Png(30, 30, 7)),
            ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo><Series>Ünïcode (1) [x]</Series></ComicInfo>")),
        };
        var zip = ZipFixtures.Build(rig.H.Root.P("x.cbz"), entries);

        var result = await rig.Converter.ConvertAsync(zip, new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cb7 }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        using var target = new SevenZipArchiver(result.NewPath!, ArchiveFormat.SevenZip, rig.Runner, rig.Cache!);
        Assert.Equal(["page1.png", "page2.png", "page10.png"], PageList.FromEntries(target.GetEntryNames()));
        foreach (var (name, data) in entries)
        {
            Assert.Equal(data, target.ReadEntry(name));
        }
    }

    [Fact]
    public async Task Cb7ConvertsToCbzAndRarNeedsConversionToWrite()
    {
        SevenZipTool.Require();
        var rig = WithSevenZip();
        var pages = Pages(3);
        var sh = new SevenZipHarness();
        _disposables.Add(sh);
        var moved = rig.H.Root.P("a.cb7");
        File.Copy(sh.Build("a.cb7", "7z", pages), moved);

        var result = await rig.Converter.ConvertAsync(moved, new ArchiveConversionOptions(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        using var zip = new ZipArchiver(result.NewPath!);
        Assert.Equal(pages.Select(p => p.Item1), zip.GetEntryNames());
        foreach (var (name, data) in pages)
        {
            Assert.Equal(data, zip.ReadEntry(name));
        }

        var cbr = rig.H.Root.P("fake.cbr");
        File.Copy(SevenZipTool.SampleRar, cbr);
        using var rar = rig.H.Open(cbr);
        var caps = rar.GetCapabilities();
        Assert.True(caps.CanRead);
        Assert.False(caps.CanWriteTags);
        Assert.True(caps.NeedsConversionToWrite);
    }

    [Theory]
    [InlineData(ConversionTargetFormat.Cbz)]
    [InlineData(ConversionTargetFormat.Cb7)]
    public async Task CancellationDuringConversionLeavesNoTempFilesAndTheOriginalUntouched(ConversionTargetFormat format)
    {
        SevenZipTool.Require();
        using var cts = new CancellationTokenSource();
        var rig = WithSevenZip(cts);
        var cbr = rig.H.Root.P("fake.cbr");
        File.Copy(SevenZipTool.SampleRar, cbr);
        var before = File.ReadAllBytes(cbr);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            rig.Converter.ConvertAsync(cbr, new ArchiveConversionOptions { TargetFormat = format, DeleteOriginal = true }, cts.Token));

        Assert.Equal(before, File.ReadAllBytes(cbr));
        Assert.Equal([cbr], Directory.GetFileSystemEntries(rig.H.Root.Root));
        Assert.Empty(rig.H.Published);
    }

    [Fact]
    public async Task SevenZipFileNamedCbrIsRenamedToCb7WhenTargetIsCb7()
    {
        SevenZipTool.Require();
        var rig = WithSevenZip();
        var sh = new SevenZipHarness();
        _disposables.Add(sh);
        var built = sh.Build("src.cb7", "7z", Pages(2));
        var path = rig.H.Root.P("x.cbr");
        File.Copy(built, path);
        var before = File.ReadAllBytes(path);

        var result = await rig.Converter.ConvertAsync(path, new ArchiveConversionOptions { TargetFormat = ConversionTargetFormat.Cb7 }, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("extension-fixed", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(rig.H.Root.P("x.cb7")));
        Assert.False(File.Exists(path));
    }
}
