using System.Text.Json;
using System.Text.Json.Serialization;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Core.Filtering;

/// <summary>One scope entry of a smart project: a root (whole share) or a folder of a root.</summary>
/// <param name="RootName">Root (share) name.</param>
/// <param name="FolderPath">Root-relative folder path with '/' ("" = the whole root).</param>
/// <param name="Recursive">Include sub folders.</param>
public sealed record SmartScopeEntry(string RootName, string FolderPath = "", bool Recursive = true);

/// <summary>Sort key of a smart project.</summary>
/// <param name="Field">Field (list and credit fields are not sortable).</param>
/// <param name="Descending">Descending order.</param>
public sealed record SmartSortKey(FilterField Field, bool Descending = false);

/// <summary>
/// Everything stored in <c>projects.filter_json</c> of a smart project (docs/plans/07 section 7.5): filter, scope (empty = all
/// roots), sort keys (natural sorting of text, numeric issue numbers) and an optional grouping field.
/// </summary>
public sealed record SmartProjectDefinition
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 64,
    };

    /// <summary>The default sort: series, issue number, year.</summary>
    public static IReadOnlyList<SmartSortKey> DefaultSort { get; } =
        [new(FilterField.Series), new(FilterField.Number), new(FilterField.Year)];

    /// <summary>Filter.</summary>
    public FilterExpression Filter { get; init; } = FilterExpression.Everything;

    /// <summary>Scope entries; empty = all roots.</summary>
    public IReadOnlyList<SmartScopeEntry> Scope { get; init; } = [];

    /// <summary>Sort keys; empty = <see cref="DefaultSort"/>.</summary>
    public IReadOnlyList<SmartSortKey> Sort { get; init; } = [];

    /// <summary>Optional grouping field (hits are ordered by it first).</summary>
    public FilterField? GroupBy { get; init; }

    /// <summary>Problems of the definition (empty = valid).</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>(Filter?.Validate() ?? ["The filter is missing."]);
        foreach (var key in Sort ?? [])
        {
            if (!IsSortable(key.Field))
            {
                errors.Add($"Field {key.Field} cannot be used for sorting.");
            }
        }

        if (GroupBy is { } group && !IsSortable(group))
        {
            errors.Add($"Field {group} cannot be used for grouping.");
        }

        foreach (var entry in Scope ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry?.RootName))
            {
                errors.Add("A scope entry has no root name.");
            }
        }

        return errors;
    }

    /// <summary>Whether a field can be sorted/grouped (single valued).</summary>
    public static bool IsSortable(FilterField field) =>
        FilterFieldInfo.Of(field).Kind is not (FilterValueKind.TextList or FilterValueKind.Credits);

    /// <summary>Serialises to JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Parses and validates; throws <see cref="FormatException"/> / <see cref="ArgumentException"/> like <see cref="FilterExpression.FromJson"/>.</summary>
    public static SmartProjectDefinition FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        SmartProjectDefinition? definition;
        try
        {
            definition = JsonSerializer.Deserialize<SmartProjectDefinition>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The smart project definition is malformed: " + ex.Message, ex);
        }

        if (definition is null)
        {
            throw new FormatException("The smart project definition is empty.");
        }

        var errors = definition.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException("Invalid smart project definition: " + string.Join("; ", errors), nameof(json));
        }

        return definition;
    }
}

/// <summary>Sorts <see cref="FilterItem"/>s by a smart project's group and sort keys.</summary>
public static class SmartProjectSorter
{
    /// <summary>Builds the comparer: group field first, then the sort keys (default when none), finally path as a stable tie-break. Empty values sort last.</summary>
    public static IComparer<FilterItem> CreateComparer(SmartProjectDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var keys = new List<SmartSortKey>();
        if (definition.GroupBy is { } group)
        {
            keys.Add(new SmartSortKey(group));
        }

        keys.AddRange(definition.Sort.Count > 0 ? definition.Sort : SmartProjectDefinition.DefaultSort);
        return new KeyComparer(keys);
    }

