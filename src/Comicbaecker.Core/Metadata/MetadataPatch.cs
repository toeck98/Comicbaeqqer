namespace Comicbaecker.Core.Metadata;

/// <summary>
/// Explicit user edits / bulk-edit values (KI-REQ-01 step "explicit user edits – always last, always win"; replaces the
/// CLI <c>-m</c> string and the <c>REMOVE</c> sentinel, spec 01 §2.1, spec 07 §7.4). Only the listed fields are touched:
/// <list type="bullet">
/// <item><see cref="FieldsToSet"/>: the value of that field in <see cref="Values"/> replaces the target value (also null/""/0 – an explicit edit to empty is a clear).</item>
/// <item><see cref="FieldsToClear"/>: the field is cleared (null / empty collection).</item>
/// <item><see cref="ListFieldsToAppend"/>: for list/set fields, items of <see cref="Values"/> are appended (NormFold de-dup, existing spelling wins) instead of replacing (#853: replace is the default).</item>
/// </list>
/// A field must not appear in more than one of the three sets (validated by MetadataMerger.ApplyPatch).
/// </summary>
public sealed class MetadataPatch
{
    /// <summary>Carrier of the new values (only fields named in <see cref="FieldsToSet"/>/<see cref="ListFieldsToAppend"/> are read).</summary>
    public GenericMetadata Values { get; set; } = new();

    /// <summary>Fields whose value is replaced by the value in <see cref="Values"/>.</summary>
    public HashSet<MetadataField> FieldsToSet { get; set; } = [];

    /// <summary>Fields that are cleared.</summary>
    public HashSet<MetadataField> FieldsToClear { get; set; } = [];

    /// <summary>List/set fields whose items are appended instead of replaced.</summary>
    public HashSet<MetadataField> ListFieldsToAppend { get; set; } = [];

    /// <summary>True if the patch changes nothing.</summary>
    public bool IsEmpty => FieldsToSet.Count == 0 && FieldsToClear.Count == 0 && ListFieldsToAppend.Count == 0;

    /// <summary>Deep copy.</summary>
    public MetadataPatch Clone() => new()
    {
        Values = Values.Clone(),
        FieldsToSet = [.. FieldsToSet],
        FieldsToClear = [.. FieldsToClear],
        ListFieldsToAppend = [.. ListFieldsToAppend],
    };
}
