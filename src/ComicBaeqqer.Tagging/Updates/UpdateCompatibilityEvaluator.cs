using System.Globalization;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Schema versions of the data that exists NOW (plan 16 16.3: <c>S</c> and <c>D</c>). Both values are the schema of the running version: it
/// migrated <c>settings.json</c> and <c>comicbaeqqer.db</c> to its own schema when it started, and nothing else writes them. Negative
/// values mean "unknown"; every rule refuses to decide on unknown data.
/// </summary>
/// <param name="SettingsSchemaVersion"><c>S</c>: schema of <c>settings.json</c>.</param>
/// <param name="DbSchemaVersion"><c>D</c>: schema of <c>comicbaeqqer.db</c>.</param>
public sealed record DataSchema(int SettingsSchemaVersion, int DbSchemaVersion)
{
    /// <summary>Both schema versions are known.</summary>
    public bool IsKnown => SettingsSchemaVersion >= 0 && DbSchemaVersion >= 0;

    /// <summary>The data schema of the running version.</summary>
    public static DataSchema From(InstalledVersionInfo installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        return new DataSchema(installed.SettingsSchemaVersion, installed.DatabaseSchemaVersion);
    }
}

/// <summary>Verdict of a forward update (plan 16 16.3 "Vorwärts-Update").</summary>
public enum UpdateVerdict
{
    /// <summary>Same schemas: a normal update (the backup is made anyway).</summary>
    Allowed,

    /// <summary>A schema is raised: allowed, but going back afterwards is only possible with the backup.</summary>
    AllowedWithWarning,

    /// <summary>Not possible (data too old for the target, data newer than the target knows, or nothing known about the target).</summary>
    Blocked,
}

/// <summary>Verdict of a rollback to an older version (plan 16 16.3 "Rückwärts-Rollback").</summary>
public enum RollbackVerdict
{
    /// <summary>The target version reads the current data: only switch <c>current</c> and restart, no data is lost.</summary>
    AllowedDirect,

    /// <summary>A schema downgrade is needed and a suitable backup exists: restore it (everything since then is lost).</summary>
    AllowedWithBackupRestore,

    /// <summary>The target cannot read the data and there is no suitable backup (or nothing is known about the target).</summary>
    Blocked,
}

/// <summary>Result of <see cref="UpdateCompatibilityEvaluator.EvaluateUpdate"/>.</summary>
/// <param name="Verdict">Decision.</param>
/// <param name="Message">German text for the confirmation dialog or the reason of the block.</param>
/// <param name="IntermediateRelease">When blocked because the data is too old: the release to install first (null: none exists, manual migration).</param>
public sealed record UpdateEvaluation(UpdateVerdict Verdict, string Message, ReleaseInfo? IntermediateRelease = null)
{
    /// <summary>The update may start.</summary>
    public bool CanProceed => Verdict != UpdateVerdict.Blocked;

    /// <summary>The dialog must warn that going back needs the backup.</summary>
    public bool HasWarning => Verdict == UpdateVerdict.AllowedWithWarning;
}

/// <summary>Result of <see cref="UpdateCompatibilityEvaluator.EvaluateRollback"/>.</summary>
/// <param name="Verdict">Decision.</param>
/// <param name="Message">German text for the confirmation dialog or the reason of the block.</param>
/// <param name="Backup">With <see cref="RollbackVerdict.AllowedWithBackupRestore"/>: the backup to restore (the newest suitable one).</param>
public sealed record RollbackEvaluation(RollbackVerdict Verdict, string Message, BackupInfo? Backup = null)
{
    /// <summary>The rollback may start.</summary>
    public bool CanProceed => Verdict != RollbackVerdict.Blocked;

    /// <summary>The rollback restores a backup first (data loss, the current state is saved before).</summary>
    public bool RequiresBackupRestore => Verdict == RollbackVerdict.AllowedWithBackupRestore;
}

