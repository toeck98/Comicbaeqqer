using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>
/// One key combination (plan 15 15.8). <see cref="Key"/> is normalised like <c>KeyboardEvent.key</c> with letters in upper case; for printable
/// non-alphanumeric characters (such as "?") <see cref="Shift"/> is always false because the shift state is part of the character.
/// </summary>
/// <param name="Key">Normalised key: one character, a named key (<c>ArrowDown</c>, <c>Enter</c>, <c>F5</c>, ...) or a space.</param>
/// <param name="Ctrl">Ctrl (or Cmd).</param>
/// <param name="Alt">Alt.</param>
/// <param name="Shift">Shift.</param>
public readonly record struct KeyBinding(string Key, bool Ctrl, bool Alt, bool Shift)
{
    private static readonly string[] NamedKeys =
    [
        "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Enter", "Escape", "Tab", "Backspace", "Delete", "Insert", "Home", "End", "PageUp", "PageDown",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
    ];

    // Combinations that belong to the browser or to the file list (Ctrl+A, Esc, arrows, ...): never offered as shortcuts.
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+F", "Ctrl+W", "Ctrl+T", "Ctrl+N", "Ctrl+Q", "Ctrl+R", "Ctrl+L", "Ctrl+Tab",
        "Ctrl+Shift+N", "Ctrl+Shift+T", "Ctrl+Shift+W", "Ctrl+Shift+I", "Ctrl+Shift+J", "Ctrl+Shift+Delete", "Ctrl+Shift+R",
        "Alt+F4", "Alt+ArrowLeft", "Alt+ArrowRight", "F5", "F11", "F12",
    };

    /// <summary>True when <paramref name="key"/> is a printable character that is not a letter or digit (the shift state is part of it).</summary>
    public static bool IsSymbol(string key) => key.Length == 1 && !char.IsLetterOrDigit(key[0]) && key != " ";

    /// <summary>Creates a normalised binding; null for an empty or unknown key.</summary>
    public static KeyBinding? Create(string? key, bool ctrl, bool alt, bool shift)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        var normalised = key.Length == 1
            ? char.IsLetter(key[0]) ? key.ToUpperInvariant() : key
            : key.Equals("Space", StringComparison.OrdinalIgnoreCase) ? " " : NamedKeys.FirstOrDefault(n => n.Equals(key, StringComparison.OrdinalIgnoreCase));
        return normalised is null ? null : new KeyBinding(normalised, ctrl, alt, shift && !IsSymbol(normalised));
    }

    /// <summary>Binding of a key event; null for pure modifier keys and keys that cannot be bound (dead keys, media keys, ...).</summary>
    public static KeyBinding? FromEvent(string? key, bool ctrl, bool alt, bool shift) => Create(key, ctrl, alt, shift);

    /// <summary>Parses the stored text (<c>Ctrl+Shift+B</c>, <c>Alt+ArrowDown</c>, <c>?</c>, German modifier names accepted); null when invalid.</summary>
    public static KeyBinding? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        bool ctrl = false, alt = false, shift = false;
        var rest = text.Trim();
        while (true)
        {
            var plus = rest.IndexOf('+');
            if (plus <= 0)
            {
                break;
            }

            var token = rest[..plus].Trim().ToLowerInvariant();
            if (token is "ctrl" or "control" or "strg")
            {
                ctrl = true;
            }
            else if (token is "alt")
            {
                alt = true;
            }
            else if (token is "shift" or "umschalt")
            {
                shift = true;
            }
            else
            {
                break;
            }

            rest = rest[(plus + 1)..];
        }

        return Create(rest.Length > 1 ? rest.Trim() : rest, ctrl, alt, shift);
    }

    /// <summary>Stored text (invariant, English key names): <c>Ctrl+Alt+Shift+Key</c>.</summary>
    public string ToStorage() => (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + (Key == " " ? "Space" : Key);

    /// <summary>German display text, e.g. <c>Strg+Umschalt+B</c> or <c>Alt+↓</c>.</summary>
    public string Display() => (Ctrl ? "Strg+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Umschalt+" : "") + Key switch
    {
        "ArrowUp" => "↑",
        "ArrowDown" => "↓",
        "ArrowLeft" => "←",
        "ArrowRight" => "→",
        " " => "Leertaste",
        "Escape" => "Esc",
        "Delete" => "Entf",
        "Insert" => "Einfg",
        "Home" => "Pos1",
        "End" => "Ende",
        "PageUp" => "Bild ↑",
        "PageDown" => "Bild ↓",
        var other => other,
    };

    /// <summary>True when the key event is this combination.</summary>
    public bool Matches(string? key, bool ctrl, bool alt, bool shift) =>
        FromEvent(key, ctrl, alt, shift) is { } pressed && pressed == this;

    /// <summary>German reason why the combination cannot be used as a shortcut, or null when it can.</summary>
    public string? Problem()
    {
        var plain = !Ctrl && !Alt;
        var function = Key.Length > 1 && Key[0] == 'F' && char.IsDigit(Key[1]);
        if (plain && !function && !IsSymbol(Key))
        {
            return "Das Kürzel braucht Strg oder Alt (oder muss eine Funktionstaste oder ein Sonderzeichen sein).";
        }

        return Reserved.Contains(ToStorage()) ? "Diese Tastenkombination ist vom Browser oder von der Dateiliste belegt." : null;
    }

    /// <summary>
    /// Whether the combination may fire while the focus is in a context: never in a modal dialog, plain keys only outside inputs,
    /// Alt+Arrow not inside drop downs (they open them).
    /// </summary>
    public bool ActiveIn(ShortcutContext context)
    {
        if (context == ShortcutContext.Modal)
        {
            return false;
        }

        if (!Ctrl && !Alt && !(Key.Length > 1 && Key[0] == 'F' && char.IsDigit(Key[1])))
        {
            return context == ShortcutContext.Other;
        }

        return !(Alt && !Ctrl && Key.StartsWith("Arrow", StringComparison.Ordinal) && context == ShortcutContext.Popup);
    }
}

