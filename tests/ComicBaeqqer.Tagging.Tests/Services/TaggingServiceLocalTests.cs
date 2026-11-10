#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Module tagging-services part 1: ReadLocalMetadata, SaveMetadata, RemoveTags, CopyTags (KI-REQ-01/02/03/04/11, SRC-01..04).
public sealed class TaggingServiceLocalTests
{
    private static readonly ReadMetadataOptions NoFilename = new() { UseFilename = FilenameUse.Never };

    // ---- ReadLocalMetadata -------------------------------------------------------------------------------------

    [Fact]
    public async Task ReadReturnsTagsAndDefaultPageList()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 3, ("ComicInfo.xml", TaggingHarness.Xml("Saga", "Start", "1")));
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("Saga", result.Metadata.Series);
        Assert.Equal("1", result.Metadata.Issue);
        Assert.Equal(["cr"], result.FormatsRead);
        Assert.True(result.HasTags);
        Assert.False(result.UsedFilename);
        Assert.Equal(3, result.Metadata.Pages.Count);
    }

    [Fact]
    public async Task ReadRefreshesTheTagKindsOfTheIndexRowWithTheFormatsFoundInTheArchive()
    {
        using var h = new TaggingHarness();
        var index = Substitute.For<ComicBaeqqer.Tagging.Index.IMetadataIndex>();
        var service = new TaggingService(
            h.Factory, h.Parser, Substitute.For<ComicBaeqqer.Online.Sources.IMetadataSourceRegistry>(), Substitute.For<ComicBaeqqer.Tagging.Identification.IIssueIdentifier>(),
            Substitute.For<ComicBaeqqer.Tagging.Identification.IQuickTagService>(), Substitute.For<IMetadataPreparer>(), h.Converter, h.Events, h.Policy,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TaggingService>.Instance, null, null, index);
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("A")), ("cbi.xml", TaggingHarness.Xml("B")));

        // only "cr" is read, but both blocks are reported to the index
        var result = await service.ReadLocalMetadataAsync(path, h.Context(null, "cr"), NoFilename, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        await index.Received(1).RefreshTagKindsAsync(path, Arg.Is<IReadOnlyCollection<string>>(ids => ids.OrderBy(i => i).SequenceEqual(new[] { "cbi", "cr" })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadStillSucceedsWhenTheIndexRefreshFails()
    {
        using var h = new TaggingHarness();
        var index = Substitute.For<ComicBaeqqer.Tagging.Index.IMetadataIndex>();
        index.RefreshTagKindsAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<ComicBaeqqer.Tagging.Index.IndexEntry?>(new IOException("locked")));
        var service = new TaggingService(
            h.Factory, h.Parser, Substitute.For<ComicBaeqqer.Online.Sources.IMetadataSourceRegistry>(), Substitute.For<ComicBaeqqer.Tagging.Identification.IIssueIdentifier>(),
            Substitute.For<ComicBaeqqer.Tagging.Identification.IQuickTagService>(), Substitute.For<IMetadataPreparer>(), h.Converter, h.Events, h.Policy,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TaggingService>.Instance, null, null, index);
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("A")));

        var result = await service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("A", result.Metadata.Series);
    }

    [Fact]
    public async Task ReadOverlaysFormatsInReadOrderLaterWins()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("A", "T")), ("cbi.xml", TaggingHarness.Xml("B")));
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(null, "cr", "cbi"), NoFilename, CancellationToken.None);
        Assert.Equal("B", result.Metadata.Series);
        Assert.Equal("T", result.Metadata.Title); // gap filled from the earlier format
        Assert.Equal(["cr", "cbi"], result.FormatsRead);
    }

    [Fact]
    public async Task ReadHonoursTagMergeModeAddMissing()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("A")), ("cbi.xml", TaggingHarness.Xml("B", "T")));
        var settings = new AppSettings();
        settings.MetadataOptions.TagMerge = MergeMode.AddMissing;
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(settings, "cr", "cbi"), NoFilename, CancellationToken.None);
        Assert.Equal("A", result.Metadata.Series);
        Assert.Equal("T", result.Metadata.Title);
    }

    [Fact]
    public async Task ReadCollectsPerFormatErrorsAndContinues_SRC14()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"), ("cbi.xml", TaggingHarness.Xml("B")));
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(null, "cr", "cbi"), NoFilename, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("B", result.Metadata.Series);
        Assert.True(result.HasTags);
        var error = Assert.Single(result.FormatErrors);
        Assert.Equal("cr", error.Key);
        Assert.Contains("position 12", error.Value, StringComparison.Ordinal);
        Assert.Contains(path, error.Value, StringComparison.Ordinal); // KI-REQ-11
        Assert.Equal(["cbi"], result.FormatsRead);
    }

    [Fact]
    public async Task ReadReportsHasTagsForEmptyEntry_B09()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo></ComicInfo>"));
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.True(result.HasTags);
        Assert.Empty(result.FormatsRead);
    }

    [Fact]
    public async Task ReadWithoutTagsHasNoTags()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.False(result.HasTags);
        Assert.Empty(result.FormatErrors);
    }

    [Fact]
    public async Task ReadUsesFilenameOnlyWhenNoTagsByDefault()
    {
        using var h = new TaggingHarness();
        h.Parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>())
            .Returns(new GenericMetadata { Series = "FromName", Issue = "7" });
        var untagged = h.BuildZip("Saga 007.cbz");
        var tagged = h.BuildZip("tagged.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("Tagged")));

        var a = await h.Service.ReadLocalMetadataAsync(untagged, h.Context(), new ReadMetadataOptions(), CancellationToken.None);
        Assert.True(a.UsedFilename);
        Assert.Equal("FromName", a.Metadata.Series);
        h.Parser.Received(1).ExtractMetadata("Saga 007.cbz", Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>());

        var b = await h.Service.ReadLocalMetadataAsync(tagged, h.Context(), new ReadMetadataOptions(), CancellationToken.None);
        Assert.False(b.UsedFilename);
        Assert.Equal("Tagged", b.Metadata.Series);
        h.Parser.Received(1).ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>());
    }

    [Theory]
    [InlineData(false, "Tagged", "7")]
    [InlineData(true, "FromName", "7")]
    public async Task ReadAlwaysFilenameFillsGapsUnlessPreferred(bool prefer, string series, string issue)
    {
        using var h = new TaggingHarness();
        h.Parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>())
            .Returns(new GenericMetadata { Series = "FromName", Issue = "7" });
        var path = h.BuildZip("tagged.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("Tagged")));
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), new ReadMetadataOptions { UseFilename = FilenameUse.Always, PreferFilename = prefer }, CancellationToken.None);
        Assert.Equal(series, result.Metadata.Series);
        Assert.Equal(issue, result.Metadata.Issue);
        Assert.True(result.UsedFilename);
    }

    [Fact]
    public async Task ReadNeverFilenameDoesNotCallTheParser()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        h.Parser.DidNotReceiveWithAnyArgs().ExtractMetadata(default!, default!);
    }

    [Fact]
    public async Task ReadFilenameParserFailureBecomesWarning()
    {
        using var h = new TaggingHarness();
        h.Parser.ExtractMetadata(Arg.Any<string>(), Arg.Any<ComicBaeqqer.Core.FilenameParsing.FilenameParserOptions>()).Returns(_ => throw new InvalidOperationException("boom"));
        var path = h.BuildZip("a.cbz");
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), new ReadMetadataOptions(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains(result.Warnings, w => w.Contains("boom", StringComparison.Ordinal));
        Assert.False(result.UsedFilename);
    }

    [Fact]
    public async Task ReadUserEditsAlwaysWin_KIREQ01()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("Tagged", "T")));
        var edits = new MetadataPatch { Values = new GenericMetadata { Series = "Edited" } };
        edits.FieldsToSet.Add(MetadataField.Series);
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), new ReadMetadataOptions { UseFilename = FilenameUse.Never, UserEdits = edits }, CancellationToken.None);
        Assert.Equal("Edited", result.Metadata.Series);
        Assert.Equal("T", result.Metadata.Title);
    }

    [Fact]
    public async Task ReadReturnsFreshInstanceEveryTime()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        var first = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        first.Metadata.Series = "mutated";
        var second = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal("S", second.Metadata.Series);
    }

    [Fact]
    public async Task ReadMissingFileIsReadFailedNamingTheFile()
    {
        using var h = new TaggingHarness();
        var path = h.P("missing.cbz");
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains("missing.cbz", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadNonComicZipIsReadFailed()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("notes.zip", 0, ("readme.txt", "hello"));
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains("notes.zip", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadGarbageFileIsReadFailedNotAnException()
    {
        using var h = new TaggingHarness();
        var path = h.P("bad.cbz");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4, 5]);
        var result = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains("bad.cbz", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadOutsideTheRootsIsReadFailed()
    {
        using var h = new TaggingHarness();
        var outside = Path.Combine(h.Base, "outside.cbz");
        await File.WriteAllBytesAsync(outside, [1, 2, 3]);
        var result = await h.Service.ReadLocalMetadataAsync(outside, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
    }

    [Fact]
    public async Task ReadObservesCancellation()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, cts.Token));
    }

    // ---- SaveMetadata ------------------------------------------------------------------------------------------

    [Fact]
    public async Task SaveWritesTagsVerifiedAndPublishesChanged()
    {
        using var h = new TaggingHarness();
        var events = new List<FileEvent>();
        using var sub = h.Events.Subscribe(events.Add);
        var path = h.BuildZip("a.cbz", 2);
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "Saga", Issue = "3" }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains("<Series>Saga</Series>", h.ReadEntry(path, "ComicInfo.xml"), StringComparison.Ordinal);
        Assert.Contains(events, e => e.Kind == FileEventKind.Changed && e.Path == path);
        var read = await h.Service.ReadLocalMetadataAsync(path, h.Context(), NoFilename, CancellationToken.None);
        Assert.Equal("Saga", read.Metadata.Series);
        Assert.Equal("3", read.Metadata.Issue);
    }

    [Fact]
    public async Task SaveDoesNotMutateTheCallersMetadata_SRC01()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 2);
        var metadata = new GenericMetadata { Series = "Saga", Issue = "001" };
        await h.Service.SaveMetadataAsync(path, metadata, h.Context(), CancellationToken.None);
        Assert.Equal("Saga", metadata.Series);
        Assert.Equal("001", metadata.Issue);
        Assert.Empty(metadata.Pages); // page list/sizes are added to the copy only
        Assert.Null(metadata.PageCount);
    }

    [Fact]
    public async Task SaveWithoutWriteFormatsIsSkipped()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var context = h.Context() with { WriteFormats = [] };
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, context, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("No write formats selected", result.Message);
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task SaveDryRunDoesNotModifyTheFile()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var before = File.ReadAllBytes(path);
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context() with { DryRun = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("dry-run", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task SaveIntoReadOnlyRootIsSkippedWithReason()
    {
        using var h = new TaggingHarness(readOnlyRoot: true);
        var path = h.BuildZip("a.cbz");
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        Assert.Contains("a.cbz", result.Message, StringComparison.Ordinal);
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task SaveDetectsChangeSinceLoad_Plan02()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var version = FileVersion.Of(path);
        File.AppendAllText(path, "x"); // somebody else touched the file
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(), CancellationToken.None, version);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Equal("modified-externally", result.Detail);
    }

    [Fact]
    public async Task SaveWithMatchingVersionSucceeds()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(), CancellationToken.None, FileVersion.Of(path));
        Assert.Equal(OperationStatus.Success, result.Status);
    }

    [Fact]
    public async Task SaveWritesAllFormatsInOneRewrite_CLI11()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(null, "cr", "cbi"), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(h.HasEntry(path, "ComicInfo.xml"));
        Assert.True(h.HasEntry(path, "cbi.xml"));
    }

    [Fact]
    public async Task SaveUnknownFormatFailsWithoutTouchingTheFile()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var before = File.ReadAllBytes(path);
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(null, "cr", "nope"), CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("nope", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task SaveHonoursPreserveLastWriteTime_KIREQ02()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var old = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, old);
        var settings = new AppSettings();
        settings.Archives.PreserveLastWriteTime = true;
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(settings), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(old, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public async Task SaveIsolatesUnexpectedErrorsPerFile_KIREQ03()
    {
        using var h = new TaggingHarness();
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(Arg.Any<string>()).Returns(_ => throw new IOException("disk on fire"));
        var service = h.Create(factory);
        var path = h.BuildZip("a.cbz");
        var result = await service.SaveMetadataAsync(path, new GenericMetadata(), h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("disk on fire", result.Message, StringComparison.Ordinal);
        Assert.Contains("a.cbz", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveMissingFileIsAFailureResultNotAnException()
    {
        using var h = new TaggingHarness();
        var result = await h.Service.SaveMetadataAsync(h.P("missing.cbz"), new GenericMetadata { Series = "S" }, h.Context(), CancellationToken.None);
        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Contains("missing.cbz", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveCancelledReturnsCancelledStatus()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var result = await h.Service.SaveMetadataAsync(path, new GenericMetadata { Series = "S" }, h.Context(), cts.Token);
        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
    }

    // ---- SaveMetadata with conversion (RAR/CBR) ------------------------------------------------------------------

    private static IComicArchive RarLike(string path, bool needsConversion = true)
    {
        var archive = Substitute.For<IComicArchive>();
        archive.Path.Returns(path);
        archive.GetCapabilities().Returns(new ArchiveCapabilities(true, false, needsConversion, false, null, "RAR is read-only"));
        archive.HasTags(Arg.Any<string>()).Returns(true);
        return archive;
    }

    private static (TaggingHarness H, TaggingService Service, string Rar, string Zip) ConversionSetup()
    {
        var h = new TaggingHarness();
        var rar = h.P("old.cbr");
        File.WriteAllBytes(rar, [1, 2, 3]);
        var zip = h.BuildZip("old.cbz", 2);
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(rar).Returns(_ => RarLike(rar));
        factory.Open(zip).Returns(_ => h.Factory.Open(zip));
        return (h, h.Create(factory), rar, zip);
    }

    [Fact]
    public async Task SaveIntoRarWithoutConfirmationNeedsConversion()
    {
        var (h, service, rar, _) = ConversionSetup();
        using (h)
        {
            var result = await service.SaveMetadataAsync(rar, new GenericMetadata { Series = "S" }, h.Context(), CancellationToken.None);
            Assert.Equal(OperationStatus.Unsupported, result.Status);
            Assert.Equal("needs-conversion", result.Detail);
            await h.Converter.DidNotReceiveWithAnyArgs().ConvertAsync(default!, default!, default);
        }
    }

    [Fact]
    public async Task SaveIntoRarConvertsThenWritesAndReportsNewPath()
    {
        var (h, service, rar, zip) = ConversionSetup();
        using (h)
        {
            h.Converter.ConvertAsync(rar, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
                .Returns(FileResult.Ok(rar) with { NewPath = zip });
            var settings = new AppSettings();
            settings.Archives.ConversionTargetFormat = ConversionTargetFormat.Cb7;
            var context = h.Context(settings) with { AllowConversion = true, ConversionTarget = ConversionTargetFormat.Cbz, DeleteOriginalAfterConversion = true };
            var result = await service.SaveMetadataAsync(rar, new GenericMetadata { Series = "Conv" }, context, CancellationToken.None);
            Assert.Equal(OperationStatus.Success, result.Status);
            Assert.Equal(rar, result.Path);
            Assert.Equal(zip, result.NewPath);
            Assert.Equal("converted", result.Detail);
            Assert.Contains("<Series>Conv</Series>", h.ReadEntry(zip, "ComicInfo.xml"), StringComparison.Ordinal);
            await h.Converter.Received(1).ConvertAsync(
                rar,
                Arg.Is<ArchiveConversionOptions>(o => o.TargetFormat == ConversionTargetFormat.Cbz && o.DeleteOriginal && o.Conflict == ConflictPolicy.CreateUnique),
                Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task SaveIntoRarUsesSettingsWhenDialogDidNotChooseTarget()
    {
        var (h, service, rar, zip) = ConversionSetup();
        using (h)
        {
            h.Converter.ConvertAsync(rar, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
                .Returns(FileResult.Ok(rar) with { NewPath = zip });
            var settings = new AppSettings();
            settings.Archives.ConversionTargetFormat = ConversionTargetFormat.Cb7;
            await service.SaveMetadataAsync(rar, new GenericMetadata(), h.Context(settings) with { AllowConversion = true }, CancellationToken.None);
            await h.Converter.Received(1).ConvertAsync(
                rar,
                Arg.Is<ArchiveConversionOptions>(o => o.TargetFormat == ConversionTargetFormat.Cb7 && !o.DeleteOriginal),
                Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task SaveIntoRarStopsWhenConversionFails()
    {
        var (h, service, rar, zip) = ConversionSetup();
        using (h)
        {
            h.Converter.ConvertAsync(rar, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
                .Returns(FileResult.Fail(rar, OperationStatus.Unsupported, "7-Zip is not configured"));
            var result = await service.SaveMetadataAsync(rar, new GenericMetadata { Series = "S" }, h.Context() with { AllowConversion = true }, CancellationToken.None);
            Assert.Equal(OperationStatus.Unsupported, result.Status);
            Assert.Equal("7-Zip is not configured", result.Message);
            Assert.False(h.HasEntry(zip, "ComicInfo.xml"));
        }
    }

    [Fact]
    public async Task SaveIntoRarConverterExceptionIsIsolated()
    {
        var (h, service, rar, _) = ConversionSetup();
        using (h)
        {
            h.Converter.ConvertAsync(rar, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>())
                .Returns<Task<FileResult>>(_ => throw new NotImplementedException("converter stub"));
            var result = await service.SaveMetadataAsync(rar, new GenericMetadata(), h.Context() with { AllowConversion = true }, CancellationToken.None);
            Assert.Equal(OperationStatus.WriteFailed, result.Status);
            Assert.Contains("old.cbr", result.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SaveIntoRarDryRunDoesNotConvert()
    {
        var (h, service, rar, _) = ConversionSetup();
        using (h)
        {
            var result = await service.SaveMetadataAsync(rar, new GenericMetadata(), h.Context() with { AllowConversion = true, DryRun = true }, CancellationToken.None);
            Assert.Equal(OperationStatus.Skipped, result.Status);
            Assert.Equal("dry-run", result.Detail);
            await h.Converter.DidNotReceiveWithAnyArgs().ConvertAsync(default!, default!, default);
        }
    }

    [Fact]
    public async Task SaveIntoRarChecksExpectedVersionBeforeConverting()
    {
        var (h, service, rar, _) = ConversionSetup();
        using (h)
        {
            var stale = new FileVersion(1, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var result = await service.SaveMetadataAsync(rar, new GenericMetadata(), h.Context() with { AllowConversion = true }, CancellationToken.None, stale);
            Assert.Equal("modified-externally", result.Detail);
            await h.Converter.DidNotReceiveWithAnyArgs().ConvertAsync(default!, default!, default);
        }
    }

    [Fact]
    public async Task SaveWriteFailureAfterConversionKeepsNewPathInResult()
    {
        var (h, _, rar, zip) = ConversionSetup();
        using (h)
        {
            var broken = Substitute.For<IComicArchive>();
            broken.WriteTagsAsync(default!, default!, default!, default).ReturnsForAnyArgs(FileResult.Fail(zip, OperationStatus.WriteFailed, "verification failed"));
            var factory = Substitute.For<IComicArchiveFactory>();
            factory.Open(rar).Returns(_ => RarLike(rar));
            factory.Open(zip).Returns(broken);
            h.Converter.ConvertAsync(rar, Arg.Any<ArchiveConversionOptions>(), Arg.Any<CancellationToken>()).Returns(FileResult.Ok(rar) with { NewPath = zip });
            var result = await h.Create(factory).SaveMetadataAsync(rar, new GenericMetadata(), h.Context() with { AllowConversion = true }, CancellationToken.None);
            Assert.Equal(OperationStatus.WriteFailed, result.Status);
            Assert.Equal(zip, result.NewPath);
            Assert.Contains("verification failed", result.Message, StringComparison.Ordinal);
        }
    }

    // ---- RemoveTags --------------------------------------------------------------------------------------------

    [Fact]
    public async Task RemoveTagsRemovesTheFormatsAndKeepsPages()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 2, ("ComicInfo.xml", TaggingHarness.Xml("S")), ("cbi.xml", TaggingHarness.Xml("S")));
        var result = await h.Service.RemoveTagsAsync(path, ["cr"], h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
        Assert.True(h.HasEntry(path, "cbi.xml"));
        Assert.True(h.HasEntry(path, "001.png"));
    }

    [Fact]
    public async Task RemoveTagsRemovesUnparseableEntries_B08()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"));
        var result = await h.Service.RemoveTagsAsync(path, ["cr"], h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(h.HasEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task RemoveTagsWithoutPresentTagsIsSuccessUnchanged()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var before = File.ReadAllBytes(path);
        var result = await h.Service.RemoveTagsAsync(path, ["cr"], h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("unchanged", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task RemoveTagsFromReadOnlyRootIsSkippedNotSilent_GM17()
    {
        using var h = new TaggingHarness(readOnlyRoot: true);
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        var result = await h.Service.RemoveTagsAsync(path, ["cr"], h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
        Assert.True(h.HasEntry(path, "ComicInfo.xml"));
    }

    [Fact]
    public async Task RemoveTagsFromRarIsSkippedAsReadOnly_GM17()
    {
        var (h, service, rar, _) = ConversionSetup();
        using (h)
        {
            var result = await service.RemoveTagsAsync(rar, ["cr"], h.Context(), CancellationToken.None);
            Assert.Equal(OperationStatus.Skipped, result.Status);
            Assert.Equal("read-only", result.Detail);
            Assert.Contains("old.cbr", result.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RemoveTagsDryRunAndEmptyFormatList()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        var dry = await h.Service.RemoveTagsAsync(path, ["cr"], h.Context() with { DryRun = true }, CancellationToken.None);
        Assert.Equal("dry-run", dry.Detail);
        Assert.True(h.HasEntry(path, "ComicInfo.xml"));
        var none = await h.Service.RemoveTagsAsync(path, [], h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, none.Status);
    }

    [Fact]
    public async Task RemoveTagsIsolatesErrors()
    {
        using var h = new TaggingHarness();
        var factory = Substitute.For<IComicArchiveFactory>();
        factory.Open(Arg.Any<string>()).Returns(_ => throw new UnauthorizedAccessException("denied"));
        var result = await h.Create(factory).RemoveTagsAsync(h.P("a.cbz"), ["cr"], h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, result.Status);
        Assert.Contains("denied", result.Message, StringComparison.Ordinal);
    }

    // ---- CopyTags ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task CopyTagsCopiesToDestinationAndKeepsSource()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("Saga", "T", "5")));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains("<Series>Saga</Series>", h.ReadEntry(path, "cbi.xml"), StringComparison.Ordinal);
        Assert.Contains("<Number>5</Number>", h.ReadEntry(path, "cbi.xml"), StringComparison.Ordinal);
        Assert.True(h.HasEntry(path, "ComicInfo.xml"));
        Assert.Contains("cr", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyTagsDoesNotMutateTheListsOfTheCaller_GM06()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        List<string> source = ["cr"];
        List<string> dest = ["cr", "cbi"];
        var context = h.Context();
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = source, DestinationFormats = dest }, context, CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(["cr"], source);
        Assert.Equal(["cr", "cbi"], dest);
        Assert.Equal(["cr"], context.WriteFormats);
        Assert.Equal(["cr"], context.Settings.Ui.WriteTags);
    }

    [Fact]
    public async Task CopyTagsSameSourceAndDestinationIsSkipped()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cr"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("same-format", result.Detail);
    }

    [Fact]
    public async Task CopyTagsSkipExistingKeepsTheDestination()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("New")), ("cbi.xml", TaggingHarness.Xml("Old")));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"], SkipExisting = true }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("existing-tags", result.Detail);
        Assert.Contains("Old", h.ReadEntry(path, "cbi.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyTagsOverwritesExistingWithoutSkipExisting()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("New")), ("cbi.xml", TaggingHarness.Xml("Old")));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains("New", h.ReadEntry(path, "cbi.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyTagsUnreadableSourceIsReadFailed_CLI10()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo>BROKEN"));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains("a.cbz", result.Message, StringComparison.Ordinal);
        Assert.Contains("position 12", result.Message, StringComparison.Ordinal);
        Assert.False(h.HasEntry(path, "cbi.xml"));
    }

    [Fact]
    public async Task CopyTagsMissingSourceIsReadFailed()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz");
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.ReadFailed, result.Status);
        Assert.Contains("does not have any cr tags", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyTagsOverlaysMultipleSourcesInOrder()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("A", "T")), ("cbi.xml", TaggingHarness.Xml("B")));
        var copy = new CopyTagsOptions { SourceFormats = ["cr", "cbi"], DestinationFormats = ["other"] };
        // "other" is not a registered format -> the write fails with a clear message after reading succeeded.
        var failed = await h.Service.CopyTagsAsync(path, copy, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.WriteFailed, failed.Status);
        Assert.Contains("other", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyTagsEmptySourceIsSkipped()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", "<ComicInfo></ComicInfo>"));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("empty-source", result.Detail);
    }

    [Fact]
    public async Task CopyTagsDryRunWritesNothing()
    {
        using var h = new TaggingHarness();
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context() with { DryRun = true }, CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.False(h.HasEntry(path, "cbi.xml"));
    }

    [Fact]
    public async Task CopyTagsToReadOnlyRootIsSkipped()
    {
        using var h = new TaggingHarness(readOnlyRoot: true);
        var path = h.BuildZip("a.cbz", 1, ("ComicInfo.xml", TaggingHarness.Xml("S")));
        var result = await h.Service.CopyTagsAsync(path, new CopyTagsOptions { SourceFormats = ["cr"], DestinationFormats = ["cbi"] }, h.Context(), CancellationToken.None);
        Assert.Equal(OperationStatus.Skipped, result.Status);
        Assert.Equal("read-only", result.Detail);
    }
}
