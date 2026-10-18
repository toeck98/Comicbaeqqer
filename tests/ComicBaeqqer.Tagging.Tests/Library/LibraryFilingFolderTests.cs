#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Library;

// Plan 11 section 11.3 (package K3): series folder, similar folders, whole folders (move/copy), merge, undo, security.
public sealed class LibraryFilingFolderTests
{
    private static LibraryFilingOptions Series(string template = "{series}", bool create = true) =>
        new() { Mode = FilingMode.Files, CreateSeriesFolder = create, SeriesFolderTemplate = template };

    private static LibraryFilingOptions Whole(FolderTransfer transfer = FolderTransfer.Move, bool rename = false, IReadOnlyList<string>? exclude = null, IReadOnlyList<string>? only = null, IReadOnlyList<string>? folders = null, IReadOnlyDictionary<string, string>? similar = null) =>
        new()
        {
            Mode = FilingMode.WholeFolder,
            FolderTransfer = transfer,
            RenameFolderByTemplate = rename,
            ExcludePatterns = exclude ?? [],
            OnlySelectedFolders = only ?? [],
            SourceFolders = folders,
            SimilarChoices = similar,
        };

    private static FilingRunOptions Run(FilingRig rig, Guid? job = null) => new() { Context = rig.Context(), JobId = job };

    // A series folder "Saga" with three comics, a cover, series.json and a sub folder.
    private static string SagaFolder(FilingRig rig, string name = "Saga")
    {
        rig.Tagged($"{name}/Saga 1.cbz", "Saga", "1");
        rig.Tagged($"{name}/Saga 2.cbz", "Saga", "2");
        rig.Tagged($"{name}/Saga 3.cbz", "Saga", "3");
        rig.Plain($"{name}/cover.jpg", "cover");
        rig.Plain($"{name}/series.json", "{}");
        rig.Plain($"{name}/extras/note.txt", "note");
        return Path.Combine(rig.Down, name);
    }

    private static async Task<FolderPlan> PlanAsync(FilingRig rig, string folder, LibraryFilingOptions options, IReadOnlyList<string>? paths = null, string general = GeneralLibraryChoices.ByField, IReadOnlyDictionary<string, string>? categories = null)
    {
        var preview = await rig.Service.PreviewAsync(paths ?? [folder], rig.Request(options: options, general: general, categories: categories), CancellationToken.None);
        return Assert.Single(preview.FolderPlans);
    }

    // ---- series folder (mode files) ---------------------------------------------------------------------------------

