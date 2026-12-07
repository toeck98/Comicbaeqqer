using Microsoft.Extensions.Configuration.Json;

namespace ComicBaeqqer.Web.Configuration;

/// <summary>One configuration file that belongs to the configuration.</summary>
/// <param name="Path">Full path.</param>
/// <param name="Role">Short description, e.g. "Einstellungen", "Umgebung Production".</param>
/// <param name="Exists">Whether the file exists.</param>
public sealed record ConfigFileInfo(string Path, string Role, bool Exists);

/// <summary>What the application found at startup: shown in the log, on the settings page and in the "no shares" banner.</summary>
public sealed class ConfigurationReport
{
    /// <summary>Content root actually used (folder of the main appsettings.json).</summary>
    public string ContentRoot { get; init; } = "";

    /// <summary>Working directory at start.</summary>
    public string WorkingDirectory { get; init; } = "";

    /// <summary>true when the working directory had no configuration and the folder of the executable was used instead.</summary>
    public bool ContentRootFallback { get; init; }

    /// <summary>The configuration files (environment variables and the command line stay above all of them).</summary>
    public IReadOnlyList<ConfigFileInfo> Files { get; init; } = [];

    /// <summary>Where the personal appsettings.json is expected.</summary>
    public string SuggestedFile { get; init; } = "";

    /// <summary>Number of configured file shares (set after the options were bound).</summary>
    public int ShareCount { get; set; }
}

/// <summary>
/// Locates the configuration. <c>appsettings.json</c> is the user's own, git-ignored file; the repository only contains the template
/// <c>appsettings.example.json</c> (the build creates <c>appsettings.json</c> from it when it is missing). Order, lowest to highest
/// priority: appsettings.json, appsettings.{Environment}.json, environment variables, command line (ASP.NET Core defaults).
/// </summary>
public static class ConfigurationLayers
{
    /// <summary>Name of the user's settings file.</summary>
    public const string SettingsFileName = "appsettings.json";

    /// <summary>Name of the template that is committed to the repository.</summary>
    public const string ExampleFileName = "appsettings.example.json";

    /// <summary>
    /// Content root: the working directory when it contains <c>appsettings.json</c> (<c>dotnet run</c> starts in the project folder,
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
        !string.IsNullOrWhiteSpace(directory) && File.Exists(Path.Combine(directory, SettingsFileName));

    /// <summary>Name of the folder with the installed program versions of a server installation (<c>releases/v0.2.0</c>, plan 16 16.1).</summary>
    public const string ReleasesFolderName = "releases";

    /// <summary>
    /// The server configuration file of an installation in the layout of docs/HOSTING.md: when the program runs from <c>&lt;base&gt;/current</c> (any folder next to
    /// <c>&lt;base&gt;/releases</c>) or from <c>&lt;base&gt;/releases/vX.Y.Z</c> (what the working directory is after the operating system resolved the
    /// <c>current</c> link), the file <c>&lt;base&gt;/appsettings.{Environment}.json</c> belongs to the installation and survives every update, because it
    /// does not live inside a release folder. Null when the program does not run in that layout (development, plain published folder, Docker).
    /// </summary>
    public static string? ServerConfigFile(string contentRoot, string environmentName)
    {
        if (string.IsNullOrWhiteSpace(contentRoot))
        {
            return null;
        }

        var parent = Path.GetDirectoryName(Path.GetFullPath(contentRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent is null)
        {
            return null;
        }

        var installation = string.Equals(Path.GetFileName(parent), ReleasesFolderName, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent)
            : Directory.Exists(Path.Combine(parent, ReleasesFolderName)) ? parent : null;
        return installation is null ? null : Path.Combine(installation, $"appsettings.{environmentName}.json");
    }

    /// <summary>
    /// Adds <see cref="ServerConfigFile"/> (when there is one) to the configuration: above the files of the program folder, below environment variables and
    /// the command line, so that <c>ComicBaeqqer__...</c> variables still win. Returns the path that was added, otherwise null.
    /// </summary>
    public static string? AddServerConfigFile(IConfigurationBuilder configuration, string contentRoot, string environmentName)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (ServerConfigFile(contentRoot, environmentName) is not { } file)
        {
            return null;
        }

        var source = new JsonConfigurationSource { Path = file, Optional = true, ReloadOnChange = false };
        source.ResolveFileProvider();
        var sources = configuration.Sources;
        var lastJson = -1;
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is JsonConfigurationSource)
            {
                lastJson = i;
            }
        }

        sources.Insert(lastJson + 1, source);
        return file;
    }

    /// <summary>Describes the configuration files for the log and the user interface.</summary>
    public static ConfigurationReport Describe(string contentRoot, string workingDirectory, string environmentName)
    {
        var main = Path.GetFullPath(Path.Combine(contentRoot, SettingsFileName));
        var env = Path.GetFullPath(Path.Combine(contentRoot, $"appsettings.{environmentName}.json"));
        var server = ServerConfigFile(contentRoot, environmentName);
        return new ConfigurationReport
        {
            ContentRoot = contentRoot,
            WorkingDirectory = workingDirectory,
            ContentRootFallback = !string.Equals(
                Path.GetFullPath(contentRoot).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(workingDirectory).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase),
            Files =
            [
                new ConfigFileInfo(main, "Einstellungen", File.Exists(main)),
                new ConfigFileInfo(env, $"Umgebung {environmentName}", File.Exists(env)),
                .. server is null ? Array.Empty<ConfigFileInfo>() : new[] { new ConfigFileInfo(server, $"Server {environmentName}", File.Exists(server)) },
            ],
            SuggestedFile = server ?? main,
        };
    }
}
