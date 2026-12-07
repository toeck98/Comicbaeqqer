namespace ComicBaeqqer.Tagging.Updates;

/// <summary>How the running instance is hosted (plan 16 section 16.1). Decides whether the in-app update actions are possible.</summary>
public enum HostingKind
{
    /// <summary>Published folder started by systemd or as a Windows service (or by hand): program and data are separate folders.</summary>
    Native,

    /// <summary>Docker container: update = switch the image tag.</summary>
    Docker,

    /// <summary>Development environment (<c>dotnet run</c>): no version management.</summary>
    Development,
}

/// <summary>What is installed and running (plan 16 section 16.2).</summary>
/// <param name="Version">Version from the <c>AssemblyInformationalVersion</c> without build metadata, e.g. "0.2.0" or "0.3.0-beta.1".</param>
/// <param name="BuildDate">Build date from the assembly metadata (<c>BuildDate</c>) when the build recorded one, otherwise null.</param>
/// <param name="SettingsSchemaVersion">Schema version of <c>settings.json</c> that this build writes (<c>AppSettings.CurrentSchemaVersion</c>).</param>
/// <param name="DatabaseSchemaVersion">Schema version of <c>comicbaeqqer.db</c> that this build writes (<c>AppDatabaseSchema.CurrentVersion</c>).</param>
/// <param name="Hosting">Hosting kind.</param>
public sealed record InstalledVersionInfo(string Version, DateTimeOffset? BuildDate, int SettingsSchemaVersion, int DatabaseSchemaVersion, HostingKind Hosting)
{
    /// <summary>The version as semantic version (null when the assembly carries no valid one).</summary>
    public SemanticVersion? Semantic => SemanticVersion.TryParse(Version);
}

/// <summary>A downloadable file of a release.</summary>
/// <param name="Name">File name, e.g. <c>ComicBaeqqer-v0.2.0-linux-x64.tar.gz</c>.</param>
/// <param name="Size">Size in bytes (0 when unknown).</param>
/// <param name="DownloadUrl">Download address (https).</param>
public sealed record ReleaseAsset(string Name, long Size, string DownloadUrl);

/// <summary>A file entry of <see cref="ReleaseManifest"/>.</summary>
/// <param name="FileName">Asset file name.</param>
/// <param name="Sha256">Lower-case hexadecimal SHA-256 sum of the file.</param>
public sealed record ManifestAsset(string FileName, string Sha256);

/// <summary>
/// Content of the <c>release-manifest.json</c> asset of a release (written by the release workflow, plan 16 section 16.3): the schema
/// versions this version writes and the oldest schema versions it can still read and migrate.
/// </summary>
/// <param name="Version">Version without "v".</param>
/// <param name="PublishedAt">Build time.</param>
/// <param name="SettingsSchemaVersion">Settings schema this version writes.</param>
/// <param name="MinSettingsSchemaVersion">Oldest settings schema this version can migrate.</param>
/// <param name="DbSchemaVersion">Database schema this version writes.</param>
/// <param name="MinDbSchemaVersion">Oldest database schema this version can migrate.</param>
/// <param name="Assets">Archives with their SHA-256 sums.</param>
public sealed record ReleaseManifest(
    string Version,
    DateTimeOffset? PublishedAt,
    int SettingsSchemaVersion,
    int MinSettingsSchemaVersion,
    int DbSchemaVersion,
    int MinDbSchemaVersion,
    IReadOnlyList<ManifestAsset> Assets);

/// <summary>A published GitHub release.</summary>
/// <param name="Version">Version without "v" (tag <c>v0.2.0</c> becomes "0.2.0").</param>
/// <param name="Tag">Git tag.</param>
/// <param name="Name">Release title (the tag when GitHub has none).</param>
/// <param name="PublishedAt">Publication time.</param>
/// <param name="IsPrerelease">Marked as pre-release.</param>
/// <param name="BodyMarkdown">Release notes in Markdown (untrusted text: render with the sanitizing renderer only).</param>
/// <param name="HtmlUrl">Address of the release page on GitHub.</param>
/// <param name="Assets">Attached files.</param>
/// <param name="Manifest">Manifest of the release; null when the release has none or it could not be read.</param>
public sealed record ReleaseInfo(
    string Version,
    string Tag,
    string Name,
    DateTimeOffset? PublishedAt,
    bool IsPrerelease,
    string BodyMarkdown,
    string HtmlUrl,
    IReadOnlyList<ReleaseAsset> Assets,
    ReleaseManifest? Manifest)
{
    /// <summary>The version as semantic version.</summary>
    public SemanticVersion? Semantic => SemanticVersion.TryParse(Version);

    /// <summary>True when installing this release raises a schema version above the installed one (afterwards going back needs a backup, plan 16 section 16.3).</summary>
    public bool HasSchemaUpgrade(InstalledVersionInfo installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        return Manifest is not null && (Manifest.SettingsSchemaVersion > installed.SettingsSchemaVersion || Manifest.DbSchemaVersion > installed.DatabaseSchemaVersion);
    }
}

/// <summary>Result of an update check.</summary>
/// <param name="HasUpdate">A release newer than the installed version exists (also when it was skipped).</param>
/// <param name="LatestRelease">Newest release that is eligible (pre-releases only when enabled); null when none is known.</param>
/// <param name="IsSkipped">The user chose to skip exactly this version (<c>Ui.DontNotifyAboutThisVersion</c>); no notice is shown.</param>
/// <param name="CheckedAt">Time of the data this result is based on (the last successful query); null when nothing was queried.</param>
/// <param name="ErrorMessage">German message when the query failed (offline, rate limit, ...); null when everything worked. Never an exception.</param>
public sealed record UpdateCheckResult(bool HasUpdate, ReleaseInfo? LatestRelease, bool IsSkipped, DateTimeOffset? CheckedAt, string? ErrorMessage)
{
    /// <summary>True when a notice should be shown: an update exists and the user has not skipped it.</summary>
    public bool ShowNotice => HasUpdate && !IsSkipped;

    /// <summary>Result of a switched-off check: nothing was queried.</summary>
    public static UpdateCheckResult Disabled { get; } = new(false, null, false, null, null);
}
