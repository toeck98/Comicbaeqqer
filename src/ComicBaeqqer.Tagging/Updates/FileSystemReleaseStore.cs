using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Default <see cref="IReleaseStore"/> (plan 16 16.1 / 16.2 / 16.3, step U7). Operates on the native layout
/// <c>&lt;install&gt;/releases/vX.Y.Z</c> and <c>&lt;install&gt;/current</c>.
/// </summary>
public sealed class FileSystemReleaseStore : IReleaseStore
{
    /// <summary>Named <see cref="HttpClient"/> used to download release archives (longer timeout than API queries).</summary>
    public const string DownloadHttpClientName = "ComicBaeqqer.UpdateDownloads";

    private const string ReleasesFolderName = "releases";
    private const string CurrentLinkName = "current";
    private const string ManifestFileName = "release-manifest.json";
    private const string PartialSuffix = ".partial";
    private const string DeletingSuffix = ".deleting";
    private const string DownloadPrefix = ".download-";
    private const int DownloadBufferSize = 81_920;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string? _installRoot;
    private readonly HostingKind _hosting;
    private readonly string _runningVersion;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<FileSystemReleaseStore> _logger;
    private readonly Func<string, long?> _freeSpaceProvider;
    private readonly Func<bool> _isWindows;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the store for the running host.</summary>
    public FileSystemReleaseStore(
        IUpdateService updates,
        IHttpClientFactory http,
        ILogger<FileSystemReleaseStore> logger,
        IHostEnvironment? environment = null)
        : this(
            ResolveInstallRoot(environment?.ContentRootPath ?? AppContext.BaseDirectory),
            updates.GetInstalled().Hosting,
            updates.GetInstalled().Version,
            http,
            logger)
    {
    }

    /// <summary>Creates the store for an explicit installation directory and platform (tests).</summary>
    internal FileSystemReleaseStore(
        string? installRoot,
        HostingKind hosting,
        string runningVersion,
        IHttpClientFactory http,
        ILogger<FileSystemReleaseStore> logger,
        Func<string, long?>? freeSpaceProvider = null,
        Func<bool>? isWindows = null)
    {
        _installRoot = string.IsNullOrWhiteSpace(installRoot) ? null : Path.GetFullPath(installRoot);
        _hosting = hosting;
        _runningVersion = NormalizeVersion(runningVersion);
        _http = http;
        _logger = logger;
        _freeSpaceProvider = freeSpaceProvider ?? DefaultFreeSpace;
        _isWindows = isWindows ?? OperatingSystem.IsWindows;
    }

    /// <summary>
    /// Resolves <c>&lt;install&gt;</c> from the content root when it follows the native layout (<c>&lt;install&gt;/current</c> or
    /// <c>&lt;install&gt;/releases/vX.Y.Z</c>). Returns null otherwise.
    /// </summary>
    public static string? ResolveInstallRoot(string? contentRoot)
    {
        if (string.IsNullOrWhiteSpace(contentRoot))
        {
            return null;
        }

        var full = Path.GetFullPath(contentRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(full);
        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent))
        {
            return null;
        }

