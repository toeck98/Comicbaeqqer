namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Helpers for messages that come from the core layer and name files by their absolute server path.</summary>
internal static class MessageText
{
    /// <summary>
    /// Replaces every absolute Windows, UNC or Unix path in <paramref name="message"/> by its last segment (texts of system
    /// exceptions name full server paths; ARCHITECTURE "never reveal absolute server paths").
    /// </summary>
    public static string? HideAbsolutePaths(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        return AbsolutePath.Replace(message, m =>
        {
            var trimmed = m.Value.TrimEnd('\\', '/');
            var cut = trimmed.LastIndexOfAny(['\\', '/']);
            return cut >= 0 && cut < trimmed.Length - 1 ? trimmed[(cut + 1)..] : m.Value;
        });
    }

    private static readonly System.Text.RegularExpressions.Regex AbsolutePath = new(
        @"(?<![\w.])(?:[A-Za-z]:[\\/]|\\\\|/)(?:[^\\/'""<>|*?\r\n]+[\\/])*[^\\/'""<>|*?\r\n]*",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Replaces the absolute <paramref name="fullPath"/> in <paramref name="message"/> by the plain file name, so UI texts never reveal
    /// the server's directory layout (see also <see cref="HideAbsolutePaths"/> for texts that may contain any absolute path).
    /// </summary>
    public static string? HidePath(string? message, string? fullPath)
    {
        if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(fullPath))
        {
            return message;
        }

        var name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return message.Replace(fullPath, name, StringComparison.OrdinalIgnoreCase);
    }
}
