namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Keyboard shortcuts of the quick editing mode (plan 07 section 7.7) that are handled at document level.</summary>
public enum ShortcutAction
{
    /// <summary>Save the current file (Ctrl+S).</summary>
    Save,

    /// <summary>Save and select the next file (Ctrl+Enter).</summary>
    SaveAndNext,

    /// <summary>Select the next file (Alt+Down), asks when there are unsaved changes.</summary>
    NextFile,

    /// <summary>Select the previous file (Alt+Up), asks when there are unsaved changes.</summary>
    PreviousFile,

    /// <summary>Open the field jump palette (Ctrl+K).</summary>
    FieldJump,

    /// <summary>Show the shortcut help (?).</summary>
    Help,

    /// <summary>Collapse or expand the left column with Freigaben and Projekte (Ctrl+B, plan 08).</summary>
    ToggleExplorer,

    /// <summary>Collapse or expand the right column with preview and editor (Ctrl+Shift+B, plan 08).</summary>
    ToggleEditor,
}

/// <summary>
/// Kind of the element that has the focus when a key is pressed. Decides whether a shortcut would collide with the native meaning of
/// the key ("only active inside inputs when they mean nothing else there").
/// </summary>
public enum ShortcutContext
{
    /// <summary>Not a text input (page, list, button, checkbox, ...).</summary>
    Other,

    /// <summary>A text input or text area.</summary>
    Text,

    /// <summary>An element with its own pop-up / arrow key semantics (select, combo box, input with a data list).</summary>
    Popup,

    /// <summary>A modal dialog is open: document shortcuts are inactive.</summary>
    Modal,
}

/// <summary>One row of the help dialog.</summary>
/// <param name="Scope">Group heading (German).</param>
/// <param name="Keys">Key combination (German key names).</param>
/// <param name="Description">What it does (German).</param>
public sealed record ShortcutInfo(string Scope, string Keys, string Description);

/// <summary>Shortcut table: resolution of key presses, help texts and tooltip suffixes. Not configurable in the first version.</summary>
public static class Shortcuts
{
    /// <summary>Display text of the key combination of a document level action.</summary>
    public static string KeysOf(ShortcutAction action) => action switch
    {
        ShortcutAction.Save => "Strg+S",
        ShortcutAction.SaveAndNext => "Strg+Enter",
        ShortcutAction.NextFile => "Alt+↓",
        ShortcutAction.PreviousFile => "Alt+↑",
        ShortcutAction.FieldJump => "Strg+K",
        ShortcutAction.Help => "?",
        ShortcutAction.ToggleExplorer => "Strg+B",
        ShortcutAction.ToggleEditor => "Strg+Umschalt+B",
        _ => "",
    };

    /// <summary>Tooltip text: <paramref name="text"/> followed by the shortcut in parentheses; an extra reason comes first.</summary>
    public static string Tip(string text, ShortcutAction action, string? extra = null) =>
        string.IsNullOrWhiteSpace(extra) ? $"{text} ({KeysOf(action)})" : $"{extra} ({text}: {KeysOf(action)})";

    /// <summary>
    /// Maps a key press to a document level action, or null when it is not a shortcut in this context. Mirrors the pre-filter of
    /// KeyboardShortcuts.razor.js (which must decide synchronously whether the browser default is suppressed).
    /// </summary>
    public static ShortcutAction? Resolve(string key, bool ctrl, bool alt, bool shift, ShortcutContext context)
    {
        if (context == ShortcutContext.Modal || string.IsNullOrEmpty(key))
        {
            return null;
        }

        if (ctrl && !alt && !shift)
        {
            switch (key)
            {
                case "s" or "S":
                    return ShortcutAction.Save;
                case "Enter":
                    return ShortcutAction.SaveAndNext;
                case "k" or "K":
                    return ShortcutAction.FieldJump;
            }
        }

        if (ctrl && !alt && key is "b" or "B")
        {
            return shift ? ShortcutAction.ToggleEditor : ShortcutAction.ToggleExplorer;
        }

        if (alt && !ctrl && !shift && context != ShortcutContext.Popup)
        {
            switch (key)
            {
                case "ArrowDown":
                    return ShortcutAction.NextFile;
                case "ArrowUp":
                    return ShortcutAction.PreviousFile;
            }
        }

        // "?" is a typed character: only outside of every input (shift is part of the character on most layouts)
        if (key == "?" && !ctrl && !alt && context == ShortcutContext.Other)
        {
            return ShortcutAction.Help;
        }

        return null;
    }

