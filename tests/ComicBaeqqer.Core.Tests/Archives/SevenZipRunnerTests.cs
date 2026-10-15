#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Integration tests of <see cref="SevenZipRunner"/> against the real 7-Zip (skipped when it is missing).</summary>
public sealed class SevenZipRunnerRealToolTests
{
    private static readonly byte[] CoverBytes = Encoding.UTF8.GetBytes("cover-bytes");

    private static (string Name, byte[] Data)[] SampleEntries() =>
    [
        ("001 Cover (Äpfel).jpg", CoverBytes),
        ("Ünder Ordner/02 Seite [x] ü.png", ZipFixtures.Png(10, 20)),
        ("ComicInfo.xml", "<ComicInfo/>"u8.ToArray()),
        ("leer.txt", []),
    ];

    [Fact]
    public async Task CheckReportsVersionVariantAndFormats()
    {
        using var h = new SevenZipHarness();
        var status = await h.Runner.CheckAsync(CancellationToken.None);
        Assert.True(status.Available, status.Message);
        Assert.False(string.IsNullOrEmpty(status.Version));
        Assert.Equal(SevenZipVariant.Official, status.Variant);
        Assert.True(status.Supports(ArchiveFormat.SevenZip));
        Assert.True(status.Supports(ArchiveFormat.Tar));
        Assert.Same(status, h.Runner.Status);
        Assert.Contains("7-Zip " + status.Version, status.Message);
    }

