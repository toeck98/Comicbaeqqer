#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Library;

// Plan 15 15.5 (package B1): format suffix (TPB / One-Shot / Annual / Digital) on the series tag when filing, items (21) and (22).
public sealed class FormatSuffixTests
{
    // ---- pure helpers ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TPB", FormatKind.Tpb)]
    [InlineData("Trade Paperback", FormatKind.Tpb)]
    [InlineData("trade-paper-back", FormatKind.Tpb)]
    [InlineData("Hardcover", FormatKind.Tpb)]
    [InlineData("One-Shot", FormatKind.OneShot)]
    [InlineData("one shot", FormatKind.OneShot)]
    [InlineData("Annual", FormatKind.Annual)]
    [InlineData("Series", FormatKind.None)]
    [InlineData("", FormatKind.None)]
    [InlineData(null, FormatKind.None)]
    public void FormatFieldIsComparedNormalised(string? format, FormatKind expected) => Assert.Equal(expected, FormatSuffix.FromFormatField(format));

    [Theory]
    [InlineData("Batman TPB.cbz", FormatKind.Tpb)]
    [InlineData("Batman - Trade Paperback 03.cbz", FormatKind.Tpb)]
    [InlineData("Batman One-Shot.cbz", FormatKind.OneShot)]
    [InlineData("Batman Annual 02.cbz", FormatKind.Annual)]
    [InlineData("Batman 001.cbz", FormatKind.None)]
    public void FileNamesAreScannedForTheFormatWord(string name, FormatKind expected) => Assert.Equal(expected, FormatSuffix.FromFileName(name));

    [Fact]
    public void VolumeWithoutAnIssueNumberInTheFileNameIsATpb()
    {
        Assert.Equal(FormatKind.Tpb, FormatSuffix.FromFileName("Batman Vol 2.cbz", volumeWithoutIssue: true));
        Assert.Equal(FormatKind.None, FormatSuffix.FromFileName("Batman Vol 2 #5.cbz", volumeWithoutIssue: false));
    }

    [Fact]
    public void ApplyAppendsTheSuffixesInOrderAndNeverTwice()
    {
        var library = new LibrarySettings();

        Assert.Equal("Batman (TPB)", FormatSuffix.Apply("Batman", FormatKind.Tpb, false, library));
        Assert.Equal("Batman (One-Shot)", FormatSuffix.Apply("Batman", FormatKind.OneShot, false, library));
        Assert.Equal("Batman (Annual)", FormatSuffix.Apply("Batman", FormatKind.Annual, false, library));
        Assert.Equal("Batman (TPB) (Digital)", FormatSuffix.Apply("Batman", FormatKind.Tpb, true, library));
        Assert.Equal("Batman (Digital)", FormatSuffix.Apply("Batman", FormatKind.None, true, library));
        Assert.Equal("Batman", FormatSuffix.Apply("Batman", FormatKind.None, false, library));

        // never double: the suffix text, or the word of the format, is already there
        Assert.Equal("Batman (TPB)", FormatSuffix.Apply("Batman (TPB)", FormatKind.Tpb, false, library));
        Assert.Equal("Batman TPB", FormatSuffix.Apply("Batman TPB", FormatKind.Tpb, false, library));
        Assert.Equal("Batman Annual", FormatSuffix.Apply("Batman Annual", FormatKind.Annual, false, library));
        Assert.Equal("Batman One Shot", FormatSuffix.Apply("Batman One Shot", FormatKind.OneShot, false, library));
        Assert.Equal("Batman (TPB) (Digital)", FormatSuffix.Apply("Batman (TPB) (Digital)", FormatKind.Tpb, true, library));
        Assert.Equal("Batman (TPB) (Digital)", FormatSuffix.Apply("Batman (TPB)", FormatKind.Tpb, true, library));
        Assert.Equal("Digital Devil Story (Digital)", FormatSuffix.Apply("Digital Devil Story", FormatKind.None, true, library));
    }