        if (string.Equals(name, CurrentLinkName, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(Path.Combine(parent, ReleasesFolderName)))
        {
            return parent;
        }

        var parentName = Path.GetFileName(parent);
        var grandParent = Path.GetDirectoryName(parent);
        if (string.Equals(parentName, ReleasesFolderName, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(grandParent))
        {
            return grandParent;
        }

        return null;
    }

    /// <inheritdoc />
    public ReleaseStoreCapability GetCapability()
    {
        if (_hosting == HostingKind.Docker)
        {
            return ReleaseStoreCapability.Unavailable(
                _hosting,
                "Im Docker-Container sind In-App-Updates und Rollbacks deaktiviert. Bitte stattdessen den Image-Tag in der docker-compose.yml wechseln.");
        }

        if (_hosting == HostingKind.Development)
        {
            return ReleaseStoreCapability.Unavailable(
                _hosting,
                "In der Entwicklungsumgebung sind In-App-Updates deaktiviert.");
        }

        if (_installRoot is null)
        {
            return ReleaseStoreCapability.Unavailable(
                _hosting,
                "Kein natives Server-Layout (releases/ und Symlink current) erkannt. Bitte die Hosting-Anleitung prüfen.");
        }

        var releasesDir = Path.Combine(_installRoot, ReleasesFolderName);
        var currentPath = Path.Combine(_installRoot, CurrentLinkName);
        if (!Directory.Exists(releasesDir))
        {
            return ReleaseStoreCapability.Unavailable(_hosting, "Der Ordner releases/ fehlt in der Installation.");
        }

        if (!IsLink(currentPath))
        {
            return ReleaseStoreCapability.Unavailable(_hosting, "Der Eintrag „current“ fehlt oder ist kein Symlink bzw. keine Junction.");
        }

        if (!CanWriteDirectory(releasesDir) || !CanWriteDirectory(_installRoot))
        {
            return ReleaseStoreCapability.Unavailable(_hosting, "Fehlende Schreibrechte auf das Installations- oder releases/-Verzeichnis.");
        }

        return ReleaseStoreCapability.Available(_hosting);
    }

    /// <inheritdoc />
    public IReadOnlyList<InstalledRelease> GetInstalledReleases()
    {
        if (_installRoot is null)
        {
            return [];
        }

        var releasesDir = Path.Combine(_installRoot, ReleasesFolderName);
        if (!Directory.Exists(releasesDir))
        {
            return [];
        }

        var currentVersion = GetCurrentVersion();
        var list = new List<InstalledRelease>();
        foreach (var dir in Directory.EnumerateDirectories(releasesDir))
        {
            var folderName = Path.GetFileName(dir);
            if (IsTemporaryName(folderName))
            {
                continue;
            }

            var version = NormalizeVersion(folderName);
            if (SemanticVersion.TryParse(version) is null)
            {
                continue;
            }

            var manifestPath = Path.Combine(dir, ManifestFileName);
            var manifest = TryReadManifest(manifestPath);
            DateTimeOffset? installedAt = File.Exists(manifestPath)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(manifestPath), TimeSpan.Zero)
                : new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir), TimeSpan.Zero);