    /// <summary>Parses the context name sent by the JS module (unknown names count as the safe, restrictive Popup).</summary>
    public static ShortcutContext ParseContext(string? name) => name switch
    {
        "other" => ShortcutContext.Other,
        "text" => ShortcutContext.Text,
        "modal" => ShortcutContext.Modal,
        _ => ShortcutContext.Popup,
    };

    /// <summary>All shortcuts for the help dialog.</summary>
    public static IReadOnlyList<ShortcutInfo> All { get; } =
    [
        new("Dateiliste", "↑ / ↓", "Datei wählen"),
        new("Dateiliste", "Enter", "Datei im Editor öffnen (Fokus springt in den Editor)"),
        new("Dateiliste", "Leertaste", "Datei markieren / Markierung aufheben"),
        new("Dateiliste", "Strg+A", "Alle Dateien markieren"),
        new("Dateiliste", "Esc", "Auswahl aufheben"),
        new("Dateiliste", "Strg+P", "Auswahl zum aktiven Projekt hinzufügen"),
        new("Editor", KeysOf(ShortcutAction.Save), "Speichern"),
        new("Editor", KeysOf(ShortcutAction.SaveAndNext), "Speichern und nächste Datei"),
        new("Editor", KeysOf(ShortcutAction.NextFile), "Nächste Datei (fragt bei ungespeicherten Änderungen)"),
        new("Editor", KeysOf(ShortcutAction.PreviousFile), "Vorige Datei (fragt bei ungespeicherten Änderungen)"),
        new("Editor", "Esc", "Änderung im aktuellen Feld verwerfen"),
        new("Editor", KeysOf(ShortcutAction.FieldJump), "Feldsprung: Feld oder Tab per Schnellsuche wählen"),
        new("Editor", "Tab / Umschalt+Tab", "Nächstes / voriges Feld"),
        new("Massenbearbeitung", KeysOf(ShortcutAction.Save) + " / " + KeysOf(ShortcutAction.SaveAndNext), "Vorschau und Anwenden öffnen"),
        new("Massenbearbeitung", KeysOf(ShortcutAction.FieldJump), "Feldsprung zu einem Feld der Massenbearbeitung"),
        new("Allgemein", KeysOf(ShortcutAction.ToggleExplorer), "Freigaben und Projekte ein-/ausklappen"),
        new("Allgemein", KeysOf(ShortcutAction.ToggleEditor), "Vorschau und Editor ein-/ausklappen"),
        new("Allgemein", KeysOf(ShortcutAction.Help), "Diese Hilfe anzeigen"),
    ];
}

/// <summary>
/// Link between the keyboard host and the file list of the same workspace frame (cascaded). The list registers the movement so that
/// the next/previous file follows the displayed (sorted, filtered) order and asks the unsaved changes question.
/// </summary>
public sealed class ShortcutHub
{
    /// <summary>Moves the list selection by the given number of files; set by FileList.</summary>
    public Func<int, Task>? MoveFile { get; set; }

    /// <summary>Starts "Vorschau &amp; Anwenden" of the bulk editor (several files selected); set by the BulkEditor, null otherwise.</summary>
    public Func<Task>? BulkApply { get; set; }

    /// <summary>Field jump targets of the bulk editor (test id of the field container, no tab); set by the BulkEditor, null otherwise.</summary>
    public Func<IReadOnlyList<ComicBaeqqer.Web.Components.Editor.FieldJumpTarget>>? BulkFieldTargets { get; set; }

    /// <summary>Collapses/expands the left column; set by the WorkspaceFrame.</summary>
    public Func<Task>? ToggleExplorer { get; set; }

    /// <summary>Collapses/expands the right column; set by the WorkspaceFrame.</summary>
    public Func<Task>? ToggleEditor { get; set; }
}
