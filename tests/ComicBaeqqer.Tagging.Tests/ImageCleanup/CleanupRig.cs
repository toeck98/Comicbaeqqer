using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Tagging.Tests.ChangeLogging;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Tags;
using SkiaSharp;

namespace ComicBaeqqer.Tagging.Tests.ImageCleanup;

/// <summary>Real ZIP stack, temp database and the cleanup services with generated images.</summary>
internal sealed class CleanupRig : IDisposable
{
    public CleanupRig(bool readOnlyRoot = false)
    {
        Rig = new HistoryRig(readOnlyRoot);
        var ops = new SafeFileOperations(Rig.Harness.Policy);
        Factory = new ComicArchiveFactory(
            new ArchiveDetector(),
            [new ZipArchiverFactory(ops), new FolderArchiverFactory()],
            new MetadataFormatRegistry([new ComicInfoFormat()]),
            Rig.Harness.Policy,
            new PathLockProvider(),
            ops,
            Rig.Harness.Events);
        Hasher = new ImageHasher();
        Fingerprints = new PageFingerprintStore(Rig.Database, Rig.Harness.Policy, Rig.Harness.Events);
        Lists = new ImageListStore(Rig.Database, TimeProvider.System);
        PageOps = new PageOperationService(Factory, Rig.Log, Rig.Settings);
        Service = new ImageCleanupService(Factory, Hasher, Fingerprints, Lists, PageOps, Rig.Harness.Converter, Rig.Harness.Policy);
    }

    public HistoryRig Rig { get; }

    public ComicArchiveFactory Factory { get; }

    public ImageHasher Hasher { get; }

    public PageFingerprintStore Fingerprints { get; }

    public ImageListStore Lists { get; }

    public PageOperationService PageOps { get; }

    public ImageCleanupService Service { get; }

    /// <summary>A structured image: background and rectangles derived from the seed; <paramref name="w"/> x <paramref name="h"/> only scales it.</summary>
    public static byte[] Image(int seed, int w = 200, int h = 300)
    {
        var random = new Random(seed * 7919 + 13);
        using var bitmap = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            for (var i = 0; i < 9; i++)
            {
                using var paint = new SKPaint { Color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)), IsAntialias = false };
                var x = (float)random.NextDouble() * 0.7f;
                var y = (float)random.NextDouble() * 0.7f;
                var rw = 0.1f + ((float)random.NextDouble() * 0.3f);
                var rh = 0.1f + ((float)random.NextDouble() * 0.3f);
                canvas.DrawRect(x * w, y * h, rw * w, rh * h, paint);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    /// <summary>Builds a CBZ whose pages are the given images (names 001.png ...) plus optional extra text entries.</summary>
    public string Zip(string name, IReadOnlyList<byte[]> pages, string? comicInfo = null, IReadOnlyList<string>? pageNames = null)
    {
        var path = Rig.P(name);
        using (var stream = new FileStream(path, FileMode.Create))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (var i = 0; i < pages.Count; i++)
            {
                var entry = zip.CreateEntry(pageNames is null ? $"{i + 1:000}.png" : pageNames[i]);
                using var s = entry.Open();
                s.Write(pages[i]);
            }

            if (comicInfo is not null)
            {
                var entry = zip.CreateEntry("ComicInfo.xml");
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes(comicInfo));
            }
        }

        return path;
    }

    /// <summary>ComicInfo with a Pages list (type per page, empty string = no type).</summary>
    public static string Info(params string[] types)
    {
        var sb = new StringBuilder("<ComicInfo><Series>Saga</Series><Number>1</Number><PageCount>" + types.Length + "</PageCount><Pages>");
        for (var i = 0; i < types.Length; i++)
        {
            sb.Append("<Page Image=\"").Append(i).Append('"');
            if (types[i].Length > 0)
            {
                sb.Append(" Type=\"").Append(types[i]).Append('"');
            }

            sb.Append("/>");
        }

        return sb.Append("</Pages></ComicInfo>").ToString();
    }

    public ImageHashSet Hashes(byte[] image)
    {
        var h = Hasher.ComputeHashes(image)!;
        return new ImageHashSet(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(image)), h.AHash, h.DHash, h.PHash);
    }

    public Task<ImageListEntry> Black(byte[] image, int threshold = ImageMatcher.DefaultThreshold) =>
        Lists.AddAsync(ImageListKind.Blacklist, new NewImageListEntry(Hashes(image), threshold), CancellationToken.None);

    public Task<ImageListEntry> White(byte[] image, int threshold = ImageMatcher.DefaultThreshold) =>
        Lists.AddAsync(ImageListKind.Whitelist, new NewImageListEntry(Hashes(image), threshold), CancellationToken.None);

    public static List<string> Names(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        return [.. z.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".png", StringComparison.Ordinal)).Order()];
    }

    public void Dispose()
    {
        Fingerprints.Dispose();
        Rig.Dispose();
    }
}