    [Fact]
    public void TheSuffixTextsAreConfigurableAndBlankMeansDefault()
    {
        var library = new LibrarySettings { SuffixTpb = "[Sammelband]", SuffixDigital = " ", SuffixAnnual = "" };

        Assert.Equal("Batman [Sammelband]", FormatSuffix.Apply("Batman", FormatKind.Tpb, false, library));
        Assert.Equal("Batman [Sammelband]", FormatSuffix.Apply("Batman [Sammelband]", FormatKind.Tpb, false, library));
        Assert.Equal("Batman (Annual)", FormatSuffix.Apply("Batman", FormatKind.Annual, false, library));
        Assert.Equal("Batman (Digital)", FormatSuffix.Apply("Batman", FormatKind.None, true, library));
    }

    [Fact]
    public void StripRemovesSeveralSuffixesAtTheEndOnly()
    {
        var library = new LibrarySettings { SuffixTpb = "[Sammelband]" };

        Assert.Equal("Batman", FormatSuffix.Strip("Batman (TPB) (Digital)", library));
        Assert.Equal("Batman", FormatSuffix.Strip("Batman [Sammelband]", library));
        Assert.Equal("Batman", FormatSuffix.Strip("Batman (One-Shot)", null));
        Assert.Equal("Batman Annual", FormatSuffix.Strip("Batman Annual (Annual)", library));
        Assert.Equal("Batman (TPB) Returns", FormatSuffix.Strip("Batman (TPB) Returns", library));
        Assert.Equal("(TPB)", FormatSuffix.Strip("(TPB)", library)); // never empty
        Assert.Equal("Batman (DE)", FormatSuffix.Strip("Batman (DE)", library));
    }

    [Fact]
    public void CleanTextDropsPathCharactersAndFallsBack()
    {
        Assert.Equal("(TPB)", FormatSuffix.CleanText("  (TPB) ", "x"));
        Assert.Equal("TPB", FormatSuffix.CleanText("/T\\P:B*", "x"));
        Assert.Equal("fallback", FormatSuffix.CleanText("///", "fallback"));
        Assert.Equal("fallback", FormatSuffix.CleanText(null, "fallback"));
    }

    // ---- item 22: the short form of the series name addition -------------------------------------------------------------------

    [Theory]
    [InlineData("(Digital)", "{series} (Digital)")]
    [InlineData("[DE]", "{series} [DE]")]
    [InlineData(" (DE)", "{series} (DE)")]
    [InlineData("-DE", "{series}-DE")]
    [InlineData("{series} (Digital)", "{series} (Digital)")]
    public void ShortFormWithBracketsIsAnAdditionWithASeparatingSpace(string input, string expected) => Assert.Equal(expected, SeriesNameTemplate.Normalize(input));

    [Fact]
    public void ShortFormWithBracketsIsAppliedNotTreatedAsATemplate()
    {
        var md = new GenericMetadata();

        Assert.True(SeriesNameTemplate.IsShortForm("(Digital)"));
        Assert.False(SeriesNameTemplate.IsShortForm("{series} (Digital)"));
        Assert.False(SeriesNameTemplate.IsShortForm(""));
        Assert.Null(SeriesNameTemplate.Validate("(Digital)"));
        Assert.Null(SeriesNameTemplate.Validate("[DE]"));
        Assert.Equal("Saga (Digital)", SeriesNameTemplate.Apply("(Digital)", "Saga", md, null));
        Assert.Equal("Saga (Digital)", SeriesNameTemplate.Apply("(Digital)", "Saga (Digital)", md, null)); // never twice
        Assert.Equal("Saga", SeriesNameTemplate.Strip("(Digital)", "Saga (Digital)"));
        Assert.Equal("Saga", SeriesNameTemplate.StripAny(["(Digital)"], "Saga (Digital)"));
    }

    // ---- settings -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SettingsDefaultsMatchThePlan()
    {
        var library = new LibrarySettings();

        Assert.True(library.AppendFormatSuffix);
        Assert.Equal("(TPB)", library.SuffixTpb);
        Assert.Equal("(One-Shot)", library.SuffixOneShot);
        Assert.Equal("(Annual)", library.SuffixAnnual);
        Assert.Equal("(Digital)", library.SuffixDigital);
        Assert.False(library.DetectDigital);
    }