    [Fact]
    public async Task ListsA7zArchiveAndCountsEntries()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("a.7z", "7z", SampleEntries());
        var listing = await h.Runner.ListAsync(archive, CancellationToken.None);
        Assert.Equal("7z", listing.Type);
        Assert.Equal(["001 Cover (Äpfel).jpg", "ComicInfo.xml", "leer.txt", "Ünder Ordner/02 Seite [x] ü.png"], listing.Entries.Where(e => !e.IsDirectory).Select(e => e.Path).Order(StringComparer.Ordinal));
        Assert.Contains(listing.Entries, e => e.IsDirectory && e.Path == "Ünder Ordner");
    }

    [Fact]
    public async Task ListsTheRealRar5Sample()
    {
        using var h = new SevenZipHarness();
        var listing = await h.Runner.ListAsync(SevenZipTool.SampleRar, CancellationToken.None);
        Assert.Equal("Rar5", listing.Type);
        Assert.Equal(10, listing.Entries.Count);
        Assert.Equal(ArchiveFormat.Rar, SevenZipListParser.FormatOf(listing.Type));
    }

    [Fact]
    public async Task ReadsSingleEntriesIncludingEmptyOnesAndUnusualNames()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("a.7z", "7z", SampleEntries());
        Assert.Equal(CoverBytes, await h.Runner.ReadEntryAsync(archive, "001 Cover (Äpfel).jpg", 1 << 20, CancellationToken.None));
        Assert.Equal(ZipFixtures.Png(10, 20), await h.Runner.ReadEntryAsync(archive, "Ünder Ordner/02 Seite [x] ü.png", 1 << 20, CancellationToken.None));
        Assert.Empty(await h.Runner.ReadEntryAsync(archive, "leer.txt", 1 << 20, CancellationToken.None));
    }

    [Fact]
    public async Task ReadsFromTheRarSample()
    {
        using var h = new SevenZipHarness();
        var bytes = await h.Runner.ReadEntryAsync(SevenZipTool.SampleRar, "page0.jpg", 1 << 20, CancellationToken.None);
        Assert.Equal(2, bytes.Length);
    }

    [Fact]
    public async Task MissingEntryIsAnErrorNotAnEmptyFile()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("a.7z", "7z", SampleEntries());
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ReadEntryAsync(archive, "nope.jpg", 1 << 20, CancellationToken.None));
        Assert.Contains("nope.jpg", ex.Message);
        Assert.Contains(archive, ex.Message);
    }

    [Fact]
    public async Task EntryLargerThanTheLimitIsRejectedAndTheProcessStopped()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("big.7z", "7z", [("big.bin", new byte[600_000])]);
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ReadEntryAsync(archive, "big.bin", 1000, CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.SuspiciousArchive, ex.Kind);
    }

    [Fact]
    public async Task EncryptedEntriesAreDetectedAndNotReadable()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("enc.7z", "7z", [("ComicInfo.xml", "<ComicInfo/>"u8.ToArray())], password: "secret");
        var listing = await h.Runner.ListAsync(archive, CancellationToken.None);
        Assert.True(listing.IsEncrypted);
        var read = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ReadEntryAsync(archive, "ComicInfo.xml", 1 << 20, CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.PasswordProtected, read.Kind);
        Assert.Equal(OperationStatus.Unsupported, read.Status);
        var extract = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ExtractAllAsync(archive, h.P("out"), CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.PasswordProtected, extract.Kind);
        Assert.False(Directory.Exists(h.P("out")) && Directory.EnumerateFileSystemEntries(h.P("out")).Any());
    }

    [Fact]
    public async Task ArchivesWithEncryptedHeadersReportPasswordProtected()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("hdr.7z", "7z", [("a.txt", "x"u8.ToArray())], password: "secret", encryptHeaders: true);
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ListAsync(archive, CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.PasswordProtected, ex.Kind);
        Assert.Contains(archive, ex.Message);
    }

    [Fact]
    public async Task NonArchiveFilesAreClassified()
    {
        using var h = new SevenZipHarness();
        File.WriteAllText(h.P("junk.cbr"), "this is not an archive");
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ListAsync(h.P("junk.cbr"), CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.NotAnArchive, ex.Kind);
        Assert.Equal(OperationStatus.ReadFailed, ex.Status);
        Assert.Contains("junk.cbr", ex.Message);
    }

    [Fact]
    public async Task TruncatedArchiveIsAnErrorNeverAnEmptyListing()
    {
        // B-32 / SRC-11: a damaged archive must not look empty
        using var h = new SevenZipHarness();
        var archive = h.Build("a.7z", "7z", SampleEntries());
        var bytes = File.ReadAllBytes(archive);
        File.WriteAllBytes(h.P("cut.7z"), bytes[..(bytes.Length / 2)]);
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ListAsync(h.P("cut.7z"), CancellationToken.None));
        Assert.Contains("cut.7z", ex.Message);
    }

    [Fact]
    public async Task ExtractsEverythingToTheTarget()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("a.7z", "7z", SampleEntries());
        await h.Runner.ExtractAllAsync(archive, h.P("out"), CancellationToken.None);
        Assert.Equal(CoverBytes, File.ReadAllBytes(Path.Combine(h.P("out"), "001 Cover (Äpfel).jpg")));
        Assert.Equal(ZipFixtures.Png(10, 20), File.ReadAllBytes(Path.Combine(h.P("out"), "Ünder Ordner", "02 Seite [x] ü.png")));
        Assert.True(File.Exists(Path.Combine(h.P("out"), "leer.txt")));
    }

    [Fact]
    public async Task ExtractsTheRarSampleAndTar()
    {
        using var h = new SevenZipHarness();
        await h.Runner.ExtractAllAsync(SevenZipTool.SampleRar, h.P("rar"), CancellationToken.None);
        Assert.Equal(10, Directory.GetFiles(h.P("rar")).Length);
        var tar = h.Build("a.tar", "tar", SampleEntries());
        await h.Runner.ExtractAllAsync(tar, h.P("tar"), CancellationToken.None);
        Assert.Equal(CoverBytes, File.ReadAllBytes(Path.Combine(h.P("tar"), "001 Cover (Äpfel).jpg")));
    }

    [Theory]
    [InlineData("../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/abs/evil.txt")]
    [InlineData("pages/../../evil.txt")]
    public async Task ZipSlipEntriesAreRejectedBeforeAnythingIsWritten(string entryName)
    {
        // SRC-10 / KI-REQ-07
        using var h = new SevenZipHarness();
        var archive = h.P("slip.zip");
        using (var stream = File.Create(archive))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using var writer = zip.CreateEntry(entryName).Open();
            writer.Write("pwned"u8);
        }

        var listing = await h.Runner.ListAsync(archive, CancellationToken.None);
        Assert.NotEmpty(listing.Entries); // 7-Zip still lists the entry; the safety check lives in the extraction
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ExtractAllAsync(archive, h.P("out"), CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.SuspiciousArchive, ex.Kind);
        Assert.Contains(archive, ex.Message);
        Assert.False(File.Exists(h.P("evil.txt")));
        Assert.False(Directory.Exists(h.P("out")) && Directory.EnumerateFileSystemEntries(h.P("out")).Any());
    }

    [Fact]
    public async Task ZipBombIsRejectedByTheSizeLimit()
    {
        using var h = new SevenZipHarness(configure: o => o.MaxExtractSizeMB = 1);
        var archive = h.Build("bomb.7z", "7z", [("zeros.bin", new byte[3 * 1024 * 1024])]);
        Assert.True(new FileInfo(archive).Length < 100_000); // compresses to almost nothing
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ExtractAllAsync(archive, h.P("out"), CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.SuspiciousArchive, ex.Kind);
        Assert.False(File.Exists(Path.Combine(h.P("out"), "zeros.bin")));
    }

    [Fact]
    public async Task AlreadyCancelledTokenStopsBeforeStarting()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("a.7z", "7z", SampleEntries());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Runner.ListAsync(archive, cts.Token));
    }

    [Fact]
    public async Task SwitchesAreNotMixedUpWhenCommandsAddContent()
    {
        // add must never carry -p (it would encrypt); build with RunAsync and verify the archive is not encrypted
        using var h = new SevenZipHarness();
        var source = h.P("src");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "hello");
        await h.Runner.RunAsync(["a", "-t7z", h.P("built.7z"), "a.txt"], source, h.P("built.7z"), CancellationToken.None);
        var listing = await h.Runner.ListAsync(h.P("built.7z"), CancellationToken.None);
        Assert.False(listing.IsEncrypted);
        Assert.Equal("hello"u8.ToArray(), await h.Runner.ReadEntryAsync(h.P("built.7z"), "a.txt", 100, CancellationToken.None));
    }

    [Fact]
    public async Task FileNamesWithApostrophesAndParenthesesSurviveTheCommandLine()
    {
        // #60, #449: no shell, no string concatenation
        using var h = new SevenZipHarness();
        var archive = h.Build("It's (a) test & more.7z", "7z", [("Dr. O'Brien's [1] & co.txt", "x"u8.ToArray())]);
        Assert.Equal("x"u8.ToArray(), await h.Runner.ReadEntryAsync(archive, "Dr. O'Brien's [1] & co.txt", 100, CancellationToken.None));
    }

    [Fact]
    public async Task WildcardCharactersInEntryNamesAreLiteral()
    {
        using var h = new SevenZipHarness();
        var archive = h.Build("w.7z", "7z", [("a.txt", "1"u8.ToArray()), ("b.txt", "2"u8.ToArray())]);
        // "*" must not match everything (-spd); the entry does not exist -> error instead of concatenated data
        await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ReadEntryAsync(archive, "*.txt", 100, CancellationToken.None));
    }
}

