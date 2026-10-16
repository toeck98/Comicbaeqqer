using ComicBaeqqer.Core.BulkEdit;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Tagging.BulkEdit;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Editing state of one field in the bulk editor (docs/plans/04-massenbearbeitung.md "Felder bearbeiten").</summary>
public sealed class BulkFieldState
{
    internal BulkFieldState(MetadataFieldDescriptor descriptor, IReadOnlyList<FieldEditMode> modes, string? commonValue, IReadOnlyList<(string Value, int Count)> topValues)
    {
        Descriptor = descriptor;
        Modes = modes;
        Mode = modes[0];
        CommonValue = commonValue;
        TopValues = topValues;
        Value = commonValue ?? "";
    }

    /// <summary>Field descriptor.</summary>
    public MetadataFieldDescriptor Descriptor { get; }

    /// <summary>Field.</summary>
    public MetadataField Field => Descriptor.Field;

    /// <summary>German label.</summary>
    public string Label => Descriptor.Label;

    /// <summary>Kind of the field.</summary>
    public MetadataFieldKind Kind => Descriptor.Kind;

    /// <summary>Allowed modes.</summary>
    public IReadOnlyList<FieldEditMode> Modes { get; }

    /// <summary>Value shared by all files (display text, empty = all empty); null when the files differ.</summary>
    public string? CommonValue { get; }

    /// <summary>True when the files have different values ("‹verschiedene›").</summary>
    public bool IsMixed => CommonValue is null;

    /// <summary>Most frequent values with their counts.</summary>
    public IReadOnlyList<(string Value, int Count)> TopValues { get; }

    /// <summary>True once the user touched the field (only touched fields change files).</summary>
    public bool Touched { get; internal set; }

    /// <summary>Current mode.</summary>
    public FieldEditMode Mode { get; set; }

    /// <summary>Value for Set (variables allowed).</summary>
    public string Value { get; set; }

    /// <summary>Search text.</summary>
    public string Find { get; set; } = "";

    /// <summary>Replacement.</summary>
    public string Replace { get; set; } = "";

    /// <summary>Find is a regular expression.</summary>
    public bool IsRegex { get; set; }

    /// <summary>List entries, one per line (variables allowed).</summary>
    public string ListText { get; set; } = "";

    /// <summary>Credits to add / to set.</summary>
    public List<Credit> Credits { get; } = [];

    /// <summary>Person filter for removing credits.</summary>
    public string RemovePerson { get; set; } = "";

    /// <summary>Role filter for removing credits.</summary>
    public string RemoveRole { get; set; } = "";

    /// <summary>True for fields whose Set value takes variables (text and numbers; also list entries and credit-free fields).</summary>
    public bool SupportsVariables => Kind is not (MetadataFieldKind.Choice or MetadataFieldKind.TriState or MetadataFieldKind.Credits);

    /// <summary>Tooltip of the "verschiedene" placeholder: the most frequent values with their counts.</summary>
    public string TooltipText => BulkEditModel.TooltipFor(TopValues);

    internal void ResetToUntouched()
    {
        Touched = false;
        Mode = Modes[0];
        Value = CommonValue ?? "";
        Find = "";
        Replace = "";
        IsRegex = false;
        ListText = "";
        Credits.Clear();
        RemovePerson = "";
        RemoveRole = "";
    }
}

/// <summary>
/// Pure state of the bulk editor: per-field state, counter options and conversion to a <see cref="BulkEditSpec"/> (only touched
/// fields are part of the spec). No UI, no I/O; metadata of the selection is passed in.
/// </summary>
public sealed class BulkEditModel
{
    private readonly Dictionary<MetadataField, BulkFieldState> _byField = [];

