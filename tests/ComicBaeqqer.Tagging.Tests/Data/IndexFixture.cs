using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Data;

/// <summary>Temp root with two shares, real ZIP stack + real ComicInfo format, temp SQLite database, fake Comic Vine id finder.</summary>
internal sealed class IndexFixture : IDisposable
{
    public IndexFixture(int parallelism = 4)
    {
        Base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-idx-" + Guid.NewGuid().ToString("N")));
        Root = Path.Combine(Base, "lib");
        Root2 = Path.Combine(Base, "lib2");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Root2);
        Policy = new FileAccessPolicy(
            Microsoft.Extensions.Options.Options.Create(new FileAccessOptions
            {
                Roots = [new FileRootOptions { Name = "Lib", Path = Root }, new FileRootOptions { Name = "Lib2", Path = Root2 }],
            }),
            NullLogger<FileAccessPolicy>.Instance);
        Events = new FileEventBus();
        var ops = new SafeFileOperations(Policy);
        var formats = new MetadataFormatRegistry([new ComicInfoFormat()]);
        Factory = new ComicArchiveFactory(new ArchiveDetector(), [new ZipArchiverFactory(ops), new FolderArchiverFactory()], formats, Policy, new PathLockProvider(), ops, Events);

        var paths = new AppPaths(Base, Base);
        paths.EnsureCreated();
        Database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        var settings = new AppSettings();
        settings.Explorer.IndexParallelism = parallelism;
        Settings = Substitute.For<ISettingsStore>();
        Settings.Current.Returns(settings);

        var source = Substitute.For<IMetadataSource>();
        source.Id.Returns("comicvine");
        source.FindIssueId(Arg.Any<GenericMetadata>()).Returns(ci => Find(ci.Arg<GenericMetadata>().Notes, "Issue ID"));
        source.FindSeriesId(Arg.Any<GenericMetadata>()).Returns(ci => Find(ci.Arg<GenericMetadata>().Notes, "Volume ID"));
        var registry = Substitute.For<IMetadataSourceRegistry>();
        registry.All.Returns([source]);
        Index = new MetadataIndex(Database, Factory, Policy, Events, registry, Settings, TimeProvider.System, NullLogger<MetadataIndex>.Instance);
    }

    public string Base { get; }

    public string Root { get; }

    public string Root2 { get; }

    public FileAccessPolicy Policy { get; }

    public FileEventBus Events { get; }

    public ComicArchiveFactory Factory { get; }

    public AppDatabase Database { get; }

    public ISettingsStore Settings { get; }

    public MetadataIndex Index { get; }

    public string P(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public FileLocation Loc(string relative) => new("Lib", relative);

    public (FileLocation, FileVersion) Stamp(string relative) => (Loc(relative), FileVersion.Of(P(relative))!);

    /// <summary>Builds a CBZ with optional ComicInfo.xml (fields as XML element name/value pairs).</summary>
    public string BuildZip(string relative, int pages = 2, params (string Element, string Value)[] info)
    {
        var path = P(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.Create))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (var i = 1; i <= pages; i++)
            {
                using var s = zip.CreateEntry($"{i:000}.png").Open();
                s.Write(Png(100 + i, 150 + i));
            }

            if (info.Length > 0)
            {
                var xml = "<?xml version=\"1.0\"?><ComicInfo>" + string.Concat(info.Select(i => $"<{i.Element}>{System.Security.SecurityElement.Escape(i.Value)}</{i.Element}>")) + "</ComicInfo>";
                using var s = zip.CreateEntry("ComicInfo.xml").Open();
                s.Write(Encoding.UTF8.GetBytes(xml));
            }
        }

        return path;
    }

    public async Task<string?> ScalarAsync(string sql)
    {
        await Database.EnsureSchemaAsync(MetadataIndex.Migrations, CancellationToken.None);
        await using var connection = await Database.OpenConnectionAsync(CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static byte[] Png(int width, int height)
    {
        var data = new byte[64];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(data, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)height);
        new Random(width).NextBytes(data.AsSpan(24));
        return data;
    }

    public void Dispose()
    {
        Index.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Base, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    private static string? Find(string? notes, string label)
    {
        var match = notes is null ? null : Regex.Match(notes, $@"\[{label} (\d+)\]");
        return match is { Success: true } ? match.Groups[1].Value : null;
    }
}
