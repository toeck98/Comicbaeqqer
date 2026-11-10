using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Dialogs;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ComicBaeqqer.Web.Tests.Dialogs;

/// <summary>Auto-tag start dialog (spec 09 §6; GD-20, GD-21; plan 05 "Suchbereich", KI-REQ-06).</summary>
public sealed class AutoTagStartDialogTests : DialogTestBase
{
    private static readonly FileLocation FolderA = new("Comics", "X-Men");
    private static readonly FileLocation FolderB = new("Comics", "Batman");

    private Task<AutoTagStartResult?> Open(FileLocation? currentFolder = null, Guid? projectId = null, params FileLocation[] folders)
    {
        var task = RealLauncher.ShowAutoTagStartAsync(new AutoTagStartRequest(3, "ComicRack", folders.Length == 0 ? [FolderA] : folders, currentFolder, projectId));
        WaitUntil(() => Assert.True(Has("start-ok")));
        return task;
    }

    private async Task<AutoTagOptions> Start(Task<AutoTagStartResult?> task)
    {
        El("start-ok").Click();
        var result = await task;
        Assert.NotNull(result);
        return result.Options;
    }

    private void VolumeReturns(string id, string name, int year, int issues, string publisher = "Marvel") =>
        Source.FetchSeriesAsync(id, Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Series(id, name, year, issues, publisher));

