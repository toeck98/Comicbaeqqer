using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.BulkEdit;

/// <summary>Per-field edit mode (docs/plans/04-massenbearbeitung.md "Felder bearbeiten" table).</summary>
public enum FieldEditMode
{
    /// <summary>Text/number/choice field: set the value (variables allowed).</summary>
    Set,

    /// <summary>Clear the field (any field kind).</summary>
    Clear,

    /// <summary>Text field: search &amp; replace (plain text or regex with $1 groups).</summary>
    SearchReplace,

    /// <summary>List field: replace the whole list by <see cref="FieldEdit.ListItems"/>.</summary>
    ListReplace,

    /// <summary>List field: add items (NormFold de-dup, existing spelling wins).</summary>
    ListAdd,

    /// <summary>List field: remove items (NormFold compare).</summary>
    ListRemove,

    /// <summary>Credits: add <see cref="FieldEdit.Credits"/> (person + role + primary).</summary>
    CreditsAdd,

    /// <summary>Credits: remove by person and/or role (<see cref="FieldEdit.RemovePerson"/>, <see cref="FieldEdit.RemoveRole"/>).</summary>
    CreditsRemove,

    /// <summary>Credits: replace all by <see cref="FieldEdit.Credits"/>.</summary>
    CreditsReplaceAll,
}

/// <summary>
/// Which <see cref="FieldEditMode"/>s a field supports (plan 04 table "Feldart | Modi"; complete, derived from
/// <see cref="MetadataFieldInfo"/>). Fields that are not bulk-editable (page list, ids, hashes, CoMet-only) support none.
/// </summary>
public static class FieldEditModes
{
    private static readonly FieldEditMode[] ScalarModes = [FieldEditMode.Set, FieldEditMode.Clear, FieldEditMode.SearchReplace];
    private static readonly FieldEditMode[] ChoiceModes = [FieldEditMode.Set, FieldEditMode.Clear];
    private static readonly FieldEditMode[] ListModes = [FieldEditMode.ListReplace, FieldEditMode.ListAdd, FieldEditMode.ListRemove, FieldEditMode.Clear];
    private static readonly FieldEditMode[] CreditModes = [FieldEditMode.CreditsAdd, FieldEditMode.CreditsRemove, FieldEditMode.CreditsReplaceAll, FieldEditMode.Clear];

    /// <summary>Allowed modes of a field (first = default mode in the editor); empty if the field is not bulk-editable.</summary>
    public static IReadOnlyList<FieldEditMode> For(MetadataField field)
    {
        var info = MetadataFieldInfo.Get(field);
        if (!info.BulkEditable)
        {
            return [];
        }

        return info.Kind switch
        {
            MetadataFieldKind.Text or MetadataFieldKind.LongText or MetadataFieldKind.IssueNumber or MetadataFieldKind.Integer or MetadataFieldKind.Decimal => ScalarModes,
            MetadataFieldKind.Choice or MetadataFieldKind.TriState => ChoiceModes,
            MetadataFieldKind.StringList or MetadataFieldKind.StringSet or MetadataFieldKind.WebLinks => ListModes,
            MetadataFieldKind.Credits => CreditModes,
            _ => [],
        };
    }

    /// <summary>True if <paramref name="mode"/> is allowed for <paramref name="field"/>.</summary>
    public static bool IsAllowed(MetadataField field, FieldEditMode mode) => For(field).Contains(mode);
}

/// <summary>
/// One field edit of a bulk edit (serialisable for presets and the job log). Only fields with an edit are touched; the page
/// list is never bulk-editable (plan 04). <see cref="MetadataField.Credits"/> uses the Credits* modes; list fields the List*
/// modes (+ Clear); text/number/choice fields Set/Clear/SearchReplace.
/// </summary>
public sealed class FieldEdit
{
    /// <summary>Edited field.</summary>
    public MetadataField Field { get; set; }

    /// <summary>Mode.</summary>
    public FieldEditMode Mode { get; set; }

    /// <summary>Value for <see cref="FieldEditMode.Set"/> (template text with variables, e.g. "{n:03}").</summary>
    public string? Value { get; set; }

    /// <summary>Search text / regex for <see cref="FieldEditMode.SearchReplace"/>.</summary>
    public string? Find { get; set; }

    /// <summary>Replacement for <see cref="FieldEditMode.SearchReplace"/> (regex: "$1" groups; variables allowed).</summary>
    public string? Replace { get; set; }

    /// <summary>Interpret <see cref="Find"/> as .NET regex (culture invariant, 1 s timeout).</summary>
    public bool IsRegex { get; set; }

    /// <summary>Items for the List* modes (each may contain variables).</summary>
    public List<string> ListItems { get; set; } = [];

    /// <summary>Credits for CreditsAdd / CreditsReplaceAll (person/role may contain variables).</summary>
    public List<Credit> Credits { get; set; } = [];

    /// <summary>CreditsRemove: person to remove (NormFold compare), null = any person.</summary>
    public string? RemovePerson { get; set; }

    /// <summary>CreditsRemove: role to remove (NormFold compare), null = any role.</summary>
    public string? RemoveRole { get; set; }
}

