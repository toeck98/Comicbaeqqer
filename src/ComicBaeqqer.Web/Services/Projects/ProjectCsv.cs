namespace ComicBaeqqer.Web.Services;

/// <summary>Helpers of the project CSV download.</summary>
public static class ProjectCsv
{
    /// <summary>Download file name: the project name with characters that are invalid in file names replaced, plus ".csv".</summary>
    public static string FileName(string? projectName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string([.. (projectName ?? "").Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim().TrimEnd('.');
        return (cleaned.Length == 0 ? "Projekt" : cleaned) + ".csv";
    }
}
