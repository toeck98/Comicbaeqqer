#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Plan 11 section 11.1: categories of download folders (model, migration, effective category, soft validation).
public sealed class DownloadCategoryTests
{
    private static LibraryFolderMap MapOf(params (string Path, string? Category)[] downloads) => new(new LibrarySettings
    {
        DownloadFolders = [.. downloads.Select(d => new LibraryFolderSetting { Root = "Comics", Path = d.Path, Category = d.Category! })],
    });

    [Theory]
    [InlineData("general", "general")]
    [InlineData("comic", "comic")]
    [InlineData("MANGA", "manga")]
    [InlineData(" Manga ", "manga")]
    [InlineData("artbook", "general")]
    [InlineData("", "general")]
    [InlineData(null, "general")]
    public void UnknownOrMissingCategoryBecomesGeneral(string? raw, string expected) => Assert.Equal(expected, DownloadCategories.Normalize(raw));

    [Fact]
    public void NewFolderDefaultsToGeneral() => Assert.Equal("general", new LibraryFolderSetting().Category);

    [Fact]
    public async Task OldSettingsFileWithoutCategoryLoadsAsGeneral()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """
            { "Library": { "DownloadFolders": [ { "Root": "Comics", "Path": "Downloads" }, { "Root": "Comics", "Path": "Neu", "Category": "bogus" } ],
                           "Targets": [ { "Category": "comic", "Root": "Comics", "Path": "Lib" } ] } }
            """);
        var store = dir.Store();

        await store.LoadAsync(CancellationToken.None);

        Assert.Equal(["general", "general"], store.Current.Library.DownloadFolders.Select(f => f.Category));
        Assert.Equal("", store.Current.Library.HintDismissed);
    }

    [Fact]
    public async Task CategoryAndHintDismissedSurviveSaveAndReload()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Comics", Path = "A", Category = "Manga" }, new() { Root = "Comics", Path = "B", Category = "comic" }];
        settings.Library.HintDismissed = " no-target ";

        var result = await store.SaveAsync(settings, CancellationToken.None);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Values));

        var reloaded = dir.Store();
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Equal(["manga", "comic"], reloaded.Current.Library.DownloadFolders.Select(f => f.Category));
        Assert.Equal("no-target", reloaded.Current.Library.HintDismissed);
    }

    [Fact]
    public async Task SaveWithMissingTargetIsAcceptedBecauseItIsOnlyAWarning()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Comics", Path = "Manga", Category = "manga" }];

        var result = await store.SaveAsync(settings, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Single(LibrarySetupRules.MissingTargets(store.Current.Library));
    }

    [Fact]
    public async Task SameFolderTwiceKeepsOneEntryWithTheFirstCategory()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Comics", Path = "A", Category = "manga" }, new() { Root = "comics", Path = "A", Category = "comic" }];

        await store.SaveAsync(settings, CancellationToken.None);

        Assert.Equal("manga", Assert.Single(store.Current.Library.DownloadFolders).Category);
    }

    [Fact]
    public void ValidationStillRejectsDuplicatesBeforeNormalisation()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.Library.DownloadFolders = [new() { Root = "Comics", Path = "A" }, new() { Root = "Comics", Path = "A", Category = "manga" }];

        var result = store.Validate(settings);

        Assert.Contains("used twice", result.Errors["Library.DownloadFolders[1]"]);
    }

    // ---- effective category -------------------------------------------------------------------------------------------

    [Fact]
    public void FolderAndEverythingBelowItHaveTheFolderCategory()
    {
        var map = MapOf(("Downloads", "comic"));

        Assert.Equal("comic", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads")));
        Assert.Equal("comic", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/Serie/Band 1.cbz")));
        Assert.Null(map.DownloadCategoryOf(new FileLocation("Comics", "Downloads2")));
        Assert.Null(map.DownloadCategoryOf(new FileLocation("Comics", "Other")));
        Assert.Null(map.DownloadCategoryOf(null));
    }

    [Fact]
    public void DeepestNestedDownloadFolderWins()
    {
        var map = MapOf(("Downloads", "general"), ("Downloads/Manga", "manga"), ("Downloads/Manga/Special", "comic"));

        Assert.Equal("general", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/Neu")));
        Assert.Equal("manga", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/Manga")));
        Assert.Equal("manga", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/Manga/Naruto/1.cbz")));
        Assert.Equal("comic", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/Manga/Special/x")));
        Assert.Equal(new FileLocation("Comics", "Downloads/Manga"), map.DownloadFolderOf(new FileLocation("Comics", "Downloads/Manga/Naruto"))!.Folder);
    }

    [Fact]
    public void NestingDoesNotDependOnTheOrderInTheSettings()
    {
        var map = MapOf(("Downloads/Manga", "manga"), ("Downloads", "comic"));

        Assert.Equal("manga", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/Manga/x")));
        Assert.Equal("comic", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads/y")));
    }

    [Fact]
    public void WholeShareAsDownloadFolderIsOverriddenByADeeperOne()
    {
        var map = MapOf(("", "general"), ("Manga", "manga"));

        Assert.Equal("general", map.DownloadCategoryOf(new FileLocation("Comics", "irgendwas/tief")));
        Assert.Equal("manga", map.DownloadCategoryOf(new FileLocation("Comics", "Manga/x")));
        Assert.Null(map.DownloadCategoryOf(new FileLocation("Archiv", "x")));
    }

    [Fact]
    public void ClassifyReportsTheOwnCategoryOfTheConfiguredFolderOnly()
    {
        var map = MapOf(("Downloads", "general"), ("Downloads/Manga", "manga"));

        Assert.Equal("manga", map.Classify(new FileLocation("Comics", "Downloads/Manga")).DownloadCategory);
        Assert.Equal("general", map.Classify(new FileLocation("Comics", "Downloads")).DownloadCategory);
        Assert.Equal(LibraryFolderKind.None, map.Classify(new FileLocation("Comics", "Downloads/Manga/Sub")).Kind);
    }

    [Fact]
    public void MapNormalisesUnknownCategories()
    {
        var map = MapOf(("Downloads", "weird"), ("Neu", null));

        Assert.Equal("general", map.DownloadCategoryOf(new FileLocation("Comics", "Downloads")));
        Assert.Equal("general", map.DownloadCategoryOf(new FileLocation("Comics", "Neu")));
    }

    // ---- soft validation ----------------------------------------------------------------------------------------------

    [Fact]
    public void MissingTargetsListsComicAndMangaFoldersWithoutTheirTarget()
    {
        var library = new LibrarySettings
        {
            DownloadFolders =
            [
                new() { Root = "C", Path = "g", Category = "general" },
                new() { Root = "C", Path = "c", Category = "comic" },
                new() { Root = "C", Path = "m", Category = "manga" },
            ],
            Targets = [new() { Category = "comic", Root = "C", Path = "lib" }],
        };

        var missing = LibrarySetupRules.MissingTargets(library);

        var warning = Assert.Single(missing);
        Assert.Equal((2, "manga"), (warning.Index, warning.Category));
        library.Targets.Add(new() { Category = "manga", Root = "C", Path = "lib2" });
        Assert.Empty(LibrarySetupRules.MissingTargets(library));
        Assert.Empty(LibrarySetupRules.MissingTargets(null));
    }

    [Fact]
    public void GeneralFoldersNeverWarn() =>
        Assert.Empty(LibrarySetupRules.MissingTargets(new LibrarySettings { DownloadFolders = [new() { Root = "C", Path = "g" }] }));
}
