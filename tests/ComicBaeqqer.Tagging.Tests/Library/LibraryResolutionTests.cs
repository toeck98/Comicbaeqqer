#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Library;

// Plan 11 section 11.1 (package K2): which library a file goes to (folder category, choice for general files, mixed selections).
public sealed class LibraryResolutionTests
{
    // ---- ResolveLibrary (pure) ----------------------------------------------------------------------------------------

    [Theory]
    // user choice wins over everything
    [InlineData("manga", "comic", "comic", "No", "manga", LibrarySource.User)]
    [InlineData("comic", "manga", "manga", "Yes", "comic", LibrarySource.User)]
    // folder category beats field and choice
    [InlineData(null, "comic", "manga", "Yes", "comic", LibrarySource.Folder)]
    [InlineData(null, "manga", "comic", "No", "manga", LibrarySource.Folder)]
    [InlineData("", "manga", "", null, "manga", LibrarySource.Folder)]
    // general folder or outside: the choice
    [InlineData(null, "general", "comic", "Yes", "comic", LibrarySource.General)]
    [InlineData(null, null, "manga", "No", "manga", LibrarySource.General)]
    [InlineData(null, "general", "field", "Yes", "manga", LibrarySource.Field)]
    [InlineData(null, null, "field", "YesAndRightToLeft", "manga", LibrarySource.Field)]
    [InlineData(null, null, "field", "No", "comic", LibrarySource.Field)]
    [InlineData(null, null, "field", null, "comic", LibrarySource.Field)]
    [InlineData(null, null, "field", "", "comic", LibrarySource.Field)]
    // no choice: undecided
    [InlineData(null, "general", "", "Yes", null, LibrarySource.Undecided)]
    [InlineData(null, null, null, "Yes", null, LibrarySource.Undecided)]
    [InlineData(null, null, "bogus", null, null, LibrarySource.Undecided)]
    public void ResolveLibrary_FollowsTheOrderOfThePlan(string? user, string? folder, string? general, string? field, string? expected, LibrarySource source)
    {
        var result = LibraryFilingService.ResolveLibrary(user, folder, general, field);

        Assert.Equal(expected, result.Category);
        Assert.Equal(source, result.Source);
        Assert.Equal(expected is null, result.Undecided);
    }

    [Theory]
    [InlineData("comic", "comic")]
    [InlineData(" Manga ", "manga")]
    [InlineData("FIELD", "field")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("whatever", "")]
    public void GeneralChoices_NormalizeTolerantly(string? input, string expected) =>
        Assert.Equal(expected, GeneralLibraryChoices.Normalize(input));

