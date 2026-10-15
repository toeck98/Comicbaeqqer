namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Helpers for messages that come from the core layer and name files by their absolute server path.</summary>
internal static class MessageText
{
    /// <summary>
    /// Replaces the absolute <paramref name="fullPath"/> in <paramref name="message"/> by the plain file name, so UI texts never reveal
    /// the server's directory layout (ARCHITECTURE "never reveal absolute server paths").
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
