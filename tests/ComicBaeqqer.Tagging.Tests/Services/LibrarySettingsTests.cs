#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Settings;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Services;

// Plan 09 section 9.1: folder roles (download folders, one target folder per category), category from the Manga field.
public sealed class LibrarySettingsTests
{
    private static IFileAccessPolicy Policy()
    {
        var policy = Substitute.For<IFileAccessPolicy>();
        policy.Roots.Returns([new FileRoot("Comics", "/data/comics", false), new FileRoot("Archiv", "/data/archiv", true)]);
        return policy;
    }

    private static AppSettings With(Action<LibrarySettings> configure)
    {
        var settings = new AppSettings();
        configure(settings.Library);
        return settings;
    }

    // ---- category ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Yes", "manga")]
    [InlineData("YesAndRightToLeft", "manga")]
    [InlineData("yes", "manga")]
    [InlineData("No", "comic")]
    [InlineData("Unknown", "comic")]
    [InlineData("", "comic")]
    [InlineData(null, "comic")]
    [InlineData("garbage", "comic")]
    public void CategoryComesFromTheMangaField(string? manga, string expected) => Assert.Equal(expected, LibraryCategories.FromMangaField(manga));

    [Fact]
    public void KnownCategoriesAreComicAndManga() => Assert.Equal(["comic", "manga"], LibraryCategories.Known);

    // ---- map --------------------------------------------------------------------------------------------------------

    private static LibraryFolderMap Map() => new(With(l =>
    {
        l.DownloadFolders = [new() { Root = "Comics", Path = "Downloads" }, new() { Root = "Archiv", Path = "" }];
        l.Targets = [new() { Category = "comic", Root = "Comics", Path = "Bibliothek/Comics" }, new() { Category = "manga", Root = "Comics", Path = "Bibliothek/Manga" }];
    }).Library);

    [Fact]
    public void ClassifyMarksOnlyTheConfiguredFolderItself()
    {
        var map = Map();

        Assert.Equal(LibraryFolderKind.Download, map.Classify(new FileLocation("Comics", "Downloads")).Kind);
        Assert.Equal(LibraryFolderKind.Download, map.Classify(new FileLocation("archiv", "")).Kind);
        Assert.Equal(new LibraryFolderInfo(LibraryFolderKind.Target, "comic"), map.Classify(new FileLocation("Comics", "Bibliothek/Comics")));
        Assert.Equal(new LibraryFolderInfo(LibraryFolderKind.Target, "manga"), map.Classify(new FileLocation("Comics", "Bibliothek/Manga")));
        Assert.Equal(LibraryFolderKind.None, map.Classify(new FileLocation("Comics", "Downloads/Serie")).Kind); // sub folders get no icon
        Assert.Equal(LibraryFolderKind.None, map.Classify(new FileLocation("Comics", "")).Kind);
        Assert.Equal(LibraryFolderKind.None, map.Classify(null).Kind);
    }

    [Fact]
    public void DownloadAreaIncludesSubFoldersButNotSiblingsWithTheSamePrefix()
    {
        var map = Map();

        Assert.True(map.IsInDownloadArea(new FileLocation("Comics", "Downloads")));
        Assert.True(map.IsInDownloadArea(new FileLocation("Comics", "Downloads/Serie/Band 1")));
        Assert.False(map.IsInDownloadArea(new FileLocation("Comics", "Downloads2")));
        Assert.False(map.IsInDownloadArea(new FileLocation("Comics", "Bibliothek")));
        Assert.True(map.IsInDownloadArea(new FileLocation("Archiv", "irgendwas/tief"))); // a whole share as download folder
        Assert.False(map.IsInDownloadArea(null));
    }

    [Fact]
    public void TargetAreaAndTargetLookup()
    {
        var map = Map();

        Assert.True(map.IsInTargetArea(new FileLocation("Comics", "Bibliothek/Manga/Naruto")));
        Assert.False(map.IsInTargetArea(new FileLocation("Comics", "Downloads")));
        Assert.Equal(new FileLocation("Comics", "Bibliothek/Manga"), map.TargetFor("MANGA"));
        Assert.Null(map.TargetFor("other"));
    }

    [Fact]
    public void EmptyMapKnowsNothing()
    {
        var map = new LibraryFolderMap(null);

        Assert.Empty(map.DownloadFolders);
        Assert.Empty(map.Targets);
        Assert.Equal(LibraryFolderKind.None, map.Classify(new FileLocation("A", "b")).Kind);
        Assert.False(map.IsInDownloadArea(new FileLocation("A", "b")));
    }

    // ---- normalisation ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SaveNormalisesPathsDuplicatesAndCategories()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());
        var settings = With(l =>
        {
            l.DownloadFolders = [new() { Root = " Comics ", Path = "\\Downloads\\New/" }, new() { Root = "comics", Path = OperatingSystem.IsWindows() ? "downloads/new" : "Downloads/New" }, new() { Root = "", Path = "x" }];
            l.Targets = [new() { Category = " Manga ", Root = "Comics", Path = "/Lib/Manga/" }];
        });

