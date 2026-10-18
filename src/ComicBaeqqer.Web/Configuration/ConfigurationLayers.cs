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

    /// <summary>Describes the configuration files for the log and the user interface.</summary>
    public static ConfigurationReport Describe(string contentRoot, string workingDirectory, string environmentName)
    {
        var main = Path.GetFullPath(Path.Combine(contentRoot, SettingsFileName));
        var env = Path.GetFullPath(Path.Combine(contentRoot, $"appsettings.{environmentName}.json"));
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
            ],
            SuggestedFile = main,
        };
    }
}
