using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

/// <summary>
/// Minimal text based metadata format (P3's ComicInfo is not on this base): the entry carries Series, Title and Number so tests
/// can see what was read/written. Content "&lt;ComicInfo&gt;BROKEN" is parseable-invalid to simulate corrupt tags.
/// </summary>
internal sealed class FakeTagFormat(string id, string entryName) : IMetadataFormat
{
    public string Id => id;

    public string DisplayName => id;

    public string ShortName => id;

    public bool Enabled => true;

    public string EntryName => entryName;

    public IReadOnlySet<MetadataField> SupportedFields { get; } = new HashSet<MetadataField>();

    public bool SupportsCreditRole(string role) => true;

    public bool IsValid(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data).TrimStart('﻿').StartsWith("<ComicInfo", StringComparison.Ordinal);

    public TagReadResult Read(ReadOnlySpan<byte> data)
    {
        var text = Encoding.UTF8.GetString(data);
        if (!IsValid(data) || text.Contains("BROKEN", StringComparison.Ordinal))
        {
            return TagReadResult.Failed("not well-formed at line 1, position 12");
        }

        return new TagReadResult(
            new GenericMetadata { Series = Tag(text, "Series"), Title = Tag(text, "Title"), Issue = Tag(text, "Number"), Manga = Tag(text, "Manga"), Format = Tag(text, "Format"), ScanInfo = Tag(text, "ScanInformation"), Publisher = Tag(text, "Publisher"), Volume = Number(text, "Volume"), Year = Number(text, "Year") },
            []);
    }

    public TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing) =>
        new(Encoding.UTF8.GetBytes($"<ComicInfo><Series>{metadata.Series}</Series><Title>{metadata.Title}</Title><Number>{metadata.Issue}</Number>{(string.IsNullOrEmpty(metadata.Format) ? "" : $"<Format>{metadata.Format}</Format>")}</ComicInfo>"), []);

    public string ReadRaw(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data);

    private static int? Number(string text, string name) => int.TryParse(Tag(text, name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string? Tag(string text, string name)
    {
        var match = Regex.Match(text, $"<{name}>(.*?)</{name}>");
        return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
    }
}

/// <summary>Temp root + real ZIP archive stack (P5) with fake tag formats "cr" (ComicInfo.xml) and "cbi" (cbi.xml).</summary>
internal sealed class TaggingHarness : IDisposable
{
    public TaggingHarness(bool readOnlyRoot = false)
    {
        Base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-tag-" + Guid.NewGuid().ToString("N")));
        Root = Path.Combine(Base, "lib");
        Directory.CreateDirectory(Root);
        Policy = new FileAccessPolicy(
            Microsoft.Extensions.Options.Options.Create(new FileAccessOptions { Roots = [new FileRootOptions { Name = "Lib", Path = Root, ReadOnly = readOnlyRoot }] }),
            NullLogger<FileAccessPolicy>.Instance);
        Events = new FileEventBus();
        var locks = new PathLockProvider();
        var ops = new SafeFileOperations(Policy);
        Formats = new MetadataFormatRegistry([new FakeTagFormat("cr", "ComicInfo.xml"), new FakeTagFormat("cbi", "cbi.xml")]);
        Factory = new ComicArchiveFactory(
            new ArchiveDetector(),
            [new ZipArchiverFactory(ops), new FolderArchiverFactory()],
            Formats,
            Policy,
            locks,
            ops,
            Events);
        Parser = Substitute.For<IFilenameParser>();
        Converter = Substitute.For<IArchiveConverter>();
        Service = Create(Factory);
    }

    public string Base { get; }

    public string Root { get; }

    public FileAccessPolicy Policy { get; }

    public FileEventBus Events { get; }

    public IMetadataFormatRegistry Formats { get; }

    public ComicArchiveFactory Factory { get; }

    public IFilenameParser Parser { get; }

    public IArchiveConverter Converter { get; }

    public TaggingService Service { get; }

    public TaggingService Create(IComicArchiveFactory factory) => new(
        factory,
        Parser,
        Substitute.For<IMetadataSourceRegistry>(),
        Substitute.For<IIssueIdentifier>(),
        Substitute.For<IQuickTagService>(),
        Substitute.For<IMetadataPreparer>(),
        Converter,
        Events,
        Policy,
        NullLogger<TaggingService>.Instance);

    public string P(string name) => Path.Combine(Root, name);

    /// <summary>Builds a CBZ with <paramref name="pages"/> images and optional text entries.</summary>
    public string BuildZip(string name, int pages = 2, params (string Entry, string Text)[] extra)
    {
        var path = P(name);
        using (var stream = new FileStream(path, FileMode.Create))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (var i = 1; i <= pages; i++)
            {
                var entry = zip.CreateEntry($"{i:000}.png");
                using var s = entry.Open();
                s.Write(Png(100 + i, 150 + i));
            }

            foreach (var (entryName, text) in extra)
            {
                var entry = zip.CreateEntry(entryName);
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        return path;
    }

    public TaggingContext Context(AppSettings? settings = null, params string[] formats) => new()
    {
        Settings = settings ?? new AppSettings(),
        ReadFormats = formats.Length == 0 ? ["cr"] : formats,
        WriteFormats = formats.Length == 0 ? ["cr"] : formats,
    };

    public static string Xml(string series, string? title = null, string? number = null) =>
        $"<ComicInfo><Series>{series}</Series><Title>{title}</Title><Number>{number}</Number></ComicInfo>";

    public static byte[] Png(int width, int height)
    {
        var data = new byte[64];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(data, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)height);
        new Random(width).NextBytes(data.AsSpan(24));
        return data;
    }

    public string ReadEntry(string zipPath, string entry)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var e = zip.GetEntry(entry);
        if (e is null)
        {
            return "";
        }

        using var reader = new StreamReader(e.Open());
        return reader.ReadToEnd();
    }

    public bool HasEntry(string zipPath, string entry)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.GetEntry(entry) is not null;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Base, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}

/// <summary>Temp data directory + paths for settings store tests.</summary>
internal sealed class SettingsDir : IDisposable
{
    public SettingsDir()
    {
        Directory = Path.Combine(Path.GetTempPath(), "cbq-set-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
        Paths = new AppPaths(Directory, Directory);
    }

    public string Directory { get; }

    public AppPaths Paths { get; }

    public string File => Paths.SettingsFile;

    public JsonSettingsStore Store(ISecretProtector? secrets = null, Core.Renaming.IMetadataTemplateFormatter? formatter = null, IFileAccessPolicy? policy = null, IMetadataSourceRegistry? sources = null)
    {
        IServiceProvider? services = null;
        if (sources is not null)
        {
            services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(IMetadataSourceRegistry)).Returns(sources);
        }

        return new(Paths, secrets ?? new PlainTextSecretProtector(), NullLogger<JsonSettingsStore>.Instance, formatter, policy, services);
    }

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}
