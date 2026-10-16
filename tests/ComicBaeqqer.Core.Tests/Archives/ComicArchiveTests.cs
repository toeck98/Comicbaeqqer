#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these archive tests

using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Tests.FileSystem;
using NSubstitute;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Minimal metadata format: the XML text carries the series so tests can see what was written.</summary>
internal sealed class FakeFormat : IMetadataFormat
{
    public string Id => "cr";

    public string DisplayName => "Fake";

    public string ShortName => "F";

    public bool Enabled { get; set; } = true;

    public string EntryName => "ComicInfo.xml";

    public IReadOnlySet<MetadataField> SupportedFields { get; } = new HashSet<MetadataField>();

    public byte[]? LastExisting { get; private set; }

    public bool ProduceInvalid { get; set; }

    public bool SupportsCreditRole(string role) => true;

    public bool IsValid(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data).TrimStart('﻿').StartsWith("<ComicInfo", StringComparison.Ordinal);

    public TagReadResult Read(ReadOnlySpan<byte> data) =>
        IsValid(data) ? new TagReadResult(new GenericMetadata(), []) : TagReadResult.Failed("not well-formed");

    public TagWriteResult Write(GenericMetadata metadata, ReadOnlySpan<byte> existing)
    {
        LastExisting = existing.ToArray();
        var text = ProduceInvalid ? "garbage" : $"<ComicInfo><Series>{metadata.Series}</Series></ComicInfo>";
        return new TagWriteResult(Encoding.UTF8.GetBytes(text), ["fake warning"]);
    }

    public string ReadRaw(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data);
}

internal sealed class Harness : IDisposable
{
    public Harness(bool readOnlyRoot = false, IEnumerable<IArchiverFactory>? extraFactories = null)
    {
        Root = new TempRoot(readOnly: readOnlyRoot);
        Format = new FakeFormat();
        Events = new FileEventBus();
        Locks = new PathLockProvider();
        Ops = new SafeFileOperations(Root.Policy);
        Subscription = Events.Subscribe(Published.Add);
        var factories = new List<IArchiverFactory> { new ZipArchiverFactory(Ops) };
        if (extraFactories is not null)
        {
            factories.AddRange(extraFactories);
        }

        factories.Add(new FolderArchiverFactory());
        Factory = new ComicArchiveFactory(new ArchiveDetector(), factories, new MetadataFormatRegistry([Format]), Root.Policy, Locks, Ops, Events);
    }

    public TempRoot Root { get; }

    public FakeFormat Format { get; }

    public FileEventBus Events { get; }

    public PathLockProvider Locks { get; }

    public SafeFileOperations Ops { get; }

    public ComicArchiveFactory Factory { get; }

    public List<FileEvent> Published { get; } = [];

    public IDisposable Subscription { get; }

    public IComicArchive Open(string path) => Factory.Open(path);

    public void Dispose()
    {
        Subscription.Dispose();
        Root.Dispose();
    }
}

public sealed class ComicArchiveTests
{
    private static readonly WriteTagsOptions NoApply = new() { ApplyArchiveInfo = false };

    private static GenericMetadata Meta(string series) => new() { Series = series };

