using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Tests.Services;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>The settings added for the update check load tolerantly from old files and are validated on save (plan 16 16.2, U2).</summary>
public sealed class UpdateSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(JsonSettingsStore Store, SettingsDir Dir)> LoadAsync(string json)
    {
        var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, json, Ct);
        var store = dir.Store();
        await store.LoadAsync(Ct);
        return (store, dir);
    }

    [Fact]
    public async Task AnOldFileWithoutTheNewKeysKeepsItsValuesAndGetsDefaults()
    {
        var (store, dir) = await LoadAsync("""{"schemaVersion":1,"general":{"checkForNewVersion":true,"blur":true},"ui":{"dontNotifyAboutThisVersion":"0.2.0"}}""");
        using (dir)
        {
            var general = store.Current.General;
            Assert.True(general.CheckForNewVersion);
            Assert.True(general.Blur);
            Assert.False(general.IncludePrereleases);
            Assert.Equal(GeneralSettings.DefaultUpdateRepository, general.UpdateRepository);
            Assert.Equal("0.2.0", store.Current.Ui.DontNotifyAboutThisVersion);
            Assert.DoesNotContain(store.LoadWarnings, w => w.Contains("General", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AFileWithoutTheGeneralGroupOrWithNullValuesStillLoads()
    {
        var (store, dir) = await LoadAsync("""{"general":null,"ui":{"dontNotifyAboutThisVersion":null}}""");
        using (dir)
        {
            Assert.NotNull(store.Current.General);
            Assert.Equal(GeneralSettings.DefaultUpdateRepository, store.Current.General.UpdateRepository);
            Assert.Equal("", store.Current.Ui.DontNotifyAboutThisVersion);
        }
    }

    [Theory]
    [InlineData("""{"general":{"updateRepository":""}}""")]
    [InlineData("""{"general":{"updateRepository":"   "}}""")]
    [InlineData("""{"general":{"updateRepository":null}}""")]
    public async Task ABlankRepositoryBecomesTheDefault(string json)
    {
        var (store, dir) = await LoadAsync(json);
        using (dir)
        {
            Assert.Equal(GeneralSettings.DefaultUpdateRepository, store.Current.General.UpdateRepository);
        }
    }

    [Theory]
    [InlineData("kein-schraegstrich")]
    [InlineData("a/b/c")]
    [InlineData("../x")]
    [InlineData("owner/..")]
    [InlineData("https://github.com/owner/name")]
    public async Task AnInvalidRepositoryFallsBackToTheDefaultWithAWarning(string repository)
    {
        var (store, dir) = await LoadAsync("{\"general\":{\"updateRepository\":\"" + repository + "\"}}");
        using (dir)
        {
            Assert.Equal(GeneralSettings.DefaultUpdateRepository, store.Current.General.UpdateRepository);
            Assert.Contains(store.LoadWarnings, w => w.Contains("General.UpdateRepository", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("toeck98/Comicbaeqqer", true)]
    [InlineData("someone/fork-1.2_x", true)]
    [InlineData("a/b", true)]
    [InlineData("", false)]
    [InlineData("owner", false)]
    [InlineData("owner/", false)]
    [InlineData("/name", false)]
    [InlineData("-owner/name", false)]
    [InlineData("owner/name/extra", false)]
    [InlineData("owner/na me", false)]
    [InlineData("owner/..", false)]
    [InlineData("owner/.", false)]
    public void RepositoryFormat(string value, bool valid) => Assert.Equal(valid, SettingsRules.IsValidRepository(value));

    [Fact]
    public void ValidationReportsAnInvalidRepository()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        var settings = new AppSettings();
        settings.General.UpdateRepository = "kein repository";

        var result = store.Validate(settings);

        Assert.False(result.IsValid);
        Assert.Contains("General.UpdateRepository", result.Errors.Keys);
        Assert.True(store.Validate(new AppSettings()).IsValid);
    }

    [Fact]
    public async Task TheUpdateSettingsAreSavedAndLoadedAgain()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        await store.LoadAsync(Ct);
        var settings = store.Current.Clone();
        settings.General.CheckForNewVersion = true;
        settings.General.IncludePrereleases = true;
        settings.General.UpdateRepository = "  someone/fork ";
        settings.Ui.DontNotifyAboutThisVersion = "0.3.0";

        var saved = await store.SaveAsync(settings, Ct);
        Assert.True(saved.IsValid);

        var reloaded = dir.Store();
        await reloaded.LoadAsync(Ct);
        Assert.True(reloaded.Current.General.CheckForNewVersion);
        Assert.True(reloaded.Current.General.IncludePrereleases);
        Assert.Equal("someone/fork", reloaded.Current.General.UpdateRepository);
        Assert.Equal("0.3.0", reloaded.Current.Ui.DontNotifyAboutThisVersion);
    }

    [Fact]
    public void TheSchemaVersionDefaultIsTheCurrentOne() => Assert.Equal(AppSettings.CurrentSchemaVersion, new AppSettings().SchemaVersion);
}
