using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Tests.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.ChangeLogging;

/// <summary>Real ZIP stack + temp SQLite change log + a TaggingService that records into it (fake "cr"/"cbi" tag formats).</summary>
internal sealed class HistoryRig : IDisposable
{
    public HistoryRig(bool readOnlyRoot = false, TimeProvider? time = null)
    {
        Online = new OnlineRig(readOnlyRoot);
        Harness = Online.Harness;
        Paths = new AppPaths(Harness.Base, Harness.Base);
        Paths.EnsureCreated();
        AppSettings = new AppSettings();
        Settings = Substitute.For<ISettingsStore>();
        Settings.Current.Returns(_ => AppSettings);
        Time = time ?? TimeProvider.System;
        Database = new AppDatabase(Paths, NullLogger<AppDatabase>.Instance);
        Log = new ChangeLog(Database, Paths, Harness.Policy, Settings, Harness.Events, Time, NullLogger<ChangeLog>.Instance);
        var preparer = new MetadataPreparer(Substitute.For<ComicBaeqqer.Core.Text.IPublisherRegistry>(), Online.Registry, Time) { Version = "9.9" };
        Service = new TaggingService(Harness.Factory, Harness.Parser, Online.Registry, Online.Identifier, Online.QuickTag, preparer, Harness.Converter, Harness.Events, Harness.Policy, NullLogger<TaggingService>.Instance, Log);
    }

    public OnlineRig Online { get; }

    public TaggingHarness Harness { get; }

    public AppPaths Paths { get; }

    public AppSettings AppSettings { get; }

    public ISettingsStore Settings { get; }

    public TimeProvider Time { get; }

    public AppDatabase Database { get; }

    public ChangeLog Log { get; }

    public TaggingService Service { get; }

    public string P(string name) => Harness.P(name);

    public TaggingContext Context(params string[] formats) => Harness.Context(AppSettings, formats);

    /// <summary>A CBZ with a "cr" tag entry of the given text.</summary>
    public string Tagged(string name, string series = "Saga", string? title = null, string? number = "1") =>
        Harness.BuildZip(name, 2, ("ComicInfo.xml", TaggingHarness.Xml(series, title, number)));

    public byte[]? RawEntry(string zipPath, string entry)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var e = zip.GetEntry(entry);
        if (e is null)
        {
            return null;
        }

        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Total size of all files below the history folder.</summary>
    public long HistoryFileBytes() =>
        Directory.Exists(Log.HistoryDirectory) ? Directory.EnumerateFiles(Log.HistoryDirectory, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    public int HistoryFileCount() =>
        Directory.Exists(Log.HistoryDirectory) ? Directory.EnumerateFiles(Log.HistoryDirectory, "*", SearchOption.AllDirectories).Count() : 0;

    /// <summary>Creates a completed entry with an original-tags blob of the given size (log area).</summary>
    public async Task<long> AddEntryAsync(string path, int blobBytes, ChangeAction action = ChangeAction.SaveTags, string? formatId = "cr")
    {
        var handle = await Log.BeginAsync(new ChangeLogRequest
        {
            Action = action,
            PathBefore = path,
            FormatId = formatId,
            Formats = formatId is null ? [] : [formatId],
            Blobs = blobBytes > 0 ? [new ChangeBlobInput(ChangeBlobKind.OriginalTags, formatId, "ComicInfo.xml", new byte[blobBytes])] : [],
        }, CancellationToken.None);
        await Log.CompleteAsync(handle, new ChangeLogCompletion(), CancellationToken.None);
        return handle.Id;
    }

    /// <summary>Creates a completed entry with a trash blob of the given size (trash area).</summary>
    public async Task<long> AddTrashEntryAsync(string path, int blobBytes, ChangeAction action = ChangeAction.RemoveImages)
    {
        var handle = await Log.BeginAsync(new ChangeLogRequest { Action = action, PathBefore = path }, CancellationToken.None);
        await Log.AttachBlobAsync(handle, new ChangeBlobInput(ChangeBlobKind.TrashImage, null, "001.png", new byte[blobBytes]), CancellationToken.None);
        await Log.CompleteAsync(handle, new ChangeLogCompletion(), CancellationToken.None);
        return handle.Id;
    }

    public void Dispose()
    {
        try
        {
            Log.Dispose();
            SqliteConnection.ClearAllPools();
        }
        finally
        {
            Online.Dispose();
        }
    }
}