    [Fact]
    public async Task OptionsAreInitialisedFromTheSettingsAndTheDefaultResultIsAutomatic()
    {
        Settings.AutoTag.SaveOnLowConfidence = true;
        Settings.AutoTag.UseYearWhenIdentifying = false;
        Settings.AutoTag.AssumeIssueOne = true;
        Settings.AutoTag.IgnoreLeadingNumbersInFilename = true;
        Settings.AutoTag.AutoImprint = true;
        Settings.IssueIdentifier.SeriesMatchIdentifyThreshold = 77;
        var task = Open();

        Assert.Contains("3 Archive", El("start-message").TextContent);
        Assert.Contains("ComicRack", El("start-message").TextContent);
        var options = await Start(task);

        Assert.True(options.SaveOnLowConfidence);
        Assert.False(options.Hints.UseYear);
        Assert.True(options.Hints.AssumeIssueOne);
        Assert.True(options.Hints.IgnoreLeadingNumbers);
        Assert.True(options.AutoImprint);
        Assert.Equal(77, options.SeriesMatchIdentifyThreshold);
        Assert.Equal(IdentificationScope.Auto, options.Scope);
        Assert.Empty(options.VolumeIds);
        Assert.False(options.SplitWords); // always starts unchecked
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClearExistingTagsIsInitialisedFromTheSettingAndHonoured_GD20(bool setting)
    {
        Settings.AutoTag.ClearTags = setting;
        var task = Open();
        Assert.Equal(setting, El("opt-clear").HasAttribute("checked"));

        El("opt-clear").Change(!setting);

        Assert.Equal(!setting, (await Start(task)).ClearExistingTags);
    }

    [Fact]
    public async Task SearchStringIsOnlyUsedWhenCheckedAndTrimmed_GD21()
    {
        var task = Open();
        El("opt-search-string").Input("typed but unchecked");
        Assert.Null((await Start(task)).Hints.SeriesOverride);

        var second = Open();
        El("opt-specify").Change(true);
        El("opt-search-string").Input("  X-Men  ");
        Assert.Equal("X-Men", (await Start(second)).Hints.SeriesOverride);
    }

    [Fact]
    public async Task OkIsDisabledWhileTheSearchStringIsCheckedButBlank_GD21()
    {
        var task = Open();
        El("opt-specify").Change(true);
        El("opt-search-string").Input("   ");
        Assert.True(El("start-ok").HasAttribute("disabled"));

        El("opt-search-string").Input("X-Men");
        Assert.False(El("start-ok").HasAttribute("disabled"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    [Theory]
    [InlineData("150", 100)]
    [InlineData("0", 1)]
    [InlineData("55", 55)]
    public async Task ThresholdIsClampedToOneToHundred(string typed, int expected)
    {
        var task = Open();
        El("opt-threshold").Change(typed);
        Assert.Equal(expected, (await Start(task)).SeriesMatchIdentifyThreshold);
    }

    [Fact]
    public async Task NumberSufficesAndCompareAllCoversMapToTheIdentificationOptions()
    {
        var task = Open();
        El("opt-number-suffices").Change(true);
        El("opt-compare-all").Change(true);

        var options = await Start(task);

        Assert.False(options.RequireCoverConfirmation);
        Assert.True(options.CompareAllCoversWhenNoNumber);
    }

    [Fact]
    public async Task VolumeScopeShowsConfirmationCardsAndReturnsTheIds()
    {
        VolumeReturns("4605", "X-Men", 1991, 280);
        VolumeReturns("4606", "X-Men Annual", 1991, 12);
        var task = Open();

        El("scope-volumes").Change(true);
        Assert.True(El("start-ok").HasAttribute("disabled")); // no volume yet
        El("volume-ids").Change("4605, https://comicvine.gamespot.com/x-men-annual/4050-4606/");

        WaitUntil(() => Assert.Equal(2, All("volume-card-name").Count));
        Assert.Equal("X-Men (1991)", All("volume-card-name")[0].TextContent);
        Assert.Contains("280 Hefte", All("volume-card-details")[0].TextContent);
        Assert.Contains("Marvel", All("volume-card-details")[0].TextContent);
        Assert.NotEmpty(All("volume-card-cover"));

        var options = await Start(task);
        Assert.Equal(IdentificationScope.FixedVolumes, options.Scope);
        Assert.Equal(["4605", "4606"], options.VolumeIds);
    }

    [Fact]
    public async Task UnknownVolumeIsMarkedRedAndBlocksStart()
    {
        var task = Open();
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4050-46050");

        WaitFor("volume-card-error");
        Assert.Contains("Volume 4050-46050 nicht gefunden", El("volume-card-error").TextContent);
        Assert.True(El("start-ok").HasAttribute("disabled"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task InvalidTextIsReportedAndBlocksStart()
    {
        var task = Open();
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4605 nonsense");

        WaitFor("volume-invalid");
        Assert.Contains("nonsense", El("volume-invalid").TextContent);
        Assert.True(El("start-ok").HasAttribute("disabled"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task IssueIdsAreNotAcceptedAsVolumes()
    {
        var task = Open();
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4000-12");

        WaitFor("volume-invalid");
        Assert.True(El("start-ok").HasAttribute("disabled"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    [Fact]
    public async Task NetworkErrorIsNotShownAsNotFoundAndDoesNotBlock()
    {
        Source.FetchSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>()).Throws(new MetadataSourceException("Comic Vine", MetadataSourceErrorKind.Network, "offline"));
        var task = Open();
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4605");

        WaitFor("volume-card-error");
        Assert.DoesNotContain("nicht gefunden", El("volume-card-error").TextContent);
        Assert.Contains("offline", El("volume-card-error").TextContent);
        Assert.Equal(["4605"], (await Start(task)).VolumeIds);
    }

    [Fact]
    public async Task RateLimitWaitsVisiblyInsteadOfReportingNotFound_KIREQ06()
    {
        var release = new TaskCompletionSource<ComicSeries?>();
        Source.FetchSeriesAsync("4605", Arg.Any<MetadataRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.ArgAt<MetadataRequestOptions>(1).RateLimitProgress!.Report(new RateLimitWait(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(40), "comicvine"));
                return release.Task;
            });
        var task = Open();
        El("scope-volumes").Change(true);

        El("volume-ids").Change("4605");

        WaitFor("rate-limit");
        Assert.Contains("40 s", El("rate-limit-text").TextContent);
        Assert.False(Has("volume-card-error"));
        release.SetResult(Series("4605", "X-Men", 1991, 280));
        WaitUntil(() => Assert.False(Has("rate-limit")));
        Assert.Equal(["4605"], (await Start(task)).VolumeIds);
    }

    [Fact]
    public async Task VolumeSuchenOpensTheSeriesOnlySearchAndAppendsTheChosenVolume()
    {
        VolumeReturns("4605", "X-Men", 1991, 280);
        VolumeReturns("4999", "X-Men Annual", 1991, 12);
        OnlineSearchRequest? seen = null;
        Launcher.ShowOnlineSearchAsync(Arg.Do<OnlineSearchRequest>(r => seen = r))
            .Returns(Task.FromResult<OnlineSearchResult?>(new OnlineSearchResult("comicvine", "4999", null, "")));
        var task = Open();
        El("scope-volumes").Change(true);
        El("volume-ids").Change("4605");
        WaitUntil(() => Assert.Single(All("volume-card-name")));

        El("volume-search").Click();

        WaitUntil(() => Assert.Equal(2, All("volume-card-name").Count));
        Assert.True(seen!.SeriesOnly);
        Assert.Equal("X-Men", seen.SeriesName); // folder name as the suggestion, never an empty search
        Assert.Equal(["4605", "4999"], (await Start(task)).VolumeIds);
    }

    [Fact]
    public async Task ExistingTagsScopeIsReturned()
    {
        var task = Open();
        El("scope-tags").Change(true);

        var options = await Start(task);

        Assert.Equal(IdentificationScope.FromExistingTags, options.Scope);
        Assert.Empty(options.VolumeIds);
    }

    [Fact]
    public async Task RememberCheckboxDependsOnTheContextAndIsOnlyReturnedForFixedVolumes()
    {
        VolumeReturns("4605", "X-Men", 1991, 280);
        var inFolder = Open(currentFolder: FolderA);
        Assert.Contains("Für diesen Ordner merken", El("remember").ParentElement!.TextContent);
        El("scope-volumes").Change(true);
        El("volume-ids").Change("4605");
        El("remember").Change(true);
        El("start-ok").Click();
        Assert.True((await inFolder)!.RememberVolumes);

        var inProject = Open(projectId: Guid.NewGuid());
        Assert.Contains("Für dieses Projekt merken", El("remember").ParentElement!.TextContent);
        El("remember").Change(true); // scope stays automatic: nothing to remember
        El("start-ok").Click();
        Assert.False((await inProject)!.RememberVolumes);

        var neither = Open();
        Assert.False(Has("remember"));
        El("start-cancel").Click();
        Assert.Null(await neither);
    }

    [Fact]
    public async Task RememberedFolderVolumeIsPreselected()
    {
        VolumeReturns("4605", "X-Men", 1991, 280);
        Assignments.GetAsync(VolumeAssignmentScope.Folder, "Comics:/X-Men", Arg.Any<CancellationToken>())
            .Returns(new VolumeAssignment(VolumeAssignmentScope.Folder, "Comics:/X-Men", [new ComicVineId(ComicVineIdKind.Volume, "4605")], DateTimeOffset.UtcNow));
        var task = Open(currentFolder: FolderA);

        WaitFor("volume-card-name");
        Assert.True(El("scope-volumes").HasAttribute("checked"));
        Assert.True(El("remember").HasAttribute("checked"));
        var options = await Start(task);
        Assert.Equal(["4605"], options.VolumeIds);
    }

    [Fact]
    public async Task RememberedProjectVolumeIsPreselected()
    {
        var project = Guid.NewGuid();
        VolumeReturns("4605", "X-Men", 1991, 280);
        Assignments.GetAsync(VolumeAssignmentScope.Project, project.ToString("D"), Arg.Any<CancellationToken>())
            .Returns(new VolumeAssignment(VolumeAssignmentScope.Project, project.ToString("D"), [new ComicVineId(ComicVineIdKind.Volume, "4605")], DateTimeOffset.UtcNow));
        var task = Open(projectId: project);

        WaitFor("volume-card-name");
        Assert.Equal(["4605"], (await Start(task)).VolumeIds);
    }

    [Fact]
    public async Task FolderTableIsFilledFromTheStoreAndReturnsPerFolderVolumes()
    {
        Assignments.GetManyAsync(VolumeAssignmentScope.Folder, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns([new VolumeAssignment(VolumeAssignmentScope.Folder, "Comics:/X-Men", [new ComicVineId(ComicVineIdKind.Volume, "4605")], DateTimeOffset.UtcNow)]);
        var task = Open(null, null, FolderA, FolderB);

        WaitFor("folder-table");
        var rows = All("folder-row");
        Assert.Equal(2, rows.Count);
        Assert.Equal("4605", rows[0].QuerySelector("input")!.GetAttribute("value"));
        rows[1].QuerySelector("input")!.Change("4050-111");

        var options = await Start(task);

        Assert.Equal(IdentificationScope.FixedVolumes, options.Scope);
        Assert.Equal(["4605"], options.FolderVolumeIds["Comics:/X-Men"]);
        Assert.Equal(["111"], options.FolderVolumeIds["Comics:/Batman"]);
        Assert.Empty(options.VolumeIds);
    }

    [Fact]
    public async Task FailingStoreDoesNotBlockTheDialog()
    {
        Assignments.GetAsync(Arg.Any<VolumeAssignmentScope>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Throws(new NotImplementedException("stub"));
        var task = Open(currentFolder: FolderA);

        Assert.Equal(IdentificationScope.Auto, (await Start(task)).Scope);
    }

    // ---- plan 09 9.1: "Nach Auto-Tag in Bibliothek verschieben" ----

    [Fact]
    public async Task ChangedCoverOptionsAreStoredWhenTheRunStarts()
    {
        VolumeReturns("4605", "X-Men", 1991, 280);
        AppSettings? saved = null;
        SettingsStore.SaveAsync(Arg.Do<AppSettings>(s => saved = s), Arg.Any<CancellationToken>()).Returns(new SettingsValidationResult(new Dictionary<string, string>()));
        var task = Open();
        El("opt-number-suffices").Change(true);
        El("opt-compare-all").Change(true);

        El("start-ok").Click();
        Assert.NotNull(await task);

        Assert.NotNull(saved);
        Assert.False(saved.AutoTag.RequireCoverConfirmation);
        Assert.True(saved.AutoTag.CompareAllCoversWhenNoNumber);
    }

    [Fact]
    public async Task UnchangedCoverOptionsDoNotTouchTheSettingsFile()
    {
        var task = Open();
        El("start-ok").Click();
        Assert.NotNull(await task);

        await SettingsStore.DidNotReceive().SaveAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>());
    }

    private void LibraryConfigured() => Settings.Library.Targets = [new LibraryTargetSetting { Category = "comic", Root = "Comics", Path = "Bibliothek" }];

    [Fact]
    public async Task MoveToLibrarySwitchIsOffByDefaultAndTheResultSaysSo()
    {
        LibraryConfigured();
        var task = Open();

        Assert.False(El("opt-move-library").HasAttribute("checked"));
        El("start-ok").Click();

        Assert.False((await task)!.MoveToLibrary);
    }

    [Fact]
    public async Task MoveToLibrarySwitchStartsWithTheSettingAndCanBeChangedPerRun()
    {
        LibraryConfigured();
        Settings.Library.MoveAfterAutoTag = true;
        var task = Open();
        Assert.True(El("opt-move-library").HasAttribute("checked"));

        El("opt-move-library").Change(false);
        El("start-ok").Click();
        Assert.False((await task)!.MoveToLibrary);

        var second = Open();
        El("opt-move-library").Change(true);
        El("start-ok").Click();
        Assert.True((await second)!.MoveToLibrary);
    }

    // ---- plan 11 11.1: "Bibliothek für allgemeine Dateien" ----

    private Task<AutoTagStartResult?> OpenWithGeneral(bool hasGeneralFiles)
    {
        var task = RealLauncher.ShowAutoTagStartAsync(new AutoTagStartRequest(3, "ComicRack", [FolderA], null, null, hasGeneralFiles));
        WaitUntil(() => Assert.True(Has("start-ok")));
        return task;
    }

    [Fact]
    public async Task GeneralChoiceIsHiddenWithoutGeneralFilesEvenWithTheSwitchOn()
    {
        LibraryConfigured();
        Settings.Library.MoveAfterAutoTag = true;
        var task = OpenWithGeneral(hasGeneralFiles: false);

        Assert.False(Has("general-choice"));
        El("start-ok").Click();
        Assert.Equal("", (await task)!.GeneralChoice);
    }

    [Fact]
    public async Task GeneralChoiceIsHiddenWhileTheSwitchIsOff()
    {
        LibraryConfigured();
        var task = OpenWithGeneral(hasGeneralFiles: true);

        Assert.False(Has("general-choice"));
        El("start-ok").Click();
        Assert.Equal("", (await task)!.GeneralChoice);
    }

    [Fact]
    public async Task GeneralChoiceAppearsWithTheSwitchAndGeneralFilesAndDefaultsToNotMoving()
    {
        LibraryConfigured();
        var task = OpenWithGeneral(hasGeneralFiles: true);

        El("opt-move-library").Change(true);

        Assert.True(Has("general-choice"));
        Assert.True(El("general-none").HasAttribute("checked"));
        Assert.False(El("general-comic").HasAttribute("checked"));
        El("start-ok").Click();
        var result = (await task)!;
        Assert.True(result.MoveToLibrary);
        Assert.Equal("", result.GeneralChoice);
    }

    [Theory]
    [InlineData("general-comic", "comic")]
    [InlineData("general-manga", "manga")]
    [InlineData("general-field", "field")]
    public async Task GeneralChoiceIsReturnedForThisRun(string testId, string expected)
    {
        LibraryConfigured();
        Settings.Library.MoveAfterAutoTag = true;
        var task = OpenWithGeneral(hasGeneralFiles: true);

        El(testId).Change(true);
        El("start-ok").Click();

        Assert.Equal(expected, (await task)!.GeneralChoice);
    }

    [Fact]
    public async Task GeneralChoiceIsNotKeptForTheNextRun()
    {
        LibraryConfigured();
        Settings.Library.MoveAfterAutoTag = true;
        var first = OpenWithGeneral(hasGeneralFiles: true);
        El("general-manga").Change(true);
        El("start-ok").Click();
        Assert.Equal("manga", (await first)!.GeneralChoice);

        var second = OpenWithGeneral(hasGeneralFiles: true);

        Assert.True(El("general-none").HasAttribute("checked"));
        El("start-ok").Click();
        Assert.Equal("", (await second)!.GeneralChoice);
    }

    [Fact]
    public async Task SwitchingTheLibraryStepOffDropsTheGeneralChoice()
    {
        LibraryConfigured();
        Settings.Library.MoveAfterAutoTag = true;
        var task = OpenWithGeneral(hasGeneralFiles: true);
        El("general-comic").Change(true);

        El("opt-move-library").Change(false);
        El("start-ok").Click();

        var result = (await task)!;
        Assert.False(result.MoveToLibrary);
        Assert.Equal("", result.GeneralChoice);
    }

    [Fact]
    public async Task MoveToLibrarySwitchIsDisabledAndOffWithoutATargetFolder()
    {
        Settings.Library.MoveAfterAutoTag = true;
        var task = Open();

        Assert.True(El("opt-move-library").HasAttribute("disabled"));
        Assert.False(El("opt-move-library").HasAttribute("checked"));
        El("start-ok").Click();
        Assert.False((await task)!.MoveToLibrary);
    }

    // ---- plan 14 14.3: "Nach Auto-Tag in Ordner einsortieren" ----

    [Fact]
    public async Task SortSwitchIsOffByDefaultAndTheResultSaysSo()
    {
        var task = Open();

        Assert.False(El("opt-sort-folders").HasAttribute("checked"));
        Assert.False(Has("sort-library-hint"));
        El("start-ok").Click();

        Assert.False((await task)!.SortIntoFolders);
    }

    [Fact]
    public async Task SortSwitchStartsWithTheSettingAndCanBeChangedPerRun()
    {
        Settings.FolderSort.SortAfterAutoTag = true;
        var task = Open();
        Assert.True(El("opt-sort-folders").HasAttribute("checked"));

        El("opt-sort-folders").Change(false);
        El("start-ok").Click();
        Assert.False((await task)!.SortIntoFolders);

        var second = Open();
        El("opt-sort-folders").Change(true);
        El("start-ok").Click();
        Assert.True((await second)!.SortIntoFolders);
    }

    [Fact]
    public async Task SortSwitchWorksWithoutALibraryTarget()
    {
        Settings.FolderSort.SortAfterAutoTag = true;
        var task = Open();

        Assert.False(El("opt-sort-folders").HasAttribute("disabled"));
        Assert.False(Has("sort-library-hint")); // the library switch is off without a target folder
        El("start-ok").Click();

        var result = (await task)!;
        Assert.True(result.SortIntoFolders);
        Assert.False(result.MoveToLibrary);
    }

    [Fact]
    public async Task HintAppearsOnlyWhenBothSwitchesAreOn()
    {
        LibraryConfigured();
        var task = Open();
        Assert.False(Has("sort-library-hint"));

        El("opt-sort-folders").Change(true);
        Assert.False(Has("sort-library-hint"));

        El("opt-move-library").Change(true);
        Assert.Equal("Dateien, die in die Bibliothek verschoben werden, werden nicht einsortiert. Die übrigen werden im Download-Ordner nach Tags einsortiert.", El("sort-library-hint").TextContent.Trim());

        El("opt-sort-folders").Change(false);
        Assert.False(Has("sort-library-hint"));
        El("start-ok").Click();

        var result = (await task)!;
        Assert.True(result.MoveToLibrary);
        Assert.False(result.SortIntoFolders);
    }

    [Fact]
    public async Task DoubleFolderWarningAppearsWithTheSortSwitchWhenTheRenameAfterTaggingMovesIntoFolders()
    {
        Settings.FileRename.RenameAfterTagging = true;
        Settings.FileRename.Move = true;
        Settings.FileRename.RenameAfterTaggingTemplate = "{series}/{series} #{issue}";
        var task = Open();
        Assert.False(Has("sort-rename-warning"));

        El("opt-sort-folders").Change(true);

        Assert.Contains("Umbenennen nach dem Taggen", El("sort-rename-warning").TextContent, StringComparison.Ordinal);
        El("start-ok").Click();
        Assert.True((await task)!.SortIntoFolders); // a warning only, the run may start
    }

    [Fact]
    public async Task NoDoubleFolderWarningWhenTheRenameTemplateHasNoFolders()
    {
        Settings.FolderSort.SortAfterAutoTag = true;
        Settings.FileRename.RenameAfterTagging = true;
        Settings.FileRename.Move = true;
        Settings.FileRename.RenameAfterTaggingTemplate = "{series} #{issue}";
        var task = Open();

        Assert.False(Has("sort-rename-warning"));
        El("start-cancel").Click();
        Assert.Null(await task);
    }

    // ---- plan 15 13: "Archive nach Erfolg aus Liste entfernen" ----

    [Fact]
    public async Task RemoveFromListSwitchIsOffByDefaultAndTheResultSaysSo()
    {
        var task = Open();

        Assert.False(El("opt-remove-from-list").HasAttribute("checked"));
        El("start-ok").Click();

        Assert.False((await task)!.RemoveFromList);
    }

    [Fact]
    public async Task RemoveFromListSwitchStartsWithTheSettingAndCanBeChangedPerRun()
    {
        Settings.AutoTag.RemoveFromListAfterSuccess = true;
        var task = Open();
        Assert.True(El("opt-remove-from-list").HasAttribute("checked"));
        El("start-ok").Click();
        Assert.True((await task)!.RemoveFromList);

        var second = Open();
        El("opt-remove-from-list").Change(false);
        El("start-ok").Click();
        Assert.False((await second)!.RemoveFromList);
    }
}

/// <summary>Option mapping, summary texts and remembering (pure logic behind the auto-tag dialogs).</summary>
public sealed class AutoTagLogicTests
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public void LiveSettingsAreNeverChangedByTheOptionBuilder()
    {
        var settings = new AppSettings();
        var before = settings.Clone();

        _ = AutoTagOptionsBuilder.Build(settings, new AutoTagDialogValues { SaveOnLowConfidence = true, DontUseYear = true, ClearExisting = true });

        Assert.Equivalent(before, settings);
    }

    [Fact]
    public void OnlyTheFourDefaultsAreWrittenBackToTheSettings()
    {
        var settings = new AppSettings();
        var options = AutoTagOptionsBuilder.Build(settings, new AutoTagDialogValues
        {
            SaveOnLowConfidence = true,
            DontUseYear = true,
            AssumeIssueOne = true,
            IgnoreLeadingNumbers = true,
            AutoImprint = true,
            SplitWords = true,
            Threshold = 50,
            SpecifySearch = true,
            SearchString = "X",
        });

        var copy = AutoTagOptionsBuilder.WithPersistedDefaults(settings, options);

        Assert.True(copy.AutoTag.SaveOnLowConfidence);
        Assert.False(copy.AutoTag.UseYearWhenIdentifying);
        Assert.True(copy.AutoTag.AssumeIssueOne);
        Assert.True(copy.AutoTag.IgnoreLeadingNumbersInFilename);
        Assert.False(copy.AutoTag.AutoImprint);
        Assert.Equal(settings.IssueIdentifier.SeriesMatchIdentifyThreshold, copy.IssueIdentifier.SeriesMatchIdentifyThreshold);
        Assert.False(settings.AutoTag.SaveOnLowConfidence); // the original is untouched
    }

    [Fact]
    public void VolumesAreOnlyPassedForTheFixedScope()
    {
        var values = new AutoTagDialogValues { Scope = IdentificationScope.FromExistingTags, VolumeIds = [new ComicVineId(ComicVineIdKind.Volume, "1")] };
        Assert.Empty(AutoTagOptionsBuilder.Build(new AppSettings(), values).VolumeIds);
        Assert.Equal(["1"], AutoTagOptionsBuilder.Build(new AppSettings(), values with { Scope = IdentificationScope.FixedVolumes }).VolumeIds);
    }

    [Fact]
    public void SummaryCountsEveryCategoryAndLeavesOutEmptyOnes()
    {
        FileResult[] results =
        [
            FileResult.Ok("a"), FileResult.Ok("b"),
            FileResult.Fail("c", OperationStatus.MultipleMatches, "m"),
            FileResult.Fail("d", OperationStatus.LowConfidence, "l"),
            FileResult.Fail("e", OperationStatus.NoMatch, "n"),
            FileResult.Fail("f", OperationStatus.FetchFailed, "x"),
            FileResult.Fail("g", OperationStatus.ReadFailed, "x"),
            FileResult.Fail("h", OperationStatus.Skipped, "x"),
        ];

        var summary = AutoTagSummary.From(results);
        var text = summary.ToText("CR");

        Assert.Equal(2, summary.Success);
        Assert.Equal(2, summary.NeedsReview);
        Assert.Contains("erfolgreich in 2 Archiv(en)", text);
        Assert.Contains("Lesefehlern: 1", text); // GD-14
        Assert.Contains("Übersprungen", text); // GD-15
        Assert.DoesNotContain("Schreibfehlern", text);
        Assert.DoesNotContain("abgebrochen", text);
    }

    [Fact]
    public async Task RememberingStoresPerFolderAndPerProjectOrCurrentFolder()
    {
        var store = Substitute.For<IVolumeAssignmentStore>();
        var options = new AutoTagOptions
        {
            Scope = IdentificationScope.FixedVolumes,
            VolumeIds = ["1", "2"],
            FolderVolumeIds = new Dictionary<string, IReadOnlyList<string>> { ["Comics:/A"] = ["9"] },
        };

        await AutoTagPersistence.RememberVolumesAsync(store, options, new FileLocation("Comics", "Cur"), null, Ct);
        await store.Received(1).SetAsync(VolumeAssignmentScope.Folder, "Comics:/A", Arg.Is<IReadOnlyList<ComicVineId>>(l => l.Single().Id == "9"), Ct);
        await store.Received(1).SetAsync(VolumeAssignmentScope.Folder, "Comics:/Cur", Arg.Is<IReadOnlyList<ComicVineId>>(l => l.Count == 2), Ct);

        var project = Guid.NewGuid();
        await AutoTagPersistence.RememberVolumesAsync(store, options, null, project, Ct);
        await store.Received(1).SetAsync(VolumeAssignmentScope.Project, project.ToString("D"), Arg.Any<IReadOnlyList<ComicVineId>>(), Ct);
    }
}
