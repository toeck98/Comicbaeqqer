using System.Diagnostics;
using System.Text;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Tests.Archives;

/// <summary>Locates the real 7-Zip console tool for the integration tests (plan 01 "Ablageort für die Entwicklung").</summary>
internal static class SevenZipTool
{
    private static readonly Lazy<string?> Located = new(Locate);

    /// <summary>Path of the tool or null.</summary>
    public static string? Path => Located.Value;

    /// <summary>Skips the current test when no 7-Zip is available.</summary>
    public static string Require()
    {
        Assert.SkipWhen(Path is null, "7-Zip not found (set COMICBAEQQER_TEST_7Z or place 7z.exe + 7z.dll in tools/7zip)");
        return Path!;
    }

    public static string SampleRar => TestData.PathOf("fake_cbr.cbr");

    private static string? Locate()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("COMICBAEQQER_TEST_7Z");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "7z.exe" } : new[] { "7zz", "7z" };
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            foreach (var name in names)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, "tools", "7zip", name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        string[] common = OperatingSystem.IsWindows()
            ? [@"C:\Program Files\7-Zip\7z.exe", @"C:\Program Files (x86)\7-Zip\7z.exe"]
            : ["/usr/bin/7zz", "/usr/local/bin/7zz", "/usr/bin/7z"];
        return common.FirstOrDefault(File.Exists);
    }
}

/// <summary>Real runner + cache wired against temp directories.</summary>
internal sealed class SevenZipHarness : IDisposable
{
    public SevenZipHarness(string? toolPath = null, Action<SevenZipOptions>? configure = null)
    {
        Temp = new TempDir();
        Options = new SevenZipOptions
        {
            Path = toolPath ?? SevenZipTool.Require(),
            TimeoutSeconds = 60,
            MaxParallelProcesses = 4,
            ExtractCacheMaxMB = 2048,
        };
        configure?.Invoke(Options);
        Runner = new SevenZipRunner(Microsoft.Extensions.Options.Options.Create(Options), NullLogger<SevenZipRunner>.Instance);
        Events = new FileEventBus();
        Paths = new AppPaths(Temp.P("data"), Temp.P("content"), Temp.P("extract"));
        Cache = new ExtractCache(Runner, Paths, Microsoft.Extensions.Options.Options.Create(Options), Events);
    }

    public TempDir Temp { get; }

    public SevenZipOptions Options { get; }

    public SevenZipRunner Runner { get; }

    public FileEventBus Events { get; }

    public AppPaths Paths { get; }

    public ExtractCache Cache { get; }

    public string P(string name) => Temp.P(name);

    public SevenZipArchiver Open(string path, ArchiveFormat format) => new(path, format, Runner, Cache);

    /// <summary>Builds an archive with the real tool from in-memory entries (nested names allowed).</summary>
    public string Build(string archiveName, string type, IEnumerable<(string Name, byte[] Data)> entries, string? password = null, bool encryptHeaders = false)
    {
        var source = P("src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        foreach (var (name, data) in entries)
        {
            var file = System.IO.Path.Combine(source, name.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
        }

        var archive = P(archiveName);
        var start = new ProcessStartInfo(Options.Path) { WorkingDirectory = source, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "a", "-t" + type, "-bd", "-y", archive, "*" })
        {
            start.ArgumentList.Add(argument);
        }

        if (password is not null)
        {
            start.ArgumentList.Add("-p" + password);
            if (encryptHeaders)
            {
                start.ArgumentList.Add("-mhe=on");
            }
        }

        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode is 0 or 1, $"building {archiveName} failed: {error}");
        return archive;
    }

    public void Dispose()
    {
        Cache.Dispose();
        Temp.Dispose();
    }
}

/// <summary>A scripted stand-in for 7z (cmd on Windows, sh elsewhere): answers "i" like 7-Zip, runs a body for everything else.</summary>
internal static class FakeSevenZip
{
    /// <summary>Creates the script; <paramref name="windowsBody"/> / <paramref name="unixBody"/> run for every command except "i".</summary>
    public static string Create(string directory, string windowsBody, string unixBody, string formatsBlock = " 0 C...F..........c.a.m+..  7z  7z  7 z")
    {
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows())
        {
            var path = System.IO.Path.Combine(directory, "fake7z.cmd");
            var text = new StringBuilder();
            text.AppendLine("@echo off");
            text.AppendLine("if \"%1\"==\"i\" goto info");
            text.AppendLine(windowsBody);
            text.AppendLine("exit /b 0");
            text.AppendLine(":info");
            text.AppendLine("echo 7-Zip 23.01 (x64) : Copyright (c) 1999-2023 Igor Pavlov : 2023-06-20");
            text.AppendLine("echo.");
            text.AppendLine("echo Formats:");
            text.AppendLine("echo" + formatsBlock);
            text.AppendLine("echo.");
            text.AppendLine("exit /b 0");
            File.WriteAllText(path, text.ToString());
            return path;
        }
        else
        {
            var path = System.IO.Path.Combine(directory, "fake7z.sh");
            var text = new StringBuilder();
            text.AppendLine("#!/bin/sh");
            text.AppendLine("if [ \"$1\" = \"i\" ]; then");
            text.AppendLine("echo '7-Zip (z) 23.01 (x64) : Copyright (c) 1999-2023 Igor Pavlov : 2023-06-20'");
            text.AppendLine("echo");
            text.AppendLine("echo 'Formats:'");
            text.AppendLine("echo '" + formatsBlock + "'");
            text.AppendLine("echo");
            text.AppendLine("exit 0");
            text.AppendLine("fi");
            text.AppendLine(unixBody);
            text.AppendLine("exit 0");
            File.WriteAllText(path, text.ToString().Replace("\r\n", "\n"));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
    }
}
