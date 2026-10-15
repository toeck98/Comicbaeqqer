using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.Renaming;

/// <summary>
/// File name sanitiser replacing <c>pathvalidate.sanitize_filename</c> (spec 07 §1.9): removes invalid characters per
/// platform, reserved device names get "_" (CON -> CON_), trailing spaces/periods stripped on Windows, "." / ".." kept
/// (but rejected later by ResolveTarget). Module core-templates-renamer.
/// </summary>
public static class FileNameSanitizer
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal)
    {
        "CON", "PRN", "AUX", "CLOCK$", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    private const string WindowsInvalid = "/\\:*?\"<>|";

    /// <summary>Sanitises one path component (without length truncation; the renamer applies the budget).</summary>
    public static string Sanitize(string component, RenamePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (component.Length == 0 || component is "." or "..")
        {
            return component;
        }

        var strict = IsStrict(platform);
        var sb = new StringBuilder(component.Length);
        foreach (var c in component)
        {
            if (c < 0x20 || c == '/' || (strict && WindowsInvalid.Contains(c, StringComparison.Ordinal)))
            {
                continue;
            }

            sb.Append(c);
        }

        var name = sb.ToString();
        if (strict)
        {
            name = FixWindowsName(name);
        }

        return name;
    }

    /// <summary>True for Windows and Universal (and Auto on a Windows server).</summary>
    public static bool IsStrict(RenamePlatform platform) =>
        platform is RenamePlatform.Windows or RenamePlatform.Universal || (platform == RenamePlatform.Auto && OperatingSystem.IsWindows());

    /// <summary>Reserved device name handling and trailing space/period stripping (Windows rules).</summary>
    internal static string FixWindowsName(string name)
    {
        if (name.Length == 0 || name is "." or "..")
        {
            return name;
        }

        var upper = name.ToUpperInvariant();
        var dot = upper.IndexOf('.');
        var baseName = dot < 0 ? upper : upper[..dot];
        if (ReservedNames.Contains(baseName))
        {
            name += "_";
        }

        if (name.EndsWith(' ') || name.EndsWith('.'))
        {
            name = name.TrimStart(' ').TrimEnd(' ', '.');
        }

        return name;
    }

    /// <summary>Number of text elements helper used by the renamer: removes trailing space/period (strict platforms only).</summary>
    internal static string TrimTrailingForStrict(string name, RenamePlatform platform) =>
        IsStrict(platform) ? name.TrimEnd(' ', '.') : name;

    internal static string FirstGraphemes(string text, Func<string, bool> fits)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        var sb = new StringBuilder();
        while (enumerator.MoveNext())
        {
            var element = (string)enumerator.Current;
            if (!fits(sb.ToString() + element))
            {
                break;
            }

            sb.Append(element);
        }

        return sb.ToString();
    }
}
