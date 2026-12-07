namespace ComicBaeqqer.Tagging.Updates;

/// <summary>A release asset for this platform together with the SHA-256 sum from the manifest.</summary>
/// <param name="Asset">The archive (<c>linux-x64.tar.gz</c> or <c>win-x64.zip</c>).</param>
/// <param name="Sha256">Lower-case hexadecimal SHA-256 sum from <c>release-manifest.json</c>.</param>
public sealed record PlatformAsset(ReleaseAsset Asset, string Sha256);

/// <summary>An operation on the release folder failed. The message is German and contains no absolute server paths.</summary>
public sealed class ReleaseStoreException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ReleaseStoreException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with its cause (written to the log, never shown).</summary>
    public ReleaseStoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The file side of the version management (plan 16 16.2): lists <c>releases/</c>, downloads and verifies a release, unpacks it safely, switches
/// the <c>current</c> link and deletes old versions. Kept behind an interface so that the installer is testable without a real file system.
/// Mutating methods are serialized.
/// </summary>
public interface IReleaseStore
{
    /// <summary>
    /// Can the in-app update work here? Checks the hosting kind, the native layout (<c>releases/</c>, <c>current</c> is a symlink or junction)
    /// and the write permission on <c>releases/</c> and the installation folder. Never throws.
    /// </summary>
    ReleaseStoreCapability GetCapability();

    /// <summary>Installed versions below <c>releases/</c>, newest first (empty without the native layout). Leftovers (<c>.partial</c>, <c>.deleting</c>, download folders) are not listed.</summary>
    IReadOnlyList<InstalledRelease> GetInstalledReleases();

    /// <summary>The version <c>current</c> points to (canonical, without "v"); null when there is no link or its target is no release folder.</summary>
    string? GetCurrentVersion();

    /// <summary>Free bytes on the volume of <c>releases/</c>; null when unknown (then the check is skipped).</summary>
    long? GetFreeSpace();

    /// <summary>The archive of this platform and its SHA-256 sum from the manifest; null when the release has no archive for this platform or no sum for it.</summary>
    PlatformAsset? FindAsset(ReleaseInfo release);

    /// <summary>
    /// Makes a release available under <c>releases/vX.Y.Z</c>: free space check (at least 3 times the archive size), download into a temporary
    /// folder inside <c>releases/</c>, SHA-256 check against the manifest (a mismatch deletes everything and changes nothing), unpacking into
    /// <c>vX.Y.Z.partial</c> with protection against zip/tar slip, manifest file, atomic rename. A version that is already installed is returned
    /// as it is (nothing is downloaded).
    /// </summary>
    /// <exception cref="ReleaseStoreException">The layout is not usable, the release has no archive/sum for this platform, there is too little space,
    /// the download or the check failed or the archive is unsafe or damaged. Nothing is left behind except what was installed before.</exception>
    Task<InstalledRelease> InstallAsync(ReleaseInfo release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Points <c>current</c> to an installed version: on Linux a new symlink <c>current.next</c> replaces <c>current</c> atomically (rename), on Windows
    /// the junction is renamed away, recreated and the old one removed (undone when creating fails). The operating system keeps running the old files.
    /// </summary>
    /// <exception cref="ReleaseStoreException">The version is not installed or the link could not be switched; <c>current</c> is unchanged in that case.</exception>
    void SwitchCurrent(string version);

    /// <summary>
    /// Deletes the oldest installed versions: keeps the <paramref name="keep"/> (at least 1) newest ones in addition to the active and the running
    /// version and all <paramref name="protectedVersions"/> (e.g. the target of the running operation). Returns the deleted versions. Never throws for a
    /// single folder that cannot be deleted (logged; the rest goes on).
    /// </summary>
    IReadOnlyList<string> ApplyRetention(int keep, IReadOnlyCollection<string> protectedVersions);

    /// <summary>Deletes one installed version that is neither active nor running nor in <paramref name="protectedVersions"/>.</summary>
    /// <exception cref="ReleaseStoreException">The version is protected, not installed or could not be deleted.</exception>
    void DeleteRelease(string version, IReadOnlyCollection<string>? protectedVersions = null);

    /// <summary>Deletes unfinished work from interrupted operations (<c>*.partial</c>, <c>*.deleting</c>, download folders); returns how many were removed. Never throws.</summary>
    int CleanupLeftovers();
}