    [Fact]
    public void SettingsAreNormalisedTolerantly()
    {
        var settings = new AppSettings { Library = { SuffixTpb = "  ", SuffixOneShot = null!, SuffixAnnual = "(Jahres/Heft)", SuffixDigital = " [Digi] " } };

        SettingsRules.NormalizeLibrary(settings);

        Assert.Equal("(TPB)", settings.Library.SuffixTpb);
        Assert.Equal("(One-Shot)", settings.Library.SuffixOneShot);
        Assert.Equal("(JahresHeft)", settings.Library.SuffixAnnual);
        Assert.Equal("[Digi]", settings.Library.SuffixDigital);
    }

    [Fact]
    public async Task SettingsRoundTripThroughTheStoreAndOldFilesLoadWithDefaults()
    {
        using var dir = new ComicBaeqqer.Tagging.Tests.Services.SettingsDir();
        var store = dir.Store();
        var settings = store.Current.Clone();
        settings.Library.AppendFormatSuffix = false;
        settings.Library.SuffixTpb = "[Sammelband]";
        settings.Library.SuffixOneShot = "(Einzelheft)";
        settings.Library.SuffixAnnual = "(Jahresband)";
        settings.Library.SuffixDigital = "[Digital]";
        settings.Library.DetectDigital = true;

        await store.SaveAsync(settings, CancellationToken.None);
        var reloaded = dir.Store();
        await reloaded.LoadAsync(CancellationToken.None);

        Assert.False(reloaded.Current.Library.AppendFormatSuffix);
        Assert.Equal("[Sammelband]", reloaded.Current.Library.SuffixTpb);
        Assert.Equal("(Einzelheft)", reloaded.Current.Library.SuffixOneShot);
        Assert.Equal("(Jahresband)", reloaded.Current.Library.SuffixAnnual);
        Assert.Equal("[Digital]", reloaded.Current.Library.SuffixDigital);
        Assert.True(reloaded.Current.Library.DetectDigital);

        // an old settings.json without the new keys
        var old = System.Text.Json.JsonSerializer.Deserialize<LibrarySettings>("""{"RemoveEmptyFolders":false}""")!;
        Assert.True(old.AppendFormatSuffix);
        Assert.Equal("(TPB)", old.SuffixTpb);
        Assert.False(old.DetectDigital);
    }

    // ---- detection and its priority ---------------------------------------------------------------------------------------------

    private static LibraryFilingService Svc(FilingRig rig, IMetadataSourceRegistry? sources = null, IFilenameParser? parser = null) =>
        new(rig.Tagging, new FileRenamer(new MetadataTemplateFormatter(), rig.Policy), rig.Policy, rig.Ops, rig.Locks, rig.Events, new ComicFileScanner(rig.Policy), null, rig.Log, sources, parser);

    private static (IMetadataSourceRegistry Registry, IMetadataSource Source) CacheOf(string? issueId, GenericMetadata? issue, string? seriesId, int? issueCount)
    {
        var source = Substitute.For<IMetadataSource>();
        source.Id.Returns("comicvine");
        source.FindIssueId(Arg.Any<GenericMetadata>()).Returns(issueId);
        source.FindSeriesId(Arg.Any<GenericMetadata>()).Returns(seriesId);
        if (issueId is not null)
        {
            source.FetchIssueAsync(issueId, Arg.Is<MetadataRequestOptions>(o => o.CacheOnly), Arg.Any<CancellationToken>()).Returns(issue);
        }

        if (seriesId is not null)
        {
            source.FetchSeriesAsync(seriesId, Arg.Is<MetadataRequestOptions>(o => o.CacheOnly), Arg.Any<CancellationToken>()).Returns(new ComicSeries { Id = seriesId, Name = "x", CountOfIssues = issueCount });
        }

        var registry = Substitute.For<IMetadataSourceRegistry>();
        registry.Find("comicvine").Returns(source);
        return (registry, source);
    }

