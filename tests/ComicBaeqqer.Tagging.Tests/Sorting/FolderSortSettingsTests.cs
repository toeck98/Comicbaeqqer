#pragma warning disable xUnit1051 // CancellationToken.None is intentional in these tests

using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Tests.Services;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Sorting;

// Plan 14 14.4: the settings group "Einsortieren".
public sealed class FolderSortSettingsTests
{
    private static IMetadataTemplateFormatter Formatter()
    {
        var formatter = Substitute.For<IMetadataTemplateFormatter>();
        formatter.Validate(Arg.Any<string>()).Returns(ci => ci.Arg<string>().Contains("{broken", StringComparison.Ordinal) ? ["unbalanced brace"] : []);
        return formatter;
    }

    [Fact]
    public void Defaults()
    {
        var sort = new AppSettings().FolderSort;

        Assert.Equal("", sort.FolderTemplate);
        Assert.Equal([FilingFields.Series], sort.RequiredFields);
        Assert.True(sort.RemoveEmptyFolders);
        Assert.False(sort.SortAfterAutoTag);
    }

    [Fact]
    public void EffectiveTemplate_EmptyIsTheSeriesFolderTemplateOfTheLibrary()
    {
        var sort = new FolderSortSettings();

        Assert.Equal("{series}", sort.EffectiveTemplate(new LibrarySettings()));
        Assert.Equal("{series} ({volume})", sort.EffectiveTemplate(new LibrarySettings { SeriesFolderTemplate = "{series} ({volume})" }));
        Assert.Equal("{series}", sort.EffectiveTemplate(null));
        sort.FolderTemplate = " {publisher}/{series} ";
        Assert.Equal("{publisher}/{series}", sort.EffectiveTemplate(new LibrarySettings()));
    }

    [Fact]
    public async Task OldSettingsFileWithoutTheGroupGetsTheDefaults()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "library": { "removeEmptyFolders": false } }""");
        var store = dir.Store(formatter: Formatter());

        await store.LoadAsync(CancellationToken.None);

        Assert.Equal("", store.Current.FolderSort.FolderTemplate);
        Assert.Equal([FilingFields.Series], store.Current.FolderSort.RequiredFields);
        Assert.True(store.Current.FolderSort.RemoveEmptyFolders);
        Assert.DoesNotContain(store.LoadWarnings, w => w.Contains("FolderSort", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ValuesAreLoadedAndCleaned()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "folderSort": { "folderTemplate": " {publisher}/{series} ", "requiredFields": ["Year", "nonsense", "series"], "removeEmptyFolders": false, "sortAfterAutoTag": true } }""");
        var store = dir.Store(formatter: Formatter());

        await store.LoadAsync(CancellationToken.None);

        var sort = store.Current.FolderSort;
        Assert.Equal("{publisher}/{series}", sort.FolderTemplate);
        Assert.Equal([FilingFields.Series, FilingFields.Year], sort.RequiredFields);
        Assert.False(sort.RemoveEmptyFolders);
        Assert.True(sort.SortAfterAutoTag);
    }

    [Fact]
    public async Task InvalidTemplateAtLoadFallsBackToTheDefault()
    {
        using var dir = new SettingsDir();
        await File.WriteAllTextAsync(dir.File, """{ "folderSort": { "folderTemplate": "{broken", "sortAfterAutoTag": true } }""");
        var store = dir.Store(formatter: Formatter());

        await store.LoadAsync(CancellationToken.None);

        Assert.Equal("", store.Current.FolderSort.FolderTemplate);
        Assert.True(store.Current.FolderSort.SortAfterAutoTag);
        Assert.Contains(store.LoadWarnings, w => w.Contains("FolderSort.FolderTemplate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SavingRejectsAnInvalidTemplateAndAcceptsAnEmptyOne()
    {
        using var dir = new SettingsDir();
        var store = dir.Store(formatter: Formatter());
        var settings = new AppSettings();

        settings.FolderSort.FolderTemplate = "{broken";
        var invalid = await store.SaveAsync(settings, CancellationToken.None);
        settings.FolderSort.FolderTemplate = "";
        settings.FolderSort.SortAfterAutoTag = true;
        var valid = await store.SaveAsync(settings, CancellationToken.None);

        Assert.False(invalid.IsValid);
        Assert.True(invalid.Errors.ContainsKey("FolderSort.FolderTemplate"));
        Assert.True(valid.IsValid, string.Join("; ", valid.Errors.Values));
        Assert.True(store.Current.FolderSort.SortAfterAutoTag);
        Assert.Contains("\"folderSort\"", await File.ReadAllTextAsync(dir.File), StringComparison.Ordinal);
    }
}