/// <summary>Runner behaviour that does not depend on the real 7-Zip (scripted stand-in tool, not-configured, exit codes).</summary>
public sealed class SevenZipRunnerFakeToolTests
{
    private static SevenZipRunner Runner(string path, int timeoutSeconds = 30, int parallel = 4)
    {
        var options = new SevenZipOptions { Path = path, TimeoutSeconds = timeoutSeconds, MaxParallelProcesses = parallel };
        return new SevenZipRunner(Options.Create(options), NullLogger<SevenZipRunner>.Instance);
    }

    [Fact]
    public async Task NotConfiguredIsReportedWithAClearMessage()
    {
        var runner = Runner("");
        var status = await runner.CheckAsync(CancellationToken.None);
        Assert.False(status.Available);
        Assert.Contains("not configured", status.Message);
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => runner.ListAsync("x.cbr", CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.NotAvailable, ex.Kind);
        Assert.Equal(OperationStatus.Unsupported, ex.Status);
        Assert.Contains("x.cbr", ex.Message);
    }

    [Fact]
    public async Task MissingExecutableIsReported()
    {
        using var temp = new TempDir();
        var runner = Runner(Path.Combine(temp.P("nope"), "7z.exe"));
        var status = await runner.CheckAsync(CancellationToken.None);
        Assert.False(status.Available);
        Assert.Contains("not found", status.Message);
        Assert.Equal(SevenZipVariant.None, status.Variant);
    }

