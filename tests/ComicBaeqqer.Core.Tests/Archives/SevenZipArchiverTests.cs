#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Read side of <see cref="SevenZipArchiver"/> with a scripted runner (no 7-Zip needed).</summary>
public sealed class SevenZipArchiverLogicTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeRunner _runner = new();
    private readonly ExtractCache _cache;

    public SevenZipArchiverLogicTests()
    {
        _cache = new ExtractCache(_runner, new AppPaths(_temp.P("data"), _temp.P("content"), _temp.P("extract")), Options.Create(new SevenZipOptions()), new FileEventBus());
    }

    public void Dispose()
    {
        _cache.Dispose();
        _temp.Dispose();
    }

    private static SevenZipListEntry File_(string path, long size, bool encrypted = false) => new(path, size, false, encrypted, "A", null);

    private static SevenZipListEntry Dir(string path) => new(path, 0, true, false, "D", null);

    private SevenZipArchiver Open(ArchiveFormat format, params SevenZipListEntry[] entries)
    {
        var path = _temp.P("x" + (format == ArchiveFormat.Rar ? ".cbr" : ".cb7"));
        File.WriteAllBytes(path, new byte[16]);
        _runner.Listing = new SevenZipListing(path, "7z", false, entries);
        return new SevenZipArchiver(path, format, _runner, _cache);
    }

    [Fact]
    public void EntryNamesExcludeDirectoriesKeepOrderDuplicatesAndZeroByteFiles()
    {
        // B-31: zero-size files are listed; duplicates are kept
        using var archive = Open(ArchiveFormat.SevenZip, Dir("d"), File_("d/b.jpg", 5), File_("ComicInfo.xml", 0), File_("a.jpg", 7), File_("a.jpg", 9));
        Assert.Equal(["d/b.jpg", "ComicInfo.xml", "a.jpg", "a.jpg"], archive.GetEntryNames());
        Assert.Same(archive.GetEntryNames(), archive.GetEntryNames()); // cached per instance
        Assert.Equal(1, _runner.ListCalls);
    }

    [Fact]
    public void MetadataBlockOfTheArchiveIsDescribedCorrectly()
    {
        using var rar = Open(ArchiveFormat.Rar);
        Assert.Equal("RAR", rar.Name);
        Assert.Equal(".cbr", rar.PreferredExtension);
        Assert.False(rar.IsWritable);
        Assert.Contains("convert to CBZ or CB7", rar.ReadOnlyReason);
        Assert.True(rar.IsHashable);
        Assert.True(rar.SupportsFiles);
        Assert.True(rar.SupportsComment); // RAR comment is read through 7-Zip (ComicBookInfo, plan 09 9.3)
        Assert.Equal("", rar.GetComment());
        using var sevenZip = Open(ArchiveFormat.SevenZip);
        Assert.Equal("7Z", sevenZip.Name);
        Assert.Equal(".cb7", sevenZip.PreferredExtension);
        Assert.True(sevenZip.IsWritable);
        Assert.Null(sevenZip.ReadOnlyReason);
    }

    [Fact]
    public void ListingTypeAndEncryptionAreExposed()
    {
        using var plain = Open(ArchiveFormat.SevenZip, File_("a.jpg", 1));
        Assert.False(plain.IsEncrypted);
        Assert.Equal("7z", plain.ListingType);
        using var encrypted = Open(ArchiveFormat.SevenZip, File_("a.jpg", 1, encrypted: true));
        Assert.True(encrypted.IsEncrypted);
    }

    [Fact]
    public void ReadEntryDelegatesToTheRunnerWithTheListedName()
    {
        string? seenName = null;
        _runner.Entry = (_, name, _) =>
        {
            seenName = name;
            return "xml"u8.ToArray();
        };
        using var archive = Open(ArchiveFormat.SevenZip, File_("pages/ComicInfo.xml", 3));
        Assert.Equal("xml"u8.ToArray(), archive.ReadEntry("pages\\comicinfo.XML")); // separator and case tolerant
        Assert.Equal("pages/ComicInfo.xml", seenName);
    }

    [Fact]
    public void ZeroByteEntriesAreReadWithoutStartingAProcess()
    {
        using var archive = Open(ArchiveFormat.SevenZip, File_("empty.txt", 0));
        Assert.Empty(archive.ReadEntry("empty.txt"));
        Assert.Equal(0, _runner.ReadCalls);
    }

    [Fact]
    public void MissingEntryThrowsAnArchiveReadExceptionNamingFileAndEntry()
    {
        using var archive = Open(ArchiveFormat.SevenZip, File_("a.jpg", 1));
        var ex = Assert.Throws<ArchiveReadException>(() => archive.ReadEntry("nope.jpg"));
        Assert.Equal("nope.jpg", ex.EntryName);
        Assert.Contains(archive.Path, ex.Message);
        Assert.Contains("nope.jpg", ex.Message);
    }

    [Fact]
    public void OversizedEntriesAreRefusedBeforeReading()
    {
        using var archive = Open(ArchiveFormat.SevenZip, File_("huge.bin", ZipArchiver.MaxEntryBytes + 1));
        var ex = Assert.Throws<ArchiveReadException>(() => archive.ReadEntry("huge.bin"));
        Assert.Contains("too large", ex.Message);
        Assert.Equal(0, _runner.ReadCalls);
    }

    [Fact]
    public void EncryptedEntriesGiveAnUnsupportedStylePasswordMessage()
    {
        using var archive = Open(ArchiveFormat.Rar, File_("a.jpg", 5, encrypted: true));
        var ex = Assert.Throws<ArchiveReadException>(() => archive.ReadEntry("a.jpg"));
        Assert.Contains("password protected", ex.Message);
        Assert.IsType<SevenZipException>(ex.InnerException);
        Assert.Throws<ArchiveReadException>(() => archive.OpenEntry("a.jpg"));
    }

    [Fact]
    public void RunnerFailuresBecomeArchiveReadExceptionsWithTheCause()
    {
        _runner.Entry = (path, _, _) => throw new SevenZipException(path, SevenZipErrorKind.DataError, "Archive is damaged (data error / CRC failed)");
        using var archive = Open(ArchiveFormat.SevenZip, File_("a.jpg", 5));
        var ex = Assert.Throws<ArchiveReadException>(() => archive.ReadEntry("a.jpg"));
        Assert.Equal("a.jpg", ex.EntryName);
        var inner = Assert.IsType<SevenZipException>(ex.InnerException);
        Assert.Equal(SevenZipErrorKind.DataError, inner.Kind);
        Assert.Contains(archive.Path, ex.Message);
    }

    [Fact]
    public void ListingFailureThrowsAnArchiveReadExceptionEveryTime()
    {
        var path = _temp.P("bad.cbr");
        File.WriteAllBytes(path, new byte[4]);
        var runner = new ThrowingListRunner();
        using var archive = new SevenZipArchiver(path, ArchiveFormat.Rar, runner, _cache);
        // SRC-11: whatever 7-Zip complains about, the caller sees ArchiveReadException (never a raw exception, never an empty list)
        Assert.Throws<ArchiveReadException>(() => archive.GetEntryNames());
        Assert.Throws<ArchiveReadException>(() => archive.GetEntryNames());
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public void MissingArchiveFileIsReportedAsFileNotFound()
    {
        using var archive = new SevenZipArchiver(_temp.P("gone.cb7"), ArchiveFormat.SevenZip, _runner, _cache);
        var ex = Assert.Throws<ArchiveReadException>(() => archive.GetEntryNames());
        Assert.IsType<FileNotFoundException>(ex.InnerException);
    }

    [Fact]
    public void UnavailableSevenZipGivesNotAvailableAndNeverAnEmptyList()
    {
        // #701: "7-Zip not configured" instead of an unclear "no comic archive"
        _runner.Status = new SevenZipStatus(false, "", null, SevenZipVariant.None, "7-Zip is not configured", DateTimeOffset.UtcNow);
        using var archive = Open(ArchiveFormat.SevenZip);
        Assert.False(archive.IsWritable);
        Assert.Equal("7-Zip is not configured", archive.ReadOnlyReason);
        var ex = Assert.Throws<ArchiveReadException>(() => archive.GetEntryNames());
        var inner = Assert.IsType<SevenZipException>(ex.InnerException);
        Assert.Equal(SevenZipErrorKind.NotAvailable, inner.Kind);
        Assert.Equal(OperationStatus.Unsupported, inner.Status);
        Assert.Contains("not configured", ex.Message);
        Assert.Equal(0, _runner.ListCalls);
    }

    [Fact]
    public void FormatsThisSevenZipCannotReadAreUnsupportedWithAnExplanation()
    {
        // KI-REQ-10: a 7zr.exe only reads 7z -> RAR/CBR is "not supported", not an unclear error
        _runner.Status = new SevenZipStatus(true, "7zr.exe", "23.01", SevenZipVariant.Official, "7-Zip 23.01 (official) - can read: 7z", DateTimeOffset.UtcNow) { Formats = new HashSet<string> { "7z" } };
        using var rar = Open(ArchiveFormat.Rar);
        var ex = Assert.Throws<ArchiveReadException>(() => rar.GetEntryNames());
        Assert.Contains("cannot read RAR", ex.Message);
        Assert.Equal(SevenZipErrorKind.NotAvailable, Assert.IsType<SevenZipException>(ex.InnerException).Kind);
        using var sevenZip = Open(ArchiveFormat.SevenZip, File_("a.jpg", 1));
        Assert.Equal(["a.jpg"], sevenZip.GetEntryNames());
        Assert.True(sevenZip.IsWritable);
        using var tar = Open(ArchiveFormat.Tar);
        Assert.False(tar.IsWritable);
        Assert.Contains("cannot handle TAR", tar.ReadOnlyReason);
    }

    [Fact]
    public void StatusIsCheckedLazilyWhenNoStartupCheckRan()
    {
        var runner = new LazyStatusRunner();
        var path = _temp.P("lazy.cb7");
        File.WriteAllBytes(path, new byte[4]);
        using var archive = new SevenZipArchiver(path, ArchiveFormat.SevenZip, runner, _cache);
        Assert.True(archive.IsWritable);
        Assert.Equal(1, runner.Checks);
        _ = archive.ReadOnlyReason;
        Assert.Equal(1, runner.Checks);
    }

    [Fact]
    public void PagesAreReadFromTheExtractedCopy()
    {
        using var archive = Open(ArchiveFormat.Rar, File_("p/1.jpg", 4), File_("2.jpg", 6));
        using (var stream = archive.OpenEntry("p/1.jpg"))
        {
            Assert.Equal(4, stream.Length);
        }

        using (var stream = archive.OpenEntry("2.jpg"))
        {
            Assert.Equal(6, stream.Length);
        }

        Assert.Equal(1, _runner.ExtractCalls); // one full extraction serves all pages
        Assert.Equal(0, _runner.ReadCalls);
    }

    [Fact]
    public void ReadAllEntriesIsForwardOnlyInContainerOrderAndClosesStreams()
    {
        using var archive = Open(ArchiveFormat.Rar, File_("z.jpg", 3), Dir("d"), File_("d/a.jpg", 5), File_("m.txt", 0));
        var seen = new List<(string, long)>();
        Stream? previous = null;
        foreach (var (name, content) in archive.ReadAllEntries())
        {
            if (previous is not null)
            {
                Assert.False(previous.CanRead); // advancing disposed the previous stream
            }

            seen.Add((name, content.Length));
            previous = content;
        }

        Assert.Equal([("z.jpg", 3L), ("d/a.jpg", 5L), ("m.txt", 0L)], seen);
        Assert.Equal(1, _runner.ExtractCalls);
    }

    [Fact]
    public void EntriesStartingWithAtSignAreReadFromTheExtractedCopy()
    {
        // "@name" would be a 7-Zip list file on the command line
        using var archive = Open(ArchiveFormat.SevenZip, File_("@weird.txt", 4));
        var bytes = archive.ReadEntry("@weird.txt");
        Assert.Equal(4, bytes.Length);
        Assert.Equal(0, _runner.ReadCalls);
    }

    [Fact]
    public void SuspiciousEntryNamesCannotEscapeTheExtractionDirectory()
    {
        // SRC-10 on the read side: even if a runner listed such a name, nothing outside the cache is opened
        File.WriteAllText(_temp.P("secret.txt"), "secret");
        using var archive = Open(ArchiveFormat.Rar, File_("../../secret.txt", 6));
        var ex = Assert.Throws<ArchiveReadException>(() => archive.OpenEntry("../../secret.txt"));
        Assert.Contains("suspicious", ex.Message);
    }

    [Fact]
    public void WriteIsRefusedForRarWithAReadableReason()
    {
        using var archive = Open(ArchiveFormat.Rar);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = [1];
        var ex = Assert.Throws<ArchiveWriteException>(() => archive.WriteChanges(changes));
        Assert.Contains(archive.Path, ex.Message);
        Assert.Contains("RAR", ex.Message);
    }

    [Fact]
    public void FactoryCreatesArchiversForTheThreeFormats()
    {
        var factory = new SevenZipArchiverFactory(_runner, _cache);
        Assert.Equal([ArchiveFormat.Rar, ArchiveFormat.SevenZip, ArchiveFormat.Tar], factory.Formats.Order());
        using var archive = factory.Open(_temp.P("a.cbt"), ArchiveFormat.Tar);
        Assert.Equal("TAR", archive.Name);
    }

    private sealed class ThrowingListRunner : ISevenZipRunner
    {
        public int Calls;

        public SevenZipStatus Status { get; } = new(true, "t", "1", SevenZipVariant.Official, null, DateTimeOffset.UtcNow) { Formats = new HashSet<string> { "rar" } };

        public Task<SevenZipStatus> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(Status);

        public Task<SevenZipListing> ListAsync(string archivePath, CancellationToken cancellationToken)
        {
            Calls++;
            throw new SevenZipException(archivePath, SevenZipErrorKind.NotAnArchive, "not an archive");
        }

        public Task<byte[]> ReadEntryAsync(string archivePath, string entryName, long maxBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExtractAllAsync(string archivePath, string targetDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SevenZipResult> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, string archivePathForMessages, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class LazyStatusRunner : ISevenZipRunner
    {
        public int Checks;

        public SevenZipStatus Status { get; private set; } = new(false, "t", null, SevenZipVariant.None, "Not checked yet", DateTimeOffset.MinValue);

        public Task<SevenZipStatus> CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            Status = new SevenZipStatus(true, "t", "1", SevenZipVariant.Official, null, DateTimeOffset.UtcNow) { Formats = new HashSet<string> { "7z" } };
            return Task.FromResult(Status);
        }

        public Task<SevenZipListing> ListAsync(string archivePath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<byte[]> ReadEntryAsync(string archivePath, string entryName, long maxBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExtractAllAsync(string archivePath, string targetDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SevenZipResult> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, string archivePathForMessages, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>End-to-end read side with the real 7-Zip (skipped when it is missing).</summary>
public sealed class SevenZipArchiverRealToolTests
{
    private static readonly byte[] Page1 = ZipFixtures.Png(30, 40);
    private static readonly byte[] Page2 = ZipFixtures.Png(31, 41);

    private static (string Name, byte[] Data)[] Pages() =>
    [
        ("001 Cover (Äpfel).png", Page1),
        ("Ünder Ordner/02 Seite [x] ü.png", Page2),
        ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo><Series>Ö</Series></ComicInfo>")),
        ("leer.txt", []),
    ];

    [Theory]
    [InlineData("7z", ArchiveFormat.SevenZip)]
    [InlineData("tar", ArchiveFormat.Tar)]
    public void ReadsAllEntriesOfSevenZipAndTar(string type, ArchiveFormat format)
    {
        using var h = new SevenZipHarness();
        var path = h.Build("a." + type, type, Pages());
        using var archive = h.Open(path, format);
        Assert.Equal(["001 Cover (Äpfel).png", "ComicInfo.xml", "leer.txt", "Ünder Ordner/02 Seite [x] ü.png"], archive.GetEntryNames().Order(StringComparer.Ordinal));
        Assert.Equal(Page1, archive.ReadEntry("001 Cover (Äpfel).png"));
        Assert.Equal("<ComicInfo><Series>Ö</Series></ComicInfo>", Encoding.UTF8.GetString(archive.ReadEntry("ComicInfo.xml")));
        Assert.Empty(archive.ReadEntry("leer.txt"));
        using var stream = archive.OpenEntry("Ünder Ordner/02 Seite [x] ü.png");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        Assert.Equal(Page2, copy.ToArray());
        Assert.False(archive.IsEncrypted);
        Assert.Equal(type, archive.ListingType, ignoreCase: true);
    }

    [Fact]
    public void ReadAllEntriesStreamsEveryFileOnce()
    {
        using var h = new SevenZipHarness();
        var path = h.Build("a.7z", "7z", Pages());
        using var archive = h.Open(path, ArchiveFormat.SevenZip);
        var all = archive.ReadAllEntries().Select(e =>
        {
            using var copy = new MemoryStream();
            e.Content.CopyTo(copy);
            return (e.Name, copy.ToArray());
        }).ToList();
        Assert.Equal(4, all.Count);
        Assert.Equal(Page2, all.Single(e => e.Name.EndsWith("ü.png", StringComparison.Ordinal)).Item2);
    }

    [Fact]
    public void ReadsTheRealRar5Sample()
    {
        using var h = new SevenZipHarness();
        using var archive = h.Open(SevenZipTool.SampleRar, ArchiveFormat.Rar);
        Assert.Equal(10, archive.GetEntryNames().Count);
        Assert.Contains("page0.jpg", archive.GetEntryNames());
        Assert.Equal(2, archive.ReadEntry("page0.jpg").Length);
        Assert.False(archive.IsWritable);
        Assert.Equal("Rar5", archive.ListingType);
        using var stream = archive.OpenEntry("Page1.jpeg");
        Assert.Equal(2, stream.Length);
        Assert.Equal(10, archive.ReadAllEntries().Count());
    }

    [Fact]
    public void EncryptedArchivesAreDetected()
    {
        using var h = new SevenZipHarness();
        var path = h.Build("enc.7z", "7z", [("a.png", Page1)], password: "pw");
        using var archive = h.Open(path, ArchiveFormat.SevenZip);
        Assert.True(archive.IsEncrypted);
        Assert.Throws<ArchiveReadException>(() => archive.ReadEntry("a.png"));
        var hidden = h.Build("hdr.7z", "7z", [("a.png", Page1)], password: "pw", encryptHeaders: true);
        using var hiddenArchive = h.Open(hidden, ArchiveFormat.SevenZip);
        var ex = Assert.Throws<ArchiveReadException>(() => hiddenArchive.GetEntryNames());
        Assert.Contains("password protected", ex.Message);
    }

    [Fact]
    public void CorruptArchiveIsAnErrorWithReasonAndFileName()
    {
        // B-32, SRC-11
        using var h = new SevenZipHarness();
        var good = h.Build("a.7z", "7z", Pages());
        var bytes = File.ReadAllBytes(good);
        File.WriteAllBytes(h.P("cut.cb7"), bytes[..(bytes.Length * 2 / 3)]);
        using var archive = h.Open(h.P("cut.cb7"), ArchiveFormat.SevenZip);
        var ex = Assert.Throws<ArchiveReadException>(() => archive.GetEntryNames());
        Assert.Contains("cut.cb7", ex.Message);
        Assert.NotEmpty(ex.Reason);
    }

    [Fact]
    public void RandomBytesWithRarExtensionGiveANamedError()
    {
        using var h = new SevenZipHarness();
        File.WriteAllBytes(h.P("junk.cbr"), new byte[200]);
        using var archive = h.Open(h.P("junk.cbr"), ArchiveFormat.Rar);
        var ex = Assert.Throws<ArchiveReadException>(() => archive.GetEntryNames());
        Assert.Contains("junk.cbr", ex.Message);
    }

    [Fact]
    public void ZipSlipArchiveIsRefusedWhenPagesAreRead()
    {
        // SRC-10: the extraction refuses and nothing is written outside the cache
        using var h = new SevenZipHarness();
        var zip = h.P("slip.zip");
        using (var stream = File.Create(zip))
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var writer = archive.CreateEntry("../../evil.png").Open();
            writer.Write(Page1);
        }

        using var sevenZip = h.Open(zip, ArchiveFormat.Zip);
        var ex = Assert.Throws<ArchiveReadException>(() => sevenZip.OpenEntry("../../evil.png"));
        Assert.Equal(SevenZipErrorKind.SuspiciousArchive, Assert.IsType<SevenZipException>(ex.InnerException).Kind);
        Assert.False(File.Exists(Path.Combine(h.Temp.Path, "evil.png")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(h.Temp.Path)!, "evil.png")));
    }

    [Fact]
    public void ExtractedCopyIsReusedForAllPagesAndDroppedOnChange()
    {
        using var h = new SevenZipHarness();
        var path = h.Build("a.7z", "7z", Pages());
        using (var archive = h.Open(path, ArchiveFormat.SevenZip))
        {
            using var a = archive.OpenEntry("001 Cover (Äpfel).png");
            using var b = archive.OpenEntry("Ünder Ordner/02 Seite [x] ü.png");
        }

        var cached = Directory.GetDirectories(h.Paths.ExtractCacheDirectory);
        Assert.Single(cached);
        h.Events.Publish(new FileEvent(FileEventKind.Changed, path));
        Assert.Empty(Directory.GetDirectories(h.Paths.ExtractCacheDirectory));
    }

    [Fact]
    public async Task ComicArchiveReportsCapabilitiesForTheRealRarSample()
    {
        using var h = new SevenZipHarness();
        using var harness = new Harness(extraFactories: [new SevenZipArchiverFactory(h.Runner, h.Cache)]);
        File.Copy(SevenZipTool.SampleRar, harness.Root.P("book.cbr"));
        using var comic = harness.Open(harness.Root.P("book.cbr"));
        var caps = comic.GetCapabilities();
        Assert.True(caps.CanRead, caps.UnsupportedReason);
        Assert.False(caps.CanWriteTags);
        Assert.True(caps.NeedsConversionToWrite);
        Assert.Equal(ArchiveFormat.Rar, comic.Format);
        await Task.CompletedTask;
    }

    [Fact]
    public void ComicArchiveMarksEncryptedSevenZipAsUnsupported()
    {
        using var h = new SevenZipHarness();
        using var harness = new Harness(extraFactories: [new SevenZipArchiverFactory(h.Runner, h.Cache)]);
        var built = h.Build("enc.7z", "7z", [("a.png", Page1)], password: "pw");
        File.Copy(built, harness.Root.P("enc.cb7"));
        using var comic = harness.Open(harness.Root.P("enc.cb7"));
        var caps = comic.GetCapabilities();
        Assert.False(caps.CanRead);
        Assert.Contains("password protected", caps.UnsupportedReason);
    }

    [Fact]
    public void ComicArchiveShowsWhyWhenSevenZipIsMissing()
    {
        // #701: the reason names 7-Zip, not "no comic archive"
        var options = new SevenZipOptions { Path = "" };
        var runner = new SevenZipRunner(Options.Create(options), Microsoft.Extensions.Logging.Abstractions.NullLogger<SevenZipRunner>.Instance);
        using var temp = new TempDir();
        var cache = new ExtractCache(runner, new AppPaths(temp.P("d"), temp.P("c"), temp.P("e")), Options.Create(options), new FileEventBus());
        using var harness = new Harness(extraFactories: [new SevenZipArchiverFactory(runner, cache)]);
        File.Copy(SevenZipTool.SampleRar, harness.Root.P("book.cbr"));
        using var comic = harness.Open(harness.Root.P("book.cbr"));
        var caps = comic.GetCapabilities();
        Assert.False(caps.CanRead);
        Assert.Contains("7-Zip", caps.UnsupportedReason);
        cache.Dispose();
    }
}