    [Fact]
    public async Task FormatFieldDecidesAndTheSuffixGoesIntoTheSeriesAndTheFolder()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var row = Assert.Single(preview.Rows);
        Assert.Equal(FormatKind.Tpb, row.Detected.Kind);
        Assert.Equal(FormatSource.FormatField, row.Detected.Source);
        Assert.Equal(FormatKind.Tpb, row.AppliedFormat);
        Assert.Equal("Saga", row.Series);
        Assert.Equal("Saga (TPB)", row.NewSeries);
        Assert.Equal(rig.InLib("Comics/Saga (TPB)/Saga (TPB) #001.cbz"), row.Target);
    }

    [Fact]
    public async Task PriorityIsFormatFieldThenAnnualNameThenComicVineThenFileName()
    {
        using var rig = new FilingRig();
        var (registry, _) = CacheOf("5", new GenericMetadata { Title = "TPB" }, "9", 1);
        var service = Svc(rig, registry);

        // 1. the Format field beats everything else
        var field = rig.Tagged("Saga Annual TPB.cbz", "Saga Annual", "1", moreTags: "<Format>One-Shot</Format>");
        // 2. "Annual" in the series beats the cache and the file name
        var annual = rig.Tagged("Batman One-Shot.cbz", "Batman Annual", "1");
        // 3. Comic Vine data beats the file name
        var cache = rig.Tagged("Spawn Annual.cbz", "Spawn", "1");
        // 4. the file name alone
        var name = rig.Tagged("Lone TPB.cbz", "Lone", "7");

        var onlyName = Svc(rig); // no cache: the file name is the last source
        var preview = await service.PreviewAsync([field, annual, cache], rig.Request(), CancellationToken.None);
        var byName = await onlyName.PreviewAsync([name], rig.Request(), CancellationToken.None);

        Assert.Equal((FormatKind.OneShot, FormatSource.FormatField), (preview.Rows[0].Detected.Kind, preview.Rows[0].Detected.Source));
        Assert.Equal((FormatKind.Annual, FormatSource.AnnualName), (preview.Rows[1].Detected.Kind, preview.Rows[1].Detected.Source));
        Assert.Equal((FormatKind.Tpb, FormatSource.ComicVine), (preview.Rows[2].Detected.Kind, preview.Rows[2].Detected.Source));
        Assert.Equal((FormatKind.Tpb, FormatSource.Filename), (byName.Rows[0].Detected.Kind, byName.Rows[0].Detected.Source));
    }

    [Fact]
    public async Task AnnualInTheNameIsDetectedButNotAppendedTwice()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Batman Annual", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var row = preview.Rows[0];
        Assert.Equal(FormatKind.Annual, row.Detected.Kind);
        Assert.Null(row.NewSeries);
        Assert.Equal(rig.InLib("Comics/Batman Annual/Batman Annual #001.cbz"), row.Target);
    }

    [Fact]
    public async Task ASeriesThatAlreadyCarriesTheSuffixGetsNoSecondOne()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga (TPB)", "1", moreTags: "<Format>TPB</Format>");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.Null(preview.Rows[0].NewSeries);
        Assert.Equal(rig.InLib("Comics/Saga (TPB)/Saga (TPB) #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task ComicVineCacheGivesTpbFromTheCachedIssueAndOneShotFromAVolumeWithOneIssue()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Hush", "1");

        var (tpbRegistry, tpbSource) = CacheOf("5", new GenericMetadata { Title = "Hush Vol. 1 TPB" }, "9", 12);
        var tpb = await Svc(rig, tpbRegistry).PreviewAsync([path], rig.Request(), CancellationToken.None);
        var (oneRegistry, _) = CacheOf(null, null, "9", 1);
        var one = await Svc(rig, oneRegistry).PreviewAsync([path], rig.Request(), CancellationToken.None);
        var (manyRegistry, _) = CacheOf(null, null, "9", 12);
        var many = await Svc(rig, manyRegistry).PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.Equal(FormatKind.Tpb, tpb.Rows[0].Detected.Kind);
        Assert.Equal("Hush (TPB)", tpb.Rows[0].NewSeries);
        Assert.Equal(FormatKind.OneShot, one.Rows[0].Detected.Kind);
        Assert.Equal("Hush (One-Shot)", one.Rows[0].NewSeries);
        Assert.Equal(FormatKind.None, many.Rows[0].Detected.Kind);
        Assert.Null(many.Rows[0].NewSeries);
        // never the network: only cache-only requests
        await tpbSource.DidNotReceive().FetchIssueAsync(Arg.Any<string>(), Arg.Is<MetadataRequestOptions>(o => !o.CacheOnly), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AVolumeWithOneIssueIsOnlyAOneShotForIssueOneOrNoNumber()
    {
        using var rig = new FilingRig();
        var (registry, _) = CacheOf(null, null, "9", 1);
        var service = Svc(rig, registry);
        var five = rig.Tagged("five.cbz", "Young Series", "5");
        var none = rig.Tagged("none.cbz", "Special", number: null);

        var preview = await service.PreviewAsync([five, none], rig.Request(required: ["series"]), CancellationToken.None);

        Assert.Equal(FormatKind.None, preview.Rows[0].Detected.Kind);
        Assert.Equal(FormatKind.OneShot, preview.Rows[1].Detected.Kind);
    }

    [Fact]
    public async Task FileNameParserDetectsAnnualAndVolumeWithoutAnIssue()
    {
        using var rig = new FilingRig();
        var parser = Substitute.For<IFilenameParser>();
        parser.ExtractMetadata("Alpha.cbz".Replace(".cbz", ""), Arg.Any<FilenameParserOptions>()).Returns(new GenericMetadata { Format = "Annual" });
        parser.ExtractMetadata("Beta", Arg.Any<FilenameParserOptions>()).Returns(new GenericMetadata { Volume = 2 });
        parser.ExtractMetadata("Gamma", Arg.Any<FilenameParserOptions>()).Returns(new GenericMetadata { Volume = 2, Issue = "4" });
        var service = Svc(rig, parser: parser);
        var alpha = rig.Tagged("Alpha.cbz", "Alpha", "1");
        var beta = rig.Tagged("Beta.cbz", "Beta", "1");
        var gamma = rig.Tagged("Gamma.cbz", "Gamma", "1");

        var preview = await service.PreviewAsync([alpha, beta, gamma], rig.Request(), CancellationToken.None);

        Assert.Equal(FormatKind.Annual, preview.Rows[0].Detected.Kind);
        Assert.Equal(FormatKind.Tpb, preview.Rows[1].Detected.Kind);
        Assert.Equal(FormatKind.None, preview.Rows[2].Detected.Kind);
    }

    // ---- Digital --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DigitalIsManualByDefaultAndCombinesWithTheFormat()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("Saga (Digital).cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");

        var auto = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);
        var manual = await rig.Service.PreviewAsync([path], RequestWith(rig, path, new FormatChoice(FormatChoiceKind.Auto, true)), CancellationToken.None);

        Assert.False(auto.Rows[0].Detected.Digital);
        Assert.Equal("Saga (TPB)", auto.Rows[0].NewSeries);
        Assert.True(manual.Rows[0].AppliedDigital);
        Assert.Equal("Saga (TPB) (Digital)", manual.Rows[0].NewSeries);
        Assert.Equal(rig.InLib("Comics/Saga (TPB) (Digital)/Saga (TPB) (Digital) #001.cbz"), manual.Rows[0].Target);
    }

    [Theory]
    [InlineData("Saga (Digital).cbz", null, null)]
    [InlineData("Saga.cbz", "Digital", null)]
    [InlineData("Saga.cbz", null, "Digital-Edition by X")]
    public async Task DigitalIsDetectedFromFileNameFormatOrScanInfoWhenTheSettingIsOn(string file, string? format, string? scan)
    {
        using var rig = new FilingRig();
        rig.Settings.Library.DetectDigital = true;
        var more = (format is null ? "" : $"<Format>{format}</Format>") + (scan is null ? "" : $"<ScanInformation>{scan}</ScanInformation>");
        var path = rig.Tagged(file, "Saga", "1", moreTags: more);

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.True(preview.Rows[0].Detected.Digital);
        Assert.True(preview.Rows[0].AppliedDigital);
        Assert.Equal("Saga (Digital)", preview.Rows[0].NewSeries);
    }

    [Fact]
    public async Task DigitalCanBeSwitchedOffByHandEvenWhenDetected()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.DetectDigital = true;
        var path = rig.Tagged("Saga (Digital).cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], RequestWith(rig, path, new FormatChoice(FormatChoiceKind.Auto, false)), CancellationToken.None);

        Assert.True(preview.Rows[0].Detected.Digital);
        Assert.False(preview.Rows[0].AppliedDigital);
        Assert.Null(preview.Rows[0].NewSeries);
    }

    // ---- manual override, switch, bulk ---------------------------------------------------------------------------------------------

    private static FilingRequest RequestWith(FilingRig rig, string path, FormatChoice choice) =>
        rig.Request() with { FormatChoices = new Dictionary<string, FormatChoice> { [path] = choice } };

    [Fact]
    public async Task ManualChoiceOverridesTheDetection()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");

        var none = await rig.Service.PreviewAsync([path], RequestWith(rig, path, new FormatChoice(FormatChoiceKind.None)), CancellationToken.None);
        var annual = await rig.Service.PreviewAsync([path], RequestWith(rig, path, new FormatChoice(FormatChoiceKind.Annual)), CancellationToken.None);
        var oneShot = await rig.Service.PreviewAsync([path], RequestWith(rig, path, new FormatChoice(FormatChoiceKind.OneShot)), CancellationToken.None);

        Assert.Null(none.Rows[0].NewSeries);
        Assert.Equal(FormatKind.Tpb, none.Rows[0].Detected.Kind); // still shown as "erkannt"
        Assert.Equal("Saga (Annual)", annual.Rows[0].NewSeries);
        Assert.Equal("Saga (One-Shot)", oneShot.Rows[0].NewSeries);
        Assert.Equal(rig.InLib("Comics/Saga (One-Shot)/Saga (One-Shot) #001.cbz"), oneShot.Rows[0].Target);
    }

    [Fact]
    public async Task TheSwitchTurnsOffTheAutomaticSuffixButNotAManualChoice()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.AppendFormatSuffix = false;
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");

        var auto = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);
        var manual = await rig.Service.PreviewAsync([path], RequestWith(rig, path, new FormatChoice(FormatChoiceKind.Tpb)), CancellationToken.None);

        Assert.Null(auto.Rows[0].NewSeries);
        Assert.Equal("Saga (TPB)", manual.Rows[0].NewSeries);
    }

    [Fact]
    public async Task CustomSuffixTextsAreUsedInTheSeriesAndTheFolder()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.SuffixTpb = "[Sammelband]";
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.Equal("Saga [Sammelband]", preview.Rows[0].NewSeries);
        Assert.Equal(rig.InLib("Comics/Saga [Sammelband]/Saga [Sammelband] #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task BulkSelectionAppliesOneChoiceToAllMarkedRows()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("a.cbz", "Alpha", "1");
        var b = rig.Tagged("b.cbz", "Beta", "1");
        var c = rig.Tagged("c.cbz", "Gamma", "1");
        var choices = new Dictionary<string, FormatChoice> { [a] = new(FormatChoiceKind.Tpb), [b] = new(FormatChoiceKind.Tpb) };

        var preview = await rig.Service.PreviewAsync([a, b, c], rig.Request() with { FormatChoices = choices }, CancellationToken.None);

        Assert.Equal(["Alpha (TPB)", "Beta (TPB)", null], preview.Rows.Select(r => r.NewSeries));
    }

    // ---- run, change log, undo, after auto-tag ---------------------------------------------------------------------------------------------

    private static async Task<string?> SeriesOfAsync(FilingRig rig, string path)
    {
        var read = await rig.Tagging.ReadLocalMetadataAsync(path, rig.Context(), new ReadMetadataOptions { UseFilename = FilenameUse.Never }, CancellationToken.None);
        return read.Metadata.Series;
    }

    [Fact]
    public async Task RunWritesTheSeriesTagBeforeTheMoveUnderTheSameJobId()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");
        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        var target = rig.InLib("Comics/Saga (TPB)/Saga (TPB) #001.cbz");
        Assert.Equal(OperationStatus.Success, Assert.Single(run.Batch.Files).Status);
        Assert.True(File.Exists(target));
        Assert.Equal("Saga (TPB)", await SeriesOfAsync(rig, target));
        var entries = await rig.EntriesAsync(run.JobId);
        Assert.Contains(entries, e => e.Action == ChangeAction.SaveTags);
        Assert.Contains(entries, e => e.Action == ChangeAction.MoveToLibrary);
        Assert.All(entries.Where(e => e.Action is ChangeAction.SaveTags or ChangeAction.MoveToLibrary), e => Assert.Equal(run.JobId, e.JobId));
        var tagIndex = entries.ToList().FindIndex(e => e.Action == ChangeAction.SaveTags);
        var moveIndex = entries.ToList().FindIndex(e => e.Action == ChangeAction.MoveToLibrary);
        Assert.True(tagIndex < moveIndex);
    }

    [Fact]
    public async Task UndoRestoresTheOldSeriesNameAndTheOldLocation()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");
        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);
        Assert.False(File.Exists(path));

        var moved = await rig.Service.UndoAsync(run.JobId, CancellationToken.None);
        var journal = new UndoJournal(rig.Log!, rig.Factory);
        var tags = await journal.UndoAsync(run.JobId, _ => Task.FromResult(true), null, CancellationToken.None);

        Assert.Equal(BatchOutcome.Succeeded, moved.Outcome);
        Assert.True(File.Exists(path));
        Assert.All(tags.Results, r => Assert.Equal(OperationStatus.Success, r.Status));
        Assert.Equal("Saga", await SeriesOfAsync(rig, path));
    }

    [Fact]
    public async Task ARunWithoutASuffixWritesNoTags()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
        Assert.DoesNotContain(await rig.EntriesAsync(run.JobId), e => e.Action == ChangeAction.SaveTags);
    }

    [Fact]
    public async Task AFileSkippedByAConflictKeepsItsSeriesTag()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");
        var target = rig.InLib("Comics/Saga (TPB)/Saga (TPB) #001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "other");
        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, run.Batch.Files[0].Status);
        Assert.Equal("Saga", await SeriesOfAsync(rig, path));
    }

    [Fact]
    public async Task AFileChangedSinceThePreviewIsNotFiled()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");
        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);
        rig.TaggedAt(path, "Other", "1", moreTags: "<Format>TPB</Format>");

        var run = await rig.Service.RunAsync(preview, rig.Run(), null, CancellationToken.None);

        Assert.Equal(OperationStatus.Skipped, run.Batch.Files[0].Status);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task AutomaticModeAfterAutoTagUsesTheDetectionAndKeepsTheJobId()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>One-Shot</Format>");
        var plain = rig.Tagged("b.cbz", "Plain", "1");
        var jobId = Guid.NewGuid();
        var tagged = new BatchResult
        {
            Kind = BatchKind.AutoTag,
            Files = [FileResult.Ok(path), FileResult.Ok(plain)],
            Outcome = BatchOutcome.Succeeded,
            StartedUtc = DateTimeOffset.UtcNow,
            FinishedUtc = DateTimeOffset.UtcNow,
        };

        var result = await rig.Service.FileAfterTaggingAsync(tagged, rig.Context(), jobId, CancellationToken.None);

        Assert.Equal(2, result.Filed);
        Assert.Equal(rig.InLib("Comics/Saga (One-Shot)/Saga (One-Shot) #001.cbz"), result.Result.Files[0].NewPath);
        Assert.Equal(rig.InLib("Comics/Plain/Plain #001.cbz"), result.Result.Files[1].NewPath);
        Assert.Equal("Saga (One-Shot)", await SeriesOfAsync(rig, result.Result.Files[0].NewPath!));
        Assert.Contains(await rig.EntriesAsync(jobId), e => e.Action == ChangeAction.SaveTags);
    }

    [Fact]
    public async Task AFilingRunTwiceNeverDoublesTheSuffix()
    {
        using var rig = new FilingRig();
        var path = rig.Tagged("a.cbz", "Saga", "1", moreTags: "<Format>TPB</Format>");
        var first = await rig.Service.RunAsync(await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None), rig.Run(), null, CancellationToken.None);
        var filed = rig.InLib("Comics/Saga (TPB)/Saga (TPB) #001.cbz");
        Assert.True(File.Exists(filed));

        var again = await rig.Service.PreviewAsync([filed], rig.Request(), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, first.Batch.Files[0].Status);
        Assert.Null(again.Rows[0].NewSeries);
        Assert.True(again.Rows[0].AlreadyInPlace);
    }

    // ---- item 21: copies of companion files ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("cover (1).jpg", "cover.jpg")]
    [InlineData("cover (12).jpg", "cover.jpg")]
    [InlineData("series - Copy.json", "series.json")]
    [InlineData("folder - Kopie (2).png", "folder.png")]
    [InlineData("random (1).txt", null)]
    [InlineData("cover.jpg", null)]
    [InlineData("poster2.jpg", null)]
    public void CopyNamesOfCompanionFilesAreRecognised(string name, string? original) => Assert.Equal(original, LibraryFilingService.CopySourceName(name));

    [Fact]
    public async Task ASimpleCopyOfACompanionFileGoesToTheTrashSoTheFolderCanBeRemoved()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "same cover");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover (1).jpg"), "same cover");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Equal([rig.InLib("Comics/Saga/cover.jpg")], run.CompanionFiles);
        Assert.Equal([Path.Combine(rig.Down, "Serie", "cover (1).jpg")], run.DuplicateCompanionFiles);
        Assert.False(File.Exists(rig.InLib("Comics/Saga/cover (1).jpg")));
        Assert.False(Directory.Exists(Path.Combine(rig.Down, "Serie"))); // nothing left: the folder was removed
    }

    [Fact]
    public async Task ACopyWithDifferentContentIsNotACopyAndStays()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "cover one");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover (1).jpg"), "a different cover");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Empty(run.DuplicateCompanionFiles);
        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "cover (1).jpg")));
    }

    [Fact]
    public async Task ACompanionWithTheSameContentAsInTheLibraryIsRemovedFromTheSource()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "series.json"), "{\"name\":\"Saga\"}");
        rig.PlainInLib("Comics/Saga/series.json", "{\"name\":\"Saga\"}");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Empty(run.CompanionFiles);
        Assert.Equal([Path.Combine(rig.Down, "Serie", "series.json")], run.DuplicateCompanionFiles);
        Assert.False(Directory.Exists(Path.Combine(rig.Down, "Serie")));
    }

    [Fact]
    public async Task ACompanionWithOtherContentInTheLibraryStaysInTheSource()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "series.json"), "{\"new\":true}");
        rig.PlainInLib("Comics/Saga/series.json", "{\"old\":true}");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Empty(run.DuplicateCompanionFiles);
        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "series.json")));
        Assert.Equal("{\"old\":true}", File.ReadAllText(rig.InLib("Comics/Saga/series.json")));
    }

    [Fact]
    public async Task CompanionCopiesStayWhileOtherComicsStillNeedTheFolder()
    {
        using var rig = new FilingRig();
        var a = rig.Tagged("Serie/a.cbz", "Saga", "1");
        rig.Tagged("Serie/b.cbz", "Saga", "2");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover.jpg"), "same");
        File.WriteAllText(Path.Combine(rig.Down, "Serie", "cover (1).jpg"), "same");
        var preview = await rig.Service.PreviewAsync([a], rig.Request(), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, rig.Run() with { TakeCompanionFiles = true }, null, CancellationToken.None);

        Assert.Empty(run.DuplicateCompanionFiles);
        Assert.True(File.Exists(Path.Combine(rig.Down, "Serie", "cover (1).jpg")));
    }

    // ---- display path in preview read errors (plan 11 R10) ---------------------------------------------------------------------------------

    [Fact]
    public async Task ReadErrorsOfThePreviewNameTheDisplayPathNotTheServerPath()
    {
        using var rig = new FilingRig();
        var broken = Path.Combine(rig.Down, "broken.cbz");
        File.WriteAllText(broken, "this is not an archive");

        var preview = await rig.Service.PreviewAsync([broken], rig.Request(), CancellationToken.None);

        var row = Assert.Single(preview.Rows);
        Assert.NotNull(row.Error);
        Assert.DoesNotContain(rig.Down, row.Error, StringComparison.OrdinalIgnoreCase);
    }
}
