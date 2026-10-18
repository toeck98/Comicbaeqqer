using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Tagging.Library;

/// <summary>
/// Matching of proposed folder names against existing folders, shared by the library filing (plan 11 11.3) and the sorting into
/// folders (plan 14): a folder whose name is the same after normalisation (<see cref="UnicodeText.NormFold"/>, case ignored, e.g.
/// <c>Batman (2016)</c> and <c>batman (2016)</c>) is reused; a merely similar folder (<see cref="SimilarKey"/>: no year, no article,
/// no special characters) is only offered as a suggestion. Caches the folder listings of one preview.
/// </summary>
internal sealed class FolderNameMatcher
{
    private static readonly string[] Articles = ["the", "a", "an", "der", "die", "das", "ein", "eine", "le", "la", "les", "el", "los", "las", "il", "lo", "l"];
    private static readonly Regex YearGroup = new(@"[\(\[\{]\s*(?:19|20)\d{2}(?:\s*[-–]\s*(?:(?:19|20)\d{2})?)?\s*[\)\]\}]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BareYear = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, string[]> _directories = new(FilingSupport.PathComparer);

    /// <summary>Names of the folders directly inside <paramref name="folder"/> (sorted, cached; empty if missing or unreadable).</summary>
    public string[] DirectoriesIn(string folder)
    {
        if (_directories.TryGetValue(folder, out var cached))
        {
            return cached;
        }

        string[] names;
        try
        {
            names = Directory.Exists(folder) ? [.. Directory.EnumerateDirectories(folder).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            names = [];
        }

        _directories[folder] = names;
        return names;
    }

    /// <summary>
    /// The existing folder in <paramref name="parent"/> that is the same as <paramref name="name"/>: exact spelling first, then ignoring
    /// case, then equal after <see cref="UnicodeText.NormFold"/> (composed/decomposed letters). Null if there is none.
    /// </summary>
    public string? FindExisting(string parent, string name)
    {
        var names = DirectoriesIn(parent);
        return names.FirstOrDefault(n => string.Equals(n, name, StringComparison.Ordinal))
            ?? names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => SameName(n, name));
    }

    /// <summary>Existing folders in <paramref name="parent"/> that are similar to <paramref name="name"/> but not the same (suggestions only).</summary>
    public List<string> FindSimilar(string parent, string name)
    {
        var key = SimilarKey(name);
        if (key.Length == 0)
        {
            return [];
        }

        return [.. DirectoriesIn(parent).Where(n => !SameName(n, name) && SimilarKey(n) == key)];
    }

    /// <summary>True if two folder names are the same after normalisation (trimmed, <see cref="UnicodeText.NormFold"/>, which ignores case).</summary>
    public static bool SameName(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || UnicodeText.NormFold((a ?? "").Trim()) == UnicodeText.NormFold((b ?? "").Trim());

    /// <summary>
    /// Comparison key of folder names for the similar-folder suggestion: year groups and bare years removed, special characters and case
    /// ignored (<see cref="UnicodeText.NormalizeForSearch"/>), articles removed ("The Walking Dead (2010)" ~ "Walking Dead").
    /// </summary>
    public static string SimilarKey(string name)
    {
        var text = YearGroup.Replace(name ?? "", " ");
        text = BareYear.Replace(text, " ");
        var words = UnicodeText.NormalizeForSearch(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Articles.Contains(w, StringComparer.Ordinal));
        return string.Join(' ', words);
    }
}
