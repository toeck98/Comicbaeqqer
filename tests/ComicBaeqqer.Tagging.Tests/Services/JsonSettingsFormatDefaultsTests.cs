#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

namespace ComicBaeqqer.Tagging.Tests.Services;

// Plan 09 section 9.3: format defaults of new installations; existing settings keep their formats.
public sealed class JsonSettingsFormatDefaultsTests
{
    [Fact]
    public async Task NewInstallationWritesAndReadsComicInfoXml()
    {
        using var dir = new SettingsDir();
        var store = dir.Store();
        await store.LoadAsync(CancellationToken.None);
        Assert.Equal(["cix", "cbl"], store.Current.Ui.ReadTags);
        Assert.Equal(["cix"], store.Current.Ui.WriteTags);
    }

    [Fact]
    public async Task ExistingComicRackSettingsStayValid()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "ui": { "readTags": ["cr"], "writeTags": ["cr"] } }""");
        var store = dir.Store();
        await store.LoadAsync(CancellationToken.None);
        Assert.Equal(["cr"], store.Current.Ui.ReadTags);
        Assert.Equal(["cr"], store.Current.Ui.WriteTags);
        Assert.Empty(store.LoadWarnings);
    }

    [Fact]
    public async Task BothProfilesCanBeSelected()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "ui": { "readTags": ["cix", "cr"], "writeTags": ["cr", "cix"] } }""");
        var store = dir.Store();
        await store.LoadAsync(CancellationToken.None);
        Assert.Equal(["cix", "cr"], store.Current.Ui.ReadTags);
        Assert.Equal(["cr", "cix"], store.Current.Ui.WriteTags);
    }
}
