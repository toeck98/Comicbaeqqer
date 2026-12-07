using ComicBaeqqer.Tagging.Updates;

namespace ComicBaeqqer.Tagging.Tests.Updates;

/// <summary>Schema rules of plan 16 16.3 (step U6): forward update and backward rollback over all schema combinations.</summary>
public sealed class UpdateCompatibilityEvaluatorTests
{
    private static ReleaseManifest Manifest(int minS, int newS, int minD, int newD) =>
        new("0.0.0", null, newS, minS, newD, minD, []);

    private static ReleaseInfo Release(string version, int minS, int newS, int minD, int newD, bool withManifest = true) =>
        new(version, "v" + version, "v" + version, null, false, "", "https://example.invalid/" + version, [], withManifest ? Manifest(minS, newS, minD, newD) : null);

    private static BackupInfo Backup(string name, int s, int d, int minute, string version = "0.1.0") =>
        new(name, version, s, d, new DateTimeOffset(2026, 12, 7, 10, minute, 0, TimeSpan.Zero), "Test");

    private static UpdateEvaluation Update(int s, int d, ReleaseInfo target, IReadOnlyList<ReleaseInfo>? releases = null, string installed = "0.1.0") =>
        UpdateCompatibilityEvaluator.EvaluateUpdate(new DataSchema(s, d), target, releases ?? [target], SemanticVersion.TryParse(installed));

    // ---- forward update --------------------------------------------------------------------------------------------------------

