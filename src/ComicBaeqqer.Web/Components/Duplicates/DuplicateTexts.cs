using System.Globalization;
using ComicBaeqqer.Tagging.Duplicates;

namespace ComicBaeqqer.Web.Components.Duplicates;

/// <summary>German display texts of the duplicate finder page (plan 07 section 7.11); numbers are culture invariant.</summary>
public static class DuplicateTexts
{
    public static string Levels(DuplicateLevel levels)
    {
        var parts = new List<string>();
        if (levels.HasFlag(DuplicateLevel.IdenticalFile))
        {
            parts.Add("identische Datei");
        }

        if (levels.HasFlag(DuplicateLevel.SamePages))
        {
            parts.Add("gleiche Seiten");
        }

        if (levels.HasFlag(DuplicateLevel.SameIssue))
        {
            parts.Add("gleiches Heft");
        }

        if (levels.HasFlag(DuplicateLevel.SameCover))
        {
            parts.Add("gleiches Cover");
        }

        return string.Join(", ", parts);
    }

    public static string Reason(DuplicateReason reason) => reason switch
    {
        DuplicateReason.MorePages => "mehr Seiten",
        DuplicateReason.HigherResolution => "höhere Auflösung",
        DuplicateReason.BetterTags => "vollständigere Tags",
        DuplicateReason.WritableFormat => "beschreibbares Format",
        DuplicateReason.LargerFile => "größerer Umfang",
        DuplicateReason.HasIssueId => "Comic-Vine-ID vorhanden",
        DuplicateReason.Newer => "neuere Datei",
        _ => reason.ToString(),
    };

    /// <summary>Short justification of the recommendation, empty when nothing is strictly better.</summary>
    public static string Reasons(IReadOnlyList<DuplicateReason> reasons) =>
        reasons.Count == 0 ? "gleichwertig, nach Dateigröße und Datum gewählt" : string.Join(", ", reasons.Select(Reason));

    public static string Field(DuplicateField field) => field switch
    {
        DuplicateField.Folder => "Ordner",
        DuplicateField.Name => "Dateiname",
        DuplicateField.Format => "Format",
        DuplicateField.Size => "Größe",
        DuplicateField.Pages => "Seiten",
        DuplicateField.Resolution => "Auflösung",
        DuplicateField.TagQuality => "Tag-Qualität",
        DuplicateField.Modified => "Geändert",
        DuplicateField.ReadOnly => "Schreibschutz",
        _ => field.ToString(),
    };

    public static string Phase(string phase) => phase switch
    {
        "Collecting" => "Dateien werden gesammelt …",
        "Indexing" => "Dateien werden indiziert …",
        "IdenticalFile" => "Identische Dateien (Hash) …",
        "SameIssue" => "Gleiche Hefte (ID, Serie/Nummer/Jahr) …",
        "SamePages" => "Gleiche Seiten (Fingerabdrücke) …",
        "SameCover" => "Gleiche Cover (Hash-Abstand) …",
        "Describing" => "Details werden gelesen …",
        "Removing" => "Dateien werden in den Papierkorb verschoben …",
        "Done" => "Fertig",
        "Cancelled" => "Abgebrochen",
        "Failed" => "Fehlgeschlagen",
        _ => phase,
    };

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? bytes.ToString(CultureInfo.InvariantCulture) + " B" : value.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public static string Resolution(DuplicateMember member) => member.Width is { } w && member.Height is { } h ? $"{w} × {h}" : "unbekannt";

    public static string Percent(double fraction) => Math.Round(fraction * 100).ToString("0", CultureInfo.InvariantCulture) + " %";

    public static string Date(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string Location(ComicBaeqqer.Core.FileSystem.FileLocation location) => location.RootName + ": " + location.RelativePath;
}
