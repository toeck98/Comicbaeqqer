using ComicBaeqqer.Core.Metadata;

namespace ComicBaeqqer.Core.Tags;

/// <summary>Which values a target format cannot store (copy hints between tag formats, plan 09 9.3).</summary>
public static class FormatCompatibility
{
    /// <summary>
    /// Labels of the fields that <paramref name="metadata"/> has a value for but <paramref name="target"/> cannot store
    /// (<see cref="IMetadataFormat.SupportedFields"/>), in field order. Empty when everything fits.
    /// </summary>
    public static IReadOnlyList<string> FieldsNotStoredBy(IMetadataFormat target, GenericMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(metadata);
        var empty = new GenericMetadata();
        var result = new List<string>();
        foreach (var ops in MetadataFieldOps.All)
        {
            if (!target.SupportedFields.Contains(ops.Field) && !ops.Equal(metadata, empty))
            {
                result.Add(MetadataFieldInfo.Get(ops.Field).Label);
            }
        }

        return result;
    }
}
