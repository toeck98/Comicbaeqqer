using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;

namespace ComicBaeqqer.Web.Configuration;

/// <summary>One configuration file that is (or would be) part of the layered configuration.</summary>
/// <param name="Path">Full path.</param>
/// <param name="Role">Short description, e.g. "Standardwerte", "Persönliche Einstellungen".</param>
/// <param name="Exists">Whether the file exists.</param>
/// <param name="Error">Set when the file exists but could not be read (invalid JSON): it is skipped, the program still starts.</param>
public sealed record ConfigFileInfo(string Path, string Role, bool Exists, string? Error = null);

/// <summary>What the application found at startup: shown in the log, on the settings page and in the "no shares" banner.</summary>
public sealed class ConfigurationReport
{
    /// <summary>Content root actually used (folder of the main appsettings.json).</summary>
    public string ContentRoot { get; init; } = "";

    /// <summary>Working directory at start.</summary>
    public string WorkingDirectory { get; init; } = "";

    /// <summary>true when the working directory had no configuration and the folder of the executable was used instead.</summary>
    public bool ContentRootFallback { get; init; }

    /// <summary>All files in load order (lowest priority first). Environment variables and command line stay above all of them.</summary>
    public IReadOnlyList<ConfigFileInfo> Files { get; init; } = [];

    /// <summary>Where a personal file should be created (next to the executable / content root).</summary>
    public string SuggestedLocalFile { get; init; } = "";

    /// <summary>Number of configured file shares (set after the options were bound).</summary>
    public int ShareCount { get; set; }
}

/// <summary>
/// Layered configuration for personal settings that must never end up in the repository (plan "Konfiguration").
/// Order, lowest to highest priority: appsettings.json, appsettings.{Environment}.json, <c>appsettings.Local.json</c> next to the
/// executable, <c>appsettings.Local.json</c> in the content root, the file named by the environment variable
/// <c>COMICBAEQQER_CONFIG</c>, then environment variables and the command line (unchanged ASP.NET Core defaults).
/// </summary>
public static class ConfigurationLayers
{
    /// <summary>Name of the personal, git-ignored settings file.</summary>
    public const string LocalFileName = "appsettings.Local.json";

    /// <summary>Environment variable with the full path of an additional configuration file outside project and build.</summary>
    public const string ConfigEnvironmentVariable = "COMICBAEQQER_CONFIG";

    /// <summary>
    /// Content root: the working directory when it contains a configuration file (<c>dotnet run</c> starts in the project folder,
    /// double click or a shell in the program folder starts there); otherwise the folder of the executable. Without this a program
    /// started from another folder (shortcut, service, terminal in the repository root) silently ran with an empty configuration.
    /// </summary>
    public static string ResolveContentRoot(string workingDirectory, string baseDirectory)
    {
        if (HasConfiguration(workingDirectory))
        {
            return workingDirectory;
        }

        var baseDir = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return HasConfiguration(baseDir) ? baseDir : workingDirectory;
    }

    private static bool HasConfiguration(string directory) =>
        !string.IsNullOrWhiteSpace(directory) &&
        (File.Exists(Path.Combine(directory, "appsettings.json")) || File.Exists(Path.Combine(directory, LocalFileName)));

    /// <summary>The personal files in load order (lowest priority first), without duplicates (same full path).</summary>
    public static IReadOnlyList<(string Path, string Role)> LocalCandidates(string contentRoot, string baseDirectory, string? environmentPath)
    {
        var list = new List<(string, string)>();
        void Add(string path, string role)
        {
            var full = Path.GetFullPath(path);
            if (!list.Any(x => string.Equals(x.Item1, full, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add((full, role));
            }
        }

        Add(Path.Combine(baseDirectory, LocalFileName), "Persönliche Einstellungen (neben dem Programm)");
        Add(Path.Combine(contentRoot, LocalFileName), "Persönliche Einstellungen (Arbeitsordner)");
        if (!string.IsNullOrWhiteSpace(environmentPath))
        {
            Add(environmentPath, $"Persönliche Einstellungen ({ConfigEnvironmentVariable})");
        }

        // Later entries win: when two paths are the same folder only the first role is kept, which is fine for the report.
        return list;
    }

    /// <summary>Adds the personal files above appsettings(.Environment).json and below environment variables / command line.</summary>
    public static ConfigurationReport Apply(
        ConfigurationManager configuration,
        string contentRoot,
        string workingDirectory,
        string baseDirectory,
        string? environmentPath,
        string environmentName)
    {
        var files = new List<ConfigFileInfo>
        {
            new(Path.GetFullPath(Path.Combine(contentRoot, "appsettings.json")), "Standardwerte", File.Exists(Path.Combine(contentRoot, "appsettings.json"))),
            new(Path.GetFullPath(Path.Combine(contentRoot, $"appsettings.{environmentName}.json")), $"Umgebung {environmentName}", File.Exists(Path.Combine(contentRoot, $"appsettings.{environmentName}.json"))),
        };

        var insertAt = LastJsonSourceIndex(configuration) + 1;
        foreach (var (path, role) in LocalCandidates(contentRoot, baseDirectory, environmentPath))
        {
            var exists = File.Exists(path);
            var directory = Path.GetDirectoryName(path);
            if (!exists || directory is null || !Directory.Exists(directory))
            {
                files.Add(new ConfigFileInfo(path, role, exists));
                continue;
            }

            var source = new JsonConfigurationSource
            {
                FileProvider = new PhysicalFileProvider(directory),
                Path = Path.GetFileName(path),
                Optional = true,
                ReloadOnChange = false,
            };
            source.ResolveFileProvider();
            try
            {
                configuration.Sources.Insert(insertAt, source);
                insertAt++;
                files.Add(new ConfigFileInfo(path, role, true));
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
            {
                // A broken personal file must not stop the program: skip it and say so (settings page, log).
                configuration.Sources.Remove(source);
                files.Add(new ConfigFileInfo(path, role, true, ex.InnerException?.Message ?? ex.Message));
            }
        }

        return new ConfigurationReport
        {
            ContentRoot = contentRoot,
            WorkingDirectory = workingDirectory,
            ContentRootFallback = !string.Equals(
                Path.GetFullPath(contentRoot).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(workingDirectory).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase),
            Files = files,
            SuggestedLocalFile = Path.GetFullPath(Path.Combine(baseDirectory, LocalFileName)),
        };
    }

    private static int LastJsonSourceIndex(ConfigurationManager configuration)
    {
        var index = -1;
        for (var i = 0; i < configuration.Sources.Count; i++)
        {
            if (configuration.Sources[i] is JsonConfigurationSource)
            {
                index = i;
            }
        }

        return index;
    }
}