    /// <summary>The grouping label of an item (null without grouping; "" for an empty value).</summary>
    public static string? GroupKey(SmartProjectDefinition definition, FilterItem item)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(item);
        return definition.GroupBy is { } group ? Text(item, group) ?? "" : null;
    }

    private static string? Text(FilterItem i, FilterField field) => field switch
    {
        FilterField.Series => i.Series,
        FilterField.Title => i.Title,
        FilterField.Publisher => i.Publisher,
        FilterField.Imprint => i.Imprint,
        FilterField.Language => i.Language,
        FilterField.AgeRating => i.AgeRating,
        FilterField.Format => i.Format,
        FilterField.ArchiveFormat => i.ArchiveFormat,
        FilterField.Extension => i.Extension,
        FilterField.FileName => i.FileName,
        FilterField.Root => i.Root,
        FilterField.Path => i.Path,
        FilterField.LastStatus => i.LastStatus,
        FilterField.ReadErrorText => i.ReadError,
        FilterField.Number => i.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        FilterField.Year => i.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        FilterField.Month => i.Month?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        FilterField.PageCount => i.PageCount?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        FilterField.FileSize => i.FileSize?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        FilterField.Modified => i.Modified?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        FilterField.Added => i.Added?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        FilterField.HasComicInfo => i.HasComicInfo.ToString(),
        FilterField.HasSourceId => i.HasSourceId.ToString(),
        FilterField.ReadError => (!string.IsNullOrEmpty(i.ReadError)).ToString(),
        FilterField.ReadOnly => i.ReadOnly.ToString(),
        FilterField.ExtensionMismatch => i.ExtensionMismatch.ToString(),
        FilterField.HasFrontCover => i.HasFrontCover.ToString(),
        _ => null,
    };

    private static double? Num(FilterItem i, FilterField field) => field switch
    {
        FilterField.Number => i.Number,
        FilterField.Year => i.Year,
        FilterField.Month => i.Month,
        FilterField.PageCount => i.PageCount,
        FilterField.FileSize => i.FileSize,
        FilterField.Modified => i.Modified?.UtcTicks,
        FilterField.Added => i.Added?.UtcTicks,
        _ => null,
    };

    private sealed class KeyComparer(IReadOnlyList<SmartSortKey> keys) : IComparer<FilterItem>
    {
        public int Compare(FilterItem? x, FilterItem? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null || y is null)
            {
                return x is null ? 1 : -1;
            }

            foreach (var key in keys)
            {
                var c = CompareField(x, y, key.Field, key.Descending);
                if (c != 0)
                {
                    return c;
                }
            }

            return NaturalPathComparer.CompareNatural(x.Path, y.Path);
        }

        private static int CompareField(FilterItem x, FilterItem y, FilterField field, bool descending)
        {
            var kind = FilterFieldInfo.Of(field).Kind;
            int result;
            if (kind is FilterValueKind.Number or FilterValueKind.Date)
            {
                var a = Num(x, field);
                var b = Num(y, field);
                if (a is null || b is null)
                {
                    // Empty values always sort last, independent of the direction.
                    return a is null && b is null ? 0 : a is null ? 1 : -1;
                }

                result = a.Value.CompareTo(b.Value);
            }
            else
            {
                var a = SmartProjectSorter.Text(x, field);
                var b = SmartProjectSorter.Text(y, field);
                var aEmpty = string.IsNullOrWhiteSpace(a);
                var bEmpty = string.IsNullOrWhiteSpace(b);
                if (aEmpty || bEmpty)
                {
                    return aEmpty && bEmpty ? 0 : aEmpty ? 1 : -1;
                }

                result = NaturalPathComparer.CompareNatural(a, b);
            }

            return descending ? -result : result;
        }
    }
}
