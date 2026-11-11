using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Folders;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>German texts of the folder operations (plan 15 15.6). Pure.</summary>
public static class FolderOperationText
{
    /// <summary>Title of the dialogs and messages of folder renaming.</summary>
    public const string RenameTitle = "Ordner umbenennen";

    /// <summary>Title of the dialogs and messages of folder moving.</summary>
    public const string MoveTitle = "Ordner verschieben";

    /// <summary>Title of the dialogs and messages of folder creation.</summary>
    public const string CreateTitle = "Neuer Ordner";

    /// <summary>Display name of a folder (share name for a root).</summary>
    public static string NameOf(FileLocation folder) => folder.RelativePath.Length == 0 ? folder.RootName : folder.Name;

    /// <summary>Why the operation did not run (the folder name is quoted where it helps).</summary>
    public static string Reason(FolderOperationResult result)
    {
        var name = NameOf(result.Folder);
        return result.Code switch
        {
            "root" => "Die Wurzel einer Freigabe kann nicht umbenannt oder verschoben werden.",
            "role-folder" => $"„{name}“ ist als Download- oder Zielordner der Bibliothek eingerichtet. Ändern Sie das zuerst in den Einstellungen (Ablage).",
            "contains-role-folder" => $"„{name}“ enthält einen Download- oder Zielordner der Bibliothek. Ändern Sie das zuerst in den Einstellungen (Ablage).",
            "read-only" => "Die Freigabe ist schreibgeschützt.",
            "denied" => "Der Zugriff auf den Ordner ist nicht erlaubt.",
            "invalid-name" => "Dieser Name ist als Ordnername nicht erlaubt.",
            "target-exists" => "Am Ziel gibt es schon einen Eintrag mit diesem Namen. Ordner werden nicht zusammengeführt; wählen Sie einen anderen Namen oder Zielordner.",
            "locked" => $"„{name}“ enthält Dateien, die gerade von einem Auftrag oder einem anderen Programm benutzt werden. Es wurde nichts verschoben.",
            "not-found" => $"„{name}“ gibt es nicht mehr.",
            "target-missing" => "Der Zielordner gibt es nicht mehr.",
            "target-inside-source" => "Ein Ordner kann nicht in sich selbst oder in einen seiner Unterordner verschoben werden.",
            "contains-links" => "Der Ordner enthält Verknüpfungen (Links) und kann deshalb nicht auf ein anderes Laufwerk verschoben werden.",
            "source-not-removed" => $"„{name}“ wurde vollständig kopiert, aber das Original ließ sich nicht ganz entfernen. Beide Ordner bleiben bestehen: {Editor.MessageText.HideAbsolutePaths(result.Message)}",
            "cancelled" => "Abgebrochen; es wurde nichts verändert.",
            "same" => "Es gibt nichts zu tun.",
            "already-reverted" => "Diese Änderung wurde schon rückgängig gemacht.",
            "not-undoable" => "Diese Änderung lässt sich nicht rückgängig machen.",
            "no-change-log" => "Das Änderungsprotokoll ist nicht verfügbar.",
            _ => $"Der Vorgang ist fehlgeschlagen: {Editor.MessageText.HideAbsolutePaths(result.Message)}",
        };
    }

    /// <summary>Success text of a rename or move.</summary>
    public static string Done(FolderOperationResult result, bool rename)
    {
        var name = NameOf(result.Folder);
        var target = result.NewLocation is { } location ? NameOf(location) : name;
        return rename
            ? $"Ordner „{name}“ umbenannt in „{target}“."
            : $"Ordner „{name}“ verschoben" + (result.NewLocation?.Parent is { } parent ? $" nach „{NameOf(parent)}“." : ".");
    }

    /// <summary>The location of <paramref name="current"/> after <paramref name="from"/> was moved to <paramref name="to"/> (unchanged when it is not inside).</summary>
    public static FileLocation Rebase(FileLocation current, FileLocation from, FileLocation to)
    {
        if (FileLocation.Comparer.Equals(current, from))
        {
            return to;
        }

        var prefix = from.RelativePath + "/";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(current.RootName, from.RootName, StringComparison.OrdinalIgnoreCase) && current.RelativePath.StartsWith(prefix, comparison))
        {
            var rest = current.RelativePath[prefix.Length..];
            return new FileLocation(to.RootName, to.RelativePath.Length == 0 ? rest : to.RelativePath + "/" + rest);
        }

        return current;
    }
}