    [Fact]
    public async Task SeriesFolder_IsCreatedWhenTheFilingTemplateHasNoFolderPart()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series()), CancellationToken.None);
        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), preview.Rows[0].Target);
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
        Assert.Equal(OperationStatus.Success, run.Batch.Files[0].Status);
    }

    [Fact]
    public async Task SeriesFolder_SwitchOffFilesDirectlyIntoTheTargetFolder()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series(create: false)), CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task SeriesFolder_LegacyDefaultDoesNotCreateOne()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(), CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task SeriesFolder_TemplateOfTheFilingTemplateWithFoldersWins()
    {
        using var rig = new FilingRig(); // "{series}/{series} #{issue}"
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series("{series} [DE]")), CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task SeriesFolder_NameComesFromTheSeriesFolderTemplate()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series("{series} [DE]")), CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga [DE]/Saga #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task SeriesFolder_InvalidCharactersOfTheSeriesAreSanitised()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Who: What?", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series()), CancellationToken.None);

        var target = preview.Rows[0].Target!;
        Assert.True(preview.Rows[0].CanRun);
        var folder = Path.GetFileName(Path.GetDirectoryName(target)!);
        Assert.DoesNotContain(':', folder);
        Assert.DoesNotContain('?', folder);
        Assert.StartsWith("Who", folder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SeriesFolder_BrokenTemplateIsReported()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series("{series")), CancellationToken.None);

        Assert.False(preview.Rows[0].CanRun);
        Assert.NotNull(preview.TemplateError);
        Assert.Contains("series folder", preview.Rows[0].Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SeriesFolder_ExistingFolderIsMergedCaseInsensitively()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        Directory.CreateDirectory(rig.InLib("Comics/SAGA"));
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series()), CancellationToken.None);
        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/SAGA/Saga #001.cbz"), preview.Rows[0].Target);
        Assert.Single(Directory.GetDirectories(rig.InLib("Comics")));
        Assert.True(File.Exists(rig.InLib("Comics/SAGA/Saga #001.cbz")));
    }

    [Fact]
    public async Task SeriesFolder_SimilarFolderIsOnlySuggestedNeverUsedAutomatically()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        Directory.CreateDirectory(rig.InLib("Comics/Saga (2012)"));
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series()), CancellationToken.None);

        var suggestion = Assert.Single(preview.SimilarFolders);
        Assert.Equal(rig.InLib("Comics/Saga"), suggestion.Proposed);
        Assert.Equal([rig.InLib("Comics/Saga (2012)")], suggestion.Existing);
        Assert.Null(suggestion.Chosen);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), preview.Rows[0].Target); // a new folder unless the user says otherwise
        Assert.Contains(preview.Rows[0].Warnings, w => w.Code == FilingWarnings.SimilarFolder);
    }

    [Fact]
    public async Task SeriesFolder_ChoosingTheSimilarFolderFilesIntoIt()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        Directory.CreateDirectory(rig.InLib("Comics/Saga (2012)"));
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var choice = new Dictionary<string, string> { [rig.InLib("Comics/Saga")] = rig.InLib("Comics/Saga (2012)") };

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series() with { SimilarChoices = choice }), CancellationToken.None);
        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga (2012)"), Assert.Single(preview.SimilarFolders).Chosen);
        Assert.True(File.Exists(rig.InLib("Comics/Saga (2012)/Saga #001.cbz")));
        Assert.False(Directory.Exists(rig.InLib("Comics/Saga")));
    }

    [Theory]
    [InlineData("X-Men", "X-Men (1991)")]
    [InlineData("The Walking Dead", "Walking Dead (2010)")]
    [InlineData("Walking Dead", "The Walking Dead")]
    [InlineData("Spider-Man", "Spider Man")]
    [InlineData("Saga", "SAGA [2012]")]
    public void SimilarKey_IgnoresYearSpecialCharactersCaseAndArticles(string a, string b) =>
        Assert.Equal(LibraryFilingService.SimilarKey(a), LibraryFilingService.SimilarKey(b));

    [Theory]
    [InlineData("Saga", "Sagan")]
    [InlineData("X-Men", "X-Force")]
    [InlineData("Batman", "Batman Beyond")]
    public void SimilarKey_DifferentSeriesAreNotSimilar(string a, string b) =>
        Assert.NotEqual(LibraryFilingService.SimilarKey(a), LibraryFilingService.SimilarKey(b));

    [Fact]
    public async Task SeriesFolder_ExactNameIsNeverSuggested()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        Directory.CreateDirectory(rig.InLib("Comics/Saga"));
        Directory.CreateDirectory(rig.InLib("Comics/Saga (2012)"));
        var path = rig.Tagged("a.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([path], rig.Request(options: Series()), CancellationToken.None);

        Assert.Empty(preview.SimilarFolders);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), preview.Rows[0].Target);
    }

    [Fact]
    public async Task SeriesFolder_TwoFilesOfOneSeriesShareOneSuggestion()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        Directory.CreateDirectory(rig.InLib("Comics/Saga (2012)"));
        var a = rig.Tagged("a.cbz", "Saga", "1");
        var b = rig.Tagged("b.cbz", "Saga", "2");

        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(options: Series()), CancellationToken.None);

        var suggestion = Assert.Single(preview.SimilarFolders);
        Assert.Equal(2, suggestion.Files);
    }

    // ---- whole folder: plan -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Plan_SummarisesTheContentOfTheFolder()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.Null(plan.Error);
        Assert.Equal(rig.InLib("Comics/Saga"), plan.Target);
        Assert.False(plan.TargetExists);
        Assert.Equal(3, plan.ComicCount);
        Assert.Equal(1, plan.Count(FolderEntryKind.Image));
        Assert.Equal(2, plan.Count(FolderEntryKind.Text));
        Assert.Equal(["extras"], plan.SubFolders);
        Assert.Equal(6, plan.Entries.Count);
        Assert.True(plan.TotalBytes > 0);
        Assert.Equal("Saga", plan.Series);
        Assert.Equal("comic", plan.Category);
        Assert.All(plan.Entries, e => Assert.True(e.Selected));
        Assert.Equal(rig.InLib("Comics/Saga/extras/note.txt"), plan.Entries.Single(e => e.Relative == "extras/note.txt").Target);
    }

    [Fact]
    public async Task Plan_NotReadyComicsAreDeselectedAndCounted()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.Untagged("Saga/raw.cbz");

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.Equal(4, plan.ComicCount);
        Assert.Equal(1, plan.NotReadyComics);
        Assert.Equal(1, plan.ComicsLeftBehind);
        var raw = plan.Entries.Single(e => e.Relative == "raw.cbz");
        Assert.False(raw.Ready);
        Assert.False(raw.Selected);
        Assert.Equal(["series", "issue"], raw.MissingFields);
        Assert.True(plan.Selected);
    }

    [Fact]
    public async Task Plan_ExcludePatternsKeepEntriesBehind()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.Plain("Saga/Thumbs.db");
        rig.Plain("Saga/extras/readme.nfo");

        var plan = await PlanAsync(rig, folder, Whole(exclude: ["*.nfo", "Thumbs.db"]));

        var excluded = plan.Entries.Where(e => e.SkipCode == FolderSkipCodes.Excluded).Select(e => e.Relative).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Thumbs.db", "extras/readme.nfo"], excluded);
        Assert.All(plan.Entries.Where(e => e.SkipCode is not null), e => Assert.False(e.Selected));
    }

    [Fact]
    public async Task Plan_NoExcludePatternsMeansEverythingIsTakenAlong()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.Plain("Saga/Thumbs.db");
        rig.Plain("Saga/readme.nfo");

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.All(plan.Entries, e => Assert.True(e.Selected));
        Assert.Contains(plan.Entries, e => e.Relative == "Thumbs.db");
    }

    [Fact]
    public async Task Plan_ExcludedFolderIsNotWalked()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.Plain("Saga/@eaDir/thumb.jpg");

        var plan = await PlanAsync(rig, folder, Whole(exclude: ["@eaDir"]));

        Assert.DoesNotContain(plan.Entries, e => e.Relative.StartsWith("@eaDir", StringComparison.Ordinal));
        Assert.Contains(plan.SkippedFolders, s => s.Relative == "@eaDir" && s.Code == FolderSkipCodes.Excluded);
    }

    [Fact]
    public async Task Plan_SymlinkIsNotFollowedAndReported()
    {
        var io = new FakeFilingIo { SameVolume = true };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        rig.Plain("Saga/escape.txt", "secret");
        io.Links.Add(Path.Combine(folder, "escape.txt"));
        Directory.CreateDirectory(Path.Combine(folder, "linkdir"));
        File.WriteAllText(Path.Combine(folder, "linkdir", "inside.txt"), "x");
        io.Links.Add(Path.Combine(folder, "linkdir"));

        var plan = await PlanAsync(rig, folder, Whole());

        var link = plan.Entries.Single(e => e.Relative == "escape.txt");
        Assert.Equal(FolderSkipCodes.Link, link.SkipCode);
        Assert.False(link.Selected);
        Assert.Contains(plan.SkippedFolders, s => s.Relative == "linkdir" && s.Code == FolderSkipCodes.Link);
        Assert.DoesNotContain(plan.Entries, e => e.Relative.StartsWith("linkdir", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plan_UnreadableSubFolderIsReportedAndNotMoved()
    {
        var io = new FakeFilingIo { SameVolume = true };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        rig.Plain("Saga/locked/secret.txt");
        io.Unreadable.Add(Path.Combine(folder, "locked"));

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.Contains(plan.SkippedFolders, s => s.Relative == "locked" && s.Code == FolderSkipCodes.Unreadable);
        Assert.DoesNotContain("locked", plan.SubFolders);
        Assert.DoesNotContain(plan.Entries, e => e.Relative.StartsWith("locked", StringComparison.Ordinal));
        Assert.Null(plan.Error);
    }

    [Fact]
    public async Task Plan_UnreadableSourceFolderIsAnError()
    {
        var io = new FakeFilingIo { SameVolume = true };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        io.Unreadable.Add(folder);

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.NotNull(plan.Error);
        Assert.False(plan.CanRun);
        Assert.False(plan.Selected);
    }

    [Fact]
    public async Task Plan_ADownloadFolderItselfCannotBeTakenAlong()
    {
        using var rig = new FilingRig();
        SagaFolder(rig);
        rig.Settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "Saga" }];

        var plan = await PlanAsync(rig, Path.Combine(rig.Down, "Saga"), Whole());

        Assert.Contains("cannot be taken along", plan.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_AFolderInTheLibraryIsRefused()
    {
        using var rig = new FilingRig();
        rig.Tagged("x.cbz");
        var folder = Path.Combine(rig.Lib, "Comics", "Saga");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "x");

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.NotNull(plan.Error);
        Assert.False(plan.CanRun);
    }

    [Fact]
    public async Task Plan_FolderOutsideTheSharesIsRefused()
    {
        using var rig = new FilingRig();
        var outside = Path.Combine(Path.GetTempPath(), "cbq-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "a.txt"), "x");

            var plan = await PlanAsync(rig, outside, Whole());

            Assert.Contains("not inside the configured shares", plan.Error, StringComparison.Ordinal);
            Assert.All(plan.Entries, e => Assert.Null(e.Target));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Plan_ReadOnlyLibraryAndMissingTargetFolderAreErrors()
    {
        using (var rig = new FilingRig(readOnlyLibrary: true))
        {
            var folder = SagaFolder(rig);
            var plan = await PlanAsync(rig, folder, Whole());
            Assert.Contains("read-only", plan.Error, StringComparison.Ordinal);
        }

        using (var rig = new FilingRig())
        {
            rig.Settings.Library.Targets = [];
            var folder = SagaFolder(rig);
            var plan = await PlanAsync(rig, folder, Whole());
            Assert.Contains("No target folder", plan.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Plan_SourceFolderInsideAnotherSourceIsPartOfIt()
    {
        using var rig = new FilingRig();
        SagaFolder(rig);
        var inner = Path.Combine(rig.Down, "Saga", "extras");

        var preview = await rig.Service.PreviewAsync([Path.Combine(rig.Down, "Saga"), inner], rig.Request(options: Whole()), CancellationToken.None);

        Assert.Single(preview.FolderPlans);
    }

    [Fact]
    public async Task Plan_FilesOfOneFolderOfferTheWholeFolderWithTheOtherFiles()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var one = Path.Combine(folder, "Saga 1.cbz");

        var plan = await PlanAsync(rig, folder, Whole(), paths: [one]);

        Assert.Equal(5, plan.ExtraFiles);
        Assert.True(plan.ExtraBytes > 0);
        Assert.Equal(6, plan.Entries.Count);
    }

    [Fact]
    public async Task Plan_OnlyTheSelectedFilesFilesThemOnTheirOwn()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var one = Path.Combine(folder, "Saga 1.cbz");

        var preview = await rig.Service.PreviewAsync([one], rig.Request(options: Whole(only: [folder])), CancellationToken.None);

        Assert.Empty(preview.FolderPlans);
        var row = Assert.Single(preview.Rows);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), row.Target);
    }

    [Fact]
    public async Task Plan_SeveralFoldersGetOnePlanEach()
    {
        using var rig = new FilingRig();
        SagaFolder(rig, "Saga");
        rig.Tagged("Paper Girls/pg1.cbz", "Paper Girls", "1");
        var paths = new[] { Path.Combine(rig.Down, "Saga", "Saga 1.cbz"), Path.Combine(rig.Down, "Paper Girls", "pg1.cbz") };

        var preview = await rig.Service.PreviewAsync(paths, rig.Request(options: Whole()), CancellationToken.None);

        Assert.Equal(2, preview.FolderPlans.Count);
        Assert.Contains(preview.FolderPlans, p => p.Target == rig.InLib("Comics/Saga"));
        Assert.Contains(preview.FolderPlans, p => p.Target == rig.InLib("Comics/Paper Girls"));
    }

    [Fact]
    public async Task Plan_ManyComicsAreChecked()
    {
        using var rig = new FilingRig();
        for (var i = 1; i <= 24; i++)
        {
            rig.Tagged($"Saga/s{i:00}.cbz", "Saga", i.ToString());
        }

        for (var i = 0; i < 3; i++)
        {
            rig.Untagged($"Saga/raw{i}.cbz");
        }

        var plan = await PlanAsync(rig, Path.Combine(rig.Down, "Saga"), Whole());

        Assert.Equal(27, plan.ComicCount);
        Assert.Equal(3, plan.NotReadyComics);
    }

    // ---- whole folder: library / names ---------------------------------------------------------------------------------

    [Fact]
    public async Task Plan_LibraryComesFromTheCategoryOfTheDownloadFolder()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        rig.Tagged("Mangas/Berserk/b1.cbz", "Berserk", "1", manga: "No");
        rig.Tagged("Comics/Saga/s1.cbz", "Saga", "1", manga: "Yes");

        var manga = await PlanAsync(rig, Path.Combine(rig.Down, "Mangas", "Berserk"), Whole());
        var comic = await PlanAsync(rig, Path.Combine(rig.Down, "Comics", "Saga"), Whole());

        Assert.Equal("manga", manga.Category);
        Assert.Equal(rig.InLib("Manga/Berserk"), manga.Target);
        Assert.Contains(comic.Warnings, w => w.Code == FilingWarnings.FieldContradictsFolder);
        Assert.Equal("comic", comic.Category);
    }

    [Fact]
    public async Task Plan_GeneralFolderWithoutAChoiceIsUndecided()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);

        var undecided = await PlanAsync(rig, folder, Whole(), general: GeneralLibraryChoices.Undecided);
        var manga = await PlanAsync(rig, folder, Whole(), general: GeneralLibraryChoices.Manga);
        var overridden = await PlanAsync(rig, folder, Whole(), general: GeneralLibraryChoices.Undecided, categories: new Dictionary<string, string> { [folder] = "manga" });

        Assert.True(undecided.Undecided);
        Assert.False(undecided.CanRun);
        Assert.False(undecided.Selected);
        Assert.Equal(rig.InLib("Manga/Saga"), manga.Target);
        Assert.Equal(rig.InLib("Manga/Saga"), overridden.Target);
    }

    [Fact]
    public async Task Plan_FolderNameIsKeptByDefaultAndRenamedByTemplateOnRequest()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig, "saga_old_scans");

        var kept = await PlanAsync(rig, folder, Whole());
        var renamed = await PlanAsync(rig, folder, Whole(rename: true));
        var custom = await PlanAsync(rig, folder, Whole(rename: true) with { SeriesFolderTemplate = "{series} [DE]" });

        Assert.Equal(rig.InLib("Comics/saga_old_scans"), kept.Target);
        Assert.Equal(rig.InLib("Comics/Saga"), renamed.Target);
        Assert.Equal(rig.InLib("Comics/Saga [DE]"), custom.Target);
    }

    [Fact]
    public async Task Plan_ExistingTargetFolderIsMergedCaseInsensitively()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        Directory.CreateDirectory(rig.InLib("Comics/SAGA"));

        var plan = await PlanAsync(rig, folder, Whole());

        Assert.Equal(rig.InLib("Comics/SAGA"), plan.Target);
        Assert.True(plan.TargetExists);
    }

    [Fact]
    public async Task Plan_SimilarTargetFolderIsOnlySuggested()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        Directory.CreateDirectory(rig.InLib("Comics/Saga (2012)"));

        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var choice = new Dictionary<string, string> { [rig.InLib("Comics/Saga")] = rig.InLib("Comics/Saga (2012)") };
        var chosen = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(similar: choice)), CancellationToken.None);

        Assert.Equal(rig.InLib("Comics/Saga"), preview.FolderPlans[0].Target);
        Assert.Equal(rig.InLib("Comics/Saga (2012)"), Assert.Single(preview.SimilarFolders).Existing[0]);
        Assert.Equal(rig.InLib("Comics/Saga (2012)"), chosen.FolderPlans[0].Target);
        Assert.True(chosen.FolderPlans[0].TargetExists);
    }

    // ---- whole folder: run (move) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Move_TakesAllContentAndRemovesTheEmptiedSourceFolder()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.Equal(6, run.Batch.Files.Count);
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/cover.jpg")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/series.json")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/extras/note.txt")));
        Assert.False(Directory.Exists(folder));
        var summary = Assert.Single(run.Folders);
        Assert.Equal(6, summary.Done);
        Assert.True(summary.SourceRemoved);
        Assert.Equal(0, summary.LeftBehind);
        Assert.True(summary.Bytes > 0);
        Assert.Contains(rig.Seen, e => e.Kind == FileEventKind.Moved && e.Path == Path.Combine(folder, "Saga 1.cbz"));
    }

    [Fact]
    public async Task Move_KeepsTheSourceFolderWhenTheSwitchIsOff()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.Settings.Library.RemoveEmptyFolders = false;
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(Directory.Exists(folder));
        Assert.False(Assert.Single(run.Folders).SourceRemoved);
    }

    [Fact]
    public async Task Move_NotReadyComicsStayBehindAndKeepTheFolder()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var raw = rig.Untagged("Saga/raw.cbz");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(File.Exists(raw));
        Assert.True(Directory.Exists(folder));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/raw.cbz")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));
        var summary = Assert.Single(run.Folders);
        Assert.Equal(1, summary.LeftBehind);
        Assert.False(summary.SourceRemoved);
        // the emptied sub folder is removed, the one with the left over file is not
        Assert.False(Directory.Exists(Path.Combine(folder, "extras")));
    }

    [Fact]
    public async Task Move_DeselectedEntriesStayInTheSource()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var plan = preview.FolderPlans[0];
        plan = plan with { Entries = [.. plan.Entries.Select(e => e.Relative == "cover.jpg" ? e with { Selected = false } : e)] };
        preview = preview with { FolderPlans = [plan] };

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(folder, "cover.jpg")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/cover.jpg")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/series.json")));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task Move_EmptySubFoldersAreRecreatedInTheTarget()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        Directory.CreateDirectory(Path.Combine(folder, "empty", "deeper"));
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(Directory.Exists(rig.InLib("Comics/Saga/empty/deeper")));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Move_SymlinkAndUnreadableFolderStayBehindAndAreNotTouched()
    {
        var io = new FakeFilingIo { SameVolume = true };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        var link = rig.Plain("Saga/escape.txt", "secret");
        rig.Plain("Saga/locked/secret.txt");
        io.Links.Add(link);
        io.Unreadable.Add(Path.Combine(folder, "locked"));
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(File.Exists(link));
        Assert.True(File.Exists(Path.Combine(folder, "locked", "secret.txt")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/escape.txt")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/locked/secret.txt")));
        Assert.True(Directory.Exists(folder));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));
        Assert.Equal(2, Assert.Single(run.Folders).LeftBehind);
    }

    [Fact]
    public async Task Move_ExcludedEntriesStayBehind()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var thumbs = rig.Plain("Saga/Thumbs.db");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(exclude: ["Thumbs.db"])), CancellationToken.None);

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(File.Exists(thumbs));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Thumbs.db")));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task Move_UndecidedFolderIsNotMoved()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(), general: GeneralLibraryChoices.Undecided), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Empty(run.Batch.Files);
        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
    }

    [Fact]
    public async Task Move_DryRunChangesNothing()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, new FilingRunOptions { Context = rig.Context() with { DryRun = true } }, null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
        Assert.False(Directory.Exists(rig.InLib("Comics/Saga")));
        Assert.All(run.Batch.Files, f => Assert.Equal("dry-run", f.Detail));
    }

    [Fact]
    public async Task Move_UndoMovesEverythingBack()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var job = Guid.NewGuid();
        await rig.Service.RunAsync(preview, Run(rig, job), null, CancellationToken.None);
        Assert.False(Directory.Exists(folder));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.All(undo.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.Equal(6, undo.Files.Count);
        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
        Assert.True(File.Exists(Path.Combine(folder, "extras", "note.txt")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));
    }

    // ---- whole folder: merge with an existing folder ----------------------------------------------------------------------

    [Fact]
    public async Task Merge_SameFileIsADuplicateAndDifferentOneIsSkippedByDefault()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        File.Copy(Path.Combine(folder, "cover.jpg"), rig.PlainInLib("Comics/Saga/cover.jpg"), overwrite: true);
        rig.PlainInLib("Comics/Saga/series.json", "different content");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var plan = preview.FolderPlans[0];
        Assert.True(plan.TargetExists);
        Assert.Equal(FilingConflict.Duplicate, plan.Entries.Single(e => e.Relative == "cover.jpg").Conflict);
        Assert.Equal(FilingConflict.Different, plan.Entries.Single(e => e.Relative == "series.json").Conflict);
        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(folder, "cover.jpg")));
        Assert.True(File.Exists(Path.Combine(folder, "series.json")));
        Assert.Equal("different content", File.ReadAllText(rig.InLib("Comics/Saga/series.json")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));
        Assert.Equal("duplicate", run.Batch.Files.Single(f => f.Path.EndsWith("cover.jpg", StringComparison.Ordinal)).Detail);
        Assert.Equal("conflict", run.Batch.Files.Single(f => f.Path.EndsWith("series.json", StringComparison.Ordinal)).Detail);
        Assert.True(Directory.Exists(folder)); // two files stayed
        Assert.Equal(2, run.Folders[0].Skipped);
    }

    [Fact]
    public async Task Merge_KeepBothAddsASuffix()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.PlainInLib("Comics/Saga/series.json", "different content");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var plan = preview.FolderPlans[0];
        preview = preview with { FolderPlans = [plan with { Entries = [.. plan.Entries.Select(e => e.Relative == "series.json" ? e with { Resolution = FilingResolution.KeepBoth } : e)] }] };

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal("different content", File.ReadAllText(rig.InLib("Comics/Saga/series.json")));
        Assert.Equal("{}", File.ReadAllText(rig.InLib("Comics/Saga/series (1).json")));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Merge_ReplaceMovesTheOldFileToTheTrashFirst()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.PlainInLib("Comics/Saga/series.json", "old content");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var plan = preview.FolderPlans[0];
        preview = preview with { FolderPlans = [plan with { Entries = [.. plan.Entries.Select(e => e.Relative == "series.json" ? e with { Resolution = FilingResolution.Replace } : e)] }] };
        var job = Guid.NewGuid();

        await rig.Service.RunAsync(preview, Run(rig, job), null, CancellationToken.None);

        Assert.Equal("{}", File.ReadAllText(rig.InLib("Comics/Saga/series.json")));
        var entries = await rig.EntriesAsync(job);
        Assert.Contains(entries, e => e.Message is not null && e.Message.Contains("Replaced by", StringComparison.Ordinal));
        var blobs = await rig.Log!.GetBlobsAsync(entries.First(e => e.Message is not null && e.Message.Contains("Replaced by", StringComparison.Ordinal)).Id, CancellationToken.None);
        Assert.Contains(blobs, b => b.Kind == ChangeBlobKind.TrashFile);
    }

    [Fact]
    public async Task Merge_DuplicateCanMoveTheSourceToTheTrash()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        File.Copy(Path.Combine(folder, "cover.jpg"), rig.PlainInLib("Comics/Saga/cover.jpg"), overwrite: true);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var plan = preview.FolderPlans[0];
        preview = preview with { FolderPlans = [plan with { Entries = [.. plan.Entries.Select(e => e.Relative == "cover.jpg" ? e with { Resolution = FilingResolution.TrashSource } : e)] }] };

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(folder, "cover.jpg")));
        Assert.False(Directory.Exists(folder));
    }

    // ---- whole folder: copy ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Copy_LeavesTheSourceAndVerifiesTheCopies()
    {
        var io = new FakeFilingIo { SameVolume = true };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.Equal(6, io.Copies);
        Assert.True(File.Exists(Path.Combine(folder, "Saga 1.cbz")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "Saga 1.cbz")), File.ReadAllBytes(rig.InLib("Comics/Saga/Saga 1.cbz")));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/extras/note.txt")));
        var summary = Assert.Single(run.Folders);
        Assert.Equal(FolderTransfer.Copy, summary.Transfer);
        Assert.False(summary.SourceRemoved);
        Assert.Equal(6, summary.Done);
        Assert.Empty(Directory.GetFiles(rig.InLib("Comics/Saga"), ".*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Copy_NeverRemovesTheSourceFolderEvenWhenTheSwitchIsOn()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.True(Directory.Exists(folder));
        Assert.Equal(6, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task Copy_ACorruptCopyFailsAndLeavesNothingBehind()
    {
        var io = new FakeFilingIo { SameVolume = true, Fault = "flip" };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.WriteFailed, f.Status));
        Assert.Contains("checksum", run.Batch.Files[0].Message, StringComparison.Ordinal);
        Assert.Equal(6, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.Exists(rig.InLib("Comics/Saga")) ? Directory.GetFiles(rig.InLib("Comics/Saga"), "*", SearchOption.AllDirectories) : []);
        Assert.Equal(6, run.Folders[0].Failed);
    }

    [Fact]
    public async Task Copy_UndoTakesTheCopiesOutIntoTheTrashAndNeverTouchesTheSource()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);
        var job = Guid.NewGuid();
        await rig.Service.RunAsync(preview, Run(rig, job), null, CancellationToken.None);
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));

        var undo = await rig.Service.UndoAsync(job, CancellationToken.None);

        Assert.All(undo.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.All(undo.Files, f => Assert.Equal("copy-removed", f.Detail));
        Assert.Equal(6, undo.Files.Count);
        Assert.False(File.Exists(rig.InLib("Comics/Saga/Saga 1.cbz")));
        Assert.False(File.Exists(rig.InLib("Comics/Saga/extras/note.txt")));
        Assert.Equal(6, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
        // trash entries exist (no hard delete)
        var entries = await rig.EntriesAsync(job);
        var trash = 0;
        foreach (var entry in entries)
        {
            trash += (await rig.Log!.GetBlobsAsync(entry.Id, CancellationToken.None)).Count(b => b.Kind == ChangeBlobKind.TrashFile);
        }

        Assert.Equal(6, trash);
        // a second undo has nothing left to do
        var again = await rig.Service.UndoAsync(job, CancellationToken.None);
        Assert.Empty(again.Files);
    }

    [Fact]
    public async Task Copy_ExistingDifferentFileIsSkippedAndDuplicateIsNotCopiedAgain()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        File.Copy(Path.Combine(folder, "cover.jpg"), rig.PlainInLib("Comics/Saga/cover.jpg"), overwrite: true);
        rig.PlainInLib("Comics/Saga/series.json", "different");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal("duplicate", run.Batch.Files.Single(f => f.Path.EndsWith("cover.jpg", StringComparison.Ordinal)).Detail);
        Assert.Equal("conflict", run.Batch.Files.Single(f => f.Path.EndsWith("series.json", StringComparison.Ordinal)).Detail);
        Assert.Equal("different", File.ReadAllText(rig.InLib("Comics/Saga/series.json")));
        Assert.Equal(4, run.Folders[0].Done);
    }

    [Fact]
    public async Task Copy_KeepBothAndReplace()
    {
        using var rig = new FilingRig();
        var folder = SagaFolder(rig);
        rig.PlainInLib("Comics/Saga/series.json", "old");
        rig.PlainInLib("Comics/Saga/cover.jpg", "old cover");
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole(FolderTransfer.Copy)), CancellationToken.None);
        var plan = preview.FolderPlans[0];
        preview = preview with
        {
            FolderPlans =
            [
                plan with
                {
                    Entries =
                    [
                        .. plan.Entries.Select(e => e.Relative switch
                        {
                            "series.json" => e with { Resolution = FilingResolution.KeepBoth },
                            "cover.jpg" => e with { Resolution = FilingResolution.Replace },
                            _ => e,
                        }),
                    ],
                },
            ],
        };

        await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.Equal("old", File.ReadAllText(rig.InLib("Comics/Saga/series.json")));
        Assert.Equal("{}", File.ReadAllText(rig.InLib("Comics/Saga/series (1).json")));
        Assert.Equal("cover", File.ReadAllText(rig.InLib("Comics/Saga/cover.jpg")));
    }

    // ---- whole folder: other volume / NAS ---------------------------------------------------------------------------------

    [Fact]
    public async Task OtherVolume_CopiesVerifiesAndRemovesTheSourceWithProgressOfFilesAndBytes()
    {
        var io = new FakeFilingIo { SameVolume = false, Delay = TimeSpan.FromMilliseconds(15) };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);
        var reports = new List<BatchProgress>();

        var run = await rig.Service.RunAsync(preview, Run(rig), new Progress(reports), CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.Success, f.Status));
        Assert.Equal(6, io.Copies);
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(rig.InLib("Comics/Saga/extras/note.txt")));
        var lines = reports.Select(r => r.LogLine).OfType<string>().Where(l => l.Contains(" files, ", StringComparison.Ordinal)).ToList();
        Assert.Equal(6, lines.Count);
        Assert.Contains("6 of 6 files", lines[^1], StringComparison.Ordinal);
        Assert.Contains(" B of ", lines[0], StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(rig.InLib("Comics/Saga"), ".*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task OtherVolume_ACopyErrorLeavesTheSourceUntouched()
    {
        var io = new FakeFilingIo { SameVolume = false, Fault = "throw" };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        var run = await rig.Service.RunAsync(preview, Run(rig), null, CancellationToken.None);

        Assert.All(run.Batch.Files, f => Assert.Equal(OperationStatus.WriteFailed, f.Status));
        Assert.Equal(6, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.Exists(rig.InLib("Comics/Saga")) ? Directory.GetFiles(rig.InLib("Comics/Saga"), "*", SearchOption.AllDirectories) : []);
        Assert.False(run.Folders[0].SourceRemoved);
    }

    [Fact]
    public async Task OtherVolume_CancelStopsTheRunAndKeepsWhatIsNotDone()
    {
        using var cts = new CancellationTokenSource();
        var io = new FakeFilingIo { SameVolume = false, Delay = TimeSpan.FromMilliseconds(5) };
        io.AfterCopy = count =>
        {
            if (count == 2)
            {
                cts.Cancel();
            }
        };
        using var rig = new FilingRig(io);
        var folder = SagaFolder(rig);
        var preview = await rig.Service.PreviewAsync([folder], rig.Request(options: Whole()), CancellationToken.None);

        RunOutcome outcome;
        try
        {
            var run = await rig.Service.RunAsync(preview, Run(rig), null, cts.Token);
            outcome = new RunOutcome(run.Batch.Outcome, run.Batch.Files.Count(f => f.Status == OperationStatus.Success));
        }
        catch (OperationCanceledException)
        {
            outcome = new RunOutcome(BatchOutcome.Cancelled, -1);
        }

        Assert.Equal(BatchOutcome.Cancelled, outcome.Outcome);
        var left = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length;
        var filed = Directory.GetFiles(rig.InLib("Comics/Saga"), "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith('.')).Count();
        Assert.True(left + filed >= 6 && left > 0 && filed < 6, $"left {left}, filed {filed}");
        Assert.Empty(Directory.GetFiles(rig.InLib("Comics/Saga"), ".*.tmp", SearchOption.AllDirectories));
        Assert.True(Directory.Exists(folder));
    }

    private sealed record RunOutcome(BatchOutcome Outcome, int Succeeded);

    // ---- settings ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Settings_DefaultsAndOptionsFromSettings()
    {
        var library = new LibrarySettings();

        var files = LibraryFilingOptions.FromSettings(library, folderEntry: false);
        var folder = LibraryFilingOptions.FromSettings(library, folderEntry: true);

        Assert.Equal(FilingMode.Files, files.Mode);
        Assert.Equal(FilingMode.WholeFolder, folder.Mode);
        Assert.True(files.CreateSeriesFolder);
        Assert.Equal("{series}", files.SeriesFolderTemplate);
        Assert.Equal(FolderTransfer.Move, folder.FolderTransfer);
        Assert.False(folder.RenameFolderByTemplate);
        Assert.Empty(folder.ExcludePatterns);
    }

    [Fact]
    public void Settings_NormalizeIsTolerant()
    {
        var settings = new AppSettings();
        settings.Library.DefaultModeForFiles = "nonsense";
        settings.Library.DefaultModeForFolder = "";
        settings.Library.FolderTransfer = "COPY";
        settings.Library.SeriesFolderTemplate = "  ";
        settings.Library.ExcludePatterns = ["*.nfo", " ", "*.NFO", "Thumbs.db"];

        SettingsRules.NormalizeLibrary(settings);

        Assert.Equal("files", settings.Library.DefaultModeForFiles);
        Assert.Equal("folder", settings.Library.DefaultModeForFolder);
        Assert.Equal("copy", settings.Library.FolderTransfer);
        Assert.Equal("{series}", settings.Library.SeriesFolderTemplate);
        Assert.Equal(["*.nfo", "Thumbs.db"], settings.Library.ExcludePatterns);
    }

    [Theory]
    [InlineData("*.nfo", "movie.NFO", true)]
    [InlineData("*.nfo", "movie.txt", false)]
    [InlineData("Thumbs.db", "thumbs.db", true)]
    [InlineData("a?c.txt", "abc.txt", true)]
    [InlineData("a?c.txt", "abbc.txt", false)]
    [InlineData("extras/*.txt", "x.txt", false)]
    public void ExcludePattern_MatchesLikeAGlob(string pattern, string name, bool expected) =>
        Assert.Equal(expected, LibraryFilingService.MatchesAny([pattern], name, name));

    [Fact]
    public void ExcludePattern_WithAFolderPartMatchesTheRelativePath() =>
        Assert.True(LibraryFilingService.MatchesAny(["extras/*.txt"], "x.txt", "extras/x.txt"));

    [Fact]
    public async Task FileAfterTagging_UsesTheSeriesFolderSwitchOfTheSettings()
    {
        using var rig = new FilingRig();
        rig.Settings.FileRename.Template = "{series} #{issue}";
        var path = rig.Tagged("a.cbz", "Saga", "1");
        var tagged = new BatchResult
        {
            Kind = BatchKind.AutoTag,
            Files = [FileResult.Ok(path)],
            Outcome = BatchOutcome.Succeeded,
            StartedUtc = DateTimeOffset.UtcNow,
            FinishedUtc = DateTimeOffset.UtcNow,
        };

        var result = await rig.Service.FileAfterTaggingAsync(tagged, rig.Context(), null, CancellationToken.None);

        Assert.Equal(1, result.Filed);
        Assert.True(File.Exists(rig.InLib("Comics/Saga/Saga #001.cbz")));
    }

    private sealed class Progress(List<BatchProgress> reports) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => reports.Add(value);
    }
}
