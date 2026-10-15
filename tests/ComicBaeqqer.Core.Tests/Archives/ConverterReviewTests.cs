using System.IO.Compression;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Results;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>R3 review: the original must survive every failed conversion; no stray temp files.</summary>
public sealed class ConverterReviewTests
{
    private static string[] Hidden(string directory) =>
        [.. Directory.GetFileSystemEntries(directory).Where(e => Path.GetFileName(e).StartsWith('.'))];

    /// <summary>A stored (uncompressed) ZIP whose second page has a flipped data byte (CRC mismatch).</summary>
    private static string DamagedZip(string path)
    {
        var pages = Enumerable.Range(1, 3).Select(i => ($"{i:000}.png", ZipFixtures.Png(100 + i, 150 + i, 600 * i))).ToList();
        ZipFixtures.Build(path, pages, CompressionLevel.NoCompression);
        var bytes = File.ReadAllBytes(path);
        var marker = pages[1].Item2.AsSpan(pages[1].Item2.Length - 64, 32);
        var at = bytes.AsSpan().IndexOf(marker);
        Assert.True(at > 0);
        bytes[at + 5] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static (Harness H, ArchiveConverter C, SevenZipRunner R) Create()
    {
        var runner = new SevenZipRunner(Microsoft.Extensions.Options.Options.Create(new SevenZipOptions { Path = SevenZipTool.Path ?? "", TimeoutSeconds = 60 }), NullLogger<SevenZipRunner>.Instance);
        var h = new Harness();
        return (h, new ArchiveConverter(h.Factory, runner, h.Ops, h.Locks, h.Events), runner);
    }

    [Fact]
    public async Task DamagedSourceFailsAndTheOriginalSurvivesUntouched()
    {
        var (h, converter, _) = Create();
        using var _h = h;
        var zip = DamagedZip(h.Root.P("bad.cbr")); // wrong extension on purpose: forces the real conversion path? no: zip->cbz is the same format
        var before = File.ReadAllBytes(zip);
        var result = await converter.ConvertAsync(zip, new ArchiveConversionOptions { DeleteOriginal = true, FixExtensionOnly = false }, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Equal(before, File.ReadAllBytes(zip));
        Assert.Empty(Hidden(h.Root.Root));
    }

    [Theory]
    [InlineData(ConversionTargetFormat.Cbz)]
    [InlineData(ConversionTargetFormat.Cb7)]
    public async Task DamagedZipToTargetFormatNeverDeletesTheOriginal(ConversionTargetFormat format)
    {
        if (format == ConversionTargetFormat.Cb7)
        {
            SevenZipTool.Require();
        }

        var runner = new SevenZipRunner(Microsoft.Extensions.Options.Options.Create(new SevenZipOptions { Path = SevenZipTool.Path ?? "", TimeoutSeconds = 60 }), NullLogger<SevenZipRunner>.Instance);
        using var h = new Harness();
        var converter = new ArchiveConverter(h.Factory, runner, h.Ops, h.Locks, h.Events);
        var zip = DamagedZip(h.Root.P("bad.cbz"));
        var before = File.ReadAllBytes(zip);
        var target = format == ConversionTargetFormat.Cb7 ? "bad.cb7" : "bad.cbz";
        var result = await converter.ConvertAsync(zip, new ArchiveConversionOptions { TargetFormat = format, DeleteOriginal = true }, CancellationToken.None);
        Assert.True(File.Exists(zip), result.Status + ": " + result.Message);
        Assert.Equal(before, File.ReadAllBytes(zip));
        if (result.Status == OperationStatus.Success)
        {
            // Converting ZIP -> CBZ is a no-op skip; a Success here would mean damaged data was blessed as verified.
            Assert.Fail("A damaged archive must not convert successfully: " + result.Message);
        }

        if (format == ConversionTargetFormat.Cb7)
        {
            Assert.False(File.Exists(h.Root.P(target)));
        }

        Assert.Empty(Hidden(h.Root.Root));
    }

    [Fact]
    public async Task DamagedRarLikeInputWithRandomBytesFailsWithoutTouchingTheFile()
    {
        var (h, converter, _) = Create();
        using var _h = h;
        var junk = h.Root.P("junk.cbr");
        File.WriteAllBytes(junk, Enumerable.Range(0, 5000).Select(i => (byte)(i * 31)).ToArray());
        var result = await converter.ConvertAsync(junk, new ArchiveConversionOptions { DeleteOriginal = true }, CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.True(File.Exists(junk));
        Assert.Empty(Hidden(h.Root.Root));
        Assert.False(File.Exists(h.Root.P("junk.cbz")));
    }
}
