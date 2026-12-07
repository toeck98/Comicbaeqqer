using System.Text.Json;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>Temporary data directory with a real WAL database and a settings file, and the backup service on top of it.</summary>
internal sealed class BackupFixture : IDisposable
{
    private SqliteConnection? _wal;

    public BackupFixture(int keep = 5, string version = "0.1.0")
    {
        Base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-backup-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Base);
        Paths = new AppPaths(Base, Base);
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        Installed = new InstalledVersionInfo(version, null, 1, 1, HostingKind.Native);
        Current = new AppSettings { General = { BackupsToKeep = keep } };
        Settings = Substitute.For<ISettingsStore>();
        Settings.Current.Returns(_ => Current);
        Updates = Substitute.For<IUpdateService>();
        Updates.GetInstalled().Returns(_ => Installed);
        Service = new SnapshotBackupService(Paths, Settings, Updates, Time, NullLogger<SnapshotBackupService>.Instance);
    }

    public string Base { get; }

    public AppPaths Paths { get; }

    public FakeTimeProvider Time { get; }

    public InstalledVersionInfo Installed { get; set; }

    public AppSettings Current { get; }

    public ISettingsStore Settings { get; }

    public IUpdateService Updates { get; }

    public SnapshotBackupService Service { get; }

    public string BackupsDirectory => Path.Combine(Base, "backups");

    public static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    public void WriteSettings(string json) => File.WriteAllText(Paths.SettingsFile, json);

    /// <summary>
    /// Creates the database in WAL mode and keeps the connection open with auto checkpoint off: the rows exist only in the <c>-wal</c> file,
    /// exactly like in the running application, so a plain copy of the <c>.db</c> file would miss them.
    /// </summary>
    public void CreateWalDatabase(int rows)
    {
        _wal = Open(Paths.AppDatabase);
        Run(_wal, "PRAGMA journal_mode = WAL;");
        Run(_wal, "PRAGMA wal_autocheckpoint = 0;");
        Run(_wal, "CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT NOT NULL);");
        AddRows(rows);
    }

    public void AddRows(int rows)
    {
        for (var i = 0; i < rows; i++)
        {
            Run(_wal!, $"INSERT INTO t(v) VALUES ('row {Guid.NewGuid():N}');");
        }
    }

    public void CloseDatabase()
    {
        _wal?.Dispose();
        _wal = null;
        SqliteConnection.ClearAllPools();
    }

    public static long CountRows(string file)
    {
        using var connection = Open(file);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM t";
        return (long)command.ExecuteScalar()!;
    }

    public async Task<BackupInfo> BackupAsync(string reason = "Test", string? suffix = null)
    {
        var info = await Service.CreateBackupAsync(reason, suffix, Ct);
        Time.Advance(TimeSpan.FromMinutes(1));
        return info;
    }

    public string BackupFile(BackupInfo info, string file) => Path.Combine(BackupsDirectory, info.Name, file);

    public void Dispose()
    {
        CloseDatabase();
        try
        {
            Directory.Delete(Base, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // temp folder: the operating system cleans up
        }
    }

    private static SqliteConnection Open(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>Snapshot backups on a real SQLite database (plan 16 16.3, step U5).</summary>
public sealed class SnapshotBackupServiceTests
{
    private static CancellationToken Ct => BackupFixture.Ct;

    [Fact]
    public async Task CreatesAFolderWithSettingsDatabaseAndManifest()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("""{ "schemaVersion": 1, "general": { "blur": true } }""");
        fx.CreateWalDatabase(20);

        var info = await fx.Service.CreateBackupAsync("Update auf v0.2.0", cancellationToken: Ct);

        Assert.Equal("v0.1.0_20261207-120000", info.Name);
        Assert.Equal("0.1.0", info.Version);
        Assert.Equal("Update auf v0.2.0", info.Reason);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero), info.CreatedAtUtc);
        Assert.True(info.SizeBytes > 0);
        Assert.True(File.Exists(fx.BackupFile(info, "settings.json")));
        Assert.True(File.Exists(fx.BackupFile(info, "comicbaeqqer.db")));
        Assert.True(File.Exists(fx.BackupFile(info, "backup.json")));
        Assert.Equal(File.ReadAllText(fx.Paths.SettingsFile), File.ReadAllText(fx.BackupFile(info, "settings.json")));
        Assert.Empty(Directory.GetDirectories(fx.BackupsDirectory, "*.partial"));
    }

    [Fact]
    public async Task WritesTheManifestWithTheDocumentedFields()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("""{ "schemaVersion": 1 }""");
        fx.CreateWalDatabase(1);

        var info = await fx.Service.CreateBackupAsync("Manuell", cancellationToken: Ct);

        using var document = JsonDocument.Parse(File.ReadAllText(fx.BackupFile(info, "backup.json")));
        var root = document.RootElement;
        Assert.Equal("0.1.0", root.GetProperty("version").GetString());
        Assert.Equal(1, root.GetProperty("settingsSchemaVersion").GetInt32());
        Assert.Equal(1, root.GetProperty("dbSchemaVersion").GetInt32());
        Assert.Equal("Manuell", root.GetProperty("reason").GetString());
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero), root.GetProperty("createdAtUtc").GetDateTimeOffset());
    }

    [Fact]
    public async Task TheBackupHoldsAllDataThatOnlyExistsInTheWalFile()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("{}");
        fx.CreateWalDatabase(500);
        var wal = fx.Paths.AppDatabase + "-wal";
        Assert.True(File.Exists(wal) && new FileInfo(wal).Length > 0, "premise: the rows are still in the -wal file");

        var info = await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);

        var copy = fx.BackupFile(info, "comicbaeqqer.db");
        Assert.Equal(500, BackupFixture.CountRows(copy));
        Assert.True(SnapshotBackupService.IsIntact(copy));
        Assert.False(File.Exists(copy + "-wal"));
        Assert.False(File.Exists(copy + "-shm"));
    }

    [Fact]
    public async Task AnUnchangedCurrentDatabaseKeepsRunningDuringTheBackup()
    {
        using var fx = new BackupFixture();
        fx.CreateWalDatabase(5);

        await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);
        fx.AddRows(3);

        Assert.Equal(8, BackupFixture.CountRows(fx.Paths.AppDatabase));
    }

    [Fact]
    public async Task TakesTheSettingsSchemaFromTheFileAndTheDatabaseSchemaFromTheRunningVersion()
    {
        using var fx = new BackupFixture();
        fx.Installed = new InstalledVersionInfo("0.3.0", null, 2, 4, HostingKind.Native);
        fx.WriteSettings("""{ "SchemaVersion": 3 }""");
        fx.CreateWalDatabase(1);

        var info = await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);

        Assert.Equal(3, info.SettingsSchemaVersion);
        Assert.Equal(4, info.DbSchemaVersion);
    }

    [Fact]
    public async Task AnUnreadableSettingsFileIsSavedAsItIsWithTheSchemaOfTheRunningVersion()
    {
        using var fx = new BackupFixture();
        fx.Installed = new InstalledVersionInfo("0.3.0", null, 2, 4, HostingKind.Native);
        fx.WriteSettings("{ not json");

        var info = await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);

        Assert.Equal(2, info.SettingsSchemaVersion);
        Assert.Equal("{ not json", File.ReadAllText(fx.BackupFile(info, "settings.json")));
    }

    [Fact]
    public async Task MakesABackupOfAFreshInstallationWithoutFiles()
    {
        using var fx = new BackupFixture();

        var info = await fx.Service.CreateBackupAsync("Manuell", cancellationToken: Ct);

        Assert.False(info.HasSettings);
        Assert.False(info.HasDatabase);
        Assert.Single(await fx.Service.ListBackupsAsync(Ct));
    }

    [Fact]
    public async Task VersionsWithPreReleaseTagsGiveAValidFolderName()
    {
        using var fx = new BackupFixture(version: "0.3.0-beta.1");

        var info = await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);

        Assert.Equal("v0.3.0-beta.1_20261207-120000", info.Name);
    }

    [Fact]
    public async Task BackupsOfTheSameSecondGetADistinctNameAndASuffixIsSupported()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("{}");

        var first = await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);
        var second = await fx.Service.CreateBackupAsync("Test", cancellationToken: Ct);
        var third = await fx.Service.CreateBackupAsync("Vor Rollback", SnapshotBackupService.BeforeRollbackSuffix, Ct);

        Assert.Equal("v0.1.0_20261207-120000", first.Name);
        Assert.Equal("v0.1.0_20261207-120000-2", second.Name);
        Assert.Equal("v0.1.0_20261207-120000_vor-rollback", third.Name);
        Assert.True(third.IsBeforeRollback);
        Assert.False(first.IsBeforeRollback);
        Assert.Equal(3, (await fx.Service.ListBackupsAsync(Ct)).Count);
    }

    [Fact]
    public async Task AFailedBackupLeavesNoPartialAndNoBackupAndNoPathInTheMessage()
    {
        using var fx = new BackupFixture();
        File.WriteAllText(fx.Paths.AppDatabase, "this is not a SQLite database, just text that is long enough to look like one......................");

        var ex = await Assert.ThrowsAsync<BackupException>(() => fx.Service.CreateBackupAsync("Test", cancellationToken: Ct));

        Assert.DoesNotContain(fx.Base, ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(fx.BackupsDirectory));
        Assert.Empty(await fx.Service.ListBackupsAsync(Ct));
    }

    [Fact]
    public async Task ACancelledBackupLeavesNothingBehind()
    {
        using var fx = new BackupFixture();
        fx.CreateWalDatabase(10);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fx.Service.CreateBackupAsync("Test", cancellationToken: cts.Token));

        Assert.True(!Directory.Exists(fx.BackupsDirectory) || Directory.GetDirectories(fx.BackupsDirectory).Length == 0);
    }

    [Fact]
    public void ABackupWithABrokenDatabaseFailsTheIntegrityCheck()
    {
        using var fx = new BackupFixture();
        var broken = Path.Combine(fx.Base, "broken.db");
        File.WriteAllText(broken, "garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage");
        var missingTable = Path.Combine(fx.Base, "ok.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = missingTable, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE t (id INTEGER)";
            command.ExecuteNonQuery();
        }

        Assert.False(SnapshotBackupService.IsIntact(broken));
        Assert.True(SnapshotBackupService.IsIntact(missingTable));
    }

    [Fact]
    public async Task ListingRemovesUnfinishedPartialFoldersAndOnlyShowsCompleteBackups()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("{}");
        var good = await fx.BackupAsync();
        var partial = Path.Combine(fx.BackupsDirectory, "v0.0.9_20260101-000000.partial");
        Directory.CreateDirectory(partial);
        File.WriteAllText(Path.Combine(partial, "comicbaeqqer.db"), "half written");
        var noManifest = Path.Combine(fx.BackupsDirectory, "somebody-elses-folder");
        Directory.CreateDirectory(noManifest);

        var list = await fx.Service.ListBackupsAsync(Ct);

        Assert.Equal([good.Name], list.Select(b => b.Name));
        Assert.False(Directory.Exists(partial));
        Assert.True(Directory.Exists(noManifest)); // foreign folders are neither listed nor deleted
    }

    [Fact]
    public async Task ABackupWhoseDatabaseFileIsMissingIsNotListed()
    {
        using var fx = new BackupFixture();
        fx.CreateWalDatabase(2);
        var info = await fx.BackupAsync();
        File.Delete(fx.BackupFile(info, "comicbaeqqer.db"));

        Assert.Empty(await fx.Service.ListBackupsAsync(Ct));
    }

    [Fact]
    public async Task CleanupIncompleteBackupsCountsTheRemovedFoldersAndNeverThrows()
    {
        using var fx = new BackupFixture();
        Assert.Equal(0, fx.Service.CleanupIncompleteBackups()); // no backup folder at all
        Directory.CreateDirectory(Path.Combine(fx.BackupsDirectory, "a.partial"));
        Directory.CreateDirectory(Path.Combine(fx.BackupsDirectory, "b.partial"));
        var kept = await fx.BackupAsync();

        Assert.Equal(2, fx.Service.CleanupIncompleteBackups());

        Assert.Equal([kept.Name], Directory.GetDirectories(fx.BackupsDirectory).Select(d => Path.GetFileName(d)));
    }

    [Fact]
    public async Task TheStartupServiceRemovesUnfinishedBackups()
    {
        using var fx = new BackupFixture();
        var partial = Path.Combine(fx.BackupsDirectory, "v0.1.0_20260101-000000.partial");
        Directory.CreateDirectory(partial);
        var startup = new BackupCleanupService(fx.Service, NullLogger<BackupCleanupService>.Instance);

        await startup.StartAsync(Ct);
        await startup.StopAsync(Ct);

        Assert.False(Directory.Exists(partial));
    }

    [Fact]
    public void TheStartupServiceSurvivesAFailingCleanup()
    {
        var backups = Substitute.For<IBackupService>();
        backups.CleanupIncompleteBackups().Returns(_ => throw new IOException("disk"));
        var startup = new BackupCleanupService(backups, NullLogger<BackupCleanupService>.Instance);

        var task = startup.StartAsync(Ct);

        Assert.True(task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ListsNewestFirstAndSumsTheSize()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("{}");
        fx.CreateWalDatabase(3);
        var first = await fx.BackupAsync();
        var second = await fx.BackupAsync();

        var list = await fx.Service.ListBackupsAsync(Ct);

        Assert.Equal([second.Name, first.Name], list.Select(b => b.Name));
        Assert.Equal(list.Sum(b => b.SizeBytes), await fx.Service.GetTotalSizeAsync(Ct));
        Assert.True(await fx.Service.GetTotalSizeAsync(Ct) > 0);
    }

    [Fact]
    public async Task TheTotalSizeOfNoBackupsIsZero()
    {
        using var fx = new BackupFixture();

        Assert.Equal(0, await fx.Service.GetTotalSizeAsync(Ct));
    }

    [Fact]
    public async Task DeletesABackupByName()
    {
        using var fx = new BackupFixture();
        var info = await fx.BackupAsync();

        Assert.True(await fx.Service.DeleteBackupAsync(info.Name, Ct));
        Assert.False(await fx.Service.DeleteBackupAsync(info.Name, Ct));

        Assert.Empty(await fx.Service.ListBackupsAsync(Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../outside")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:evil")]
    [InlineData("v0.1.0_20260101-000000.partial")]
    public async Task RefusesNamesThatAreNotAPlainBackupFolder(string name)
    {
        using var fx = new BackupFixture();

        await Assert.ThrowsAsync<BackupException>(() => fx.Service.DeleteBackupAsync(name, Ct));
        await Assert.ThrowsAsync<BackupException>(() => fx.Service.RestoreBackupAsync(name, cancellationToken: Ct));
    }

    [Fact]
    public async Task KeepsTheNewestNAndTheNewestOfEveryVersion()
    {
        using var fx = new BackupFixture(keep: 2);
        fx.WriteSettings("{}");
        var names = new List<string>();
        foreach (var version in new[] { "0.1.0", "0.1.0", "0.1.0", "0.2.0", "0.2.0" })
        {
            fx.Installed = new InstalledVersionInfo(version, null, 1, 1, HostingKind.Native);
            names.Add((await fx.BackupAsync()).Name);
        }

        var left = await fx.Service.ListBackupsAsync(Ct);

        // newest two: the two 0.2.0 backups; newest of 0.1.0: the third one; the two oldest are gone
        Assert.Equal([names[4], names[3], names[2]], left.Select(b => b.Name));
    }

    [Fact]
    public async Task NeverDeletesBelowOneBackup()
    {
        using var fx = new BackupFixture(keep: 0);
        await fx.BackupAsync();
        await fx.BackupAsync();

        Assert.Single(await fx.Service.ListBackupsAsync(Ct));
    }

    [Fact]
    public void TheRetentionRuleKeepsTheNewestNAndTheNewestPerVersion()
    {
        static BackupInfo B(int minute, string version) =>
            new($"v{version}_{minute:00}", version, 1, 1, new DateTimeOffset(2026, 12, 7, 12, minute, 0, TimeSpan.Zero), "Test");
        var backups = new[]
        {
            B(1, "0.1.0"), B(2, "0.1.0"), B(3, "0.1.0"), B(4, "0.2.0"), B(5, "0.2.0"), B(6, "0.3.0"), B(7, "0.3.0"), B(8, "0.3.0"),
        };

        var deleted = BackupRetention.SelectForDeletion(backups, 3).Select(b => b.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        // kept: 08, 07, 06 (newest three) and 05 (newest 0.2.0) and 03 (newest 0.1.0)
        Assert.Equal(["v0.1.0_01", "v0.1.0_02", "v0.2.0_04"], deleted);
    }

    [Theory]
    [InlineData(5, 3, 0)]
    [InlineData(3, 3, 0)]
    [InlineData(1, 4, 3)]
    [InlineData(0, 4, 3)]
    [InlineData(-5, 4, 3)]
    public void TheRetentionRuleOfOneVersionDeletesTheOldOnes(int keep, int count, int expectedDeleted)
    {
        var backups = Enumerable.Range(1, count)
            .Select(i => new BackupInfo($"b{i}", "0.1.0", 1, 1, new DateTimeOffset(2026, 12, 7, 12, i, 0, TimeSpan.Zero), "Test"))
            .ToList();

        var deleted = BackupRetention.SelectForDeletion(backups, keep);

        Assert.Equal(expectedDeleted, deleted.Count);
        Assert.DoesNotContain(deleted, b => b.Name == $"b{count}"); // the newest is always kept
    }

    [Fact]
    public async Task RestoreWritesTheOldDatabaseAndSettingsBackAndRemovesWalAndShm()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("""{ "schemaVersion": 1, "general": { "blur": false } }""");
        fx.CreateWalDatabase(10);
        var info = await fx.BackupAsync();
        fx.AddRows(15);
        fx.WriteSettings("""{ "schemaVersion": 2, "general": { "blur": true } }""");
        fx.CloseDatabase();
        Assert.Equal(25, BackupFixture.CountRows(fx.Paths.AppDatabase));
        File.WriteAllText(fx.Paths.AppDatabase + "-wal", "stale wal of the newer database");
        File.WriteAllText(fx.Paths.AppDatabase + "-shm", "stale shm");

        await fx.Service.RestoreBackupAsync(info.Name, cancellationToken: Ct);

        Assert.Equal(10, BackupFixture.CountRows(fx.Paths.AppDatabase));
        Assert.Contains("\"blur\": false", File.ReadAllText(fx.Paths.SettingsFile), StringComparison.Ordinal);
        // the stale files of the newer database are gone (SQLite itself leaves no -wal/-shm behind once the last connection is closed)
        Assert.False(File.Exists(fx.Paths.AppDatabase + "-wal") && File.ReadAllText(fx.Paths.AppDatabase + "-wal").Contains("stale", StringComparison.Ordinal));
        Assert.False(File.Exists(fx.Paths.AppDatabase + "-shm") && File.ReadAllText(fx.Paths.AppDatabase + "-shm").Contains("stale", StringComparison.Ordinal));
        Assert.False(File.Exists(fx.Paths.AppDatabase + RestoreFileSuffix));
        Assert.False(File.Exists(fx.Paths.SettingsFile + RestoreFileSuffix));
        Assert.True(SnapshotBackupService.IsIntact(fx.Paths.AppDatabase));
        _ = fx.Settings.Received(1).LoadAsync(Arg.Any<CancellationToken>());
        Assert.Single(await fx.Service.ListBackupsAsync(Ct)); // the backup itself stays
    }

    private const string RestoreFileSuffix = ".restore";

    [Fact]
    public async Task RestoreCanSaveTheCurrentStateFirstAsABeforeRollbackBackup()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("""{ "schemaVersion": 1 }""");
        fx.CreateWalDatabase(10);
        var info = await fx.BackupAsync();
        fx.AddRows(5);
        fx.CloseDatabase();

        await fx.Service.RestoreBackupAsync(info.Name, backupCurrentFirst: true, Ct);

        var list = await fx.Service.ListBackupsAsync(Ct);
        var safety = Assert.Single(list, b => b.IsBeforeRollback);
        Assert.Equal(15, BackupFixture.CountRows(fx.BackupFile(safety, "comicbaeqqer.db")));
        Assert.Equal(10, BackupFixture.CountRows(fx.Paths.AppDatabase));
    }

    [Fact]
    public async Task RestoreRefusesADamagedBackupAndChangesNothing()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("""{ "schemaVersion": 1 }""");
        fx.CreateWalDatabase(10);
        var info = await fx.BackupAsync();
        fx.AddRows(5);
        fx.CloseDatabase();
        File.WriteAllText(fx.BackupFile(info, "comicbaeqqer.db"), "garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage garbage");

        var ex = await Assert.ThrowsAsync<BackupException>(() => fx.Service.RestoreBackupAsync(info.Name, backupCurrentFirst: true, Ct));

        Assert.Contains("beschädigt", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.Base, ex.Message, StringComparison.Ordinal);
        Assert.Equal(15, BackupFixture.CountRows(fx.Paths.AppDatabase));
        Assert.Single(await fx.Service.ListBackupsAsync(Ct)); // no safety copy was made for a restore that could not happen
    }

    [Fact]
    public async Task RestoreOfAnUnknownBackupFails()
    {
        using var fx = new BackupFixture();

        var ex = await Assert.ThrowsAsync<BackupException>(() => fx.Service.RestoreBackupAsync("v9.9.9_20260101-000000", cancellationToken: Ct));

        Assert.Contains("nicht gefunden", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreOfABackupWithoutDatabaseRemovesTheCurrentOne()
    {
        using var fx = new BackupFixture();
        fx.WriteSettings("""{ "schemaVersion": 1 }""");
        var info = await fx.BackupAsync();
        fx.CreateWalDatabase(3);
        fx.CloseDatabase();

        await fx.Service.RestoreBackupAsync(info.Name, cancellationToken: Ct);

        Assert.False(File.Exists(fx.Paths.AppDatabase));
        Assert.True(File.Exists(fx.Paths.SettingsFile));
    }

    [Fact]
    public void RegistersTheBackupServiceAndTheStartupCleanup()
    {
        var services = new ServiceCollection().AddComicBaeqqerUpdates();

        Assert.Contains(services, d => d.ServiceType == typeof(IBackupService) && d.ImplementationType == typeof(SnapshotBackupService) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(BackupCleanupService));
    }
}