/// <summary>The commands of the document level shortcuts that are not (only) catalogue actions, and the defaults of every command.</summary>
public static class ShortcutCommands
{
    /// <summary>Id of "Speichern" (also a catalogue action).</summary>
    public const string Save = "save";

    /// <summary>Id of "Speichern und nächste Datei".</summary>
    public const string SaveAndNext = "save-and-next";

    /// <summary>Id of "Nächste Datei".</summary>
    public const string NextFile = "next-file";

    /// <summary>Id of "Vorige Datei".</summary>
    public const string PreviousFile = "previous-file";

    /// <summary>Id of the command palette / field jump.</summary>
    public const string FieldJump = "field-jump";

    /// <summary>Id of the shortcut help.</summary>
    public const string Help = "help";

    /// <summary>Id of "left column".</summary>
    public const string ToggleExplorer = "toggle-explorer";

    /// <summary>Id of "right column".</summary>
    public const string ToggleEditor = "toggle-editor";

    /// <summary>Id of the catalogue action "Zu Projekt hinzufügen" (the shortcut adds without a dialog).</summary>
    public const string AddToProject = "add-to-project";

    /// <summary>Built-in commands that are not catalogue actions: id, German name, document level action.</summary>
    public static IReadOnlyList<(string Id, string Name, ShortcutAction Action)> BuiltIn { get; } =
    [
        (SaveAndNext, "Speichern und nächste Datei", ShortcutAction.SaveAndNext),
        (NextFile, "Nächste Datei", ShortcutAction.NextFile),
        (PreviousFile, "Vorige Datei", ShortcutAction.PreviousFile),
        (FieldJump, "Befehlspalette / Feldsprung", ShortcutAction.FieldJump),
        (Help, "Tastenkürzel anzeigen", ShortcutAction.Help),
        (ToggleExplorer, "Freigaben und Projekte ein-/ausklappen", ShortcutAction.ToggleExplorer),
        (ToggleEditor, "Vorschau und Editor ein-/ausklappen", ShortcutAction.ToggleEditor),
    ];

