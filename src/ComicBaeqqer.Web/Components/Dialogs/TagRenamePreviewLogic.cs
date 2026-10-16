using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>Request of the combined preview (tag changes + new file name) shown before saving with "Nach dem Speichern umbenennen".</summary>
/// <param name="Inputs">Files with the metadata that will be written.</param>
/// <param name="Context">Tagging context (settings, formats).</param>
/// <param name="Options">Rename options (switch, template).</param>
public sealed record TagRenamePreviewRequest(IReadOnlyList<TagRenameInput> Inputs, TaggingContext Context, TagRenameOptions Options);

/// <summary>German texts and display rules of the combined preview.</summary>
public static class TagRenamePreviewLogic
{
    /// <summary>German label of a metadata field name (falls back to the field name).</summary>
    public static string FieldLabel(string field) => field switch
    {
        "Series" => "Serie",
        "Issue" => "Ausgabe",
        "Title" => "Titel",
        "Publisher" => "Verlag",
        "Imprint" => "Imprint",
        "Volume" => "Band",
        "Year" => "Jahr",
        "Month" => "Monat",
        "Day" => "Tag",
        "Genre" => "Genre",
        "Summary" => "Zusammenfassung",
        "Notes" => "Notizen",
        "Language" => "Sprache",
        "Web" => "Web-Link",
        "IssueId" => "Ausgabe-ID",
        "SeriesId" => "Serien-ID",
        _ => field,
    };

    /// <summary>German text of a warning.</summary>
    public static string WarningText(TagRenameWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        return warning.Kind switch
        {
            TagRenameWarningKind.TooLong => "Der Dateiname bzw. Pfad ist zu lang.",
            TagRenameWarningKind.Collision => "Eine Datei mit diesem Namen existiert bereits oder ist doppelt vergeben; die Datei erhält eine Nummer.",
            TagRenameWarningKind.ReadOnly => "Die Datei oder der Zielordner ist schreibgeschützt (Nur-Lesen-Freigabe); nicht umbenennbar.",
            TagRenameWarningKind.Invalid => "Ungültige Vorlage oder ungültiger Name: " + warning.Message,
            _ => warning.Message,
        };
    }

    /// <summary>"alt → neu" of one change (empty values shown as "(leer)").</summary>
    public static string ChangeText(TagFieldChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return $"{FieldLabel(change.Field)}: {Shorten(change.Before)} → {Shorten(change.After)}";
    }

    /// <summary>Text for the new name column: "alt → neu" with the folder when the file moves.</summary>
    public static string NewNameText(TagRenamePreviewItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Rename is null)
        {
            return "";
        }

        if (!item.WillRename)
        {
            return item.Rename.Unchanged ? "(Name bleibt gleich)" : "(wird nicht umbenannt)";
        }

        var target = item.Rename.TargetPath!;
        return item.MovesFolder
            ? $"{System.IO.Path.GetFileName(target)}  →  {System.IO.Path.GetDirectoryName(target)}"
            : System.IO.Path.GetFileName(target);
    }

    /// <summary>True if the user may confirm: at least one file will be written and no template error blocks the save.</summary>
    public static bool CanConfirm(TagRenamePreview preview) =>
        preview.TemplateError is null && preview.Items.Count > 0;

    /// <summary>Summary line under the table.</summary>
    public static string Summary(TagRenamePreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var renames = preview.Items.Count(i => i.WillRename);
        var warned = preview.Items.Count(i => i.Warnings.Count > 0);
        var text = $"{preview.Items.Count} Datei(en), {renames} werden umbenannt";
        return warned > 0 ? text + $", {warned} mit Warnung." : text + ".";
    }

    private static string Shorten(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "(leer)";
        }

        var flat = value.ReplaceLineEndings(" ");
        return flat.Length > 60 ? flat[..57] + "..." : flat;
    }
}