    [Theory]
    // S  D  | minS newS minD newD | verdict
    [InlineData(1, 1, 1, 1, 1, 1, UpdateVerdict.Allowed)] // same schemas: normal update
    [InlineData(2, 3, 1, 2, 1, 3, UpdateVerdict.Allowed)] // same schemas at a higher level, older data still readable
    [InlineData(2, 2, 2, 2, 2, 2, UpdateVerdict.Allowed)] // min = new
    [InlineData(1, 1, 1, 2, 1, 1, UpdateVerdict.AllowedWithWarning)] // settings schema raised
    [InlineData(1, 1, 1, 1, 1, 2, UpdateVerdict.AllowedWithWarning)] // database schema raised
    [InlineData(1, 1, 1, 2, 1, 2, UpdateVerdict.AllowedWithWarning)] // both raised
    [InlineData(1, 1, 1, 5, 1, 7, UpdateVerdict.AllowedWithWarning)] // raised by several steps, still readable
    [InlineData(2, 1, 1, 3, 1, 1, UpdateVerdict.AllowedWithWarning)] // only settings differ
    [InlineData(1, 1, 2, 3, 1, 1, UpdateVerdict.Blocked)] // S < S_min
    [InlineData(1, 1, 1, 1, 2, 3, UpdateVerdict.Blocked)] // D < D_min
    [InlineData(1, 1, 2, 3, 2, 3, UpdateVerdict.Blocked)] // both below the minimum
    [InlineData(1, 4, 2, 3, 1, 4, UpdateVerdict.Blocked)] // S below although D matches
    [InlineData(4, 1, 1, 4, 2, 4, UpdateVerdict.Blocked)] // D below although S matches
    [InlineData(2, 1, 1, 1, 1, 1, UpdateVerdict.Blocked)] // data newer than the target knows (S > S_new)
    [InlineData(1, 2, 1, 1, 1, 1, UpdateVerdict.Blocked)] // data newer than the target knows (D > D_new)
    [InlineData(3, 3, 1, 2, 1, 2, UpdateVerdict.Blocked)] // both newer
    public void ForwardUpdateFollowsTheSchemaRules(int s, int d, int minS, int newS, int minD, int newD, UpdateVerdict expected)
    {
        var result = Update(s, d, Release("0.5.0", minS, newS, minD, newD));

        Assert.Equal(expected, result.Verdict);
        Assert.Equal(expected != UpdateVerdict.Blocked, result.CanProceed);
        Assert.Equal(expected == UpdateVerdict.AllowedWithWarning, result.HasWarning);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void ANormalUpdateMentionsTheBackupAndNeedsNoWarning()
    {
        var result = Update(1, 1, Release("0.2.0", 1, 1, 1, 1));

        Assert.Equal(UpdateVerdict.Allowed, result.Verdict);
        Assert.Contains("v0.2.0", result.Message, StringComparison.Ordinal);
        Assert.Contains("Backup", result.Message, StringComparison.Ordinal);
        Assert.Null(result.IntermediateRelease);
    }

    [Fact]
    public void ARaisedSchemaWarnsThatGoingBackNeedsTheBackup()
    {
        var result = Update(1, 1, Release("0.2.0", 1, 2, 1, 3));

        Assert.Equal(UpdateVerdict.AllowedWithWarning, result.Verdict);
        Assert.Contains("Zurückgehen", result.Message, StringComparison.Ordinal);
        Assert.Contains("Backup", result.Message, StringComparison.Ordinal);
        Assert.Contains("1 → 2", result.Message, StringComparison.Ordinal);
        Assert.Contains("1 → 3", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockedUpdateNamesTheIntermediateVersion()
    {
        var target = Release("0.3.0", minS: 2, newS: 3, minD: 1, newD: 1);
        var intermediate = Release("0.2.0", minS: 1, newS: 2, minD: 1, newD: 1);
        var releases = new[] { target, intermediate, Release("0.1.0", 1, 1, 1, 1) };

        var result = Update(1, 1, target, releases);

        Assert.Equal(UpdateVerdict.Blocked, result.Verdict);
        Assert.Same(intermediate, result.IntermediateRelease);
        Assert.Contains("Zuerst auf v0.2.0 aktualisieren", result.Message, StringComparison.Ordinal);
        Assert.Contains("v0.3.0", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheIntermediateVersionThatGetsClosestToTheTargetIsChosen()
    {
        var target = Release("0.4.0", minS: 3, newS: 3, minD: 1, newD: 1);
        var releases = new[]
        {
            target,
            Release("0.2.0", 1, 2, 1, 1),
            Release("0.3.0", 2, 3, 1, 1), // cannot read S = 1 any more
            Release("0.2.5", 1, 2, 1, 1), // newest one that reads S = 1
            Release("0.5.0", 1, 3, 1, 1), // newer than the target
        };

        var result = Update(1, 1, target, releases);

        Assert.Equal("0.2.5", result.IntermediateRelease?.Version);
    }

    [Fact]
    public void WithoutAnIntermediateVersionTheMessagePointsToAManualMigration()
    {
        var target = Release("0.3.0", minS: 3, newS: 3, minD: 1, newD: 1);
        var releases = new[] { target, Release("0.2.0", 2, 2, 1, 1) }; // also needs S >= 2

        var result = Update(1, 1, target, releases);

        Assert.Equal(UpdateVerdict.Blocked, result.Verdict);
        Assert.Null(result.IntermediateRelease);
        Assert.Contains("keine passende Zwischenversion", result.Message, StringComparison.Ordinal);
        Assert.Contains("von Hand migriert", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyUsableReleasesBetweenInstalledAndTargetCountAsIntermediate()
    {
        var target = Release("0.4.0", minS: 2, newS: 3, minD: 1, newD: 1);
        var releases = new[]
        {
            target,
            Release("0.1.0", 1, 2, 1, 1), // not newer than the installed version 0.1.0
            Release("0.2.0", 1, 2, 1, 1, withManifest: false), // no manifest: nothing is known about it
            Release("0.2.1", 1, 1, 1, 1), // reads the data but gets nothing forward
            Release("0.2.2", 3, 2, 1, 1), // broken manifest: min above new
            Release("not-a-version", 1, 2, 1, 1),
        };

        var result = Update(1, 1, target, releases);

        Assert.Null(result.IntermediateRelease);
        Assert.Equal(UpdateVerdict.Blocked, result.Verdict);
    }

    [Fact]
    public void AnUnknownInstalledVersionDoesNotLimitTheIntermediateSearch()
    {
        var target = Release("0.3.0", minS: 2, newS: 3, minD: 1, newD: 1);
        var releases = new[] { target, Release("0.1.0", 1, 2, 1, 1) };

        var result = UpdateCompatibilityEvaluator.EvaluateUpdate(new DataSchema(1, 1), target, releases, installed: null);

        Assert.Equal("0.1.0", result.IntermediateRelease?.Version);
    }

    [Fact]
    public void AMissingManifestBlocksTheUpdate()
    {
        var result = Update(1, 1, Release("0.2.0", 1, 1, 1, 1, withManifest: false));

        Assert.Equal(UpdateVerdict.Blocked, result.Verdict);
        Assert.Contains("Manifest", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, 1, 1, 1)] // negative minimum
    [InlineData(1, 1, 1, -3)]
    [InlineData(3, 2, 1, 1)] // minimum above the schema the version writes
    [InlineData(1, 1, 5, 2)]
    public void ABrokenManifestBlocksTheUpdate(int minS, int newS, int minD, int newD)
    {
        var result = Update(1, 1, Release("0.2.0", minS, newS, minD, newD));

        Assert.Equal(UpdateVerdict.Blocked, result.Verdict);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(-1, -1)]
    public void UnknownCurrentSchemasBlockBothDirections(int s, int d)
    {
        var update = Update(s, d, Release("0.2.0", 1, 1, 1, 1));
        var rollback = UpdateCompatibilityEvaluator.EvaluateRollback(new DataSchema(s, d), "0.1.0", Manifest(1, 1, 1, 1), [Backup("b", 1, 1, 0)]);

        Assert.Equal(UpdateVerdict.Blocked, update.Verdict);
        Assert.Equal(RollbackVerdict.Blocked, rollback.Verdict);
        Assert.Contains("nicht bekannt", update.Message, StringComparison.Ordinal);
        Assert.Contains("nicht bekannt", rollback.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDataSchemaOfTheRunningVersionComesFromTheInstalledInfo()
    {
        var schema = DataSchema.From(new InstalledVersionInfo("0.3.0", null, 2, 5, HostingKind.Native));

        Assert.Equal(new DataSchema(2, 5), schema);
        Assert.True(schema.IsKnown);
        Assert.False(new DataSchema(1, -1).IsKnown);
    }

    // ---- rollback --------------------------------------------------------------------------------------------------------------

    private static RollbackEvaluation Rollback(int s, int d, ReleaseManifest? target, params BackupInfo[] backups) =>
        UpdateCompatibilityEvaluator.EvaluateRollback(new DataSchema(s, d), "0.1.0", target, backups);

    [Theory]
    // S  D  | minS newS minD newD
    [InlineData(1, 1, 1, 1, 1, 1)] // same schemas
    [InlineData(1, 1, 1, 2, 1, 2)] // target knows newer schemas, reads the current ones
    [InlineData(2, 3, 1, 2, 1, 3)] // current is the newest the target writes
    [InlineData(2, 1, 2, 2, 1, 1)] // at the lower limit of the readable range
    [InlineData(1, 1, 1, 9, 1, 9)]
    public void RollbackIsDirectWhenTheTargetReadsTheCurrentData(int s, int d, int minS, int newS, int minD, int newD)
    {
        var result = Rollback(s, d, Manifest(minS, newS, minD, newD));

        Assert.Equal(RollbackVerdict.AllowedDirect, result.Verdict);
        Assert.True(result.CanProceed);
        Assert.False(result.RequiresBackupRestore);
        Assert.Null(result.Backup);
    }

    [Theory]
    // S  D  | minS newS minD newD | backup S D | expected
    [InlineData(2, 1, 1, 1, 1, 1, 1, 1, RollbackVerdict.AllowedWithBackupRestore)] // settings downgrade, backup fits
    [InlineData(1, 2, 1, 1, 1, 1, 1, 1, RollbackVerdict.AllowedWithBackupRestore)] // database downgrade
    [InlineData(3, 3, 1, 2, 1, 2, 2, 2, RollbackVerdict.AllowedWithBackupRestore)] // both, backup at the upper limit
    [InlineData(3, 3, 1, 2, 1, 2, 1, 1, RollbackVerdict.AllowedWithBackupRestore)] // backup at the lower limit
    [InlineData(2, 1, 1, 1, 1, 1, 2, 1, RollbackVerdict.Blocked)] // backup has the schema the target cannot read
    [InlineData(2, 1, 1, 1, 1, 1, 1, 2, RollbackVerdict.Blocked)] // backup database too new
    [InlineData(3, 3, 2, 2, 2, 2, 1, 2, RollbackVerdict.Blocked)] // backup settings below the readable minimum
    [InlineData(3, 3, 2, 2, 2, 2, 2, 1, RollbackVerdict.Blocked)] // backup database below the readable minimum
    [InlineData(1, 1, 2, 2, 1, 1, 2, 1, RollbackVerdict.AllowedWithBackupRestore)] // current too OLD for the target, a fitting backup helps
    [InlineData(1, 1, 2, 2, 1, 1, 1, 1, RollbackVerdict.Blocked)] // current too old and no fitting backup
    public void RollbackThatNeedsADowngradeNeedsAFittingBackup(int s, int d, int minS, int newS, int minD, int newD, int backupS, int backupD, RollbackVerdict expected)
    {
        var result = Rollback(s, d, Manifest(minS, newS, minD, newD), Backup("b1", backupS, backupD, 0));

        Assert.Equal(expected, result.Verdict);
        Assert.Equal(expected == RollbackVerdict.AllowedWithBackupRestore, result.RequiresBackupRestore);
        Assert.Equal(expected != RollbackVerdict.Blocked, result.CanProceed);
        Assert.Equal(expected == RollbackVerdict.AllowedWithBackupRestore, result.Backup is not null);
    }

    [Fact]
    public void TheNewestFittingBackupIsChosen()
    {
        var older = Backup("older", 1, 1, 10);
        var newest = Backup("newest", 1, 1, 40);
        var tooNew = Backup("too-new", 2, 1, 50); // newest overall, but the target cannot read it
        var middle = Backup("middle", 1, 1, 20);

        var result = Rollback(2, 1, Manifest(1, 1, 1, 1), older, tooNew, newest, middle);

        Assert.Equal(RollbackVerdict.AllowedWithBackupRestore, result.Verdict);
        Assert.Same(newest, result.Backup);
    }

    [Fact]
    public void TheBackupOfTheSameMinuteWithTheGreaterNameWinsAsATieBreak()
    {
        var a = Backup("v0.1.0_20261207-100000", 1, 1, 0);
        var b = Backup("v0.1.0_20261207-100000-2", 1, 1, 0);

        var result = Rollback(2, 1, Manifest(1, 1, 1, 1), a, b);

        Assert.Same(b, result.Backup);
    }

    [Fact]
    public void TheRestoreMessageNamesTimestampDataLossAndTheSafetyCopy()
    {
        var backup = Backup("b", 1, 1, 30, version: "0.1.0");

        var result = Rollback(2, 1, Manifest(1, 1, 1, 1), backup);

        Assert.Contains("07.12.2026 10:30 UTC", result.Message, StringComparison.Ordinal);
        Assert.Contains("Alle Änderungen seitdem gehen verloren", result.Message, StringComparison.Ordinal);
        Assert.Contains("Projekte", result.Message, StringComparison.Ordinal);
        Assert.Contains("Tags-Verlauf", result.Message, StringComparison.Ordinal);
        Assert.Contains("vor-rollback", result.Message, StringComparison.Ordinal);
        Assert.Contains("v0.1.0", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAnyBackupTheRollbackIsBlockedWithTheMessageOfThePlan()
    {
        var result = UpdateCompatibilityEvaluator.EvaluateRollback(new DataSchema(2, 1), "v0.1.0", Manifest(1, 1, 1, 1), []);

        Assert.Equal(RollbackVerdict.Blocked, result.Verdict);
        Assert.False(result.CanProceed);
        Assert.Null(result.Backup);
        Assert.Contains("Die Daten wurden von einer neueren Version geändert", result.Message, StringComparison.Ordinal);
        Assert.Contains("kein Backup, mit dem Version v0.1.0 sie lesen könnte", result.Message, StringComparison.Ordinal);
        Assert.Contains("neueste Version beibehalten oder ein Backup einspielen", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTargetVersionIsNeverShownWithADoubleV()
    {
        var result = UpdateCompatibilityEvaluator.EvaluateRollback(new DataSchema(2, 1), "V0.1.0", Manifest(1, 1, 1, 1), []);

        Assert.DoesNotContain("vv", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("v0.1.0", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADirectRollbackIgnoresBackupsEntirely()
    {
        var result = Rollback(1, 1, Manifest(1, 2, 1, 2), Backup("b", 1, 1, 0));

        Assert.Equal(RollbackVerdict.AllowedDirect, result.Verdict);
        Assert.Null(result.Backup);
    }

    [Fact]
    public void AMissingManifestBlocksTheRollbackEvenWithBackups()
    {
        var result = Rollback(1, 1, null, Backup("b", 1, 1, 0));

        Assert.Equal(RollbackVerdict.Blocked, result.Verdict);
        Assert.Contains("Manifest", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, 1, 1, 1)] // min above new
    [InlineData(1, 1, 3, 2)]
    [InlineData(-1, 1, 1, 1)]
    public void ABrokenManifestBlocksTheRollback(int minS, int newS, int minD, int newD)
    {
        var result = Rollback(1, 1, Manifest(minS, newS, minD, newD), Backup("b", 1, 1, 0));

        Assert.Equal(RollbackVerdict.Blocked, result.Verdict);
    }

    [Fact]
    public void ATooOldDataSetHasItsOwnMessageWhenNoBackupFits()
    {
        var result = Rollback(1, 1, Manifest(2, 2, 1, 1));

        Assert.Equal(RollbackVerdict.Blocked, result.Verdict);
        Assert.Contains("zu alt", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("neueren Version geändert", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABackupOfANewerVersionWithAReadableSchemaIsStillUsable()
    {
        // the schemas decide, not the version number: a 0.3.0 backup with schema 1 is readable by 0.1.0
        var result = Rollback(2, 1, Manifest(1, 1, 1, 1), Backup("b", 1, 1, 0, version: "0.3.0"));

        Assert.Equal(RollbackVerdict.AllowedWithBackupRestore, result.Verdict);
    }
}