    /// <summary>Builds the model for the metadata of the selected files.</summary>
    public BulkEditModel(IReadOnlyList<GenericMetadata> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        FileCount = files.Count;
        var list = new List<BulkFieldState>();
        foreach (var descriptor in MetadataFieldInfo.BulkEditable)
        {
            var modes = FieldEditModes.For(descriptor.Field);
            if (modes.Count == 0)
            {
                continue;
            }

            var (common, top) = BulkEditDisplay.Summarize(files, descriptor.Field);
            var state = new BulkFieldState(descriptor, modes, common, top);
            list.Add(state);
            _byField[descriptor.Field] = state;
        }

        Fields = list;
    }

    /// <summary>Number of files.</summary>
    public int FileCount { get; }

    /// <summary>All bulk-editable fields in editor order.</summary>
    public IReadOnlyList<BulkFieldState> Fields { get; }

    /// <summary>Counter options for {n}.</summary>
    public CounterOptions Counter { get; private set; } = new();

    /// <summary>Header text.</summary>
    public string Header => $"Massenbearbeitung – {FileCount} {(FileCount == 1 ? "Datei" : "Dateien")}";

    /// <summary>State of a field.</summary>
    public BulkFieldState Get(MetadataField field) => _byField[field];

    /// <summary>Marks a field as touched.</summary>
    public void Touch(MetadataField field) => _byField[field].Touched = true;

    /// <summary>Resets a field to untouched (the ✕ next to a touched field).</summary>
    public void Reset(MetadataField field) => _byField[field].ResetToUntouched();

    /// <summary>True when at least one field is touched.</summary>
    public bool HasChanges => Fields.Any(f => f.Touched);

    /// <summary>Touched fields.</summary>
    public int TouchedCount => Fields.Count(f => f.Touched);

    /// <summary>True when a touched field uses {n} (the counter options are shown then).</summary>
    public bool UsesCounter => Fields.Any(f => f.Touched && FieldUsesCounter(f));

    /// <summary>Replaces the counter options (copy).</summary>
    public void SetCounter(CounterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Counter = new CounterOptions { Start = options.Start, Step = options.Step, Order = options.Order, RestartPer = options.RestartPer };
    }

    /// <summary>Builds the spec of all touched fields (a fresh object, never aliasing the editing state).</summary>
    public BulkEditSpec BuildSpec()
    {
        var spec = new BulkEditSpec { Counter = new CounterOptions { Start = Counter.Start, Step = Counter.Step, Order = Counter.Order, RestartPer = Counter.RestartPer } };
        foreach (var state in Fields.Where(f => f.Touched))
        {
            spec.Edits.Add(ToEdit(state));
        }

        return spec;
    }

    /// <summary>Loads a stored spec (preset): resets everything and marks the fields of the spec as touched.</summary>
    public void LoadSpec(BulkEditSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        foreach (var state in Fields)
        {
            state.ResetToUntouched();
        }

        SetCounter(spec.Counter);
        foreach (var edit in spec.Edits)
        {
            if (!_byField.TryGetValue(edit.Field, out var state) || !state.Modes.Contains(edit.Mode))
            {
                continue; // field no longer bulk-editable / unknown mode: ignore silently
            }

            state.Touched = true;
            state.Mode = edit.Mode;
            state.Value = edit.Value ?? "";
            state.Find = edit.Find ?? "";
            state.Replace = edit.Replace ?? "";
            state.IsRegex = edit.IsRegex;
            state.ListText = string.Join('\n', edit.ListItems);
            state.Credits.Clear();
            state.Credits.AddRange(edit.Credits.Select(c => c.Clone()));
            state.RemovePerson = edit.RemovePerson ?? "";
            state.RemoveRole = edit.RemoveRole ?? "";
        }
    }

    /// <summary>Text of the "verschiedene" tooltip: "Wert (Anzahl)" per line.</summary>
    public static string TooltipFor(IReadOnlyList<(string Value, int Count)> topValues) =>
        string.Join('\n', topValues.Select(t => $"{(t.Value.Length == 0 ? "(leer)" : t.Value)} ({t.Count})"));