    [Fact]
    public void StatusBeforeTheFirstCheckIsNotAvailable()
    {
        var runner = Runner("whatever");
        Assert.False(runner.Status.Available);
        Assert.Equal("whatever", runner.Status.Path);
    }

    [Fact]
    public async Task AnExecutableThatIsNotSevenZipIsNotAccepted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "uses hostname.exe");
        var hostname = Path.Combine(Environment.SystemDirectory, "hostname.exe");
        Assert.SkipUnless(File.Exists(hostname), "hostname.exe not found");
        var status = await Runner(hostname).CheckAsync(CancellationToken.None);
        Assert.False(status.Available);
        Assert.Contains("did not answer like 7-Zip", status.Message);
    }

    [Fact]
    public async Task CheckParsesBannerFormatsAndBuildsASummary()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "rem body", "true");
        var status = await Runner(script).CheckAsync(CancellationToken.None);
        Assert.True(status.Available, status.Message);
        Assert.Equal("23.01", status.Version);
        Assert.True(status.Supports(ArchiveFormat.SevenZip));
        Assert.False(status.Supports(ArchiveFormat.Rar));
        Assert.Equal("7-Zip 23.01 (official) - can read: 7z; cannot read: ZIP, TAR, RAR", status.Message);
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, SevenZipErrorKind.Fatal)]
    [InlineData(7, SevenZipErrorKind.CommandLine)]
    [InlineData(8, SevenZipErrorKind.OutOfMemory)]
    [InlineData(255, SevenZipErrorKind.Cancelled)]
    public async Task ExitCodesAreMapped(int exitCode, SevenZipErrorKind? expected)
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, $"exit /b {exitCode}", $"exit {exitCode}");
        var runner = Runner(script);
        if (expected is null)
        {
            var result = await runner.RunAsync(["t", "a.7z"], null, "a.7z", CancellationToken.None);
            Assert.Equal(1, result.ExitCode); // warning: returned, caller verifies the result
        }
        else
        {
            var ex = await Assert.ThrowsAsync<SevenZipException>(() => runner.RunAsync(["t", "a.7z"], null, "a.7z", CancellationToken.None));
            Assert.Equal(expected, ex.Kind);
            Assert.Equal(exitCode, ex.ExitCode);
            Assert.Contains("a.7z", ex.Message);
        }
    }

    [Theory]
    [InlineData("ERROR: Data Error in encrypted file. Wrong password? : a.txt", SevenZipErrorKind.PasswordProtected)]
    [InlineData("ERROR: x : Cannot open encrypted archive. Wrong password?", SevenZipErrorKind.PasswordProtected)]
    [InlineData("ERROR: x : Cannot open the file as archive", SevenZipErrorKind.NotAnArchive)]
    [InlineData("ERROR: CRC Failed : a.jpg", SevenZipErrorKind.DataError)]
    [InlineData("ERROR: Data Error : a.jpg", SevenZipErrorKind.DataError)]
    [InlineData("ERROR: something else broke", SevenZipErrorKind.Fatal)]
    public async Task StderrDistinguishesTheFailureKinds(string stderr, SevenZipErrorKind expected)
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, $"echo {stderr} 1>&2\r\nexit /b 2", $"echo '{stderr}' >&2\nexit 2");
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => Runner(script).RunAsync(["t", "a.7z"], null, "a.7z", CancellationToken.None));
        Assert.Equal(expected, ex.Kind);
        Assert.Contains("a.7z", ex.Message);
        Assert.Contains(stderr.Split(':')[0], ex.StandardError);
    }

    [Fact]
    public async Task DefaultSwitchesComeRightAfterTheCommandAndStdinIsClosed()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "echo %*", "echo \"$@\"");
        var result = await Runner(script).RunAsync(["l", "-slt", "--", "my archive (1).7z"], null, "my archive (1).7z", CancellationToken.None);
        var line = result.StandardOutput.Trim();
        Assert.StartsWith("l -y -bd -sccUTF-8 -pcbq-no-password -slt -- ", line);
        Assert.Contains("my archive (1).7z", line);
    }

    [Fact]
    public async Task PasswordSwitchIsNotAddedToWriteCommands()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "echo %*", "echo \"$@\"");
        var result = await Runner(script).RunAsync(["a", "x.7z", "ComicInfo.xml"], null, "x.7z", CancellationToken.None);
        Assert.DoesNotContain("-p", result.StandardOutput);
        Assert.Contains("a -y -bd -sccUTF-8 x.7z ComicInfo.xml", result.StandardOutput);
    }

    [Fact]
    public async Task TimeoutKillsTheProcessTree()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "ping -n 30 127.0.0.1 >nul", "sleep 30");
        var runner = Runner(script, timeoutSeconds: 1);
        var watch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => runner.RunAsync(["t", "a.7z"], null, "a.7z", CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.Timeout, ex.Kind);
        Assert.Contains("a.7z", ex.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task CancellationStopsARunningProcess()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "ping -n 30 127.0.0.1 >nul", "sleep 30");
        var runner = Runner(script);
        await runner.CheckAsync(CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var task = runner.RunAsync(["t", "a.7z"], null, "a.7z", cts.Token);
        await Task.Delay(500);
        var watch = Stopwatch.StartNew();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task ParallelProcessesAreLimitedServerWide()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "ping -n 3 127.0.0.1 >nul", "sleep 2");
        var runner = Runner(script, parallel: 1);
        await runner.CheckAsync(CancellationToken.None);
        var watch = Stopwatch.StartNew();
        await Task.WhenAll(
            runner.RunAsync(["t", "a.7z"], null, "a.7z", CancellationToken.None),
            runner.RunAsync(["t", "b.7z"], null, "b.7z", CancellationToken.None),
            runner.RunAsync(["t", "c.7z"], null, "c.7z", CancellationToken.None));
        // three calls of about two seconds each cannot finish in less than about four seconds when they run one at a time
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(3.5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task WaitingForTheSemaphoreCanBeCancelled()
    {
        using var temp = new TempDir();
        var script = FakeSevenZip.Create(temp.Path, "ping -n 5 127.0.0.1 >nul", "sleep 4");
        var runner = Runner(script, parallel: 1);
        await runner.CheckAsync(CancellationToken.None);
        var first = runner.RunAsync(["t", "a.7z"], null, "a.7z", CancellationToken.None);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(["t", "b.7z"], null, "b.7z", cts.Token));
        await first;
    }

    [Theory]
    [InlineData("../x.txt", false)]
    [InlineData("a/../../x.txt", false)]
    [InlineData("..\\x.txt", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("\\share\\x", false)]
    [InlineData("C:/Windows/x", false)]
    [InlineData("C:x", false)]
    [InlineData("", false)]
    [InlineData("a/b/c.jpg", true)]
    [InlineData("a/..b/c.jpg", true)]
    [InlineData("..hidden", true)]
    [InlineData("Ünder/Seite [1].png", true)]
    public void EntryNamePolicy(string name, bool safe) => Assert.Equal(safe, SevenZipRunner.IsSafeEntryName(name));

    [Fact]
    public void StatusSupportsIsFalseWhenUnavailable()
    {
        var status = new SevenZipStatus(false, "x", null, SevenZipVariant.None, "gone", DateTimeOffset.UtcNow) { Formats = new HashSet<string> { "7z" } };
        Assert.False(status.Supports(ArchiveFormat.SevenZip));
        Assert.False(status.Supports(ArchiveFormat.Folder));
    }
}