        var result = await store.SaveAsync(settings, CancellationToken.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors.Values));
        var library = store.Current.Library;
        Assert.Single(library.DownloadFolders);
        Assert.Equal("Downloads/New", library.DownloadFolders[0].Path);
        Assert.Equal("Comics", library.DownloadFolders[0].Root);
        Assert.Equal("manga", library.Targets[0].Category);
        Assert.Equal("Lib/Manga", library.Targets[0].Path);
    }

    // ---- validation -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ValidConfigurationSavesAndSurvivesReload()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());
        var settings = With(l =>
        {
            l.DownloadFolders = [new() { Root = "Comics", Path = "Downloads" }, new() { Root = "Archiv", Path = "" }]; // a read-only share is fine for downloads
            l.Targets = [new() { Category = "comic", Root = "Comics", Path = "Lib/Comics" }, new() { Category = "manga", Root = "Comics", Path = "Lib/Manga" }];
        });

        var result = await store.SaveAsync(settings, CancellationToken.None);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Values));

        var reloaded = dir.Store(policy: Policy());
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Equal(2, reloaded.Current.Library.DownloadFolders.Count);
        Assert.Equal("Lib/Manga", reloaded.Current.Library.Targets.Single(t => t.Category == "manga").Path);
        Assert.Empty(reloaded.LoadWarnings);
    }

    [Fact]
    public void TargetInReadOnlyShareIsRejected()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());

        var result = store.Validate(With(l => l.Targets = [new() { Category = "comic", Root = "Archiv", Path = "Lib" }]));

        Assert.False(result.IsValid);
        Assert.Contains("read-only", result.Errors["Library.Targets[0]"]);
    }

    [Fact]
    public void UnknownShareIsRejectedForDownloadsAndTargets()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());

        var result = store.Validate(With(l =>
        {
            l.DownloadFolders = [new() { Root = "Nope", Path = "x" }];
            l.Targets = [new() { Category = "comic", Root = "Gone", Path = "y" }];
        }));

        Assert.Contains("'Nope' is not configured", result.Errors["Library.DownloadFolders[0]"]);
        Assert.Contains("'Gone' is not configured", result.Errors["Library.Targets[0]"]);
    }

    [Fact]
    public void SecondTargetOfTheSameCategoryIsRejected()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());

        var result = store.Validate(With(l => l.Targets =
        [
            new() { Category = "manga", Root = "Comics", Path = "A" },
            new() { Category = "Manga", Root = "Comics", Path = "B" },
        ]));

        Assert.False(result.Errors.ContainsKey("Library.Targets[0]"));
        Assert.Contains("more than one target folder", result.Errors["Library.Targets[1]"]);
    }

    [Fact]
    public void FolderCannotBeDownloadAndTargetAtTheSameTime()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());

        var result = store.Validate(With(l =>
        {
            l.DownloadFolders = [new() { Root = "Comics", Path = "Mix" }];
            l.Targets = [new() { Category = "comic", Root = "Comics", Path = "Mix" }];
        }));

        Assert.Contains("both a download folder and a target folder", result.Errors["Library.Targets[0]"]);
    }

    [Fact]
    public void ParentSegmentsAreRejected()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(policy: Policy());

        var result = store.Validate(With(l => l.DownloadFolders = [new() { Root = "Comics", Path = "a/../b" }]));

        Assert.Contains("'..'", result.Errors["Library.DownloadFolders[0]"]);
    }

    [Fact]
    public void WithoutPolicyOnlyStructureIsChecked()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();

        Assert.True(store.Validate(With(l => l.Targets = [new() { Category = "comic", Root = "Whatever", Path = "x" }])).IsValid);
    }

    [Fact]
    public void DefaultsAreEmpty()
    {
        var library = new AppSettings().Library;

        Assert.Empty(library.DownloadFolders);
        Assert.Empty(library.Targets);
        Assert.Empty(new AppSettings().Clone().Library.Targets);
    }

    [Fact]
    public async Task InvalidEntriesAreDroppedOnLoadWithWarningsAndValidOnesKept()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """
            {"library":{
              "downloadFolders":[{"root":"Nope","path":"a"},{"root":"Comics","path":"Downloads"},{"root":"Gone","path":"b"}],
              "targets":[{"category":"comic","root":"Archiv","path":"ro"},{"category":"manga","root":"Comics","path":"Manga"}]}}
            """);
        var store = dir.Store(policy: Policy());

        await store.LoadAsync(CancellationToken.None);

        Assert.Equal(["Downloads"], store.Current.Library.DownloadFolders.Select(f => f.Path));
        Assert.Equal(["manga"], store.Current.Library.Targets.Select(t => t.Category));
        Assert.Equal(3, store.LoadWarnings.Count(w => w.Contains("Library.", StringComparison.Ordinal)));
    }
}
