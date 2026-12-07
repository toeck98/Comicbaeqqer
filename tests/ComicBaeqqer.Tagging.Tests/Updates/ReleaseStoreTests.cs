using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace ComicBaeqqer.Tagging.Tests.Updates;

public sealed class ReleaseStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cb-relstore-" + Guid.NewGuid().ToString("N")[..8]);

    public ReleaseStoreTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // best effort
        }
    }

    [Fact]
    public void CapabilityIsUnavailableForDockerAndDevelopment()
    {
        var docker = CreateStore(_root, HostingKind.Docker, "0.1.0");
        var dev = CreateStore(_root, HostingKind.Development, "0.1.0");

        Assert.False(docker.GetCapability().IsAvailable);
        Assert.Contains("Docker", docker.GetCapability().Reason!, StringComparison.OrdinalIgnoreCase);
        Assert.False(dev.GetCapability().IsAvailable);
    }

    [Fact]
    public void CapabilityDetectsNativeLayoutWithSymlink()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Symlink creation in temp requires Developer Mode or elevation on Windows
        }

        SetupNativeLayout("0.1.0");
        var store = CreateStore(_root, HostingKind.Native, "0.1.0");

        var cap = store.GetCapability();
        Assert.True(cap.IsAvailable, cap.Reason);
        Assert.Equal("0.1.0", store.GetCurrentVersion());
        Assert.Single(store.GetInstalledReleases());
    }

    [Fact]
    public void ResolveInstallRootRecognizesCurrentAndReleaseSubfolder()
    {
        SetupNativeLayout("0.1.0");
        var currentDir = Path.Combine(_root, "current");
        var releaseDir = Path.Combine(_root, "releases", "v0.1.0");

        Assert.Equal(Path.GetFullPath(_root), FileSystemReleaseStore.ResolveInstallRoot(currentDir));
        Assert.Equal(Path.GetFullPath(_root), FileSystemReleaseStore.ResolveInstallRoot(releaseDir));
        Assert.Null(FileSystemReleaseStore.ResolveInstallRoot(_root));
    }

    [Fact]
    public async Task InstallVerifiesSha256ExtractsAtomicallyAndSwitchesCurrent()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        SetupNativeLayout("0.1.0");
        var archiveBytes = CreateTarGz(("ComicBaeqqer.Web.dll", "binary"), ("sub/readme.txt", "hello"));
        var sha = Convert.ToHexStringLower(SHA256.HashData(archiveBytes));

        var release = MakeRelease("0.2.0", "ComicBaeqqer-v0.2.0-linux-x64.tar.gz", archiveBytes.Length, sha);
        var store = CreateStore(_root, HostingKind.Native, "0.1.0", archiveBytes);

        var installed = await store.InstallAsync(release, null, CancellationToken.None);

        Assert.Equal("0.2.0", installed.Version);
        Assert.True(File.Exists(Path.Combine(_root, "releases", "v0.2.0", "ComicBaeqqer.Web.dll")));
        Assert.True(File.Exists(Path.Combine(_root, "releases", "v0.2.0", "release-manifest.json")));

        store.SwitchCurrent("0.2.0");
        Assert.Equal("0.2.0", store.GetCurrentVersion());
    }

    [Fact]
    public async Task InstallRejectsSha256MismatchAndLeavesNothingBehind()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        SetupNativeLayout("0.1.0");
        var archiveBytes = CreateTarGz(("app.txt", "ok"));
        var release = MakeRelease("0.2.0", "ComicBaeqqer-v0.2.0-linux-x64.tar.gz", archiveBytes.Length, new string('0', 64));
        var store = CreateStore(_root, HostingKind.Native, "0.1.0", archiveBytes);

        var ex = await Assert.ThrowsAsync<ReleaseStoreException>(() => store.InstallAsync(release, null, CancellationToken.None));
        Assert.Contains("SHA-256", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(_root, "releases", "v0.2.0")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "releases"), "*.partial"));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "releases"), ".download-*"));
    }

    [Fact]
    public async Task InstallRejectsZipSlipArchive()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        SetupNativeLayout("0.1.0");
        var evilZip = CreateZip(("../escape.txt", "pwned"));
        var sha = Convert.ToHexStringLower(SHA256.HashData(evilZip));
        var release = MakeRelease("0.2.0", "ComicBaeqqer-v0.2.0-win-x64.zip", evilZip.Length, sha);
        var store = CreateStore(_root, HostingKind.Native, "0.1.0", evilZip, isWindows: true);

        await Assert.ThrowsAsync<ReleaseStoreException>(() => store.InstallAsync(release, null, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_root, "releases", "escape.txt")));
        Assert.False(Directory.Exists(Path.Combine(_root, "releases", "v0.2.0")));
    }

    [Fact]
    public void RetentionAndDeleteProtectActiveAndRunningVersions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        SetupNativeLayout("0.4.0");
        Directory.CreateDirectory(Path.Combine(_root, "releases", "v0.1.0"));
        Directory.CreateDirectory(Path.Combine(_root, "releases", "v0.2.0"));
        Directory.CreateDirectory(Path.Combine(_root, "releases", "v0.3.0"));
        var store = CreateStore(_root, HostingKind.Native, "0.4.0");

        var deleted = store.ApplyRetention(keep: 1, protectedVersions: ["0.2.0"]);
        Assert.Equal(["0.1.0"], deleted);
        Assert.False(Directory.Exists(Path.Combine(_root, "releases", "v0.1.0")));
        Assert.True(Directory.Exists(Path.Combine(_root, "releases", "v0.2.0")));
        Assert.True(Directory.Exists(Path.Combine(_root, "releases", "v0.3.0")));
        Assert.True(Directory.Exists(Path.Combine(_root, "releases", "v0.4.0")));

        Assert.Throws<ReleaseStoreException>(() => store.DeleteRelease("0.4.0"));
        store.DeleteRelease("0.3.0");
        Assert.False(Directory.Exists(Path.Combine(_root, "releases", "v0.3.0")));
    }

    [Fact]
    public void CleanupLeftoversRemovesPartialAndDownloadFoldersOnly()
    {
        var releasesDir = Path.Combine(_root, "releases");
        Directory.CreateDirectory(Path.Combine(releasesDir, "v0.1.0"));
        Directory.CreateDirectory(Path.Combine(releasesDir, "v0.2.0.partial"));
        Directory.CreateDirectory(Path.Combine(releasesDir, ".download-abcd1234"));
        var store = CreateStore(_root, HostingKind.Native, "0.1.0");

        var removed = store.CleanupLeftovers();

        Assert.Equal(2, removed);
        Assert.True(Directory.Exists(Path.Combine(releasesDir, "v0.1.0")));
    }

    [Fact]
    public void UpdateStateStoreRecordsAndConfirmsSwitch()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        var file = Path.Combine(_root, "update-state.json");
        var store = new UpdateStateStore(file, time, NullLogger<UpdateStateStore>.Instance);

        var recorded = store.RecordSwitch("0.1.0", "0.2.0");
        Assert.False(recorded.Confirmed);
        Assert.Equal("0.2.0", store.Read()?.TargetVersion);

        time.Advance(TimeSpan.FromSeconds(15));
        var wrongVersion = new InstalledVersionInfo("0.1.0", null, 1, 1, HostingKind.Native);
        Assert.False(store.ConfirmCurrent(wrongVersion));

        var rightVersion = new InstalledVersionInfo("0.2.0", null, 2, 3, HostingKind.Native);
        Assert.True(store.ConfirmCurrent(rightVersion));

        var confirmed = store.Read();
        Assert.NotNull(confirmed);
        Assert.True(confirmed!.Confirmed);
        Assert.Equal(2, confirmed.SettingsSchemaVersion);
        Assert.Equal(3, confirmed.DbSchemaVersion);
    }

    private void SetupNativeLayout(string activeVersion)
    {
        var releases = Path.Combine(_root, "releases");
        var activeDir = Path.Combine(releases, "v" + activeVersion);
        Directory.CreateDirectory(activeDir);
        var current = Path.Combine(_root, "current");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(current, Path.Combine("releases", "v" + activeVersion));
        }
    }

    private static FileSystemReleaseStore CreateStore(string root, HostingKind hosting, string runningVersion, byte[]? downloadPayload = null, bool? isWindows = null)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        var handler = new FakeDownloadHandler(downloadPayload ?? []);
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler));
        return new FileSystemReleaseStore(
            root,
            hosting,
            runningVersion,
            factory,
            NullLogger<FileSystemReleaseStore>.Instance,
            freeSpaceProvider: _ => 10L * 1024 * 1024 * 1024,
            isWindows: () => isWindows ?? OperatingSystem.IsWindows());
    }

    private static ReleaseInfo MakeRelease(string version, string assetName, long size, string sha256)
    {
        var asset = new ReleaseAsset(assetName, size, $"https://example.invalid/releases/{assetName}");
        var manifest = new ReleaseManifest(version, DateTimeOffset.UtcNow, 1, 1, 1, 1, [new ManifestAsset(assetName, sha256)]);
        return new ReleaseInfo(version, "v" + version, "v" + version, DateTimeOffset.UtcNow, false, "## Notes", "https://github.com/toeck98/Comicbaeqqer/releases", [asset], manifest);
    }

    private static byte[] CreateTarGz(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var data = Encoding.UTF8.GetBytes(content);
                var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(data),
                };
                tar.WriteEntry(entry);
            }
        }

        return ms.ToArray();
    }

    private static byte[] CreateZip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private sealed class FakeDownloadHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        }
    }
}