/// <summary>
/// The schema rules of plan 16 16.3 as pure functions (no I/O, no clock): may the update to a release start, may the rollback to an installed
/// version start, and what has to happen before. Releases are compared by the <c>settingsSchemaVersion</c>/<c>dbSchemaVersion</c> they write and
/// the <c>minSettingsSchemaVersion</c>/<c>minDbSchemaVersion</c> they can still migrate (<see cref="ReleaseManifest"/>). Without a usable
/// manifest or with unknown current schema versions the answer is always "blocked": a guess could destroy data.
/// </summary>
public static class UpdateCompatibilityEvaluator
{
    /// <summary>
    /// Forward update to <paramref name="target"/>. With <c>S</c>/<c>D</c> = <paramref name="current"/> and the values of the target manifest:
    /// <c>S &lt; S_min</c> or <c>D &lt; D_min</c> blocks (message names the intermediate version from <paramref name="releases"/> that reads the
    /// current data and gets closest to the target, or points to a manual migration); <c>S &gt; S_new</c> or <c>D &gt; D_new</c> blocks too (the
    /// target does not know data that new); equal schemas are a normal update; a raised schema is allowed with a warning.
    /// </summary>
    /// <param name="current">Schema versions of the data now.</param>
    /// <param name="target">Release to install.</param>
    /// <param name="releases">Known releases (for the search of an intermediate version); may contain the target.</param>
    /// <param name="installed">Running version; intermediate versions must be newer than it (null: no such limit).</param>
    public static UpdateEvaluation EvaluateUpdate(DataSchema current, ReleaseInfo target, IReadOnlyList<ReleaseInfo> releases, SemanticVersion? installed)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(releases);
        var name = V(target.Version);
        if (!current.IsKnown)
        {
            return new UpdateEvaluation(UpdateVerdict.Blocked, "Der Schema-Stand der vorhandenen Einstellungen und Datenbank ist nicht bekannt. Das Update wird nicht gestartet, damit keine Daten verloren gehen.");
        }

        if (!IsUsable(target.Manifest))
        {
            return new UpdateEvaluation(UpdateVerdict.Blocked, $"Für Version {name} fehlt ein lesbares Release-Manifest. Ob sie die vorhandenen Daten lesen kann, lässt sich nicht prüfen. Bitte von Hand aktualisieren (siehe Hosting-Anleitung).");
        }

        var manifest = target.Manifest!;
        var s = current.SettingsSchemaVersion;
        var d = current.DbSchemaVersion;
        if (s < manifest.MinSettingsSchemaVersion || d < manifest.MinDbSchemaVersion)
        {
            var intermediate = FindIntermediate(current, target, releases, installed);
            var reason = $"Version {name} kann die vorhandenen Daten nicht mehr umwandeln (Einstellungen: Schema {s}, Datenbank: Schema {d}; benötigt werden mindestens {manifest.MinSettingsSchemaVersion} und {manifest.MinDbSchemaVersion}).";
            return intermediate is null
                ? new UpdateEvaluation(UpdateVerdict.Blocked, reason + " Es gibt keine passende Zwischenversion. Die Daten müssen von Hand migriert werden (siehe Hosting-Anleitung).")
                : new UpdateEvaluation(UpdateVerdict.Blocked, $"Zuerst auf {V(intermediate.Version)} aktualisieren. {reason} Danach kann auf {name} aktualisiert werden.", intermediate);
        }

        if (s > manifest.SettingsSchemaVersion || d > manifest.DbSchemaVersion)
        {
            return new UpdateEvaluation(UpdateVerdict.Blocked, $"Die vorhandenen Daten (Einstellungen: Schema {s}, Datenbank: Schema {d}) sind neuer, als Version {name} sie kennt (Schema {manifest.SettingsSchemaVersion} und {manifest.DbSchemaVersion}). Dafür ist kein Update, sondern ein Rollback mit Backup nötig.");
        }

        if (s == manifest.SettingsSchemaVersion && d == manifest.DbSchemaVersion)
        {
            return new UpdateEvaluation(UpdateVerdict.Allowed, $"Normales Update auf {name}. Die Daten bleiben unverändert lesbar; vorher wird ein Backup angelegt.");
        }

