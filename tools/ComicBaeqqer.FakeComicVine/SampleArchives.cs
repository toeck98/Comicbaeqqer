using System.IO.Compression;
using System.Text;

namespace ComicBaeqqer.FakeComicVine;

/// <summary>Writes the sample CBZ archives of <see cref="FakeCatalog.Samples"/> (first page = cover with the sample's seed).</summary>
public static class SampleArchives
{
    /// <summary>Generates all samples into <paramref name="directory"/> (created if missing; existing files are overwritten). Returns the written paths.</summary>
    public static IReadOnlyList<string> Generate(string directory)
    {
        Directory.CreateDirectory(directory);
        var written = new List<string>();
        foreach (var sample in FakeCatalog.Samples)
        {
            var path = Path.Combine(directory, sample.FileName);
            Write(path, sample);
            written.Add(path);
        }

        File.WriteAllText(Path.Combine(directory, "SAMPLES.txt"), string.Join('\n', FakeCatalog.Samples.Select(s => $"{s.FileName}: {s.Scenario}")) + "\n", new UTF8Encoding(false));
        return written;
    }

    private static void Write(string path, SampleArchive sample)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        for (var page = 0; page < sample.PageCount; page++)
        {
            // Page 0 is the cover; further pages use other patterns that appear nowhere in the catalog.
            var seed = page == 0 ? sample.CoverSeed : 1000 + sample.CoverSeed * 10 + page;
            var entry = zip.CreateEntry($"page-{page + 1:000}.png", CompressionLevel.Optimal);
            entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = entry.Open();
            stream.Write(PatternImage.Render(seed));
        }
    }
}
