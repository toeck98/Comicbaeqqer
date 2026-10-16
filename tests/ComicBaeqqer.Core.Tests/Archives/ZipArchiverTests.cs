#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Tests.FileSystem;

namespace ComicBaeqqer.Core.Tests.Archives;

public sealed class ZipArchiverTests
{
    private static byte[] Xml(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void ListsNonDirectoryEntriesInContainerOrderKeepingDuplicatesAndEmptyFiles()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("b.jpg", [1]), ("dir/", []), ("dir/a.jpg", [2]), ("empty.txt", []), ("b.jpg", [3])]);
        using var zip = new ZipArchiver(path);
        Assert.Equal(["b.jpg", "dir/a.jpg", "empty.txt", "b.jpg"], zip.GetEntryNames());
    }

    [Fact]
    public void ReadsStoredAndDeflatedEntriesAndLastDuplicateWins()
    {
        using var t = new TempDir();
        var big = Enumerable.Range(0, 50000).Select(i => (byte)(i % 7)).ToArray();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("big.bin", big), ("dup.txt", [1]), ("dup.txt", [2])]);
        using var zip = new ZipArchiver(path);
        Assert.Equal(big, zip.ReadEntry("big.bin"));
        Assert.Equal([2], zip.ReadEntry("dup.txt"));
        var stored = ZipFixtures.Build(t.P("s.cbz"), [("x.bin", big)], CompressionLevel.NoCompression);
        using var zip2 = new ZipArchiver(stored);
        Assert.Equal(big, zip2.ReadEntry("x.bin"));
        using var stream = zip2.OpenEntry("x.bin");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        Assert.Equal(big, ms.ToArray());
    }

    [Fact]
    public async Task ReadingWhileAnotherSessionReplacesTheArchiveNeverReportsADamagedEntry()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("pad.bin", new byte[3000]), ("ComicInfo.xml", Xml("<ComicInfo>one</ComicInfo>"))]);
        var other = ZipFixtures.Build(t.P("b.cbz"), [("ComicInfo.xml", Xml("<ComicInfo>two</ComicInfo>")), ("pad.bin", new byte[10]), ("more.bin", new byte[500])]);
        var spare = t.P("spare.cbz");
        var expected = new[] { Xml("<ComicInfo>one</ComicInfo>"), Xml("<ComicInfo>two</ComicInfo>") };

        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            // File.Replace swaps the content under the name, like an atomic tag write of another session; the sources alternate.
            var sources = new[] { other, path + ".src" };
            File.Copy(path, sources[1], overwrite: true);
            for (var i = 0; !stop.IsCancellationRequested; i++)
            {
                File.Copy(sources[i % 2], spare, overwrite: true);
                File.Replace(spare, path, null);
                Thread.Sleep(3); // a replacement is an occasional event, not a spin loop
            }
        });

        try
        {
            using var zip = new ZipArchiver(path);
            for (var i = 0; i < 400; i++)
            {
                byte[] data;
                try
                {
                    data = zip.ReadEntry("ComicInfo.xml");
                }
                catch (ArchiveReadException ex) when (ex.InnerException is IOException)
                {
                    // File.Replace leaves a window in which the name does not resolve; callers outside the archiver wait it out.
                    Thread.Sleep(20);
                    continue;
                }

                Assert.Contains(expected, e => e.AsSpan().SequenceEqual(data));
            }
        }
        finally
        {
            stop.Cancel();
            await writer;
        }
    }

    [Fact]
    public void MissingEntryThrowsReadExceptionNamingArchiveAndEntry()
    {
        using var t = new TempDir();
        using var zip = new ZipArchiver(ZipFixtures.BuildPages(t.P("a.cbz"), 1));
        var ex = Assert.Throws<ArchiveReadException>(() => zip.ReadEntry("nope.jpg"));
        Assert.Equal("nope.jpg", ex.EntryName);
        Assert.Contains("a.cbz", ex.Message);
    }

    [Fact]
    public void DecodesUtf8Cp437AndBackslashNames()
    {
        using var t = new TempDir();
        var utf8 = ZipFixtures.Build(t.P("u.cbz"), [("Übersicht/日本.jpg", [1]), ("a\\b.jpg", [2])]);
        using (var zip = new ZipArchiver(utf8))
        {
            Assert.Equal(["Übersicht/日本.jpg", "a/b.jpg"], zip.GetEntryNames());
            Assert.Equal([2], zip.ReadEntry("a/b.jpg"));
            Assert.Equal([2], zip.ReadEntry("a\\b.jpg"));
        }

        var cp437 = CodePagesEncodingProvider.Instance.GetEncoding(437)!;
        var legacy = ZipFixtures.Build(t.P("l.cbz"), [("Ünï.jpg", [1])], nameEncoding: cp437);
        using var zip2 = new ZipArchiver(legacy);
        Assert.Equal(["Ünï.jpg"], zip2.GetEntryNames());
    }

    [Fact]
    public void CorruptArchiveThrowsInsteadOfLookingEmpty()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 3);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..(bytes.Length - 30)]);
        using var zip = new ZipArchiver(path);
        Assert.Throws<ArchiveReadException>(() => zip.GetEntryNames());
        Assert.False(zip.IsWritable);
        Assert.NotNull(zip.ReadOnlyReason);
    }

    [Fact]
    public void CorruptedEntryDataIsDetectedByCrc()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("a.bin", Enumerable.Repeat((byte)5, 4000).ToArray())], CompressionLevel.NoCompression);
        var bytes = File.ReadAllBytes(path);
        bytes[100] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        using var zip = new ZipArchiver(path);
        var ex = Assert.Throws<ArchiveReadException>(() => zip.ReadEntry("a.bin"));
        Assert.Contains("CRC", ex.Message);
    }

    /// <summary>Forward-only stream: makes System.IO.Compression write data descriptors (flag bit 3, zero sizes in the local header).</summary>
    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    [Fact]
    public void RewriteOfAStreamedZipWithDataDescriptorsKeepsAllPagesReadable_Review()
    {
        using var t = new TempDir();
        var path = t.P("streamed.cbz");
        var pages = Enumerable.Range(0, 5).ToDictionary(i => $"{i:00}.jpg", i => Enumerable.Range(0, 20000 + i).Select(x => (byte)((x * 31 + i) % 251)).ToArray());
        using (var file = File.Create(path))
        using (var zip = new ZipArchive(new ForwardOnlyStream(file), ZipArchiveMode.Create))
        {
            foreach (var (name, data) in pages)
            {
                using var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                s.Write(data);
            }
        }

        Assert.True(ZipFixtures.Directory(path).Entries.All(e => (e.Flags & 0x0008) != 0), "fixture must use data descriptors");
        using (var archiver = new ZipArchiver(path))
        {
            var changes = new ArchiveChangeSet();
            changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
            archiver.WriteChanges(changes);
        }

        using var bcl = ZipFile.OpenRead(path);
        Assert.Equal(6, bcl.Entries.Count);
        foreach (var (name, data) in pages)
        {
            using var s = bcl.GetEntry(name)!.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            Assert.Equal(data, ms.ToArray());
        }
    }

    [Fact]
    public void WriteAddsEntryAndKeepsEveryOtherEntryByteIdentical()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 4);
        var before = ZipFixtures.Directory(path);
        var rawBefore = before.Entries.ToDictionary(e => e.Name, e => ZipFixtures.RawData(path, e.Name));
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        zip.WriteChanges(changes);

        var after = ZipFixtures.Directory(path);
        Assert.Equal(5, after.Entries.Count);
        foreach (var e in before.Entries)
        {
            var kept = after.Entries.Single(x => x.Name == e.Name);
            Assert.Equal(e.Crc, kept.Crc);
            Assert.Equal(e.DosTime, kept.DosTime);
            Assert.Equal(e.DosDate, kept.DosDate);
            Assert.Equal(e.ExternalAttributes, kept.ExternalAttributes);
            Assert.Equal(e.Method, kept.Method);
            Assert.Equal(rawBefore[e.Name], ZipFixtures.RawData(path, e.Name));
        }

        using var reopened = new ZipArchiver(path);
        Assert.Equal(Xml("<ComicInfo/>"), reopened.ReadEntry("ComicInfo.xml"));
        Assert.Empty(t.Leftovers());
        using var bcl = ZipFile.OpenRead(path);
        Assert.Equal(5, bcl.Entries.Count);
    }

    [Fact]
    public void WriteRemovesAllCaseVariantsAndDuplicates_B07_B29_SRC08()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("001.jpg", [1]), ("comicinfo.xml", Xml("a")), ("ComicInfo.xml", Xml("b")), ("sub/ComicInfo.xml", Xml("keep")), ("COMICINFO.XML", Xml("c"))]);
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("new");
        zip.WriteChanges(changes);
        using var reopened = new ZipArchiver(path);
        Assert.Equal(["001.jpg", "sub/ComicInfo.xml", "ComicInfo.xml"], reopened.GetEntryNames());
        Assert.Equal(Xml("new"), reopened.ReadEntry("ComicInfo.xml"));
    }

    [Fact]
    public void NullValueDeletesEntryEvenIfAbsent()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("001.jpg", [1]), ("ComicInfo.xml", Xml("<x"))]);
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet();
        changes.Entries["comicinfo.xml"] = null;
        changes.Entries["missing.txt"] = null;
        zip.WriteChanges(changes);
        Assert.Equal(["001.jpg"], zip.GetEntryNames());
    }

    [Fact]
    public void OriginalCommentBytesArePreservedExactlyUnlessChanged_SRC09()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 2);
        byte[] latin = [0x43, 0x61, 0x66, 0xE9]; // "Café" in Latin1 - invalid UTF-8
        ZipFixtures.SetRawComment(path, latin);
        using var zip = new ZipArchiver(path);
        Assert.Equal(4, zip.GetComment().Length);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        zip.WriteChanges(changes);
        Assert.Equal(latin, ZipFixtures.Directory(path).CommentRaw);

        var change2 = new ArchiveChangeSet { NewComment = "Grüße 日本" };
        zip.WriteChanges(change2);
        Assert.Equal("Grüße 日本", new ZipArchiver(path).GetComment());
        Assert.Equal(Encoding.UTF8.GetBytes("Grüße 日本"), ZipFixtures.Directory(path).CommentRaw);

        zip.WriteChanges(new ArchiveChangeSet { NewComment = "" });
        Assert.Equal("", zip.GetComment());
    }

    [Fact]
    public void CommentDecodingIsTolerant()
    {
        Assert.Equal("", ZipDirectory.DecodeComment([]));
        Assert.Equal("Grüße", ZipDirectory.DecodeComment(Encoding.UTF8.GetBytes("Grüße")));
        var legacy = ZipDirectory.DecodeComment([0x43, 0x61, 0x66, 0xE9, 0xFF, 0xFE]);
        Assert.StartsWith("Caf", legacy);
        Assert.DoesNotContain('�', legacy);
    }

    [Fact]
    public void OverlongCommentIsTruncatedOnACharacterBoundary()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 1);
        using var zip = new ZipArchiver(path);
        zip.WriteChanges(new ArchiveChangeSet { NewComment = new string('日', 30000) });
        var raw = ZipFixtures.Directory(path).CommentRaw;
        Assert.True(raw.Length <= 65535);
        Assert.Equal(0, raw.Length % 3);
        Assert.DoesNotContain('�', zip.GetComment());
    }

    [Fact]
    public void FailedVerificationKeepsOriginalUntouchedAndRemovesTempFile_KIREQ02()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 3);
        var original = File.ReadAllBytes(path);
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet { Verify = _ => false };
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        var ex = Assert.Throws<ArchiveWriteException>(() => zip.WriteChanges(changes));
        Assert.Contains("a.cbz", ex.Message);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(t.Leftovers());
    }

    [Fact]
    public void ThrowingVerificationAlsoAbortsCleanly()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 3);
        var original = File.ReadAllBytes(path);
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet { Verify = _ => throw new InvalidOperationException("boom") };
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        Assert.Throws<ArchiveWriteException>(() => zip.WriteChanges(changes));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(t.Leftovers());
    }

    [Fact]
    public void VerifyCallbackSeesNewContent()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 1);
        using var zip = new ZipArchiver(path);
        byte[]? seen = null;
        var changes = new ArchiveChangeSet { Verify = a => { seen = a.ReadEntry("ComicInfo.xml"); return true; } };
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo>x</ComicInfo>");
        zip.WriteChanges(changes);
        Assert.Equal(Xml("<ComicInfo>x</ComicInfo>"), seen);
    }

    [Fact]
    public void CancellationLeavesOriginalAndNoTempFile()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 3);
        var original = File.ReadAllBytes(path);
        using var zip = new ZipArchiver(path);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        Assert.ThrowsAny<OperationCanceledException>(() => zip.WriteChanges(changes, cts.Token));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(t.Leftovers());
    }

    [Fact]
    public void PreserveLastWriteTimeRestoresOriginalTimestamp()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 1);
        var stamp = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet { PreserveLastWriteTime = true };
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        zip.WriteChanges(changes);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void EmptyChangeSetDoesNothing()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 1);
        var original = File.ReadAllBytes(path);
        using var zip = new ZipArchiver(path);
        zip.WriteChanges(new ArchiveChangeSet());
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void PrefixedZipIsReadableButReadOnly()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 2);
        var prefixed = t.P("sfx.cbz");
        File.WriteAllBytes(prefixed, [.. new byte[300], .. File.ReadAllBytes(path)]);
        using var zip = new ZipArchiver(prefixed);
        Assert.Equal(["001.png", "002.png"], zip.GetEntryNames());
        Assert.Equal(ZipFixtures.Png(101, 151, 200), zip.ReadEntry("001.png"));
        Assert.False(zip.IsWritable);
        Assert.Contains("prefixed", zip.ReadOnlyReason);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("x");
        Assert.Throws<ArchiveWriteException>(() => zip.WriteChanges(changes));
    }

    [Fact]
    public void EncryptedEntriesMakeTheArchiveReadOnlyAndUnreadable()
    {
        using var t = new TempDir();
        var path = ZipFixtures.BuildPages(t.P("a.cbz"), 1);
        var bytes = File.ReadAllBytes(path);

        // Set the "encrypted" general purpose bit in the central directory record.
        var cd = BitConverter.ToInt32(bytes, bytes.Length - 22 + 16);
        bytes[cd + 8] |= 1;
        File.WriteAllBytes(path, bytes);
        using var zip = new ZipArchiver(path);
        Assert.False(zip.IsWritable);
        Assert.Contains("encrypted", zip.ReadOnlyReason);
        Assert.True(zip.HasEncryptedEntries);
        var ex = Assert.Throws<ArchiveReadException>(() => zip.ReadEntry("001.png"));
        Assert.Contains("encrypted", ex.Message);
    }

    [Fact]
    public void RewriteHandlesMoreThan65535EntriesWithZip64EndRecords()
    {
        using var t = new TempDir();
        var path = t.P("many.cbz");
        using (var stream = new FileStream(path, FileMode.Create))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 70000; i++)
            {
                zip.CreateEntry($"f/{i:000000}.txt", CompressionLevel.NoCompression);
            }
        }

        using var archiver = new ZipArchiver(path);
        Assert.Equal(70000, archiver.GetEntryNames().Count);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        archiver.WriteChanges(changes);
        using var reopened = new ZipArchiver(path);
        Assert.Equal(70001, reopened.GetEntryNames().Count);
        Assert.Equal(Xml("<ComicInfo/>"), reopened.ReadEntry("ComicInfo.xml"));
        using var bcl = ZipFile.OpenRead(path);
        Assert.Equal(70001, bcl.Entries.Count);
    }

    [Fact]
    public void RewritePreservesUtf8FlagNamesAndDirectoryEntries()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("Kapitel/", []), ("Kapitel/Seite 日本.png", ZipFixtures.Png(10, 20))]);
        using var zip = new ZipArchiver(path);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        zip.WriteChanges(changes);
        using var bcl = ZipFile.OpenRead(path);
        Assert.Equal(["Kapitel/", "Kapitel/Seite 日本.png", "ComicInfo.xml"], bcl.Entries.Select(e => e.FullName));
    }

    [Fact]
    public void WorksThroughSafeFileOperationsAndStillVerifies()
    {
        using var root = new TempRoot();
        var path = ZipFixtures.BuildPages(root.P("a.cbz"), 2);
        var original = File.ReadAllBytes(path);
        var ops = new SafeFileOperations(root.Policy);
        using var zip = new ZipArchiver(path, ops);
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo/>");
        zip.WriteChanges(changes);
        Assert.Equal(3, zip.GetEntryNames().Count);

        var failing = new ArchiveChangeSet { Verify = _ => false };
        failing.Entries["ComicInfo.xml"] = Xml("other");
        var snapshot = File.ReadAllBytes(path);
        Assert.Throws<ArchiveWriteException>(() => zip.WriteChanges(failing));
        Assert.Equal(snapshot, File.ReadAllBytes(path));
        Assert.NotEqual(original, snapshot);
        Assert.Empty(Directory.GetFiles(root.Root, ".*.tmp"));
    }

    [Fact]
    public void WriteOutsideThePolicyIsRejectedAndLeavesNoTempFile()
    {
        using var root = new TempRoot();
        var path = ZipFixtures.BuildPages(Path.Combine(root.Outside, "a.cbz"), 1);
        var original = File.ReadAllBytes(path);
        using var zip = new ZipArchiver(path, new SafeFileOperations(root.Policy));
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("x");
        Assert.Throws<ArchiveWriteException>(() => zip.WriteChanges(changes));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void ReadAllEntriesStreamsEveryEntryInOrder()
    {
        using var t = new TempDir();
        var path = ZipFixtures.Build(t.P("a.cbz"), [("a.bin", [1, 2]), ("b.bin", [3])]);
        using var zip = new ZipArchiver(path);
        var seen = new List<string>();
        foreach (var (name, content) in zip.ReadAllEntries())
        {
            using var ms = new MemoryStream();
            content.CopyTo(ms);
            seen.Add(name + ":" + ms.Length);
        }

        Assert.Equal(["a.bin:2", "b.bin:1"], seen);
    }

    [Fact]
    public void ReadsTheSampleCbzAndRewritesItWithoutTouchingPages()
    {
        using var t = new TempDir();
        var sample = Directory.GetFiles(Path.GetDirectoryName(TestData.PathOf("fake_cbr.cbr"))!, "Cory*.cbz").Single();
        var copy = t.P("sample.cbz");
        File.Copy(sample, copy);
        var before = ZipFixtures.Directory(copy);
        var raw = before.Entries.ToDictionary(e => e.Name, e => ZipFixtures.RawData(copy, e.Name));
        using var zip = new ZipArchiver(copy);
        Assert.True(zip.IsWritable);
        Assert.NotEmpty(PageList.FromEntries(zip.GetEntryNames()));
        var changes = new ArchiveChangeSet();
        changes.Entries["ComicInfo.xml"] = Xml("<ComicInfo><Series>X</Series></ComicInfo>");
        zip.WriteChanges(changes);
        var after = ZipFixtures.Directory(copy);
        foreach (var e in before.Entries.Where(e => !e.Name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Equal(raw[e.Name], ZipFixtures.RawData(copy, e.Name));
        }

        Assert.Contains(after.Entries, e => e.Name == "ComicInfo.xml");
        using var bcl = ZipFile.OpenRead(copy);
        foreach (var entry in bcl.Entries)
        {
            using var s = entry.Open();
            s.CopyTo(Stream.Null);
        }
    }
}