    [Fact]
    public void OpensZipAndReportsFormatCapabilitiesAndPages()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 3);
        using var archive = h.Open(path);
        Assert.Equal(ArchiveFormat.Zip, archive.Format);
        Assert.True(archive.IsZip);
        Assert.Equal("ZIP", archive.FormatName);
        Assert.Equal(".cbz", archive.PreferredExtension);
        Assert.False(archive.ExtensionMismatch);
        Assert.Equal(3, archive.PageCount);
        Assert.Equal(["001.png", "002.png", "003.png"], archive.GetPageNames());
        var caps = archive.GetCapabilities();
        Assert.True(caps.CanRead);
        Assert.True(caps.CanWriteTags);
        Assert.True(caps.CanRename);
        Assert.False(caps.NeedsConversionToWrite);
        Assert.Null(caps.ReadOnlyReason);
        Assert.True(archive.SeemsToBeAComicArchive());
        Assert.NotNull(archive.Version);
    }

    [Fact]
    public void ZipWithCbrExtensionIsDetectedByContentAndFlagged_820()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbr"), 1);
        using var archive = h.Open(path);
        Assert.Equal(ArchiveFormat.Zip, archive.Format);
        Assert.True(archive.ExtensionMismatch);
        Assert.Equal(".cbz", archive.Detection.ExpectedExtension);
    }

    [Fact]
    public async Task OpenWaitsForAWriterThatIsReplacingTheFile()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2);
        var parked = h.Root.P("a.parked");
        // a writer holds the path lock while the name does not resolve (the File.Replace window, stretched well past the detector's own retry)
        var writer = await h.Locks.AcquireAsync(Path.GetFullPath(path), CancellationToken.None);
        File.Move(path, parked);
        var restore = Task.Run(async () =>
        {
            await Task.Delay(400);
            File.Move(parked, path);
            await writer.DisposeAsync();
        });

        using var archive = h.Open(path);
        await restore;

        Assert.Equal(ArchiveFormat.Zip, archive.Format);
        Assert.Equal(2, archive.PageCount);
    }

    [Fact]
    public void PathOutsideTheRootsThrowsAccessDenied()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(Path.Combine(h.Root.Outside, "a.cbz"), 1);
        Assert.Throws<FileAccessDeniedException>(() => h.Open(path));
    }

    [Fact]
    public async Task ReadPageReturnsBytesAndContentTypeAndRejectsBadIndices_B16()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 3);
        using var archive = h.Open(path);
        var page = await archive.ReadPageAsync(1, CancellationToken.None);
        Assert.True(page.Success);
        Assert.Equal("image/png", page.ContentType);
        Assert.Equal("002.png", page.EntryName);
        Assert.Equal(ZipFixtures.Png(102, 152, 400), page.Data);

        foreach (var index in new[] { -1, 3, 99, int.MinValue })
        {
            var bad = await archive.ReadPageAsync(index, CancellationToken.None);
            Assert.False(bad.Success);
            Assert.NotNull(bad.Error);
            Assert.Null(bad.Data);
        }
    }

    [Fact]
    public async Task CorruptPageIsReportedAsErrorNeverAsLogoData_B20()
    {
        using var h = new Harness();
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(10, 10, 3000)), ("002.png", ZipFixtures.Png(11, 11, 3000))], System.IO.Compression.CompressionLevel.NoCompression);
        var bytes = File.ReadAllBytes(path);
        bytes[200] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        using var archive = h.Open(path);
        var page = await archive.ReadPageAsync(0, CancellationToken.None);
        Assert.False(page.Success);
        Assert.Contains("001.png", page.Error);
        Assert.True((await archive.ReadPageAsync(1, CancellationToken.None)).Success);
    }

    [Fact]
    public void ComicInfoLookupIsCaseInsensitiveAtTheRootOnly_B07()
    {
        using var h = new Harness();
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("comicinfo.XML", Encoding.UTF8.GetBytes("<ComicInfo/>"))]);
        using var archive = h.Open(path);
        Assert.True(archive.HasTags("cr"));
        Assert.Equal(["cr"], archive.GetPresentFormats());

        var nested = ZipFixtures.Build(h.Root.P("b.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("sub/ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo/>"))]);
        using var archive2 = h.Open(nested);
        Assert.False(archive2.HasTags("cr"));
        Assert.Empty(archive2.GetPresentFormats());
        Assert.False(archive2.HasTags("unknown"));
    }

    [Fact]
    public async Task RawTagBytesAreByteExactAndNullWhenAbsent()
    {
        using var h = new Harness();
        byte[] exact = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<ComicInfo>\r\n  <Unknown>x</Unknown>\r\n</ComicInfo>   ")];
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("ComicInfo.xml", exact)]);
        using var archive = h.Open(path);
        Assert.Equal(exact, await archive.ReadRawTagBytesAsync("cr", CancellationToken.None));
        Assert.Contains("Unknown", await archive.ReadRawTagsAsync("cr", CancellationToken.None));

        var plain = ZipFixtures.BuildPages(h.Root.P("b.cbz"), 1);
        using var archive2 = h.Open(plain);
        Assert.Null(await archive2.ReadRawTagBytesAsync("cr", CancellationToken.None));
        Assert.Equal("", await archive2.ReadRawTagsAsync("cr", CancellationToken.None));
    }

    [Fact]
    public async Task ReadTagsOfAbsentEntryIsEmptyWithoutError()
    {
        using var h = new Harness();
        using var archive = h.Open(ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2));
        var result = await archive.ReadTagsAsync("cr", CancellationToken.None);
        Assert.True(result.Success);
        Assert.True(result.Metadata.IsEmpty);
        var unknown = await archive.ReadTagsAsync("zz", CancellationToken.None);
        Assert.False(unknown.Success);
    }

    [Fact]
    public async Task ReadTagsAppliesPageListAndReturnsNewInstanceEveryTime_B15_SRC28()
    {
        using var h = new Harness();
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo/>"))]);
        using var archive = h.Open(path);
        var first = await archive.ReadTagsAsync("cr", CancellationToken.None);
        var second = await archive.ReadTagsAsync("cr", CancellationToken.None);
        Assert.NotSame(first.Metadata, second.Metadata);
        Assert.Single(first.Metadata.Pages);
    }

    [Fact]
    public async Task ApplyArchiveInfoWorksOnACopyAndFillsSizesAndHash()
    {
        using var h = new Harness();
        using var archive = h.Open(ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2));
        var original = Meta("S");
        var result = await archive.ApplyArchiveInfoAsync(original, new ArchiveInfoOptions { HashAlgorithm = "sha256" }, CancellationToken.None);
        Assert.NotSame(original, result);
        Assert.Empty(original.Pages);
        Assert.Equal(2, result.PageCount);
        Assert.NotNull(result.OriginalHash);
    }

    [Fact]
    public async Task WriteTagsWritesOneVerifiedRewriteKeepsPagesAndPublishesChanged()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 3);
        var rawBefore = ZipFixtures.RawData(path, "002.png");
        using var archive = h.Open(path);
        var versionBefore = archive.Version;
        var result = await archive.WriteTagsAsync(Meta("Batman"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains("fake warning", result.Warnings);
        Assert.Equal(path, result.Path);
        Assert.Equal(rawBefore, ZipFixtures.RawData(path, "002.png"));
        Assert.Equal("<ComicInfo><Series>Batman</Series></ComicInfo>", Encoding.UTF8.GetString((await archive.ReadRawTagBytesAsync("cr", CancellationToken.None))!));
        Assert.Equal(new FileEvent(FileEventKind.Changed, path), Assert.Single(h.Published));
        Assert.NotEqual(versionBefore, archive.Version);
        Assert.Empty(Directory.GetFiles(h.Root.Root, ".*.tmp"));
        Assert.Equal(3, archive.PageCount);
    }

    [Fact]
    public async Task WriteTagsUsesExistingEntryAsTemplateAndReplacesAllVariants()
    {
        using var h = new Harness();
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("comicinfo.xml", Encoding.UTF8.GetBytes("<ComicInfo>old</ComicInfo>")), ("ComicInfo.XML", Encoding.UTF8.GetBytes("<ComicInfo>old2</ComicInfo>"))]);
        using var archive = h.Open(path);
        var result = await archive.WriteTagsAsync(Meta("New"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("<ComicInfo>old2</ComicInfo>", Encoding.UTF8.GetString(h.Format.LastExisting!));
        using var reopened = new ZipArchiver(path);
        Assert.Equal(["001.png", "ComicInfo.xml"], reopened.GetEntryNames());
    }

    [Fact]
    public async Task CallersMetadataIsNeverModified_SRC13()
    {
        using var h = new Harness();
        using var archive = h.Open(ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1));
        var metadata = Meta("Original");
        await archive.WriteTagsAsync(metadata, ["cr"], NoApply, CancellationToken.None);
        Assert.Equal("Original", metadata.Series);
        Assert.Null(metadata.PageCount);
        Assert.Empty(metadata.Pages);
    }

    [Fact]
    public async Task InvalidSerialisationFailsVerificationAndLeavesTheOriginalUntouched_KIREQ02()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2);
        var original = File.ReadAllBytes(path);
        h.Format.ProduceInvalid = true;
        using var archive = h.Open(path);
        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("a.cbz", result.Message);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(h.Root.Root, ".*.tmp"));
        Assert.Empty(h.Published);
    }

    [Fact]
    public async Task ExpectedVersionMismatchWritesNothing_ModifiedExternally()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2);
        using var archive = h.Open(path);
        var stale = archive.Version;
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-5));
        var original = File.ReadAllBytes(path);

        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false, ExpectedVersion = stale }, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Equal("modified-externally", result.Detail);
        Assert.Equal(original, File.ReadAllBytes(path));

        var current = FileVersion.Of(path);
        var ok = await archive.WriteTagsAsync(Meta("X"), ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false, ExpectedVersion = current }, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, ok.Status);
    }

    [Fact]
    public async Task DryRunWritesNothing()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        var original = File.ReadAllBytes(path);
        using var archive = h.Open(path);
        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false, DryRun = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("dry-run", result.Detail);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task UnknownOrDisabledFormatAndEmptySelectionAreReported()
    {
        using var h = new Harness();
        using var archive = h.Open(ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1));
        Assert.Equal(OperationStatus.WriteFailed, (await archive.WriteTagsAsync(Meta("X"), ["nope"], NoApply, CancellationToken.None)).Status);
        Assert.Equal(OperationStatus.Skipped, (await archive.WriteTagsAsync(Meta("X"), [], NoApply, CancellationToken.None)).Status);
        h.Format.Enabled = false;
        var disabled = await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, disabled.Status);
        Assert.False(archive.HasTags("cr"));
    }

    [Fact]
    public async Task RemoveTagsRemovesUnparseableEntriesToo_B08()
    {
        using var h = new Harness();
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo><broken"))]);
        using var archive = h.Open(path);
        Assert.True(archive.HasTags("cr"));
        var result = await archive.RemoveTagsAsync(["cr"], CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(archive.HasTags("cr"));
        Assert.Equal(["001.png"], new ZipArchiver(path).GetEntryNames());
        Assert.Single(h.Published);
    }

    [Fact]
    public async Task RemoveTagsWithoutEntryIsANoOpWithoutEvent()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        var original = File.ReadAllBytes(path);
        using var archive = h.Open(path);
        var result = await archive.RemoveTagsAsync(["cr"], CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("unchanged", result.Detail);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(h.Published);
    }

    [Fact]
    public async Task WriteRawTagsRestoresBytesExactlyAndCanRemove()
    {
        using var h = new Harness();
        byte[] odd = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<ComicInfo>  \r\n<Foreign a='1'/></ComicInfo>\r\n\r\n")];
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(1, 1)), ("ComicInfo.xml", odd)]);
        using var archive = h.Open(path);
        var snapshot = await archive.ReadRawTagBytesAsync("cr", CancellationToken.None);
        await archive.WriteTagsAsync(Meta("Changed"), ["cr"], NoApply, CancellationToken.None);
        Assert.NotEqual(snapshot, await archive.ReadRawTagBytesAsync("cr", CancellationToken.None));

        var restore = await archive.WriteRawTagsAsync("cr", snapshot, NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, restore.Status);
        Assert.Equal(odd, await archive.ReadRawTagBytesAsync("cr", CancellationToken.None));

        var invalid = Encoding.UTF8.GetBytes("this is not xml at all");
        Assert.Equal(OperationStatus.Success, (await archive.WriteRawTagsAsync("cr", invalid, NoApply, CancellationToken.None)).Status);
        Assert.Equal(invalid, await archive.ReadRawTagBytesAsync("cr", CancellationToken.None));

        var removed = await archive.WriteRawTagsAsync("cr", null, NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, removed.Status);
        Assert.Null(await archive.ReadRawTagBytesAsync("cr", CancellationToken.None));
        Assert.Equal("unchanged", (await archive.WriteRawTagsAsync("cr", null, NoApply, CancellationToken.None)).Detail);
    }

    [Fact]
    public async Task WriteRawTagsHonoursExpectedVersion()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        using var archive = h.Open(path);
        var stale = new FileVersion(1, DateTime.UtcNow);
        var result = await archive.WriteRawTagsAsync("cr", [1, 2], new WriteTagsOptions { ExpectedVersion = stale }, CancellationToken.None);
        Assert.Equal("modified-externally", result.Detail);
        Assert.Null(await archive.ReadRawTagBytesAsync("cr", CancellationToken.None));
    }

    [Fact]
    public async Task ReadOnlyRootSkipsWritingButStillAllowsReading()
    {
        using var h = new Harness(readOnlyRoot: true);
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        using var archive = h.Open(path);
        var caps = archive.GetCapabilities();
        Assert.True(caps.CanRead);
        Assert.False(caps.CanWriteTags);
        Assert.False(caps.CanRename);
        Assert.NotNull(caps.ReadOnlyReason);
        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        Assert.Contains("a.cbz", result.Message);
        Assert.True((await archive.ReadPageAsync(0, CancellationToken.None)).Success);
    }

    [Fact]
    public async Task ReadOnlyFileAttributeSkipsWriting()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var archive = h.Open(path);
            Assert.False(archive.GetCapabilities().CanWriteTags);
            Assert.Equal(OperationStatus.Skipped, (await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None)).Status);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task CorruptZipIsAReadFailureNotAnEmptyArchive_B32()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 3);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..(bytes.Length - 40)]);
        using var archive = h.Open(path);
        var caps = archive.GetCapabilities();
        Assert.False(caps.CanRead);
        Assert.NotNull(caps.UnsupportedReason);
        Assert.False(archive.SeemsToBeAComicArchive());
        Assert.True(caps.CanRename);
        Assert.Throws<ArchiveReadException>(() => archive.GetPageNames());
        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
    }

    [Fact]
    public async Task UnknownFileHasNoArchiverAndIsUnsupported()
    {
        using var h = new Harness();
        var path = h.Root.Touch("notes.txt", "hello");
        using var archive = h.Open(path);
        Assert.Equal(ArchiveFormat.Unknown, archive.Format);
        Assert.Equal("Unknown", archive.FormatName);
        Assert.False(archive.GetCapabilities().CanRead);
        Assert.False(archive.SeemsToBeAComicArchive());
        Assert.Empty(archive.GetPageNames());
        Assert.Equal(0, archive.PageCount);
        Assert.Equal("", archive.GetComment());
        Assert.False(archive.HasTags("cr"));
        Assert.Equal(OperationStatus.Unsupported, (await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None)).Status);
        Assert.False((await archive.ReadPageAsync(0, CancellationToken.None)).Success);
    }

    [Fact]
    public async Task RarWithoutAnOpenableArchiverIsUnsupportedButRenamable()
    {
        using var h = new Harness();
        File.Copy(TestData.PathOf("fake_cbr.cbr"), h.Root.P("x.cbr"));
        using var archive = h.Open(h.Root.P("x.cbr"));
        Assert.Equal(ArchiveFormat.Rar, archive.Format);
        var caps = archive.GetCapabilities();
        Assert.False(caps.CanRead);
        Assert.True(caps.CanRename);
        Assert.Equal(OperationStatus.Unsupported, (await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task RarNeedsConversionToWrite()
    {
        var rar = Substitute.For<IArchiver>();
        rar.Format.Returns(ArchiveFormat.Rar);
        rar.Name.Returns("RAR");
        rar.SupportsFiles.Returns(true);
        rar.IsWritable.Returns(false);
        rar.ReadOnlyReason.Returns("RAR cannot be written; convert to CBZ/CB7");
        rar.GetEntryNames().Returns(["001.jpg", "002.jpg"]);
        var factory = Substitute.For<IArchiverFactory>();
        factory.Formats.Returns(new HashSet<ArchiveFormat> { ArchiveFormat.Rar, ArchiveFormat.SevenZip });
        factory.Open(Arg.Any<string>(), Arg.Any<ArchiveFormat>()).Returns(rar);

        using var h = new Harness(extraFactories: [factory]);
        File.Copy(TestData.PathOf("fake_cbr.cbr"), h.Root.P("x.cbr"));
        using var archive = h.Open(h.Root.P("x.cbr"));
        var caps = archive.GetCapabilities();
        Assert.True(caps.CanRead);
        Assert.False(caps.CanWriteTags);
        Assert.True(caps.NeedsConversionToWrite);
        Assert.Equal(2, archive.PageCount);
        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("needs-conversion", result.Detail);
        Assert.Equal(OperationStatus.Unsupported, (await archive.WriteRawTagsAsync("cr", [1], NoApply, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task FailingArchiverFactoryDoesNotMakeOpenThrow()
    {
        var factory = Substitute.For<IArchiverFactory>();
        factory.Formats.Returns(new HashSet<ArchiveFormat> { ArchiveFormat.Rar });
        factory.Open(Arg.Any<string>(), Arg.Any<ArchiveFormat>()).Returns(_ => throw new NotImplementedException("7-Zip"));
        using var h = new Harness(extraFactories: [factory]);
        File.Copy(TestData.PathOf("fake_cbr.cbr"), h.Root.P("x.cbr"));
        using var archive = h.Open(h.Root.P("x.cbr"));
        Assert.False(archive.GetCapabilities().CanRead);
        Assert.Contains("7-Zip", archive.GetCapabilities().UnsupportedReason);
        Assert.Equal(OperationStatus.Unsupported, (await archive.RemoveTagsAsync(["cr"], CancellationToken.None)).Status);
    }

    [Fact]
    public async Task EncryptedZipIsPasswordProtectedUnsupported()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        var bytes = File.ReadAllBytes(path);
        var cd = BitConverter.ToInt32(bytes, bytes.Length - 22 + 16);
        bytes[cd + 8] |= 1;
        File.WriteAllBytes(path, bytes);
        using var archive = h.Open(path);
        Assert.False(archive.GetCapabilities().CanRead);
        Assert.Contains("password", archive.GetCapabilities().UnsupportedReason);
        Assert.Equal(OperationStatus.Unsupported, (await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ConcurrentWritesAreSerialisedByThePathLock_KIREQ12()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 5);
        var tasks = Enumerable.Range(0, 6).Select(async i =>
        {
            using var archive = h.Open(path);
            return await archive.WriteTagsAsync(Meta("S" + i), ["cr"], NoApply, CancellationToken.None);
        }).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.Equal(OperationStatus.Success, r.Status));
        using var check = new ZipArchiver(path);
        Assert.Equal(6, check.GetEntryNames().Count);
        Assert.Single(check.GetEntryNames(), n => n == "ComicInfo.xml");
        Assert.Equal(6, h.Published.Count);
    }

    [Fact]
    public async Task CancelledWriteReportsCancelledAndKeepsTheFile()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 2);
        var original = File.ReadAllBytes(path);
        using var archive = h.Open(path);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await archive.WriteTagsAsync(Meta("X"), ["cr"], NoApply, cts.Token);
        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task PreserveLastWriteTimeOptionIsHonoured()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1);
        var stamp = new DateTime(2018, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);
        using var archive = h.Open(path);
        await archive.WriteTagsAsync(Meta("X"), ["cr"], new WriteTagsOptions { ApplyArchiveInfo = false, PreserveLastWriteTime = true }, CancellationToken.None);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void ScannerPageAndCommentAreAvailable()
    {
        using var h = new Harness();
        var entries = Enumerable.Range(1, 9).Select(i => ($"{i:00}.png", ZipFixtures.Png(10, 10))).Append(("zzz_scan.png", ZipFixtures.Png(10, 10)));
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), entries);
        ZipFixtures.SetRawComment(path, Encoding.UTF8.GetBytes("a comment"));
        using var archive = h.Open(path);
        Assert.Equal(9, archive.GetScannerPageIndex());
        Assert.Equal("a comment", archive.GetComment());
    }

    // ---- archive info (page sizes, hash) ----

    [Fact]
    public async Task ArchiveInfoMeasuresPagesAndHashesTheFileAndIsCached_SRC13()
    {
        using var h = new Harness();
        var path = ZipFixtures.BuildPages(h.Root.P("a.cbz"), 3);
        using var archive = h.Open(path);
        var info = await archive.GetArchiveInfoAsync(new ArchiveInfoOptions { HashAlgorithm = "SHA256" }, CancellationToken.None);
        Assert.Equal(3, info.Pages.Count);
        Assert.Equal(101, info.Pages[0].Width);
        Assert.Equal(151, info.Pages[0].Height);
        Assert.Equal(ZipFixtures.Png(102, 152, 400).Length, info.Pages[1].ByteSize);
        Assert.All(info.Pages, p => Assert.Null(p.Error));
        Assert.NotNull(info.OriginalHash);
        Assert.Equal("sha256", info.OriginalHash!.Name);
        using var sha = System.Security.Cryptography.SHA256.Create();
        Assert.Equal(Convert.ToHexStringLower(sha.ComputeHash(File.ReadAllBytes(path))), info.OriginalHash.Hash);
        Assert.Same(info, await archive.GetArchiveInfoAsync(new ArchiveInfoOptions { HashAlgorithm = "sha256" }, CancellationToken.None));
    }

    [Fact]
    public async Task ArchiveInfoMarksUnreadablePagesWithoutPlaceholderValues_B20()
    {
        using var h = new Harness();
        var path = ZipFixtures.Build(h.Root.P("a.cbz"), [("001.png", ZipFixtures.Png(10, 20, 3000)), ("002.png", ZipFixtures.Png(30, 40, 3000))], System.IO.Compression.CompressionLevel.NoCompression);
        var second = ZipFixtures.Directory(path).Entries[1];
        var bytes = File.ReadAllBytes(path);
        bytes[second.LocalHeaderOffset + 30 + second.RawName.Length + 200] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        using var archive = h.Open(path);
        var info = await archive.GetArchiveInfoAsync(new ArchiveInfoOptions(), CancellationToken.None);
        Assert.Equal(10, info.Pages[0].Width);
        Assert.Equal(3024, info.Pages[0].ByteSize);
        Assert.Null(info.Pages[0].Error);
        Assert.NotNull(info.Pages[1].Error);
        Assert.Null(info.Pages[1].ByteSize);
        Assert.Null(info.Pages[1].Width);
        Assert.Null(info.Pages[1].Height);
        Assert.Contains(info.Warnings, w => w.Contains("002.png"));
    }

    [Fact]
    public async Task UnsupportedHashAlgorithmGivesAWarningInsteadOfSilence()
    {
        using var h = new Harness();
        using var archive = h.Open(ZipFixtures.BuildPages(h.Root.P("a.cbz"), 1));
        var info = await archive.GetArchiveInfoAsync(new ArchiveInfoOptions { HashAlgorithm = "blake2b", CalculatePageSizes = false }, CancellationToken.None);
        Assert.Null(info.OriginalHash);
        Assert.Contains(info.Warnings, w => w.Contains("blake2b"));
    }

    // ---- folder archives ----

    [Fact]
    public async Task FolderArchiveWritesComicInfoAndSkipsHashing_B12()
    {
        using var h = new Harness();
        Directory.CreateDirectory(h.Root.P("Comic"));
        File.WriteAllBytes(h.Root.P("Comic/001.png"), ZipFixtures.Png(10, 10));
        File.WriteAllBytes(h.Root.P("Comic/002.png"), ZipFixtures.Png(20, 10));
        using var archive = h.Open(h.Root.P("Comic"));
        Assert.Equal(ArchiveFormat.Folder, archive.Format);
        Assert.Equal(2, archive.PageCount);
        Assert.True(archive.GetCapabilities().CanWriteTags);
        var result = await archive.WriteTagsAsync(Meta("F"), ["cr"], NoApply, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(File.Exists(h.Root.P("Comic/ComicInfo.xml")));
        Assert.True(archive.HasTags("cr"));
        Assert.Equal(2, archive.PageCount);
        var info = await archive.GetArchiveInfoAsync(new ArchiveInfoOptions { HashAlgorithm = "sha256" }, CancellationToken.None);
        Assert.Null(info.OriginalHash);
        Assert.Empty(info.Warnings);
        Assert.Equal(20, info.Pages[1].Width);
        Assert.Equal(OperationStatus.Success, (await archive.RemoveTagsAsync(["cr"], CancellationToken.None)).Status);
        Assert.False(File.Exists(h.Root.P("Comic/ComicInfo.xml")));
    }
}
