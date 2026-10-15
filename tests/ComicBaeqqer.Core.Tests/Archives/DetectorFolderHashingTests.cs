#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Tests.FileSystem;

namespace ComicBaeqqer.Core.Tests.Archives;

public sealed class ArchiveDetectorTests
{
    private readonly ArchiveDetector _detector = new();

    [Theory]
    [InlineData("a.cbz", ArchiveFormat.Zip, false)]
    [InlineData("a.ZIP", ArchiveFormat.Zip, false)]
    [InlineData("a.CbZ", ArchiveFormat.Zip, false)]
    [InlineData("a.cbr", ArchiveFormat.Zip, true)]
    [InlineData("a.cb7", ArchiveFormat.Zip, true)]
    [InlineData("a", ArchiveFormat.Zip, true)]
    public void ZipContentIsDetectedRegardlessOfExtension(string name, ArchiveFormat format, bool mismatch)
    {
        using var t = new TempDir();
        ZipFixtures.BuildPages(t.P(name), 1);
        var result = _detector.Detect(t.P(name));
        Assert.Equal(format, result.Format);
        Assert.Equal(mismatch, result.ExtensionMismatch);
        Assert.Equal(".cbz", result.ExpectedExtension);
        Assert.Null(result.Error);
    }

    [Fact]
    public void RarIsDetectedFromTheSampleFileAndReadOnly()
    {
        var result = _detector.Detect(TestData.PathOf("fake_cbr.cbr"));
        Assert.Equal(ArchiveFormat.Rar, result.Format);
        Assert.False(result.ExtensionMismatch);
        Assert.Equal(".cbr", result.ExpectedExtension);
        Assert.Contains("RAR", result.ReadOnlyReason);
    }

    [Theory]
    [InlineData(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00, 0, 0, 0 })]
    [InlineData(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00, 0, 0 })]
    [InlineData(new byte[] { 0x52, 0x45, 0x7E, 0x5E, 0, 0, 0, 0 })]
    public void RarSignaturesAreAccepted(byte[] content)
    {
        using var t = new TempDir();
        File.WriteAllBytes(t.P("x.dat"), content);
        var result = _detector.Detect(t.P("x.dat"));
        Assert.Equal(ArchiveFormat.Rar, result.Format);
        Assert.True(result.ExtensionMismatch);
    }

    [Fact]
    public void SevenZipNeedsAValidStartHeaderCrc()
    {
        using var t = new TempDir();
        var header = new byte[32];
        new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }.CopyTo(header, 0);
        header[12] = 7;
        BitConverter.TryWriteBytes(header.AsSpan(8), Crc32.Compute(header.AsSpan(12, 20)));
        File.WriteAllBytes(t.P("a.7z"), header);
        var ok = _detector.Detect(t.P("a.7z"));
        Assert.Equal(ArchiveFormat.SevenZip, ok.Format);
        Assert.Equal(".cb7", ok.ExpectedExtension);
        Assert.False(ok.ExtensionMismatch);

        header[13] ^= 1;
        File.WriteAllBytes(t.P("bad.7z"), header);
        Assert.Equal(ArchiveFormat.Unknown, _detector.Detect(t.P("bad.7z")).Format);
    }

    [Fact]
    public void TarIsDetectedByUstarMagic()
    {
        using var t = new TempDir();
        var data = new byte[512];
        "ustar"u8.CopyTo(data.AsSpan(257));
        File.WriteAllBytes(t.P("a.cbt"), data);
        var result = _detector.Detect(t.P("a.cbt"));
        Assert.Equal(ArchiveFormat.Tar, result.Format);
        Assert.False(result.ExtensionMismatch);
    }

    [Fact]
    public void DirectoriesAreFolders()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.P("Comic.cbz"));
        var result = _detector.Detect(t.P("Comic.cbz"));
        Assert.Equal(ArchiveFormat.Folder, result.Format);
        Assert.False(result.ExtensionMismatch);
        Assert.Equal("", result.ExpectedExtension);
    }

    [Fact]
    public void PrefixedZipIsDetectedAsReadOnlyZip()
    {
        using var t = new TempDir();
        var zip = ZipFixtures.BuildPages(t.P("z.cbz"), 1);
        File.WriteAllBytes(t.P("sfx.exe"), [.. Encoding.ASCII.GetBytes("MZ stub program"), .. File.ReadAllBytes(zip)]);
        var result = _detector.Detect(t.P("sfx.exe"));
        Assert.Equal(ArchiveFormat.Zip, result.Format);
        Assert.Contains("prefixed", result.ReadOnlyReason);
    }

    [Fact]
    public void ZipWithCommentIsStillFoundInTail()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("z.cbz"), 1);
        ZipFixtures.SetRawComment(path, new byte[1000]);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(t.P("p.bin"), [.. new byte[10], .. bytes]);
        Assert.Equal(ArchiveFormat.Zip, _detector.Detect(t.P("p.bin")).Format);
    }

    [Fact]
    public void UnknownContentAndEmptyFilesAreUnknownWithoutError()
    {
        using var t = new TempDir();
        File.WriteAllText(t.P("a.cbz"), "definitely not a zip");
        File.WriteAllBytes(t.P("empty.cbz"), []);
        var text = _detector.Detect(t.P("a.cbz"));
        Assert.Equal(ArchiveFormat.Unknown, text.Format);
        Assert.Null(text.Error);
        Assert.Equal(ArchiveFormat.Unknown, _detector.Detect(t.P("empty.cbz")).Format);
    }

    [Fact]
    public void MissingFileAndBadPathsReportErrorsAndNeverThrow_701_B10()
    {
        using var t = new TempDir();
        Assert.NotNull(_detector.Detect(t.P("missing.cbz")).Error);
        Assert.NotNull(_detector.Detect("").Error);
        Assert.Equal(ArchiveFormat.Unknown, _detector.Detect("bad\0path.cbz").Format);
        Assert.Equal(ArchiveFormat.Unknown, _detector.Detect(new string('x', 5000)).Format);
    }

    [Fact]
    public void LockedFileCanStillBeSniffedBecauseOfSharedReadWrite()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 1);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal(ArchiveFormat.Zip, _detector.Detect(path).Format);
    }
}

