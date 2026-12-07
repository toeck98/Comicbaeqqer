using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;

namespace ComicBaeqqer.Core.Configuration;

/// <summary>
/// Admin configuration bound from the <c>ComicBaeqqer</c> section of <c>appsettings.json</c>
/// (see docs/ARCHITECTURE.md "Configuration", level 1). Not editable from the UI.
/// User-editable settings live in <c>ComicBaeqqer.Tagging.Settings.AppSettings</c> instead.
/// </summary>
/// <remarks>FROZEN shared contract (owned by nobody).</remarks>
public sealed class ComicBaeqqerOptions
{
    /// <summary>Configuration section name: <c>"ComicBaeqqer"</c>.</summary>
    public const string SectionName = "ComicBaeqqer";

    /// <summary>File system roots and access rules (KI-REQ-07).</summary>
    public FileAccessOptions FileAccess { get; set; } = new();

    /// <summary>External tools (7-Zip console, docs/plans/01-7zip-integration.md).</summary>
    public ToolsOptions Tools { get; set; } = new();

    /// <summary>
    /// Directory for <c>settings.json</c>, <c>comicbaeqqer.db</c> (metadata index + projects), <c>cache.db</c>, caches,
    /// undo journal and the log files.
    /// Relative paths are resolved against the content root of the web app. Default <c>"data"</c>.
    /// This directory should NOT be inside one of the file access roots.
    /// </summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Authentication settings.</summary>
    public SecurityOptions Security { get; set; } = new();
}

/// <summary><c>ComicBaeqqer:Tools</c>.</summary>
public sealed class ToolsOptions
{
    /// <summary><c>ComicBaeqqer:Tools:SevenZip</c>.</summary>
    public SevenZipOptions SevenZip { get; set; } = new();
}

/// <summary>Security part of the admin configuration.</summary>
public sealed class SecurityOptions
{
    /// <summary>
    /// <c>"None"</c> (default, no authentication) or <c>"Windows"</c> (Negotiate/Kerberos/NTLM via
    /// Microsoft.AspNetCore.Authentication.Negotiate; every request must be authenticated). Compared case-insensitively.
    /// </summary>
    public string Authentication { get; set; } = AuthenticationModes.None;

    /// <summary>
    /// User names or Windows groups allowed to trigger server-level actions (in-app updates, rollbacks, manual backups) when
    /// <see cref="Authentication"/> is <c>"Windows"</c>. Empty list = nobody is administrator when Windows authentication is active.
    /// Ignored when <see cref="Authentication"/> is <c>"None"</c>.
    /// </summary>
    public List<string> Administrators { get; set; } = [];
}

/// <summary>Allowed values of <see cref="SecurityOptions.Authentication"/>.</summary>
public static class AuthenticationModes
{
    /// <summary>No authentication.</summary>
    public const string None = "None";

    /// <summary>Windows authentication (Negotiate).</summary>
    public const string Windows = "Windows";
}
