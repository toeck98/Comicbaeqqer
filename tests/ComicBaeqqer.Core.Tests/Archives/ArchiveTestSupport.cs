using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Core.Archives;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Temp directory without any policy (standalone archiver tests); deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cbq-ar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string P(string name) => System.IO.Path.Combine(Path, name);

    public string[] Leftovers() => Directory.GetFiles(Path, ".*.tmp", SearchOption.AllDirectories);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}

internal static class ZipFixtures
{
    /// <summary>Fake image bytes with a valid PNG header of the given size.</summary>
    public static byte[] Png(int width, int height, int padding = 32)
    {
        var data = new byte[24 + padding];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(data, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)height);
        new Random(width * 31 + height).NextBytes(data.AsSpan(24));
        return data;
    }

    public static string Build(string path, IEnumerable<(string Name, byte[] Data)> entries, CompressionLevel level = CompressionLevel.Optimal, Encoding? nameEncoding = null)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, false, nameEncoding);
        foreach (var (name, data) in entries)
        {
            var entry = zip.CreateEntry(name, level);
            entry.LastWriteTime = new DateTimeOffset(2020, 5, 17, 13, 44, 10, TimeSpan.Zero);
            using var s = entry.Open();
            s.Write(data);
        }

        return path;
    }

    public static string BuildPages(string path, int pages, string ext = ".png")
    {
        var list = new List<(string, byte[])>();
        for (var i = 1; i <= pages; i++)
        {
            list.Add(($"{i:000}{ext}", Png(100 + i, 150 + i, 200 * i)));
        }

        return Build(path, list);
    }

    /// <summary>Replaces the (empty) comment of a zip written without comment by raw bytes.</summary>
    public static void SetRawComment(string path, byte[] comment)
    {
        var bytes = File.ReadAllBytes(path);
        var eocd = bytes.Length - 22;
        Assert.Equal(0x06054b50u, BitConverter.ToUInt32(bytes, eocd));
        BitConverter.TryWriteBytes(bytes.AsSpan(eocd + 20), (ushort)comment.Length);
        File.WriteAllBytes(path, [.. bytes, .. comment]);
    }

    public static byte[] RawData(string zipPath, string name)
    {
        using var file = File.OpenRead(zipPath);
        var dir = ZipDirectory.Read(file);
        var entry = dir.Entries.Last(e => e.Name == name);
        var header = new byte[30];
        file.Seek(entry.LocalHeaderOffset, SeekOrigin.Begin);
        file.ReadExactly(header);
        var start = entry.LocalHeaderOffset + 30 + BitConverter.ToUInt16(header, 26) + BitConverter.ToUInt16(header, 28);
        var data = new byte[entry.CompressedSize];
        file.Seek(start, SeekOrigin.Begin);
        file.ReadExactly(data);
        return data;
    }

    public static ZipDirectory Directory(string zipPath)
    {
        using var file = File.OpenRead(zipPath);
        return ZipDirectory.Read(file);
    }
}
