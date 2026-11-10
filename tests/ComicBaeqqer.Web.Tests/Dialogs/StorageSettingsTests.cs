using Bunit;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Online.Cache;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Settings;
using ComicBaeqqer.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;

namespace ComicBaeqqer.Web.Tests.Dialogs;

public sealed class StorageTextTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void Usage_IsGermanAndUsesTheUnitOfTheLimit()
    {
        Assert.Equal("3,2 von 5 GB belegt", StorageText.Usage((long)(3.2 * Gb), 5 * Gb));
        Assert.Equal("100 von 500 MB belegt", StorageText.Usage(100L * 1024 * 1024, 500L * 1024 * 1024));
        Assert.Equal("1,5 GB belegt (unbegrenzt)", StorageText.Usage((long)(1.5 * Gb), 0));
    }

    [Fact]
    public void Bytes_PicksUnit()
    {
        Assert.Equal("0 B", StorageText.Bytes(0));
        Assert.Equal("0 B", StorageText.Bytes(-5));
        Assert.Equal("2 KB", StorageText.Bytes(2048));
        Assert.Equal("1,5 MB", StorageText.Bytes(1024 * 1024 * 3 / 2));
        Assert.Equal("10 GB", StorageText.Bytes(10 * Gb));
    }

    [Fact]
    public void Percent_AndBar_AreClamped()
    {
        Assert.Equal(0, StorageText.BarPercent(100, 0));
        Assert.Equal(50, StorageText.BarPercent(50, 100));
        Assert.Equal(100, StorageText.BarPercent(300, 100));
        Assert.Equal(300, StorageText.Percent(300, 100));
    }

    [Theory]
    [InlineData("5", 5120)]
    [InlineData("2,5", 2560)]
    [InlineData("2.5", 2560)]
    [InlineData(" 0 ", 0)]
    [InlineData("0,001", 1)]
    public void GbTextToMb_ParsesBothSeparators(string text, int mb) => Assert.Equal(mb, StorageText.GbTextToMb(text));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("99999999999")]
    [InlineData("NaN")]
    public void GbTextToMb_RejectsInvalid(string? text) => Assert.Null(StorageText.GbTextToMb(text));

    [Fact]
    public void MbToGbText_RoundTrips() => Assert.Equal("2,5", StorageText.MbToGbText(2560));

    [Fact]
    public void IsReduction_TreatsZeroAsUnlimited()
    {
        var big = new ChangeLogLimits(5 * Gb, 10 * Gb, null);
        Assert.False(StorageLimitGuard.IsReduction(big, big));
        Assert.True(StorageLimitGuard.IsReduction(big, big with { MaxLogBytes = Gb }));
        Assert.False(StorageLimitGuard.IsReduction(big, big with { MaxLogBytes = 0 }));
        Assert.True(StorageLimitGuard.IsReduction(big with { MaxTrashBytes = 0 }, big));
        Assert.True(StorageLimitGuard.IsReduction(big, big with { MaxAge = TimeSpan.FromDays(30) }));
        Assert.True(StorageLimitGuard.IsReduction(big with { MaxAge = TimeSpan.FromDays(60) }, big with { MaxAge = TimeSpan.FromDays(30) }));
        Assert.False(StorageLimitGuard.IsReduction(big with { MaxAge = TimeSpan.FromDays(30) }, big with { MaxAge = TimeSpan.FromDays(60) }));
    }

    [Fact]
    public void LimitsOf_UsesAgeOnlyWhenSwitchedOn()
    {
        var h = new HistorySettings { MaxAgeDays = 30 };
        Assert.Null(StorageLimitGuard.LimitsOf(h).MaxAge);
        h.DeleteOldEntries = true;
        Assert.Equal(TimeSpan.FromDays(30), StorageLimitGuard.LimitsOf(h).MaxAge);
        Assert.Equal(5120L * 1024 * 1024, StorageLimitGuard.LimitsOf(h).MaxLogBytes);
    }

    [Fact]
    public async Task Guard_AsksOnlyWhenReducingAndSomethingWouldBeDeleted()
    {
        var log = Substitute.For<IChangeLog>();
        var ui = Substitute.For<IUiDialogService>();
        var current = new HistorySettings();
        var smaller = new HistorySettings { MaxLogSizeMb = 100 };

        // No reduction: no preview, no question.
        Assert.Equal((true, false), await StorageLimitGuard.ConfirmAsync(log, current, new HistorySettings(), ui, Xunit.TestContext.Current.CancellationToken));
        await log.DidNotReceiveWithAnyArgs().PreviewCleanupAsync(default, Xunit.TestContext.Current.CancellationToken);

        // Reduction but nothing to delete.
        log.PreviewCleanupAsync(Arg.Any<ChangeLogLimits?>(), Arg.Any<CancellationToken>()).Returns(new ChangeLogCleanupResult { Preview = true });
        Assert.Equal((true, false), await StorageLimitGuard.ConfirmAsync(log, current, smaller, ui, Xunit.TestContext.Current.CancellationToken));
        await ui.DidNotReceiveWithAnyArgs().ConfirmAsync(default!, default!);

        // Reduction with deletions: the user decides.
        log.PreviewCleanupAsync(Arg.Any<ChangeLogLimits?>(), Arg.Any<CancellationToken>()).Returns(new ChangeLogCleanupResult { Preview = true, EntriesRemoved = 12, LogBytesFreed = 3 * Gb });
        ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true, false);
        Assert.Equal((true, true), await StorageLimitGuard.ConfirmAsync(log, current, smaller, ui, Xunit.TestContext.Current.CancellationToken));
        Assert.Equal((false, false), await StorageLimitGuard.ConfirmAsync(log, current, smaller, ui, Xunit.TestContext.Current.CancellationToken));
        await ui.Received().ConfirmAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("12 Protokolleinträge") && m.Contains("3 GB")), Arg.Any<string>(), Arg.Any<string>(), true);
    }

    [Fact]
    public void CacheStorage_MeasuresAndClears()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbq-storage-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[100]);
            File.WriteAllBytes(Path.Combine(dir, "sub", "b.bin"), new byte[50]);
            File.SetAttributes(Path.Combine(dir, "a.bin"), FileAttributes.ReadOnly);
            Assert.Equal(150, CacheStorage.DirectorySize(dir));
            Assert.Equal(0, CacheStorage.DirectorySize(Path.Combine(dir, "missing")));
            Assert.Equal(0, CacheStorage.ClearDirectory(dir));
            Assert.True(Directory.Exists(dir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
            Assert.Equal(0, CacheStorage.DatabaseSize(Path.Combine(dir, "none.db")));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }
}

