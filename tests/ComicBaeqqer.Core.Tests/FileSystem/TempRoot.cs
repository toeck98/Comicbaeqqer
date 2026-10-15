using System.Diagnostics;
using ComicBaeqqer.Core.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Tests.FileSystem;

/// <summary>Temp directory with a "Lib" root (and optionally more roots) plus helpers; deleted on dispose.</summary>
internal sealed class TempRoot : IDisposable
{
    public TempRoot(bool followSymlinks = false, bool readOnly = false)
    {
        // Resolve the temp path once so symlinked temp folders (macOS /var) do not confuse containment checks.
        Base = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cbq-fs-" + Guid.NewGuid().ToString("N")));
        Root = Path.Combine(Base, "lib");
        Outside = Path.Combine(Base, "outside");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Outside);
        Options = new FileAccessOptions
        {
            FollowSymlinksOutsideRoots = followSymlinks,
            Roots = [new FileRootOptions { Name = "Lib", Path = Root, ReadOnly = readOnly }],
        };
        Policy = new FileAccessPolicy(Microsoft.Extensions.Options.Options.Create(Options), NullLogger<FileAccessPolicy>.Instance);
    }

    public string Base { get; }

    public string Root { get; }

    public string Outside { get; }

    public FileAccessOptions Options { get; }

    public FileAccessPolicy Policy { get; }

    public string P(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public string Touch(string relative, string content = "x")
    {
        var path = P(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public FileAccessPolicy PolicyWith(Action<FileAccessOptions> configure)
    {
        var options = new FileAccessOptions();
        configure(options);
        return new FileAccessPolicy(Microsoft.Extensions.Options.Options.Create(options), NullLogger<FileAccessPolicy>.Instance);
    }

    /// <summary>Creates a directory link (junction on Windows, symlink elsewhere); false if the platform/permissions refuse.</summary>
    public static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                })!;
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit();
                return Directory.Exists(link);
            }

            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Creates a file symlink; false if not permitted (Windows without developer mode).</summary>
    public static bool TryCreateFileLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Base, "*", SearchOption.AllDirectories))
            {
                // Junctions/symlinks must be removed as links, never recursed into.
                if (new DirectoryInfo(dir).LinkTarget is not null)
                {
                    Directory.Delete(dir);
                }
            }

            Directory.Delete(Base, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
