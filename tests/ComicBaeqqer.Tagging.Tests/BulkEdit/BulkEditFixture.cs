using System.IO.Compression;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.BulkEdit;

/// <summary>Temp library (one writable and one read-only share), real ZIP stack, real ComicInfo format, real TaggingService and journal.</summary>
internal sealed class BulkEditFixture : IDisposable
{
    private const string PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    public BulkEditFixture(TimeProvider? time = null)
    {
        Base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-bulk-" + Guid.NewGuid().ToString("N")));
        Root = Path.Combine(Base, "lib");
        ReadOnlyRoot = Path.Combine(Base, "ro");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ReadOnlyRoot);
        Policy = new FileAccessPolicy(
            Microsoft.Extensions.Options.Options.Create(new FileAccessOptions
            {
                Roots = [new FileRootOptions { Name = "Lib", Path = Root }, new FileRootOptions { Name = "Ro", Path = ReadOnlyRoot, ReadOnly = true }],
            }),
            NullLogger<FileAccessPolicy>.Instance);
        Events = new FileEventBus();
        var ops = new SafeFileOperations(Policy);
        var formats = new MetadataFormatRegistry([new ComicInfoFormat()]);
        FormatId = new ComicInfoFormat().Id;
        Factory = new ComicArchiveFactory(new ArchiveDetector(), [new ZipArchiverFactory(ops), new FolderArchiverFactory()], formats, Policy, new PathLockProvider(), ops, Events);
        Parser = Substitute.For<IFilenameParser>();
        Parser.Parse(Arg.Any<string>(), Arg.Any<FilenameParserOptions>()).Returns(ci => new FilenameParseResult(new FilenameInfo { Series = Path.GetFileNameWithoutExtension(ci.Arg<string>()), Issue = "9" }));
        Paths = new AppPaths(Base, Base);
        Paths.EnsureCreated();
        Settings = Substitute.For<ISettingsStore>();
        AppSettings = new AppSettings();
        Settings.Current.Returns(AppSettings);
        Time = time ?? TimeProvider.System;
        Database = new AppDatabase(Paths, NullLogger<AppDatabase>.Instance);
        ChangeLog = new ChangeLog(Database, Paths, Policy, Settings, Events, Time, NullLogger<ChangeLog>.Instance);
        Tagging = new TaggingService(
            Factory,
            Parser,
            Substitute.For<IMetadataSourceRegistry>(),
            Substitute.For<IIssueIdentifier>(),
            Substitute.For<IQuickTagService>(),
            Substitute.For<IMetadataPreparer>(),
            Substitute.For<IArchiveConverter>(),
            Events,
            Policy,
            NullLogger<TaggingService>.Instance,
            ChangeLog);
        Journal = new UndoJournal(ChangeLog, Factory);
        Service = new BulkEditService(Tagging, Parser, Factory, Policy, Journal, ChangeLog);
    }

    public string Base { get; }

    public string Root { get; }

    public string ReadOnlyRoot { get; }

    public string FormatId { get; }

    public FileAccessPolicy Policy { get; }

    public FileEventBus Events { get; }

    public ComicArchiveFactory Factory { get; }

    public IFilenameParser Parser { get; }

    public TaggingService Tagging { get; }

    public AppPaths Paths { get; }

    public ISettingsStore Settings { get; }

    public AppSettings AppSettings { get; }

    public TimeProvider Time { get; }

    public UndoJournal Journal { get; }

    public AppDatabase Database { get; }

    public ChangeLog ChangeLog { get; }

    public BulkEditService Service { get; }

    public TaggingContext Context(bool dryRun = false, bool allowConversion = false) => new()
    {
        Settings = AppSettings,
        ReadFormats = [FormatId],
        WriteFormats = [FormatId],
        DryRun = dryRun,
        AllowConversion = allowConversion,
    };

    public string P(string name) => Path.Combine(Root, name);

    public static string ComicInfo(string series, string number, string? title = null, string extra = "") =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\r\n  <Series>{series}</Series>\r\n  <Number>{number}</Number>\r\n{(title is null ? "" : $"  <Title>{title}</Title>\r\n")}{extra}</ComicInfo>";

    /// <summary>Builds a real ZIP with two page images and an optional ComicInfo.xml (written byte-exact as given).</summary>
    public string BuildZip(string fullPath, string? comicInfo = null)
    {
        using (var stream = new FileStream(fullPath, FileMode.Create))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "001.png", "002.png" })
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(Convert.FromBase64String(PngBase64));
            }

            if (comicInfo is not null)
            {
                using var s = zip.CreateEntry("ComicInfo.xml").Open();
                s.Write(Encoding.UTF8.GetBytes(comicInfo));
            }
        }

        return fullPath;
    }

    public string Zip(string name, string series, string number, string? title = null, string extra = "") =>
        BuildZip(P(name), ComicInfo(series, number, title, extra));

    public async Task<GenericMetadata> ReadAsync(string path)
    {
        var result = await Tagging.ReadLocalMetadataAsync(path, Context(), new ReadMetadataOptions { UseFilename = FilenameUse.Never }, CancellationToken.None);
        return result.Metadata;
    }

    public byte[]? RawTags(string path)
    {
        using var archive = Factory.Open(path);
        return archive.ReadRawTagBytesAsync(FormatId, CancellationToken.None).GetAwaiter().GetResult();
    }

    public static BulkEditSpec Set(MetadataField field, string value, CounterOptions? counter = null) => new()
    {
        Edits = [new FieldEdit { Field = field, Mode = FieldEditMode.Set, Value = value }],
        Counter = counter ?? new CounterOptions(),
    };

    public void Dispose()
    {
        try
        {
            ChangeLog.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(Base, true);
        }
        catch (IOException)
        {
            // temp folder, best effort
        }
        catch (UnauthorizedAccessException)
        {
            // temp folder, best effort
        }
    }
}