    /// <summary>German label of a mode (depends on the field kind for Set).</summary>
    public static string ModeLabel(FieldEditMode mode, MetadataFieldKind kind) => mode switch
    {
        FieldEditMode.Set => kind is MetadataFieldKind.Choice or MetadataFieldKind.TriState ? "Wert wählen" : "Setzen",
        FieldEditMode.Clear => "Leeren",
        FieldEditMode.SearchReplace => "Suchen & Ersetzen",
        FieldEditMode.ListReplace => "Ersetzen durch",
        FieldEditMode.ListAdd => "Hinzufügen",
        FieldEditMode.ListRemove => "Entfernen",
        FieldEditMode.CreditsAdd => "Hinzufügen",
        FieldEditMode.CreditsRemove => "Entfernen",
        FieldEditMode.CreditsReplaceAll => "Alle ersetzen",
        _ => mode.ToString(),
    };

    /// <summary>German label of a counter order.</summary>
    public static string OrderLabel(CounterOrder order) => order switch
    {
        CounterOrder.ListOrder => "Aktuelle Listen-Sortierung",
        CounterOrder.FileName => "Dateiname (natürlich)",
        CounterOrder.ReleaseDate => "Erscheinungsdatum",
        CounterOrder.IssueNumber => "Bisherige Nummer",
        CounterOrder.ProjectOrder => "Eigene Projekt-Reihenfolge",
        _ => order.ToString(),
    };

    /// <summary>German label of a restart option.</summary>
    public static string RestartLabel(CounterRestart restart) => restart switch
    {
        CounterRestart.None => "Durchgehend",
        CounterRestart.PerFolder => "Je Ordner neu beginnen",
        CounterRestart.PerSeries => "Je Serie neu beginnen",
        _ => restart.ToString(),
    };

    /// <summary>Inserts <c>{variable}</c> at the cursor (selection replaced); a cursor outside the text appends.</summary>
    public static (string Text, int Cursor) InsertVariable(string? text, int selectionStart, int selectionEnd, string variable)
    {
        text ??= "";
        var token = "{" + variable + "}";
        var start = selectionStart < 0 || selectionStart > text.Length ? text.Length : selectionStart;
        var end = selectionEnd < start || selectionEnd > text.Length ? start : selectionEnd;
        return (string.Concat(text.AsSpan(0, start), token, text.AsSpan(end)), start + token.Length);
    }

    /// <summary>Splits the list editor text into entries (one per line, trimmed, empty lines dropped).</summary>
    public static List<string> SplitLines(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : [.. text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0)];

    private static FieldEdit ToEdit(BulkFieldState state)
    {
        var edit = new FieldEdit { Field = state.Field, Mode = state.Mode };
        switch (state.Mode)
        {
            case FieldEditMode.Set:
                edit.Value = state.Value;
                break;
            case FieldEditMode.SearchReplace:
                edit.Find = state.Find;
                edit.Replace = state.Replace;
                edit.IsRegex = state.IsRegex;
                break;
            case FieldEditMode.ListReplace or FieldEditMode.ListAdd or FieldEditMode.ListRemove:
                edit.ListItems = SplitLines(state.ListText);
                break;
            case FieldEditMode.CreditsAdd or FieldEditMode.CreditsReplaceAll:
                edit.Credits = [.. state.Credits.Select(c => c.Clone())];
                break;
            case FieldEditMode.CreditsRemove:
                edit.RemovePerson = string.IsNullOrWhiteSpace(state.RemovePerson) ? null : state.RemovePerson.Trim();
                edit.RemoveRole = string.IsNullOrWhiteSpace(state.RemoveRole) ? null : state.RemoveRole.Trim();
                break;
        }

        return edit;
    }

    private static bool FieldUsesCounter(BulkFieldState state)
    {
        static bool Has(string? text) => text is not null && text.Contains("{n", StringComparison.Ordinal);
        return state.Mode switch
        {
            FieldEditMode.Set => Has(state.Value),
            FieldEditMode.SearchReplace => Has(state.Replace),
            FieldEditMode.ListReplace or FieldEditMode.ListAdd or FieldEditMode.ListRemove => Has(state.ListText),
            _ => false,
        };
    }
}