        return new UpdateEvaluation(
            UpdateVerdict.AllowedWithWarning,
            $"Version {name} stellt die Daten beim ersten Start auf ein neueres Schema um (Einstellungen: {s} → {manifest.SettingsSchemaVersion}, Datenbank: {d} → {manifest.DbSchemaVersion}). Danach ist ein Zurückgehen auf die bisherige Version nur über das Backup möglich, das vorher angelegt wird.");
    }

    /// <summary>
    /// Rollback to an installed older version whose manifest is <paramref name="targetManifest"/>. If the target reads the current data
    /// (<c>S_min ≤ S ≤ S_new</c> and <c>D_min ≤ D ≤ D_new</c>) the switch is direct; otherwise the newest backup whose schemas the target can
    /// read (<c>S_min ≤ backup ≤ S_new</c>, same for the database) is restored first; without such a backup the rollback is blocked.
    /// </summary>
    /// <param name="current">Schema versions of the data now.</param>
    /// <param name="targetVersion">Version to go back to (only used in texts).</param>
    /// <param name="targetManifest">Manifest of the target version; null or unusable blocks.</param>
    /// <param name="backups">Complete backups (<see cref="IBackupService.ListBackupsAsync"/>), in any order.</param>
    public static RollbackEvaluation EvaluateRollback(DataSchema current, string targetVersion, ReleaseManifest? targetManifest, IReadOnlyList<BackupInfo> backups)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(targetVersion);
        ArgumentNullException.ThrowIfNull(backups);
        var name = V(targetVersion);
        if (!current.IsKnown)
        {
            return new RollbackEvaluation(RollbackVerdict.Blocked, "Der Schema-Stand der vorhandenen Einstellungen und Datenbank ist nicht bekannt. Das Zurückgehen wird nicht gestartet, damit keine Daten verloren gehen.");
        }

        if (!IsUsable(targetManifest))
        {
            return new RollbackEvaluation(RollbackVerdict.Blocked, $"Für Version {name} fehlt ein lesbares Release-Manifest. Ob sie die vorhandenen Daten lesen kann, lässt sich nicht prüfen.");
        }

        var manifest = targetManifest!;
        var s = current.SettingsSchemaVersion;
        var d = current.DbSchemaVersion;
        if (Reads(manifest, s, d))
        {
            return new RollbackEvaluation(RollbackVerdict.AllowedDirect, $"Version {name} kann die vorhandenen Daten lesen. Es wird nur umgeschaltet, es gehen keine Daten verloren.");
        }

        var backup = backups
            .Where(b => Reads(manifest, b.SettingsSchemaVersion, b.DbSchemaVersion))
            .OrderByDescending(b => b.CreatedAtUtc)
            .ThenByDescending(b => b.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (backup is null)
        {
            return new RollbackEvaluation(
                RollbackVerdict.Blocked,
                (s > manifest.SettingsSchemaVersion || d > manifest.DbSchemaVersion
                    ? "Die Daten wurden von einer neueren Version geändert; "
                    : $"Die vorhandenen Daten sind für Version {name} zu alt; ")
                + $"es gibt kein Backup, mit dem Version {name} sie lesen könnte. Bitte stattdessen die neueste Version beibehalten oder ein Backup einspielen.");
        }

        var since = backup.CreatedAtUtc.UtcDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " UTC";
        return new RollbackEvaluation(
            RollbackVerdict.AllowedWithBackupRestore,
            $"Version {name} kann die vorhandenen Daten nicht lesen (Einstellungen: Schema {s}, Datenbank: Schema {d}). Möglich ist ein Rollback mit Wiederherstellung des Backups vom {since} (Version {V(backup.Version)}). " +
            "Alle Änderungen seitdem gehen verloren: Einstellungen, Tags-Verlauf, Projekte sowie Dubletten- und Bildprüfungsdaten, die in der Datenbank liegen. " +
            $"Vorher wird der aktuelle Stand zusätzlich gesichert (Backup mit dem Zusatz „{SnapshotBackupService.BeforeRollbackSuffix}“), damit auch dieser Schritt umkehrbar bleibt.",
            backup);
    }

    // schema values a manifest promises must make sense: not negative, and the oldest readable schema is not newer than the written one
    private static bool IsUsable(ReleaseManifest? manifest) =>
        manifest is { MinSettingsSchemaVersion: >= 0, MinDbSchemaVersion: >= 0 }
        && manifest.MinSettingsSchemaVersion <= manifest.SettingsSchemaVersion
        && manifest.MinDbSchemaVersion <= manifest.DbSchemaVersion;

    // the version of the manifest reads and migrates data with these schema versions
    private static bool Reads(ReleaseManifest manifest, int settingsSchema, int dbSchema) =>
        settingsSchema >= manifest.MinSettingsSchemaVersion && settingsSchema <= manifest.SettingsSchemaVersion
        && dbSchema >= manifest.MinDbSchemaVersion && dbSchema <= manifest.DbSchemaVersion;

    // The newest release below the target that reads the current data, is newer than the installed version and gets the data forward
    // (raises a schema); the newest one gets closest to the target. Releases without a usable manifest or version are ignored.
    private static ReleaseInfo? FindIntermediate(DataSchema current, ReleaseInfo target, IReadOnlyList<ReleaseInfo> releases, SemanticVersion? installed)
    {
        var targetVersion = target.Semantic;
        ReleaseInfo? best = null;
        SemanticVersion? bestVersion = null;
        foreach (var release in releases)
        {
            if (!IsUsable(release.Manifest) || release.Semantic is not { } version || SemanticVersion.SameVersion(release.Version, target.Version))
            {
                continue;
            }

            if ((targetVersion is not null && version >= targetVersion) || (installed is not null && version <= installed))
            {
                continue;
            }

            var manifest = release.Manifest!;
            var reads = Reads(manifest, current.SettingsSchemaVersion, current.DbSchemaVersion);
            var progresses = manifest.SettingsSchemaVersion > current.SettingsSchemaVersion || manifest.DbSchemaVersion > current.DbSchemaVersion;
            if (reads && progresses && (bestVersion is null || version > bestVersion))
            {
                best = release;
                bestVersion = version;
            }
        }

        return best;
    }

    private static string V(string version) => "v" + version.TrimStart('v', 'V');
}
