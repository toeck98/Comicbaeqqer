using System.Diagnostics;
using System.IO.Compression;
using ComicBaeqqer.Core.Archives.SevenZip;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>R3 review: hostile archives against the real 7-Zip.</summary>
public sealed class SevenZipReviewTests
{
    private static void PatchSizes(string zipPath, uint fakeSize)
    {
        var bytes = File.ReadAllBytes(zipPath);
        for (var i = 0; i + 30 < bytes.Length; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4b && bytes[i + 2] == 0x03 && bytes[i + 3] == 0x04)
            {
                BitConverter.GetBytes(fakeSize).CopyTo(bytes, i + 22);
            }
            else if (bytes[i] == 0x50 && bytes[i + 1] == 0x4b && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02)
            {
                BitConverter.GetBytes(fakeSize).CopyTo(bytes, i + 24);
            }
        }

        File.WriteAllBytes(zipPath, bytes);
    }

    [Fact]
    public async Task ZipBombWithLyingHeaderIsStoppedWhileExtracting()
    {
        using var h = new SevenZipHarness(configure: o => o.MaxExtractSizeMB = 2);
        var zip = h.P("bomb.zip");
        using (var stream = File.Create(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using var writer = archive.CreateEntry("page.png", CompressionLevel.SmallestSize).Open();
            var chunk = new byte[1 << 20];
            for (var i = 0; i < 600; i++)
            {
                writer.Write(chunk);
            }
        }

        PatchSizes(zip, 1000);
        var target = h.P("out");
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ExtractAllAsync(zip, target, CancellationToken.None));
        // 7-Zip itself stops at the declared size (data error); the runner watchdog is the second line of defense.
        Assert.True(ex.Kind is SevenZipErrorKind.SuspiciousArchive or SevenZipErrorKind.DataError, ex.Kind.ToString());
        var written = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        Assert.True(written < 64L * 1024 * 1024, $"{written} bytes were written before the stop ({sw.ElapsedMilliseconds} ms)");
    }

    [Fact]
    public async Task HonestOversizedArchiveIsRefusedBeforeExtraction()
    {
        using var h = new SevenZipHarness(configure: o => o.MaxExtractSizeMB = 1);
        var zip = h.P("big.zip");
        using (var stream = File.Create(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using var writer = archive.CreateEntry("page.png").Open();
            writer.Write(new byte[3 << 20]);
        }

        var ex = await Assert.ThrowsAsync<SevenZipException>(() => h.Runner.ExtractAllAsync(zip, h.P("out"), CancellationToken.None));
        Assert.Equal(SevenZipErrorKind.SuspiciousArchive, ex.Kind);
        Assert.False(Directory.Exists(h.P("out")) && Directory.EnumerateFileSystemEntries(h.P("out")).Any());
    }

    [Fact]
    public async Task ExtractionCancelledMidwayThrowsOperationCancelled()
    {
        using var h = new SevenZipHarness();
        var zip = h.P("c.zip");
        using (var stream = File.Create(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using var writer = archive.CreateEntry("page.png", CompressionLevel.SmallestSize).Open();
            var chunk = new byte[1 << 20];
            for (var i = 0; i < 1500; i++)
            {
                writer.Write(chunk);
            }
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Runner.ExtractAllAsync(zip, h.P("out"), cts.Token));
    }
}
