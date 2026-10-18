using System.IO.Compression;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Tests.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Library;

/// <summary>Two shares (Down = download area, Lib = library) with the real ZIP stack, a SQLite change log and the filing service.</summary>
internal sealed class FilingRig : IDisposable
{
    public FilingRig(IFilingIo? io = null, bool readOnlyLibrary = false, bool withChangeLog = true)
    {
        Base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-fil-" + Guid.NewGuid().ToString("N")));
        Down = Path.Combine(Base, "down");
        Lib = Path.Combine(Base, "lib");
        Directory.CreateDirectory(Down);
        Directory.CreateDirectory(Lib);
        Policy = new FileAccessPolicy(
            Microsoft.Extensions.Options.Options.Create(new FileAccessOptions
            {
                Roots =
                [
                    new FileRootOptions { Name = "Down", Path = Down },
                    new FileRootOptions { Name = "Lib", Path = Lib, ReadOnly = readOnlyLibrary },
                ],
            }),
            NullLogger<FileAccessPolicy>.Instance);
        Events = new FileEventBus();
        Events.Subscribe(Seen.Add);
        Locks = new PathLockProvider();
        Ops = new SafeFileOperations(Policy);
        var formats = new MetadataFormatRegistry([new FakeTagFormat("cr", "ComicInfo.xml")]);
        Factory = new ComicArchiveFactory(new ArchiveDetector(), [new ZipArchiverFactory(Ops), new FolderArchiverFactory()], formats, Policy, Locks, Ops, Events);
        Settings = new AppSettings();
        Settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "" }];
        Settings.Library.Targets =
        [
            new LibraryTargetSetting { Category = "comic", Root = "Lib", Path = "Comics" },
            new LibraryTargetSetting { Category = "manga", Root = "Lib", Path = "Manga" },
        ];
        Settings.FileRename.Template = "{series}/{series} #{issue}";
        Settings.FileRename.IssueNumberPadding = 3;
        var store = Substitute.For<ISettingsStore>();
        store.Current.Returns(_ => Settings);
        if (withChangeLog)
        {
            var paths = new AppPaths(Base, Base);
            paths.EnsureCreated();
            Log = new ChangeLog(new AppDatabase(paths, NullLogger<AppDatabase>.Instance), paths, Policy, store, Events, TimeProvider.System, NullLogger<ChangeLog>.Instance);
        }

        Tagging = new TaggingService(
            Factory,
            Substitute.For<IFilenameParser>(),
            Substitute.For<IMetadataSourceRegistry>(),
            Substitute.For<IIssueIdentifier>(),
            Substitute.For<IQuickTagService>(),
            Substitute.For<IMetadataPreparer>(),
            Substitute.For<IArchiveConverter>(),
            Events,
            Policy,
            NullLogger<TaggingService>.Instance,
            Log);
        Service = new LibraryFilingService(
            Tagging,
            new FileRenamer(new MetadataTemplateFormatter(), Policy),
            Policy,
            Ops,
            Locks,
            Events,
            new ComicFileScanner(Policy),
            io,
            Log);
    }

    public string Base { get; }

    public string Down { get; }

    public string Lib { get; }

    public FileAccessPolicy Policy { get; }

    public FileEventBus Events { get; }

    public List<FileEvent> Seen { get; } = [];

    public PathLockProvider Locks { get; }

    public SafeFileOperations Ops { get; }

    public ComicArchiveFactory Factory { get; }

    public AppSettings Settings { get; }

    public ChangeLog? Log { get; }

    public TaggingService Tagging { get; }

    public LibraryFilingService Service { get; }

    public TaggingContext Context() => new() { Settings = Settings, ReadFormats = ["cr"], WriteFormats = ["cr"] };

    public FilingRequest Request(string? template = null, IReadOnlyList<string>? required = null, IReadOnlyDictionary<string, string>? categories = null, string general = GeneralLibraryChoices.ByField, LibraryFilingOptions? options = null) =>
        new() { Context = Context(), Template = template, RequiredFields = required, CategoryOverrides = categories, GeneralChoice = general, Options = options ?? new LibraryFilingOptions() };

    /// <summary>A plain (non-comic) file below the download share.</summary>
    public string Plain(string relative, string content = "x")
    {
        var path = Path.Combine(Down, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>A plain file below the library share.</summary>
    public string PlainInLib(string relative, string content = "x")
    {
        var path = InLib(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Download folders of plan 11: the share root as general plus "Comics" (comic) and "Mangas" (manga) below it.</summary>
    public void UseCategoryFolders(string rootCategory = "general")
    {
        Settings.Library.DownloadFolders =
        [
            new LibraryFolderSetting { Root = "Down", Path = "", Category = rootCategory },
            new LibraryFolderSetting { Root = "Down", Path = "Comics", Category = "comic" },
            new LibraryFolderSetting { Root = "Down", Path = "Mangas", Category = "manga" },
        ];
    }

    public FilingRunOptions Run() => new() { Context = Context() };

    /// <summary>A tagged CBZ below the download share (relative path with '/').</summary>
    public string Tagged(string relative, string series = "Saga", string? number = "1", int pages = 2, string? extraText = null, string? manga = null, string? moreTags = null) =>
        TaggedAt(Path.Combine(Down, relative.Replace('/', Path.DirectorySeparatorChar)), series, number, pages, extraText, manga, moreTags);

    /// <summary>A tagged CBZ at an absolute path; <paramref name="moreTags"/> is raw ComicInfo XML added to the tags (e.g. "&lt;Publisher&gt;DC&lt;/Publisher&gt;").</summary>
    public string TaggedAt(string path, string series = "Saga", string? number = "1", int pages = 2, string? extraText = null, string? manga = null, string? moreTags = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        for (var i = 1; i <= pages; i++)
        {
            using var s = zip.CreateEntry($"{i:000}.png").Open();
            s.Write(TaggingHarness.Png(100 + i, 150 + i));
        }

        using (var s = zip.CreateEntry("ComicInfo.xml").Open())
        {
            var xml = TaggingHarness.Xml(series, null, number);
            if (moreTags is not null)
            {
                xml = xml.Replace("</ComicInfo>", moreTags + "</ComicInfo>", StringComparison.Ordinal);
            }

            if (manga is not null)
            {
                xml = xml.Replace("</ComicInfo>", $"<Manga>{manga}</Manga></ComicInfo>", StringComparison.Ordinal);
            }

            s.Write(System.Text.Encoding.UTF8.GetBytes(xml));
        }

        if (extraText is not null)
        {
            using var s = zip.CreateEntry("note.txt").Open();
            s.Write(System.Text.Encoding.UTF8.GetBytes(extraText));
        }

        return path;
    }

    /// <summary>A CBZ without any tags.</summary>
    public string Untagged(string relative)
    {
        var path = Path.Combine(Down, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        using var s = zip.CreateEntry("001.png").Open();
        s.Write(TaggingHarness.Png(120, 170));
        return path;
    }

    public string InLib(string relative) => Path.Combine(Lib, relative.Replace('/', Path.DirectorySeparatorChar));

    public async Task<IReadOnlyList<ChangeLogEntry>> EntriesAsync(Guid? jobId = null) =>
        Log is null ? [] : await Log.QueryAsync(new ChangeLogQuery { JobId = jobId, Limit = 1000, OldestFirst = true }, CancellationToken.None);

    public void Dispose()
    {
        Log?.Dispose();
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

/// <summary>Filing IO of the tests: forces the cross-volume route and can corrupt or abort the copy.</summary>
internal sealed class FakeFilingIo : IFilingIo
{
    public bool SameVolume { get; set; }

    /// <summary>"none" (copy correctly), "truncate" (copy is shorter), "flip" (same size, different content), "throw" (aborts after a partial copy).</summary>
    public string Fault { get; set; } = "none";

    public int Copies { get; private set; }

    /// <summary>Paths (full) that count as symbolic links.</summary>
    public HashSet<string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders (full) whose listing is refused (access denied).</summary>
    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Delay of every copy (a slow network share).</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Called after every copy (e.g. to cancel the run).</summary>
    public Action<int>? AfterCopy { get; set; }

    public bool IsSameVolume(string source, string destination) => SameVolume;

    public bool IsLink(string path) => Links.Contains(Path.GetFullPath(path));

    public IReadOnlyList<string> ListEntries(string directory)
    {
        if (Unreadable.Contains(Path.GetFullPath(directory)))
        {
            throw new UnauthorizedAccessException($"Access to '{directory}' is denied");
        }

        return Directory.GetFileSystemEntries(directory);
    }

    public async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        Copies++;
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        var bytes = await File.ReadAllBytesAsync(source, cancellationToken);
        switch (Fault)
        {
            case "truncate":
                await File.WriteAllBytesAsync(destination, bytes.AsSpan(0, bytes.Length / 2).ToArray(), cancellationToken);
                break;
            case "flip":
                bytes[^1] ^= 0xFF;
                await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
                break;
            case "throw":
                await File.WriteAllBytesAsync(destination, bytes.AsSpan(0, Math.Max(1, bytes.Length / 3)).ToArray(), cancellationToken);
                throw new IOException("The network connection was lost");
            default:
                await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
                break;
        }

        AfterCopy?.Invoke(Copies);
    }
}