public sealed class FileHashingTests
{
    [Theory]
    [InlineData("sha256", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("SHA256", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("md5", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("sha1", "a9993e364706816aba3e25717850c26c9cd0d89d")]
    public async Task KnownDigestsOfAbc(string algorithm, string expected)
    {
        using var t = new TempDir();
        File.WriteAllText(t.P("f"), "abc");
        var hash = await FileHashing.ComputeAsync(t.P("f"), algorithm, CancellationToken.None);
        Assert.NotNull(hash);
        Assert.Equal(algorithm.ToLowerInvariant(), hash.Name);
        Assert.Equal(expected, hash.Hash);
    }

    [Fact]
    public async Task UnsupportedAlgorithmsReturnNullWithoutThrowing()
    {
        using var t = new TempDir();
        File.WriteAllText(t.P("f"), "abc");
        Assert.Null(await FileHashing.ComputeAsync(t.P("f"), "blake2b", CancellationToken.None));
        Assert.Null(await FileHashing.ComputeAsync(t.P("f"), "", CancellationToken.None));
        Assert.Null(await FileHashing.ComputeAsync(t.P("does-not-exist"), "nonsense", CancellationToken.None));
    }

    [Fact]
    public async Task ShakeDigestsHaveFixedLengths()
    {
        if (!FileHashing.SupportedAlgorithms.Contains("shake_128"))
        {
            return; // platform without SHAKE support
        }

        using var t = new TempDir();
        File.WriteAllText(t.P("f"), "abc");
        Assert.Equal(32, (await FileHashing.ComputeAsync(t.P("f"), "shake_128", CancellationToken.None))!.Hash.Length);
        Assert.Equal(64, (await FileHashing.ComputeAsync(t.P("f"), "shake_256", CancellationToken.None))!.Hash.Length);
    }

    [Fact]
    public void BclAlgorithmsAreAlwaysListed()
    {
        Assert.All(new[] { "md5", "sha1", "sha256", "sha384", "sha512" }, a => Assert.Contains(a, FileHashing.SupportedAlgorithms));
    }

    [Fact]
    public async Task HashesLargeFilesInChunksAndOpensReadOnlyWithShareRead_SRC12()
    {
        using var t = new TempDir();
        var data = new byte[3 * 1024 * 1024 + 17];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(t.P("big"), data);
        var path = t.P("big");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            // Another reader holds the file: hashing must still work (no read/write open).
            using var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = await FileHashing.ComputeAsync(path, "sha512", CancellationToken.None);
            Assert.Equal(Convert.ToHexStringLower(SHA512.HashData(data)), hash!.Hash);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task CancellationIsHonoured()
    {
        using var t = new TempDir();
        File.WriteAllText(t.P("f"), "abc");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileHashing.ComputeAsync(t.P("f"), "sha256", cts.Token));
    }
}

public sealed class FolderArchiverTests
{
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void ListsFilesRecursivelyWithForwardSlashesAndHidesTempFiles()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.P("sub/deeper"));
        File.WriteAllText(t.P("a.jpg"), "1");
        File.WriteAllText(t.P("sub/b.jpg"), "2");
        File.WriteAllText(t.P("sub/deeper/c.txt"), "");
        File.WriteAllText(t.P(".ComicInfo.xml." + Guid.NewGuid().ToString("N") + ".tmp"), "tmp");
        using var folder = new FolderArchiver(t.Path);
        Assert.Equal(["a.jpg", "sub/b.jpg", "sub/deeper/c.txt"], folder.GetEntryNames().Order(StringComparer.Ordinal));
        Assert.False(folder.IsHashable);
        Assert.True(folder.IsWritable);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("..\\secret.txt")]
    [InlineData("sub/../../secret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("\\windows\\win.ini")]
    [InlineData("C:\\windows\\win.ini")]
    [InlineData("a.txt:stream")]
    [InlineData("./a.txt")]
    [InlineData("sub//a.txt")]
    [InlineData("CON")]
    [InlineData("sub/nul.txt")]
    [InlineData("")]
    public void ReadAndWriteRejectNamesEscapingTheFolder_B27(string name)
    {
        using var t = new TempDir();
        var inner = Directory.CreateDirectory(t.P("folder")).FullName;
        File.WriteAllText(t.P("secret.txt"), "secret");
        using var folder = new FolderArchiver(inner);
        Assert.Throws<ArchiveReadException>(() => folder.ReadEntry(name));
        Assert.Throws<ArchiveReadException>(() => folder.OpenEntry(name));
        var changes = new ArchiveChangeSet();
        changes.Entries[name] = B("evil");
        Assert.Throws<ArchiveWriteException>(() => folder.WriteChanges(changes));
        Assert.Equal("secret", File.ReadAllText(t.P("secret.txt")));
        Assert.DoesNotContain(Directory.GetFiles(t.Path, "*", SearchOption.TopDirectoryOnly), f => !f.EndsWith("secret.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadsEntriesAndRejectsHugeAndMissingFiles()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.P("sub"));
        File.WriteAllBytes(t.P("sub/a.bin"), [1, 2, 3]);
        using var folder = new FolderArchiver(t.Path);
        Assert.Equal([1, 2, 3], folder.ReadEntry("sub/a.bin"));
        Assert.Equal([1, 2, 3], folder.ReadEntry("sub\\a.bin"));
        using (var s = folder.OpenEntry("sub/a.bin"))
        {
            Assert.Equal(3, s.Length);
        }

        Assert.Throws<ArchiveReadException>(() => folder.ReadEntry("nope.bin"));
    }

    [Fact]
    public void WriteIsAtomicPerFileAndCreatesSubdirectories()
    {
        using var t = new TempDir();
        using var folder = new FolderArchiver(t.Path);
        File.WriteAllText(t.P("ComicInfo.xml"), "old");
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = B("<ComicInfo/>");
        changes.Entries["meta/extra.txt"] = B("x");
        folder.WriteChanges(changes);
        Assert.Equal("<ComicInfo/>", File.ReadAllText(t.P("ComicInfo.xml")));
        Assert.Equal("x", File.ReadAllText(t.P("meta/extra.txt")));
        Assert.Empty(t.Leftovers());
        Assert.Contains("ComicInfo.xml", folder.GetEntryNames());
    }

    [Fact]
    public void DeleteRemovesCaseVariantsAndIsSilentWhenAbsent()
    {
        using var t = new TempDir();
        File.WriteAllText(t.P("comicinfo.XML"), "x");
        File.WriteAllText(t.P("a.jpg"), "x");
        using var folder = new FolderArchiver(t.Path);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = null;
        changes.Entries["never.txt"] = null;
        folder.WriteChanges(changes);
        Assert.Equal(["a.jpg"], folder.GetEntryNames());
    }

    [Fact]
    public void FailedPerFileWriteIsPropagatedNotIgnored_B28()
    {
        using var t = new TempDir();
        // A directory occupies the target name: the file write must fail loudly.
        Directory.CreateDirectory(t.P("ComicInfo.xml"));
        using var folder = new FolderArchiver(t.Path);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = B("x");
        Assert.Throws<ArchiveWriteException>(() => folder.WriteChanges(changes));
        Assert.Empty(t.Leftovers());
    }

    [Fact]
    public void VerifyFailureIsReportedAfterWriting()
    {
        using var t = new TempDir();
        using var folder = new FolderArchiver(t.Path);
        var changes = new ArchiveChangeSet { Verify = _ => false };
        changes.Entries["ComicInfo.xml"] = B("x");
        Assert.Throws<ArchiveWriteException>(() => folder.WriteChanges(changes));
    }

    [Fact]
    public void CommentIsReadAsUtf8WithLatin1FallbackAndWrittenAsUtf8WithoutBom_B26()
    {
        using var t = new TempDir();
        using var folder = new FolderArchiver(t.Path);
        Assert.Equal("", folder.GetComment());

        folder.WriteChanges(new ArchiveChangeSet { NewComment = "Café 日本" });
        var raw = File.ReadAllBytes(t.P(FolderArchiver.CommentFileName));
        Assert.Equal(B("Café 日本"), raw);
        Assert.Equal("Café 日本", folder.GetComment());

        File.WriteAllBytes(t.P(FolderArchiver.CommentFileName), [0xEF, 0xBB, 0xBF, .. B("bom")]);
        Assert.Equal("bom", folder.GetComment());

        File.WriteAllBytes(t.P(FolderArchiver.CommentFileName), [0x43, 0x61, 0x66, 0xE9]);
        Assert.Equal("Café", folder.GetComment());

        folder.WriteChanges(new ArchiveChangeSet { NewComment = "" });
        Assert.False(File.Exists(t.P(FolderArchiver.CommentFileName)));
        Assert.Equal("", folder.GetComment());
    }

    [Fact]
    public void ReadAllEntriesYieldsEveryFile()
    {
        using var t = new TempDir();
        File.WriteAllBytes(t.P("a.bin"), [1]);
        File.WriteAllBytes(t.P("b.bin"), [2, 3]);
        using var folder = new FolderArchiver(t.Path);
        var sizes = folder.ReadAllEntries().Select(e => e.Name + ":" + e.Content.Length).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["a.bin:1", "b.bin:2"], sizes);
    }

    [Fact]
    public void LinkedFilesPointingOutsideTheFolderAreRejected()
    {
        using var t = new TempDir();
        var inner = Directory.CreateDirectory(t.P("folder")).FullName;
        File.WriteAllText(t.P("outside.txt"), "secret");
        if (!TempRoot.TryCreateFileLink(Path.Combine(inner, "link.txt"), t.P("outside.txt")))
        {
            return; // symlinks not permitted on this machine
        }

        using var folder = new FolderArchiver(inner);
        Assert.Throws<ArchiveReadException>(() => folder.ReadEntry("link.txt"));
    }
}

public sealed class ImageHeaderReaderTests
{
    [Fact]
    public void ReadsPngSize()
    {
        Assert.True(ImageHeaderReader.TryGetSize(ZipFixtures.Png(640, 480), out var w, out var h));
        Assert.Equal((640, 480), (w, h));
    }

    [Fact]
    public void ReadsGifAndBmpSizes()
    {
        byte[] gif = [.. "GIF89a"u8, 0x2C, 0x01, 0x90, 0x01, 0, 0, 0, 0];
        Assert.True(ImageHeaderReader.TryGetSize(gif, out var w, out var h));
        Assert.Equal((300, 400), (w, h));

        var bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(14), 40u);
        BitConverter.TryWriteBytes(bmp.AsSpan(18), 50);
        BitConverter.TryWriteBytes(bmp.AsSpan(22), -60);
        Assert.True(ImageHeaderReader.TryGetSize(bmp, out w, out h));
        Assert.Equal((50, 60), (w, h));
    }

    [Fact]
    public void ReadsJpegSizeBehindExifBlock()
    {
        var jpeg = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8, 0xFF, 0xC0, 0x00, 0x11, 8, 0x03, 0x20, 0x02, 0x58, 3 };
        jpeg.AddRange(new byte[20]);
        Assert.True(ImageHeaderReader.TryGetSize(jpeg.ToArray(), out var w, out var h));
        Assert.Equal((600, 800), (w, h));
    }

    [Fact]
    public void ReadsWebPLosslessAndExtendedSizes()
    {
        var lossless = new byte[40];
        "RIFF"u8.CopyTo(lossless);
        "WEBPVP8L"u8.CopyTo(lossless.AsSpan(8));
        lossless[20] = 0x2F;
        var bits = (uint)(199 | (299 << 14));
        BitConverter.TryWriteBytes(lossless.AsSpan(21), bits);
        Assert.True(ImageHeaderReader.TryGetSize(lossless, out var w, out var h));
        Assert.Equal((200, 300), (w, h));

        var extended = new byte[40];
        "RIFF"u8.CopyTo(extended);
        "WEBPVP8X"u8.CopyTo(extended.AsSpan(8));
        extended[24] = 0x63; // 99 -> width 100
        extended[27] = 0xC7; // 199 -> height 200
        Assert.True(ImageHeaderReader.TryGetSize(extended, out w, out h));
        Assert.Equal((100, 200), (w, h));
    }

    [Fact]
    public void GarbageAndTruncatedDataGiveFalseNeverThrow()
    {
        Assert.False(ImageHeaderReader.TryGetSize([], out _, out _));
        Assert.False(ImageHeaderReader.TryGetSize([0xFF, 0xD8, 0xFF], out _, out _));
        Assert.False(ImageHeaderReader.TryGetSize([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], out _, out _));
        Assert.False(ImageHeaderReader.TryGetSize(new byte[100], out _, out _));
        Assert.False(ImageHeaderReader.TryGetSize([(byte)'I', (byte)'I', 42, 0, 0xFF, 0xFF, 0xFF, 0x7F], out _, out _));
    }
}
