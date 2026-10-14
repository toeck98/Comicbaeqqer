namespace ComicBaeqqer.Core.Configuration;

/// <summary>
/// Resolved absolute paths inside the application data directory (<see cref="ComicBaeqqerOptions.DataDirectory"/>).
/// Registered as singleton (the web host creates it at startup). FROZEN shared contract.
/// </summary>
public interface IAppPaths
{
    /// <summary>Absolute data directory (created at startup).</summary>
    string DataDirectory { get; }

    /// <summary><c>&lt;data&gt;/settings.json</c> – user settings (KI-REQ-13), owned by the settings store.</summary>
    string SettingsFile { get; }

    /// <summary><c>&lt;data&gt;/publishers.json</c> – optional admin publisher/imprint overrides (spec 02 §2.3).</summary>
    string PublishersOverrideFile { get; }

    /// <summary>
    /// <c>&lt;data&gt;/comicbaeqqer.db</c> – application database: metadata index (plan 02), projects (plan 03), volume
    /// assignments (plan 05), bulk edit presets (plan 04). NOT cleared by "Cache leeren".
    /// </summary>
    string AppDatabase { get; }

    /// <summary><c>&lt;data&gt;/cache.db</c> – SQLite online metadata cache incl. image index and quick-tag bad ids (spec 05 §5, KI-REQ-05).</summary>
    string CacheDatabase { get; }

    /// <summary><c>&lt;data&gt;/cache/images</c> – downloaded cover image files (spec 05 §8.4).</summary>
    string ImageCacheDirectory { get; }

    /// <summary><c>&lt;data&gt;/cache/thumbs</c> – generated thumbnails (plan 02, LRU bounded).</summary>
    string ThumbnailDirectory { get; }

    /// <summary>7-Zip extract cache: <c>Tools:SevenZip:ExtractCacheDirectory</c> or <c>&lt;data&gt;/cache/extract</c> (plan 01).</summary>
    string ExtractCacheDirectory { get; }

    /// <summary><c>&lt;data&gt;/undo</c> – bulk edit undo journal, one sub folder per job (plan 04).</summary>
    string UndoDirectory { get; }

    /// <summary><c>&lt;data&gt;/logs</c> – Serilog rolling log files.</summary>
    string LogDirectory { get; }
}

/// <summary>Default implementation of <see cref="IAppPaths"/> (complete, no stubs).</summary>
public sealed class AppPaths : IAppPaths
{
    /// <summary>Creates the paths from an (absolute or content-root relative) data directory.</summary>
    /// <param name="dataDirectory">Configured data directory.</param>
    /// <param name="contentRootPath">Content root used to resolve relative paths.</param>
    /// <param name="extractCacheDirectory">Configured 7-Zip extract cache directory ("" = default below the data directory).</param>
    public AppPaths(string dataDirectory, string contentRootPath, string? extractCacheDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(contentRootPath);
        var dir = string.IsNullOrWhiteSpace(dataDirectory) ? "data" : dataDirectory.Trim();
        DataDirectory = Path.GetFullPath(Path.IsPathRooted(dir) ? dir : Path.Combine(contentRootPath, dir));
        ExtractCacheDirectory = string.IsNullOrWhiteSpace(extractCacheDirectory)
            ? Path.Combine(DataDirectory, "cache", "extract")
            : Path.GetFullPath(Path.IsPathRooted(extractCacheDirectory) ? extractCacheDirectory : Path.Combine(contentRootPath, extractCacheDirectory));
    }

    /// <inheritdoc />
    public string DataDirectory { get; }

    /// <inheritdoc />
    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    /// <inheritdoc />
    public string PublishersOverrideFile => Path.Combine(DataDirectory, "publishers.json");

    /// <inheritdoc />
    public string AppDatabase => Path.Combine(DataDirectory, "comicbaeqqer.db");

    /// <inheritdoc />
    public string CacheDatabase => Path.Combine(DataDirectory, "cache.db");

    /// <inheritdoc />
    public string ImageCacheDirectory => Path.Combine(DataDirectory, "cache", "images");

    /// <inheritdoc />
    public string ThumbnailDirectory => Path.Combine(DataDirectory, "cache", "thumbs");

    /// <inheritdoc />
    public string ExtractCacheDirectory { get; }

    /// <inheritdoc />
    public string UndoDirectory => Path.Combine(DataDirectory, "undo");

    /// <inheritdoc />
    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Creates all directories (idempotent).</summary>
    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ImageCacheDirectory);
        Directory.CreateDirectory(ThumbnailDirectory);
        Directory.CreateDirectory(ExtractCacheDirectory);
        Directory.CreateDirectory(UndoDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