public sealed class StorageComponentTests : BunitContext
{
    private const long Gb = 1024L * 1024 * 1024;
    private readonly IChangeLog _log = Substitute.For<IChangeLog>();
    private readonly IUiDialogService _ui = Substitute.For<IUiDialogService>();
    private readonly IOnlineCache _online = Substitute.For<IOnlineCache>();
    private readonly IImageCache _images = Substitute.For<IImageCache>();
    private readonly IThumbnailService _thumbs = Substitute.For<IThumbnailService>();
    private readonly ComicBaeqqer.Tagging.Index.IMetadataIndex _index = Substitute.For<ComicBaeqqer.Tagging.Index.IMetadataIndex>();
    private readonly string _data = Path.Combine(Path.GetTempPath(), "cbq-storage-ui-" + Guid.NewGuid().ToString("N"));

    public StorageComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        var paths = Substitute.For<IAppPaths>();
        paths.CacheDatabase.Returns(Path.Combine(_data, "cache.db"));
        paths.AppDatabase.Returns(Path.Combine(_data, "app.db"));
        paths.ImageCacheDirectory.Returns(Path.Combine(_data, "images"));
        paths.ThumbnailDirectory.Returns(Path.Combine(_data, "thumbs"));
        paths.ExtractCacheDirectory.Returns(Path.Combine(_data, "extract"));
        Directory.CreateDirectory(Path.Combine(_data, "thumbs"));
        File.WriteAllBytes(Path.Combine(_data, "thumbs", "t.jpg"), new byte[2048]);
        Services.AddSingleton(paths);
        Services.AddSingleton(_log);
        Services.AddSingleton(_ui);
        Services.AddSingleton(_online);
        Services.AddSingleton(_images);
        Services.AddSingleton(_thumbs);
        Services.AddSingleton(_index);
        var db = Substitute.For<IAppDatabase>();
        db.OpenConnectionAsync(Arg.Any<CancellationToken>()).Returns<Task<Microsoft.Data.Sqlite.SqliteConnection>>(_ => throw new InvalidOperationException("no database in this test"));
        Services.AddSingleton(db);
        _log.GetUsageAsync(Arg.Any<CancellationToken>()).Returns(Usage());
        Render<MudPopoverProvider>();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_data))
        {
            Directory.Delete(_data, true);
        }
    }

    private static ChangeLogUsage Usage(long log = (long)(3.2 * Gb), long trash = 9500L * 1024 * 1024) => new()
    {
        LogBytes = log,
        LogLimitBytes = 5 * Gb,
        TrashBytes = trash,
        TrashLimitBytes = 10 * Gb,
        EntryCount = 42,
        OldestEntryUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero),
        ByAction =
        [
            new(HistoryArea.Log, ChangeAction.SaveTags, 40, log - 1000),
            new(HistoryArea.Log, ChangeAction.BulkEdit, 2, 1000),
            new(HistoryArea.Trash, ChangeAction.Convert, 1, trash),
        ],
    };

    [Fact]
    public void Tab_ShowsUsageBarsEntryCountsBreakdownAndWarning()
    {
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        Assert.Equal("3,2 von 5 GB belegt", cut.Find("[data-testid=usage-log-text]").TextContent);
        Assert.Equal("42 Einträge", cut.Find("[data-testid=usage-log-entries]").TextContent);
        Assert.Contains("1 Einträge", cut.Find("[data-testid=usage-trash-entries]").TextContent);
        Assert.Contains("width:64%", cut.Find("[data-testid=usage-log-bar]").GetAttribute("style"));
        Assert.Empty(cut.FindAll("[data-testid=usage-log-warning]"));
        Assert.Contains("bald gelöscht", cut.Find("[data-testid=usage-trash-warning]").TextContent);
        Assert.Contains("Originale vor Konvertierung", cut.Find("[data-testid=usage-trash-actions]").TextContent);
        Assert.Contains("Massenbearbeitung", cut.Find("[data-testid=usage-log-actions]").TextContent);
        Assert.Contains("02.01.2026", cut.Find("[data-testid=usage-oldest]").TextContent);
    }

    [Fact]
    public void Tab_EditsLimitsInGbAndAgeSwitch()
    {
        var settings = new AppSettings();
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, settings));
        Assert.Equal("5", cut.Find("[data-testid=log-limit-input]").GetAttribute("value"));
        Assert.Equal("10", cut.Find("[data-testid=trash-limit-input]").GetAttribute("value"));
        cut.Find("[data-testid=log-limit-input]").Change("2,5");
        cut.Find("[data-testid=trash-limit-input]").Change("20");
        cut.Find("[data-testid=log-limit-input]").Change("kaputt"); // ignored
        Assert.Equal(2560, settings.History.MaxLogSizeMb);
        Assert.Equal(20480, settings.History.MaxTrashSizeMb);
        Assert.True(cut.Find("[data-testid=age-days-input]").HasAttribute("disabled"));
        cut.Find("[data-testid=age-switch]").Change(true);
        Assert.True(settings.History.DeleteOldEntries);
        Assert.False(cut.Find("[data-testid=age-days-input]").HasAttribute("disabled"));
        cut.Find("[data-testid=age-days-input]").Change("90");
        Assert.Equal(90, settings.History.MaxAgeDays);
        cut.Find("[data-testid=keep-trash]").Change(false);
        Assert.False(settings.History.KeepTrash);
    }

    [Fact]
    public void Tab_UsageFailureIsShownInsteadOfCrashing()
    {
        _log.GetUsageAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<ChangeLogUsage>(new IOException("kaputt")));
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        Assert.Contains("kaputt", cut.Find("[data-testid=usage-error]").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-testid=cache-thumbs]"));
    }

    [Fact]
    public void Tab_PruneButtonCallsTheIndexAndReportsTheResult()
    {
        _index.PruneMissingAsync(null, true, Arg.Any<CancellationToken>()).Returns(new ComicBaeqqer.Tagging.Index.IndexPruneResult(3, ["NAS"]));
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));

        cut.Find("[data-testid=index-prune]").Click();

        cut.WaitForAssertion(() => Assert.Equal("3 Einträge fehlender Dateien entfernt. Übersprungen (nicht erreichbar): NAS.", cut.Find("[data-testid=index-prune-message]").TextContent));
    }

    [Fact]
    public void PruneSummaryReadsNaturalGerman()
    {
        Assert.Equal("Es gab nichts zu entfernen.", StorageText.PruneSummary(new(0, [])));
        Assert.Equal("1 Eintrag einer fehlenden Datei entfernt.", StorageText.PruneSummary(new(1, [])));
    }

    [Fact]
    public void Tab_ListsCachesWithSizes()
    {
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        Assert.Equal(4, cut.FindAll("[data-testid=cache-table] tr").Count);
        Assert.Equal("2 KB", cut.Find("[data-testid=cache-thumbs-size]").TextContent);
        Assert.Equal("0 B", cut.Find("[data-testid=cache-extract-size]").TextContent);
    }

    [Fact]
    public void Tab_ClearOnlineCacheAsksFirst()
    {
        _ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(false, true);
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        cut.Find("[data-testid=cache-online-clear]").Click();
        _online.DidNotReceiveWithAnyArgs().ClearAsync(Xunit.TestContext.Current.CancellationToken);
        cut.Find("[data-testid=cache-online-clear]").Click();
        _online.Received(1).ClearAsync(Arg.Any<CancellationToken>());
        _images.Received(1).ClearAsync(Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Contains("wurde geleert", cut.Find("[data-testid=cache-message]").TextContent));
    }

    [Fact]
    public void Tab_ClearThumbnailsEmptiesTheDirectory()
    {
        _ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        cut.Find("[data-testid=cache-thumbs-clear]").Click();
        cut.WaitForAssertion(() => Assert.Contains("wurde geleert", cut.Find("[data-testid=cache-message]").TextContent));
        _thumbs.Received(1).TrimAsync(0, Arg.Any<CancellationToken>());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_data, "thumbs")));
        Assert.Equal("0 B", cut.Find("[data-testid=cache-thumbs-size]").TextContent);
    }

    [Fact]
    public void Tab_ClearFailureIsReported()
    {
        _ui.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        _online.ClearAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("locked")));
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        cut.Find("[data-testid=cache-online-clear]").Click();
        cut.WaitForAssertion(() => Assert.Contains("locked", cut.Find("[data-testid=cache-message]").TextContent));
    }

    [Fact]
    public void Tab_CleanupNowShowsAmountAndRunsAfterConfirmation()
    {
        _log.PreviewCleanupAsync(null, Arg.Any<CancellationToken>()).Returns(new ChangeLogCleanupResult { Preview = true, EntriesRemoved = 7, LogBytesFreed = 2 * Gb });
        _log.CleanupAsync(Arg.Any<CancellationToken>()).Returns(new ChangeLogCleanupResult { EntriesRemoved = 7, LogBytesFreed = 2 * Gb });
        _ui.ConfirmAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("7 Protokolleinträge")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        cut.Find("[data-testid=cleanup-now]").Click();
        cut.WaitForAssertion(() => Assert.Contains("7 Protokolleinträge", cut.Find("[data-testid=cleanup-message]").TextContent));
        _log.Received(1).CleanupAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Tab_CleanupNowWithNothingToDo()
    {
        _log.PreviewCleanupAsync(null, Arg.Any<CancellationToken>()).Returns(new ChangeLogCleanupResult { Preview = true });
        var cut = Render<StorageTab>(p => p.Add(c => c.Settings, new AppSettings()));
        cut.Find("[data-testid=cleanup-now]").Click();
        cut.WaitForAssertion(() => Assert.Contains("nichts aufzuräumen", cut.Find("[data-testid=cleanup-message]").TextContent));
        _log.DidNotReceive().CleanupAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Indicator_ShowsFooterText()
    {
        var cut = Render<StorageIndicator>();
        cut.WaitForAssertion(() => Assert.Contains("Protokoll 3,2 von 5 GB belegt · Papierkorb 9,3 von 10 GB belegt", cut.Find("[data-testid=storage-indicator]").TextContent));
        Assert.Contains("bald gelöscht", cut.Find("[data-testid=storage-indicator]").TextContent);
    }

    [Fact]
    public void Indicator_RendersNothingWithoutChangeLogOrOnFailure()
    {
        _log.GetUsageAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<ChangeLogUsage>(new IOException("x")));
        var cut = Render<StorageIndicator>();
        Assert.Empty(cut.FindAll("[data-testid=storage-indicator]"));

        using var other = new BunitContext();
        var bare = other.Render<StorageIndicator>();
        Assert.Empty(bare.FindAll("[data-testid=storage-indicator]"));
    }

    [Fact]
    public void Indicator_RefreshesWhenTheLogChanges()
    {
        var cut = Render<StorageIndicator>();
        cut.WaitForAssertion(() => Assert.Contains("3,2 von 5 GB", cut.Markup));
        _log.GetUsageAsync(Arg.Any<CancellationToken>()).Returns(Usage(log: Gb));
        _log.Changed += Raise.Event<Action>();
        cut.WaitForAssertion(() => Assert.Contains("Protokoll 1 von 5 GB", cut.Markup), TimeSpan.FromSeconds(5));
    }
}