    /// <summary>Default binding (stored text) per command id; commands without an entry have no default shortcut.</summary>
    public static IReadOnlyDictionary<string, string> Defaults { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Save] = "Ctrl+S",
        [SaveAndNext] = "Ctrl+Enter",
        [NextFile] = "Alt+ArrowDown",
        [PreviousFile] = "Alt+ArrowUp",
        [FieldJump] = "Ctrl+K",
        [Help] = "?",
        [ToggleExplorer] = "Ctrl+B",
        [ToggleEditor] = "Ctrl+Shift+B",
        [AddToProject] = "Ctrl+P",
    };

    /// <summary>The command id of a document level action.</summary>
    public static string IdOf(ShortcutAction action) => action == ShortcutAction.Save ? Save : BuiltIn.First(b => b.Action == action).Id;

    /// <summary>The document level action of a command id (null for plain catalogue actions).</summary>
    public static ShortcutAction? ActionOf(string id) =>
        string.Equals(id, Save, StringComparison.OrdinalIgnoreCase) ? ShortcutAction.Save : BuiltIn.Where(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)).Select(b => (ShortcutAction?)b.Action).FirstOrDefault();
}

/// <summary>A key combination used by several commands.</summary>
/// <param name="Binding">The combination.</param>
/// <param name="CommandIds">The commands that use it (at least two).</param>
public sealed record ShortcutConflict(KeyBinding Binding, IReadOnlyList<string> CommandIds);

/// <summary>
/// The effective shortcut bindings: built-in defaults plus the deviations of <see cref="KeyboardSettings"/> (plan 15 15.8). Immutable; changes
/// return a new map. Loading is tolerant: unknown ids and texts that cannot be parsed or are not allowed keep the default.
/// </summary>
public sealed class ShortcutMap
{
    private readonly Dictionary<string, KeyBinding?> _bindings;
    private readonly string[] _order;

    private ShortcutMap(Dictionary<string, KeyBinding?> bindings, string[] order)
    {
        _bindings = bindings;
        _order = order;
    }

    /// <summary>The defaults only.</summary>
    public static ShortcutMap Default { get; } = From(null);

    /// <summary>Every command id the map knows (built-ins, defaults and the given catalogue ids), in a stable order.</summary>
    public IReadOnlyList<string> CommandIds => _order;

    /// <summary>
    /// Builds the map. <paramref name="knownIds"/> are the ids of the catalogue actions; ids of the settings that are neither built in nor known
    /// are ignored (null = accept every id).
    /// </summary>
    public static ShortcutMap From(KeyboardSettings? settings, IEnumerable<string>? knownIds = null)
    {
        var order = new List<string>();
        var bindings = new Dictionary<string, KeyBinding?>(StringComparer.OrdinalIgnoreCase);

        void Add(string id)
        {
            if (!bindings.ContainsKey(id))
            {
                order.Add(id);
                bindings[id] = ShortcutCommands.Defaults.TryGetValue(id, out var text) ? KeyBinding.Parse(text) : null;
            }
        }

        foreach (var id in ShortcutCommands.Defaults.Keys)
        {
            Add(id);
        }

        foreach (var (id, _, _) in ShortcutCommands.BuiltIn)
        {
            Add(id);
        }

        var known = knownIds?.ToList();
        foreach (var id in known ?? [])
        {
            Add(id);
        }

        foreach (var (id, text) in settings?.Bindings ?? [])
        {
            if (string.IsNullOrWhiteSpace(id) || (known is not null && !bindings.ContainsKey(id)))
            {
                continue;
            }

            if (known is null)
            {
                Add(id);
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                bindings[id] = null; // explicitly unbound
            }
            else if (KeyBinding.Parse(text) is { } parsed && parsed.Problem() is null)
            {
                bindings[id] = parsed;
            }
        }

        return new ShortcutMap(bindings, [.. order]);
    }