/// <summary>Order in which <c>{n}</c> is assigned (plan 04 "Einstellungen für {n}").</summary>
public enum CounterOrder
{
    /// <summary>Current list sorting (order of the files passed in).</summary>
    ListOrder,

    /// <summary>File name, natural sort (2 before 10).</summary>
    FileName,

    /// <summary>Release date (Year/Month/Day from the tags; missing last).</summary>
    ReleaseDate,

    /// <summary>Previous issue number (IssueNumberComparer).</summary>
    IssueNumber,

    /// <summary>Custom project order (projects only).</summary>
    ProjectOrder,
}

/// <summary>When <c>{n}</c> restarts at <see cref="CounterOptions.Start"/>.</summary>
public enum CounterRestart
{
    /// <summary>Continuous.</summary>
    None,

    /// <summary>Per folder.</summary>
    PerFolder,

    /// <summary>Per series (previous value).</summary>
    PerSeries,
}

/// <summary>Counter settings for <c>{n}</c>.</summary>
public sealed class CounterOptions
{
    /// <summary>Start (default 1).</summary>
    public int Start { get; set; } = 1;

    /// <summary>Step (default 1).</summary>
    public int Step { get; set; } = 1;

    /// <summary>Order.</summary>
    public CounterOrder Order { get; set; } = CounterOrder.ListOrder;

    /// <summary>Restart rule.</summary>
    public CounterRestart RestartPer { get; set; } = CounterRestart.None;
}

/// <summary>A complete bulk edit (plan 04 "Modell"): serialisable with System.Text.Json (presets, job log).</summary>
public sealed class BulkEditSpec
{
    /// <summary>Field edits (at most one per field).</summary>
    public List<FieldEdit> Edits { get; set; } = [];

    /// <summary>Counter options for {n}.</summary>
    public CounterOptions Counter { get; set; } = new();
}

/// <summary>Input of the evaluator for one file (all values are COPIES; the evaluator never mutates them).</summary>
/// <param name="Path">Absolute path.</param>
/// <param name="Location">Root-relative location (for {folder}/{share}).</param>
/// <param name="Metadata">Previous metadata (variables always refer to the state BEFORE the edit).</param>
/// <param name="ParsedFilename">Filename parser result ({fn.*}); null = not available.</param>
/// <param name="ListIndex">Position in the current list sorting (0-based).</param>
/// <param name="ProjectOrder">Custom project order, null outside projects.</param>
public sealed record BulkEditFile(string Path, FileLocation? Location, GenericMetadata Metadata, FilenameInfo? ParsedFilename, int ListIndex, int? ProjectOrder);

/// <summary>One changed field in the preview ("alt -> neu").</summary>
/// <param name="Field">Field.</param>
/// <param name="OldValue">Old value as display text.</param>
/// <param name="NewValue">New value as display text.</param>
public sealed record FieldChange(MetadataField Field, string? OldValue, string? NewValue);

/// <summary>Evaluation result for one file (preview row = exactly what will be written).</summary>
/// <param name="Path">File.</param>
/// <param name="Position">1-based position in the counter order.</param>
/// <param name="Number">Value of {n} for this file.</param>
/// <param name="Result">New metadata (new instance).</param>
/// <param name="Changes">Changed fields.</param>
/// <param name="Errors">Validation errors (invalid year/month/day, 31 Feb, "1,5" in a number field, unknown variable "{serie}", bad regex). Files with errors are not written.</param>
public sealed record BulkEditFileResult(string Path, int Position, int Number, GenericMetadata Result, IReadOnlyList<FieldChange> Changes, IReadOnlyList<string> Errors)
{
    /// <summary>True if there are no errors.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Pure bulk edit evaluation (docs/plans/04-massenbearbeitung.md "Auswertung (Core)"): uses TemplateEngine in Value mode;
/// variable context per file = copy of the previous metadata + {filename} {ext} {folder} {share} + {fn.*} + {n} {total};
/// strict number/date validation (StrictNumbers, no "1,5" -> 15, SRC-16). No I/O, fully unit-testable. Module bulk-edit.
/// </summary>
public static class BulkEditEvaluator
{
    /// <summary>Validates a spec without files (syntax of templates/regex, field/mode compatibility). Empty = valid.</summary>
    public static IReadOnlyList<string> Validate(BulkEditSpec spec) =>
        throw new NotImplementedException("bulk-edit: see docs/plans/04-massenbearbeitung.md (Variablen, Prüfung)");

    /// <summary>Evaluates the spec for all files: orders them per <see cref="CounterOptions"/>, assigns {n}, applies the edits.</summary>
    public static IReadOnlyList<BulkEditFileResult> Evaluate(IReadOnlyList<BulkEditFile> files, BulkEditSpec spec) =>
        throw new NotImplementedException("bulk-edit: see docs/plans/04-massenbearbeitung.md (Auswertung, Beispiele)");

    /// <summary>Variables offered by the {x} menu (template fields + filename, ext, folder, share, fn.*, n, n:03, total).</summary>
    public static IReadOnlyList<string> AvailableVariables =>
        throw new NotImplementedException("bulk-edit: see docs/plans/04-massenbearbeitung.md (Variablen einfügen)");
}