            var isCurrent = currentVersion is not null && SemanticVersion.SameVersion(currentVersion, version);
            var isRunning = _runningVersion.Length > 0 && SemanticVersion.SameVersion(_runningVersion, version);
            list.Add(new InstalledRelease(version, folderName, isCurrent, isRunning, manifest, installedAt));
        }

        list.Sort((a, b) =>
        {
            var sa = a.Semantic;
            var sb = b.Semantic;
            if (sa is not null && sb is not null)
            {
                return sb.CompareTo(sa);
            }

            return string.Compare(b.Version, a.Version, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    /// <inheritdoc />
    public string? GetCurrentVersion()
    {
        if (_installRoot is null)
        {
            return null;
        }

        var currentPath = Path.Combine(_installRoot, CurrentLinkName);
        if (!IsLink(currentPath))
        {
            return null;
        }

        try
        {
            var info = new DirectoryInfo(currentPath);
            var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.LinkTarget;
            if (string.IsNullOrWhiteSpace(target))
            {
                return null;
            }

            var resolved = Path.IsPathRooted(target) ? Path.GetFullPath(target) : Path.GetFullPath(Path.Combine(_installRoot, target));
            var releasesDir = Path.GetFullPath(Path.Combine(_installRoot, ReleasesFolderName));
            if (!ArchiveExtractor.IsInside(releasesDir, resolved))
            {
                return null;
            }

            var folderName = Path.GetFileName(resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var version = NormalizeVersion(folderName);
            return SemanticVersion.TryParse(version) is not null ? version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not resolve current link target");
            return null;
        }
    }

    /// <inheritdoc />
    public long? GetFreeSpace()
    {
        if (_installRoot is null)
        {
            return null;
        }

        var releasesDir = Path.Combine(_installRoot, ReleasesFolderName);
        return Directory.Exists(releasesDir) ? _freeSpaceProvider(releasesDir) : null;
    }

    /// <inheritdoc />
    public PlatformAsset? FindAsset(ReleaseInfo release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (release.Manifest is null || release.Manifest.Assets.Count == 0)
        {
            return null;
        }

        var suffix = _isWindows() ? "-win-x64.zip" : "-linux-x64.tar.gz";
        var asset = release.Assets.FirstOrDefault(a => a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            return null;
        }

        var manifestAsset = release.Manifest.Assets.FirstOrDefault(a => string.Equals(a.FileName, asset.Name, StringComparison.OrdinalIgnoreCase));
        if (manifestAsset is null || string.IsNullOrWhiteSpace(manifestAsset.Sha256))
        {
            return null;
        }

        return new PlatformAsset(asset, manifestAsset.Sha256.Trim().ToLowerInvariant());
    }

    /// <inheritdoc />
    public async Task<InstalledRelease> InstallAsync(ReleaseInfo release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var capability = GetCapability();
            if (!capability.IsAvailable || _installRoot is null)
            {
                throw new ReleaseStoreException(capability.Reason ?? "In-App-Updates sind in dieser Installation nicht verfügbar.");
            }

            var canonical = NormalizeVersion(release.Version);
            if (SemanticVersion.TryParse(canonical) is null)
            {
                throw new ReleaseStoreException("Die Zielversion hat kein gültiges Versionsformat.");
            }

            var existing = GetInstalledReleases().FirstOrDefault(r => SemanticVersion.SameVersion(r.Version, canonical));
            if (existing is not null)
            {
                return existing;
            }

            var platformAsset = FindAsset(release)
                ?? throw new ReleaseStoreException($"Für Version v{canonical} fehlt das passende Plattform-Archiv oder die SHA-256-Prüfsumme im Manifest.");

            var freeSpace = GetFreeSpace();
            if (freeSpace is { } available && platformAsset.Asset.Size > 0 && available < platformAsset.Asset.Size * 3)
            {
                throw new ReleaseStoreException("Im Verzeichnis releases/ ist nicht genug freier Speicherplatz vorhanden (mindestens das Dreifache der Archivgröße erforderlich).");
            }

            var releasesDir = Path.Combine(_installRoot, ReleasesFolderName);
            var downloadDir = Path.Combine(releasesDir, DownloadPrefix + Guid.NewGuid().ToString("N")[..8]);
            var partialDir = Path.Combine(releasesDir, $"v{canonical}{PartialSuffix}");
            var finalDir = Path.Combine(releasesDir, $"v{canonical}");

            try
            {
                Directory.CreateDirectory(downloadDir);
                var archivePath = Path.Combine(downloadDir, Path.GetFileName(platformAsset.Asset.Name));

                progress?.Report(new UpdateProgress(UpdateStep.Download, $"Version v{canonical} wird heruntergeladen …", 0));
                var actualSha = await DownloadAndHashAsync(platformAsset.Asset, archivePath, progress, cancellationToken).ConfigureAwait(false);

                progress?.Report(new UpdateProgress(UpdateStep.Verify, "SHA-256-Prüfsumme wird überprüft …"));
                if (!string.Equals(actualSha, platformAsset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ReleaseStoreException("Die SHA-256-Prüfsumme des heruntergeladenen Archivs stimmt nicht mit dem Manifest überein. Der Vorgang wurde abgebrochen.");
                }

                if (Directory.Exists(partialDir))
                {
                    Directory.Delete(partialDir, recursive: true);
                }

                progress?.Report(new UpdateProgress(UpdateStep.Extract, $"Version v{canonical} wird sicher entpackt …"));
                ArchiveExtractor.Extract(archivePath, partialDir, ArchiveExtractor.DefaultMaxBytes, cancellationToken);

                var manifestPath = Path.Combine(partialDir, ManifestFileName);
                if (!File.Exists(manifestPath) && release.Manifest is not null)
                {
                    var manifestJson = JsonSerializer.Serialize(release.Manifest, ManifestJsonOptions);
                    await File.WriteAllTextAsync(manifestPath, manifestJson, cancellationToken).ConfigureAwait(false);
                }

                Directory.Move(partialDir, finalDir);
                return GetInstalledReleases().First(r => SemanticVersion.SameVersion(r.Version, canonical));
            }
            catch
            {
                TryDeleteDirectory(partialDir);
                throw;
            }
            finally
            {
                TryDeleteDirectory(downloadDir);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void SwitchCurrent(string version)
    {
        _gate.Wait();
        try
        {
            var capability = GetCapability();
            if (!capability.IsAvailable || _installRoot is null)
            {
                throw new ReleaseStoreException(capability.Reason ?? "Der Link „current“ kann in dieser Installation nicht umgelegt werden.");
            }

            var canonical = NormalizeVersion(version);
            var targetFolderName = $"v{canonical}";
            var targetFull = Path.Combine(_installRoot, ReleasesFolderName, targetFolderName);
            if (!Directory.Exists(targetFull))
            {
                throw new ReleaseStoreException($"Version v{canonical} ist unter releases/ nicht installiert.");
            }

            var currentPath = Path.Combine(_installRoot, CurrentLinkName);
            if (_isWindows())
            {
                SwitchCurrentWindows(currentPath, targetFull);
            }
            else
            {
                var relativeTarget = Path.Combine(ReleasesFolderName, targetFolderName);
                SwitchCurrentUnix(_installRoot, currentPath, relativeTarget);
            }
        }
        catch (ReleaseStoreException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ReleaseStoreException("Der Link „current“ konnte nicht auf die neue Version umgestellt werden.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ApplyRetention(int keep, IReadOnlyCollection<string> protectedVersions)
    {
        _gate.Wait();
        try
        {
            var keepCount = Math.Max(1, keep);
            var installed = GetInstalledReleases();
            var protectedSet = new HashSet<string>(protectedVersions.Select(NormalizeVersion), StringComparer.OrdinalIgnoreCase);

            var nonProtected = new List<InstalledRelease>();
            foreach (var item in installed)
            {
                if (item.IsProtected || protectedSet.Contains(item.Version))
                {
                    continue;
                }

                nonProtected.Add(item);
            }

            if (nonProtected.Count <= keepCount || _installRoot is null)
            {
                return [];
            }

            var deleted = new List<string>();
            var releasesDir = Path.Combine(_installRoot, ReleasesFolderName);
            foreach (var victim in nonProtected.Skip(keepCount))
            {
                var dir = Path.Combine(releasesDir, victim.DirectoryName);
                if (TryDeleteReleaseFolder(dir))
                {
                    deleted.Add(victim.Version);
                }
            }

            return deleted;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void DeleteRelease(string version, IReadOnlyCollection<string>? protectedVersions = null)
    {
        _gate.Wait();
        try
        {
            if (_installRoot is null)
            {
                throw new ReleaseStoreException("Kein natives releases/-Verzeichnis vorhanden.");
            }

            var canonical = NormalizeVersion(version);
            var entry = GetInstalledReleases().FirstOrDefault(r => SemanticVersion.SameVersion(r.Version, canonical))
                ?? throw new ReleaseStoreException($"Version v{canonical} ist nicht installiert.");

            var isExtraProtected = protectedVersions?.Any(v => SemanticVersion.SameVersion(v, canonical)) == true;
            if (entry.IsProtected || isExtraProtected)
            {
                throw new ReleaseStoreException($"Version v{canonical} ist aktiv oder geschützt und kann nicht gelöscht werden.");
            }

            var dir = Path.Combine(_installRoot, ReleasesFolderName, entry.DirectoryName);
            if (!TryDeleteReleaseFolder(dir))
            {
                throw new ReleaseStoreException($"Version v{canonical} konnte nicht gelöscht werden (möglicherweise noch in Verwendung).");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public int CleanupLeftovers()
    {
        if (_installRoot is null)
        {
            return 0;
        }

        var releasesDir = Path.Combine(_installRoot, ReleasesFolderName);
        if (!Directory.Exists(releasesDir))
        {
            return 0;
        }

        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(releasesDir))
        {
            var name = Path.GetFileName(dir);
            if (!IsTemporaryName(name))
            {
                continue;
            }

            if (TryDeleteDirectory(dir))
            {
                removed++;
            }
        }

        return removed;
    }

    private async Task<string> DownloadAndHashAsync(ReleaseAsset asset, string destinationPath, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ReleaseStoreException("Die Download-Adresse des Release-Archivs ist ungültig (nur HTTPS erlaubt).");
        }

        try
        {
            var client = _http.CreateClient(DownloadHttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ComicBaeqqer", _runningVersion.Length > 0 ? _runningVersion : "0.0.0"));

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ReleaseStoreException($"Der Download des Release-Archivs schlug fehl (HTTP {(int)response.StatusCode}).");
            }

            var totalBytes = response.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : (long?)null);
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, DownloadBufferSize, useAsync: true);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var buffer = new byte[DownloadBufferSize];
            var downloaded = 0L;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                downloaded += read;
                if (totalBytes is > 0)
                {
                    var fraction = Math.Clamp((double)downloaded / totalBytes.Value, 0, 1);
                    progress?.Report(new UpdateProgress(UpdateStep.Download, "Release-Archiv wird heruntergeladen …", fraction));
                }
            }

            return Convert.ToHexStringLower(hasher.GetCurrentHash());
        }
        catch (ReleaseStoreException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            throw new ReleaseStoreException("Das Release-Archiv konnte nicht heruntergeladen werden. Bitte Netzwerkverbindung prüfen.", ex);
        }
    }

    private static void SwitchCurrentUnix(string installRoot, string currentPath, string relativeTarget)
    {
        var nextPath = Path.Combine(installRoot, CurrentLinkName + ".next." + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            Directory.CreateSymbolicLink(nextPath, relativeTarget);
            if (RenameNative(nextPath, currentPath) != 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw new IOException($"Atomic rename of current symlink failed (errno {errno}).");
            }
        }
        catch
        {
            TryDeleteLink(nextPath);
            throw;
        }
    }

    private static void SwitchCurrentWindows(string currentPath, string targetFull)
    {
        var backupPath = currentPath + ".old." + Guid.NewGuid().ToString("N")[..6];
        Directory.Move(currentPath, backupPath);
        try
        {
            try
            {
                Directory.CreateSymbolicLink(currentPath, targetFull);
            }
            catch (UnauthorizedAccessException)
            {
                CreateWindowsJunction(currentPath, targetFull);
            }

            TryDeleteLink(backupPath);
        }
        catch
        {
            TryDeleteLink(currentPath);
            if (Directory.Exists(backupPath) && !Directory.Exists(currentPath))
            {
                Directory.Move(backupPath, currentPath);
            }

            throw;
        }
    }

    private static void CreateWindowsJunction(string linkPath, string targetPath)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        }) ?? throw new IOException("cmd.exe could not be started to create junction.");

        process.WaitForExit(10_000);
        if (process.ExitCode != 0)
        {
            throw new IOException($"mklink /J failed with exit code {process.ExitCode}.");
        }
    }

    [DllImport("libc", EntryPoint = "rename", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int RenameNative(string oldPath, string newPath);

    private static bool IsLink(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && !string.IsNullOrEmpty(info.LinkTarget);
        }
        catch
        {
            return false;
        }
    }

    private static bool CanWriteDirectory(string directory)
    {
        var probe = Path.Combine(directory, ".cb-write-probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static ReleaseManifest? TryReadManifest(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            return GitHubReleaseParser.ParseManifest(json);
        }
        catch
        {
            return null;
        }
    }

    private static long? DefaultFreeSpace(string path)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path)) ?? path);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsTemporaryName(string name) =>
        name.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(DeletingSuffix, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeVersion(string? version)
    {
        var text = (version ?? "").Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        return text;
    }

    private bool TryDeleteReleaseFolder(string dir)
    {
        var deleting = dir + DeletingSuffix + "." + Guid.NewGuid().ToString("N")[..6];
        try
        {
            Directory.Move(dir, deleting);
            Directory.Delete(deleting, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete old release folder");
            TryDeleteDirectory(deleting);
            return false;
        }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                return true;
            }
        }
        catch
        {
            // best effort
        }

        return false;
    }

    private static void TryDeleteLink(string path)
    {
        try
        {
            if (Directory.Exists(path) || File.Exists(path))
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch
        {
            // best effort
        }
    }
}