    /// <summary>The binding of a command (null = no shortcut or unknown).</summary>
    public KeyBinding? BindingOf(string id) => _bindings.TryGetValue(id, out var binding) ? binding : null;

    /// <summary>German display text of the binding (null = no shortcut).</summary>
    public string? DisplayOf(string id) => BindingOf(id)?.Display();

    /// <summary>True when the command has its default binding.</summary>
    public bool IsDefault(string id)
    {
        ShortcutCommands.Defaults.TryGetValue(id, out var text);
        return BindingOf(id) == KeyBinding.Parse(text);
    }

    /// <summary>The command a key press triggers in the context (null = none). On a conflict the first command in <see cref="CommandIds"/> wins.</summary>
    public string? Resolve(string? key, bool ctrl, bool alt, bool shift, ShortcutContext context)
    {
        if (context == ShortcutContext.Modal || KeyBinding.FromEvent(key, ctrl, alt, shift) is not { } pressed || !pressed.ActiveIn(context))
        {
            return null;
        }

        return _order.FirstOrDefault(id => _bindings[id] == pressed);
    }

    /// <summary>The other commands that use the same combination as <paramref name="binding"/>.</summary>
    public IReadOnlyList<string> UsedBy(KeyBinding binding, string? exceptId = null) =>
        [.. _order.Where(id => _bindings[id] == binding && !string.Equals(id, exceptId, StringComparison.OrdinalIgnoreCase))];

    /// <summary>All combinations that are used by more than one command.</summary>
    public IReadOnlyList<ShortcutConflict> Conflicts() =>
        [.. _order.Where(id => _bindings[id] is not null).GroupBy(id => _bindings[id]!.Value).Where(g => g.Count() > 1).Select(g => new ShortcutConflict(g.Key, [.. g]))];

    /// <summary>A copy with the command bound to <paramref name="binding"/> (null = no shortcut). Does not look at conflicts.</summary>
    public ShortcutMap With(string id, KeyBinding? binding)
    {
        var copy = new Dictionary<string, KeyBinding?>(_bindings, StringComparer.OrdinalIgnoreCase);
        var order = _order;
        if (!copy.ContainsKey(id))
        {
            order = [.. order, id];
        }

        copy[id] = binding;
        return new ShortcutMap(copy, order);
    }

    /// <summary>A copy with the command back at its default.</summary>
    public ShortcutMap Reset(string id) =>
        With(id, ShortcutCommands.Defaults.TryGetValue(id, out var text) ? KeyBinding.Parse(text) : null);

    /// <summary>A copy with every command back at its default (keeps the known ids).</summary>
    public ShortcutMap ResetAll() => _order.Aggregate(this, (map, id) => map.Reset(id));

    /// <summary>The settings holding only the deviations from the defaults.</summary>
    public KeyboardSettings ToSettings()
    {
        var settings = new KeyboardSettings();
        foreach (var id in _order.Where(id => !IsDefault(id)))
        {
            settings.Bindings[id] = _bindings[id]?.ToStorage() ?? string.Empty;
        }

        return settings;
    }

    /// <summary>The bindings for the JavaScript pre-filter (which only decides whether the browser default is suppressed).</summary>
    public IReadOnlyList<object> JsBindings() =>
    [
        .. _order.Where(id => _bindings[id] is not null).Select(id => _bindings[id]!.Value).Distinct().Select(b => (object)new
        {
            key = b.Key,
            ctrl = b.Ctrl,
            alt = b.Alt,
            shift = b.Shift,
            ignoreShift = KeyBinding.IsSymbol(b.Key),
            popupOk = b.ActiveIn(ShortcutContext.Popup),
            textOk = b.ActiveIn(ShortcutContext.Text),
            otherOk = b.ActiveIn(ShortcutContext.Other),
        }),
    ];

    /// <inheritdoc />
    public override string ToString() => string.Join("; ", _order.Where(id => _bindings[id] is not null).Select(id => id + "=" + _bindings[id]!.Value.ToStorage()));
}
