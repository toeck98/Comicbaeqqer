using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace ComicBaeqqer.Tagging.Tests.BulkEdit;

public sealed class BulkEditPresetStoreTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "cbq-preset-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero));
    private readonly AppDatabase _database;
    private readonly BulkEditPresetStore _store;

    public BulkEditPresetStoreTests()
    {
        var paths = new AppPaths(_base, _base);
        paths.EnsureCreated();
        _database = new AppDatabase(paths, NullLogger<AppDatabase>.Instance);
        _store = new BulkEditPresetStore(_database, _time);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_base, true);
        }
        catch (IOException)
        {
            // temp folder
        }
    }

    private static BulkEditSpec ComplexSpec() => new()
    {
        Counter = new CounterOptions { Start = 5, Step = 2, Order = CounterOrder.FileName, RestartPer = CounterRestart.PerFolder },
        Edits =
        [
            new FieldEdit { Field = MetadataField.Title, Mode = FieldEditMode.Set, Value = "{series} {n:03}" },
            new FieldEdit { Field = MetadataField.Series, Mode = FieldEditMode.SearchReplace, Find = "^(\\w+)", Replace = "$1!", IsRegex = true },
            new FieldEdit { Field = MetadataField.Genres, Mode = FieldEditMode.ListAdd, ListItems = ["Action", "{publisher}"] },
            new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsAdd, Credits = [new Credit("Jane", "Writer", true)] },
            new FieldEdit { Field = MetadataField.Credits, Mode = FieldEditMode.CreditsRemove, RemovePerson = "Joe", RemoveRole = "Inker" },
        ],
    };

    [Fact]
    public async Task EmptyStoreReturnsNothing() => Assert.Empty(await _store.GetAllAsync(CancellationToken.None));

    [Fact]
    public async Task SaveAndLoadRoundTripsEverything()
    {
        await _store.SaveAsync("Durchnummerieren ab 1", ComplexSpec(), CancellationToken.None);
        var preset = Assert.Single(await _store.GetAllAsync(CancellationToken.None));

        Assert.Equal("Durchnummerieren ab 1", preset.Name);
        Assert.Equal(_time.GetUtcNow(), preset.UpdatedUtc);
        var spec = preset.Spec;
        Assert.Equal(5, spec.Counter.Start);
        Assert.Equal(2, spec.Counter.Step);
        Assert.Equal(CounterOrder.FileName, spec.Counter.Order);
        Assert.Equal(CounterRestart.PerFolder, spec.Counter.RestartPer);
        Assert.Equal(5, spec.Edits.Count);
        Assert.Equal("{series} {n:03}", spec.Edits[0].Value);
        Assert.Equal(MetadataField.Series, spec.Edits[1].Field);
        Assert.True(spec.Edits[1].IsRegex);
        Assert.Equal("$1!", spec.Edits[1].Replace);
        Assert.Equal(["Action", "{publisher}"], spec.Edits[2].ListItems);
        Assert.Equal(FieldEditMode.ListAdd, spec.Edits[2].Mode);
        var credit = Assert.Single(spec.Edits[3].Credits);
        Assert.Equal(("Jane", "Writer", true), (credit.Person, credit.Role, credit.Primary));
        Assert.Equal("Joe", spec.Edits[4].RemovePerson);
        Assert.Equal("Inker", spec.Edits[4].RemoveRole);
    }

    [Fact]
    public async Task StoredJsonUsesStringEnums()
    {
        await _store.SaveAsync("x", ComplexSpec(), CancellationToken.None);
        await using var connection = await _database.OpenConnectionAsync(CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT spec_json FROM bulk_edit_presets";
        var json = (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains("\"mode\":\"SearchReplace\"", json, StringComparison.Ordinal);
        Assert.Contains("\"order\":\"FileName\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SavingTheSameNameReplacesCaseInsensitively()
    {
        await _store.SaveAsync("Vorlage", BulkEditFixture.Set(MetadataField.Title, "a"), CancellationToken.None);
        _time.Advance(TimeSpan.FromHours(1));
        await _store.SaveAsync("vorlage", BulkEditFixture.Set(MetadataField.Title, "b"), CancellationToken.None);
        var preset = Assert.Single(await _store.GetAllAsync(CancellationToken.None));
        Assert.Equal("b", preset.Spec.Edits.Single().Value);
        Assert.Equal(_time.GetUtcNow(), preset.UpdatedUtc);
    }

    [Fact]
    public async Task PresetsAreOrderedByName()
    {
        foreach (var name in new[] { "Zebra", "alpha", "Beta" })
        {
            await _store.SaveAsync(name, new BulkEditSpec(), CancellationToken.None);
        }

        Assert.Equal(["alpha", "Beta", "Zebra"], (await _store.GetAllAsync(CancellationToken.None)).Select(p => p.Name));
    }

    [Fact]
    public async Task DeleteRemovesOnlyThatPreset()
    {
        await _store.SaveAsync("a", new BulkEditSpec(), CancellationToken.None);
        await _store.SaveAsync("b", new BulkEditSpec(), CancellationToken.None);
        await _store.DeleteAsync("A", CancellationToken.None);
        await _store.DeleteAsync("does not exist", CancellationToken.None);
        Assert.Equal(["b"], (await _store.GetAllAsync(CancellationToken.None)).Select(p => p.Name));
    }

    [Fact]
    public async Task EmptyNamesAreRejectedAndNamesAreTrimmed()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveAsync("   ", new BulkEditSpec(), CancellationToken.None));
        await _store.SaveAsync("  x  ", new BulkEditSpec(), CancellationToken.None);
        Assert.Equal("x", Assert.Single(await _store.GetAllAsync(CancellationToken.None)).Name);
    }

    [Fact]
    public async Task ACorruptRowDoesNotHideTheOthers()
    {
        await _store.SaveAsync("good", new BulkEditSpec(), CancellationToken.None);
        await using (var connection = await _database.OpenConnectionAsync(CancellationToken.None))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO bulk_edit_presets (name, spec_json, updated_utc) VALUES ('bad', '{not json', 'x')";
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(["good"], (await _store.GetAllAsync(CancellationToken.None)).Select(p => p.Name));
    }

    [Fact]
    public async Task ASecondStoreInstanceSeesTheSameData()
    {
        await _store.SaveAsync("shared", new BulkEditSpec(), CancellationToken.None);
        var other = new BulkEditPresetStore(_database, _time);
        Assert.Single(await other.GetAllAsync(CancellationToken.None));
    }
}

public sealed class BulkEditDisplayTests
{
    private static GenericMetadata Md(string? series = null, int? year = null, params string[] genres) =>
        new() { Series = series, Year = year, Genres = new OrderedStringSet(genres) };

    [Fact]
    public void IdenticalValuesAreCommon()
    {
        var (common, top) = BulkEditDisplay.Summarize([Md("A"), Md("A"), Md("A")], MetadataField.Series);
        Assert.Equal("A", common);
        Assert.Equal([("A", 3)], top);
    }

    [Fact]
    public void DifferentValuesGiveNullAndTheMostFrequentFirst()
    {
        var (common, top) = BulkEditDisplay.Summarize([Md("A"), Md("B"), Md("B"), Md("C"), Md("B"), Md("A")], MetadataField.Series);
        Assert.Null(common);
        Assert.Equal([("B", 3), ("A", 2), ("C", 1)], top);
    }

    [Fact]
    public void TiesAreOrderedByValueAndLimitedToFive()
    {
        var files = new[] { "g", "f", "e", "d", "c", "b", "a" }.Select(s => Md(s)).ToList();
        var (common, top) = BulkEditDisplay.Summarize(files, MetadataField.Series);
        Assert.Null(common);
        Assert.Equal(["a", "b", "c", "d", "e"], top.Select(t => t.Value));
    }

    [Fact]
    public void EmptyValuesCountAsTheEmptyString()
    {
        var (common, top) = BulkEditDisplay.Summarize([Md(), Md("A"), Md()], MetadataField.Series);
        Assert.Null(common);
        Assert.Equal([("", 2), ("A", 1)], top);
    }

    [Fact]
    public void AllEmptyIsACommonEmptyValue()
    {
        var (common, top) = BulkEditDisplay.Summarize([Md(), Md()], MetadataField.Series);
        Assert.Equal("", common);
        Assert.Equal([("", 2)], top);
    }

    [Fact]
    public void NumbersAndListsUseTheirDisplayText()
    {
        Assert.Equal("2001", BulkEditDisplay.Summarize([Md(year: 2001), Md(year: 2001)], MetadataField.Year).CommonValue);
        var (common, top) = BulkEditDisplay.Summarize([Md(genres: ["A", "B"]), Md(genres: ["A", "B"]), Md(genres: ["A"])], MetadataField.Genres);
        Assert.Null(common);
        Assert.Equal([("A, B", 2), ("A", 1)], top);
    }

    [Fact]
    public void EmptyListAndNonEditableFieldsAreHandled()
    {
        var empty = BulkEditDisplay.Summarize([], MetadataField.Series);
        Assert.Equal("", empty.CommonValue);
        Assert.Empty(empty.TopValues);
        var (common, top) = BulkEditDisplay.Summarize([Md("A")], MetadataField.DataOrigin);
        Assert.Equal("", common);
        Assert.Empty(top);
    }
}