    // ---- preview ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_ComicFolderDecidesEvenWhenTheMangaFieldSaysNothing()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("Comics/a.cbz", "Saga", "1");

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: ""), CancellationToken.None)).Rows);

        Assert.Equal("comic", row.Category);
        Assert.Equal(LibrarySource.Folder, row.CategorySource);
        Assert.Equal("comic", row.FolderCategory);
        Assert.False(row.Undecided);
        Assert.True(row.Selected);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), row.Target);
        Assert.DoesNotContain(row.Warnings, w => w.Code == FilingWarnings.FieldContradictsFolder);
    }

    [Fact]
    public async Task Preview_MangaFolderDecidesEvenWhenTheFileIsNotTaggedAsManga()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("Mangas/b.cbz", "Berserk", "1");

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: ""), CancellationToken.None)).Rows);

        Assert.Equal("manga", row.Category);
        Assert.Equal(rig.InLib("Manga/Berserk/Berserk #001.cbz"), row.Target);
    }

    [Fact]
    public async Task Preview_FolderBelowACategoryFolderBelongsToItsCategory()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("Mangas/Berserk/Band 1/b.cbz", "Berserk", "1");

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: ""), CancellationToken.None)).Rows);

        Assert.Equal("manga", row.Category);
    }

    [Fact]
    public async Task Preview_GeneralFolderWithoutChoiceIsUndecidedAndNotMoved()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("x/a.cbz", "Saga", "1");

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: GeneralLibraryChoices.Undecided), CancellationToken.None)).Rows);

        Assert.True(row.Undecided);
        Assert.Equal("", row.Category);
        Assert.Equal(LibrarySource.Undecided, row.CategorySource);
        Assert.False(row.Selected);
        Assert.False(row.CanRun);
        Assert.Null(row.Target);
        Assert.Contains(row.Warnings, w => w.Code == FilingWarnings.LibraryUndecided);
    }

    [Fact]
    public async Task Preview_FileOutsideEveryDownloadFolderBehavesLikeGeneral()
    {
        using var rig = new FilingRig();
        rig.Settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", Path = "Comics", Category = "comic" }];
        var path = rig.Tagged("elsewhere/a.cbz", "Saga", "1");

        var undecided = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: ""), CancellationToken.None)).Rows);
        var comic = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: "comic"), CancellationToken.None)).Rows);

        Assert.True(undecided.Undecided);
        Assert.Null(undecided.FolderCategory);
        Assert.Equal("comic", comic.Category);
        Assert.Equal(LibrarySource.General, comic.CategorySource);
    }

    [Theory]
    [InlineData("comic", "Comics", "comic")]
    [InlineData("manga", "Manga", "manga")]
    public async Task Preview_GeneralChoiceComicOrMangaAppliesToAllGeneralFiles(string choice, string folder, string expected)
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var a = rig.Tagged("x/a.cbz", "Saga", "1", manga: "Yes");
        var b = rig.Tagged("x/b.cbz", "Saga", "2", manga: "No");

        var preview = await rig.Service.PreviewAsync([a, b], rig.Request(general: choice), CancellationToken.None);

        Assert.All(preview.Rows, r => Assert.Equal(expected, r.Category));
        Assert.Equal(rig.InLib($"{folder}/Saga/Saga #001.cbz"), preview.Rows[0].Target);
        Assert.Equal(rig.InLib($"{folder}/Saga/Saga #002.cbz"), preview.Rows[1].Target);
    }

    [Fact]
    public async Task Preview_GeneralChoiceByFieldUsesTheMangaFieldAndCountsMissingValuesAsComic()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var manga = rig.Tagged("x/a.cbz", "Berserk", "1", manga: "YesAndRightToLeft");
        var none = rig.Tagged("x/b.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([manga, none], rig.Request(general: "field"), CancellationToken.None);

        Assert.Equal("manga", preview.Rows[0].Category);
        Assert.Equal("comic", preview.Rows[1].Category);
    }

    [Fact]
    public async Task Preview_MixedSelectionEachFileFollowsItsOwnFolderAndOneChoiceCoversTheGeneralFiles()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var comic = rig.Tagged("Comics/c.cbz", "Saga", "1");
        var manga = rig.Tagged("Mangas/m.cbz", "Berserk", "1");
        var general1 = rig.Tagged("x/g1.cbz", "Akira", "1");
        var general2 = rig.Tagged("y/g2.cbz", "Akira", "2");

        var preview = await rig.Service.PreviewAsync([comic, manga, general1, general2], rig.Request(general: "manga"), CancellationToken.None);

        Assert.Equal(["comic", "manga", "manga", "manga"], preview.Rows.Select(r => r.Category));
        Assert.Equal([LibrarySource.Folder, LibrarySource.Folder, LibrarySource.General, LibrarySource.General], preview.Rows.Select(r => r.CategorySource));
    }

    [Fact]
    public async Task Preview_MixedSelectionWithoutChoiceLeavesOnlyTheGeneralFilesUndecided()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var comic = rig.Tagged("Comics/c.cbz", "Saga", "1");
        var general = rig.Tagged("x/g.cbz", "Akira", "1");

        var preview = await rig.Service.PreviewAsync([comic, general], rig.Request(general: ""), CancellationToken.None);

        Assert.False(preview.Rows[0].Undecided);
        Assert.True(preview.Rows[0].Selected);
        Assert.True(preview.Rows[1].Undecided);
        Assert.Single(preview.Selected);
    }

    [Fact]
    public async Task Preview_NestedDownloadFoldersTheDeeperOneDecides()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders(rootCategory: "comic");
        var inMangas = rig.Tagged("Mangas/m.cbz", "Berserk", "1");
        var inRoot = rig.Tagged("other/o.cbz", "Saga", "1");

        var preview = await rig.Service.PreviewAsync([inMangas, inRoot], rig.Request(general: ""), CancellationToken.None);

        Assert.Equal("manga", preview.Rows[0].Category);
        Assert.Equal("comic", preview.Rows[1].Category);
    }

    [Fact]
    public async Task Preview_UserChoicePerFileBeatsTheFolderAndSuppressesTheWarning()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("Comics/c.cbz", "Berserk", "1", manga: "Yes");
        var overrides = new Dictionary<string, string> { [path] = "manga" };

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(categories: overrides, general: ""), CancellationToken.None)).Rows);

        Assert.Equal("manga", row.Category);
        Assert.Equal(LibrarySource.User, row.CategorySource);
        Assert.DoesNotContain(row.Warnings, w => w.Code == FilingWarnings.FieldContradictsFolder);
    }

    [Fact]
    public async Task Preview_UserChoiceMakesAnUndecidedRowRunnable()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("x/g.cbz", "Akira", "1");
        var overrides = new Dictionary<string, string> { [path] = "comic" };

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(categories: overrides, general: ""), CancellationToken.None)).Rows);

        Assert.False(row.Undecided);
        Assert.True(row.Selected);
        Assert.Equal(rig.InLib("Comics/Akira/Akira #001.cbz"), row.Target);
    }

    // ---- warning when field and folder disagree -----------------------------------------------------------------------

    [Theory]
    [InlineData("Comics", "Yes", true)]
    [InlineData("Comics", "YesAndRightToLeft", true)]
    [InlineData("Comics", "No", false)]
    [InlineData("Comics", null, false)]
    [InlineData("Comics", "Unknown", false)]
    [InlineData("Mangas", "No", true)]
    [InlineData("Mangas", "Yes", false)]
    [InlineData("Mangas", "YesAndRightToLeft", false)]
    [InlineData("Mangas", null, false)]
    [InlineData("Mangas", "Unknown", false)]
    public async Task Preview_WarnsWhenTheMangaFieldContradictsTheFolderButDoesNotBlock(string folder, string? field, bool warns)
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged($"{folder}/f.cbz", "Saga", "1", manga: field);

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: ""), CancellationToken.None)).Rows);

        Assert.Equal(warns, row.Warnings.Any(w => w.Code == FilingWarnings.FieldContradictsFolder));
        Assert.Equal(folder == "Comics" ? "comic" : "manga", row.Category); // the folder wins without a user choice
        Assert.True(row.Selected); // a warning never blocks
    }

    [Fact]
    public async Task Preview_NoContradictionWarningForGeneralFiles()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var path = rig.Tagged("x/g.cbz", "Saga", "1", manga: "Yes");

        var row = Assert.Single((await rig.Service.PreviewAsync([path], rig.Request(general: "comic"), CancellationToken.None)).Rows);

        Assert.DoesNotContain(row.Warnings, w => w.Code == FilingWarnings.FieldContradictsFolder);
    }

    // ---- remembered choice (settings) ---------------------------------------------------------------------------------

    [Fact]
    public void RememberedGeneralChoice_DefaultsToNothingAndIsNormalizedOnSave()
    {
        var folder = new LibraryFolderSetting { Root = "Down" };
        Assert.Equal("", folder.RememberedGeneralChoice);

        folder.RememberedGeneralChoice = "garbage";
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [folder];
        SettingsRules.NormalizeLibrary(settings);
        var cleaned = settings;

        Assert.Equal("", cleaned.Library.DownloadFolders[0].RememberedGeneralChoice);
    }

    [Fact]
    public void RememberedGeneralChoice_ValidValuesSurviveNormalization()
    {
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new LibraryFolderSetting { Root = "Down", RememberedGeneralChoice = "Field" }];

        SettingsRules.NormalizeLibrary(settings);
        var cleaned = settings;

        Assert.Equal("field", cleaned.Library.DownloadFolders[0].RememberedGeneralChoice);
    }

    // ---- scope helper -------------------------------------------------------------------------------------------------

    [Fact]
    public void Scope_ClassifiesFilesAndListsTheGeneralFolders()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var map = new LibraryFolderMap(rig.Settings.Library);
        var comic = rig.Tagged("Comics/c.cbz");
        var general = rig.Tagged("x/g.cbz");
        var general2 = rig.Tagged("y/g.cbz");

        Assert.False(LibraryFilingScope.IsGeneral(comic, map, rig.Policy));
        Assert.True(LibraryFilingScope.IsGeneral(general, map, rig.Policy));
        Assert.True(LibraryFilingScope.IsGeneral(Path.Combine(rig.Base, "outside", "o.cbz"), map, rig.Policy));
        var folders = LibraryFilingScope.GeneralFolders([comic, general, general2], map, rig.Policy);
        Assert.Single(folders); // both general files lie in the same general download folder
        Assert.Equal("", folders[0].Folder.RelativePath);
    }

    // ---- after auto-tag -----------------------------------------------------------------------------------------------

    private static BatchResult Tagged(params FileResult[] files) => new() { Kind = BatchKind.AutoTag, Files = files, Outcome = BatchOutcome.Succeeded, StartedUtc = DateTimeOffset.UtcNow, FinishedUtc = DateTimeOffset.UtcNow };

    [Fact]
    public async Task AfterAutoTag_FilesFromComicAndMangaFoldersMoveAutomatically()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var comic = rig.Tagged("Comics/c.cbz", "Saga", "1");
        var manga = rig.Tagged("Mangas/m.cbz", "Berserk", "1");

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(comic, "tagged"), FileResult.Ok(manga, "tagged")), rig.Context(), null, CancellationToken.None, GeneralLibraryChoices.Undecided);

        Assert.Equal(2, result.Filed);
        Assert.Equal(0, result.NotFiled);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), result.Result.Files[0].NewPath);
        Assert.Equal(rig.InLib("Manga/Berserk/Berserk #001.cbz"), result.Result.Files[1].NewPath);
    }

    [Fact]
    public async Task AfterAutoTag_GeneralFilesStayWhenNotToBeMovedAndTheReasonSaysWhy()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var comic = rig.Tagged("Comics/c.cbz", "Saga", "1");
        var general = rig.Tagged("x/g.cbz", "Akira", "1");

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(comic, "tagged"), FileResult.Ok(general, "tagged")), rig.Context(), null, CancellationToken.None, GeneralLibraryChoices.Undecided);

        Assert.Equal(1, result.Filed);
        Assert.Equal(1, result.NotFiled);
        Assert.True(File.Exists(general));
        Assert.Contains(result.Result.Files[1].Warnings, w => w.Contains("no library was chosen", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("comic", "Comics/Akira/Akira #001.cbz")]
    [InlineData("manga", "Manga/Akira/Akira #001.cbz")]
    public async Task AfterAutoTag_ChoiceForGeneralFilesAppliesToThisRun(string choice, string expected)
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var general = rig.Tagged("x/g.cbz", "Akira", "1");

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(general, "tagged")), rig.Context(), null, CancellationToken.None, choice);

        Assert.Equal(1, result.Filed);
        Assert.Equal(rig.InLib(expected), result.Result.Files[0].NewPath);
    }

    [Fact]
    public async Task AfterAutoTag_ChoiceByFieldFollowsTheMangaFieldOfEachGeneralFile()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var manga = rig.Tagged("x/a.cbz", "Berserk", "1", manga: "Yes");
        var comic = rig.Tagged("x/b.cbz", "Saga", "1");

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(manga, "tagged"), FileResult.Ok(comic, "tagged")), rig.Context(), null, CancellationToken.None, GeneralLibraryChoices.ByField);

        Assert.Equal(rig.InLib("Manga/Berserk/Berserk #001.cbz"), result.Result.Files[0].NewPath);
        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), result.Result.Files[1].NewPath);
    }

    [Fact]
    public async Task AfterAutoTag_FolderCategoryBeatsTheChoiceForGeneralFiles()
    {
        using var rig = new FilingRig();
        rig.UseCategoryFolders();
        var comic = rig.Tagged("Comics/c.cbz", "Saga", "1");

        var result = await rig.Service.FileAfterTaggingAsync(Tagged(FileResult.Ok(comic, "tagged")), rig.Context(), null, CancellationToken.None, GeneralLibraryChoices.Manga);

        Assert.Equal(rig.InLib("Comics/Saga/Saga #001.cbz"), result.Result.Files[0].NewPath);
    }
}
