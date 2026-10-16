using System.Globalization;
using ComicBaeqqer.Core.Filtering;

namespace ComicBaeqqer.Web.Services.Projects;

/// <summary>How many operand inputs an operator needs in the filter editor.</summary>
public enum OperandShape
{
    /// <summary>No operand (leer / nicht leer).</summary>
    None,

    /// <summary>One text input.</summary>
    Single,

    /// <summary>Two inputs (zwischen).</summary>
    Two,

    /// <summary>Several values separated by ';'.</summary>
    List,

    /// <summary>A true/false choice.</summary>
    Bool,

    /// <summary>Contributor: person and role.</summary>
    Credit,
}

/// <summary>German labels of the filter editor (UI texts; the model itself stays English).</summary>
public static class FilterLabels
{
    private static readonly Dictionary<FilterField, string> Fields = new()
    {
        [FilterField.Series] = "Serie",
        [FilterField.Number] = "Nummer",
        [FilterField.Title] = "Titel",
        [FilterField.Year] = "Jahr",
        [FilterField.Month] = "Monat",
        [FilterField.Publisher] = "Verlag",
        [FilterField.Imprint] = "Imprint",
        [FilterField.Genre] = "Genre",
        [FilterField.Tags] = "Tags",
        [FilterField.Characters] = "Charaktere",
        [FilterField.Teams] = "Teams",
        [FilterField.Locations] = "Orte",
        [FilterField.StoryArc] = "Story-Arc",
        [FilterField.Contributor] = "Mitwirkende",
        [FilterField.Language] = "Sprache",
        [FilterField.AgeRating] = "Altersfreigabe",
        [FilterField.Format] = "Format",
        [FilterField.PageCount] = "Seitenzahl",
        [FilterField.FileSize] = "Dateigröße (MB)",
        [FilterField.ArchiveFormat] = "Dateiformat (Zip, Rar, SevenZip, Tar, Folder)",
        [FilterField.Extension] = "Endung (ohne Punkt)",
        [FilterField.FileName] = "Dateiname",
        [FilterField.HasComicInfo] = "Hat ComicInfo",
        [FilterField.HasSourceId] = "Hat Comic-Vine-ID",
        [FilterField.Root] = "Freigabe",
        [FilterField.Path] = "Ordner/Pfad",
        [FilterField.Modified] = "Geändert am",
        [FilterField.Added] = "Hinzugefügt am",
        [FilterField.LastStatus] = "Status der letzten Aktion",
        [FilterField.ReadError] = "Lesefehler",
        [FilterField.ReadErrorText] = "Text des Lesefehlers",
        [FilterField.ReadOnly] = "Nur lesbar",
        [FilterField.ExtensionMismatch] = "Endung passt nicht zum Inhalt",
        [FilterField.HasFrontCover] = "Hat Titelseiten-Typ",
    };

    private static readonly Dictionary<FilterOperator, string> Operators = new()
    {
        [FilterOperator.Is] = "ist",
        [FilterOperator.IsNot] = "ist nicht",
        [FilterOperator.Contains] = "enthält",
        [FilterOperator.DoesNotContain] = "enthält nicht",
        [FilterOperator.StartsWith] = "beginnt mit",
        [FilterOperator.EndsWith] = "endet mit",
        [FilterOperator.Regex] = "passt auf regulären Ausdruck",
        [FilterOperator.InList] = "ist eines von",
        [FilterOperator.NotInList] = "ist keines von",
        [FilterOperator.GreaterThan] = "größer als",
        [FilterOperator.GreaterOrEqual] = "größer oder gleich",
        [FilterOperator.LessThan] = "kleiner als",
        [FilterOperator.LessOrEqual] = "kleiner oder gleich",
        [FilterOperator.Between] = "zwischen",
        [FilterOperator.IsEmpty] = "ist leer",
        [FilterOperator.IsNotEmpty] = "ist nicht leer",
        [FilterOperator.Before] = "vor",
        [FilterOperator.After] = "nach",
        [FilterOperator.InLastDays] = "in den letzten (Tagen)",
    };

    /// <summary>German name of a field.</summary>
    public static string Field(FilterField field) => Fields.TryGetValue(field, out var text) ? text : field.ToString();

    /// <summary>German name of an operator.</summary>
    public static string Operator(FilterOperator op) => Operators.TryGetValue(op, out var text) ? text : op.ToString();

    /// <summary>Operator text for a field (bool fields read "ist ja/nein"; credits "ist/enthält").</summary>
    public static string Operator(FilterField field, FilterOperator op) => op switch
    {
        FilterOperator.Is when FilterFieldInfo.Of(field).Kind == FilterValueKind.Bool => "ist",
        _ => Operator(op),
    };

    /// <summary>Fields usable for sorting and grouping.</summary>
    public static IReadOnlyList<FilterField> SortableFields { get; } = [.. FilterFieldInfo.All.Where(i => SmartProjectDefinition.IsSortable(i.Field)).Select(i => i.Field)];
}

/// <summary>Mutable editor model of one filter node (group or condition); converts from/to <see cref="FilterExpression"/>.</summary>
public sealed class FilterNodeModel
{
    private const double MegaByte = 1024d * 1024d;

    /// <summary>Group or condition.</summary>
    public FilterNodeKind Kind { get; set; } = FilterNodeKind.Condition;

    /// <summary>"nicht" – the node result is inverted.</summary>
    public bool Negate { get; set; }

    /// <summary>"alle" (AND) or "mindestens eine" (OR).</summary>
    public FilterGroupMode Mode { get; set; } = FilterGroupMode.And;

    /// <summary>Children of a group.</summary>
    public List<FilterNodeModel> Children { get; } = [];

    /// <summary>Field of a condition.</summary>
    public FilterField Field { get; set; } = FilterField.Series;

    /// <summary>Operator of a condition.</summary>
    public FilterOperator Operator { get; set; } = FilterOperator.Contains;

    /// <summary>First operand (file size in MB).</summary>
    public string Value { get; set; } = "";

    /// <summary>Second operand (contributor role).</summary>
    public string Value2 { get; set; } = "";

    /// <summary>List operand, values separated by ';'.</summary>
    public string ValuesText { get; set; } = "";

    /// <summary>Kind and operators of the current field.</summary>
    public FilterFieldInfo Info => FilterFieldInfo.Of(Field);

    /// <summary>The operand inputs the current operator needs.</summary>
    public OperandShape Shape
    {
        get
        {
            if (Info.Kind == FilterValueKind.Bool)
            {
                return OperandShape.Bool;
            }

            if (Info.Kind == FilterValueKind.Credits && Operator is not (FilterOperator.IsEmpty or FilterOperator.IsNotEmpty))
            {
                return OperandShape.Credit;
            }

            return Operator switch
            {
                FilterOperator.IsEmpty or FilterOperator.IsNotEmpty => OperandShape.None,
                FilterOperator.Between => OperandShape.Two,
                FilterOperator.InList or FilterOperator.NotInList => OperandShape.List,
                _ => OperandShape.Single,
            };
        }
    }

    /// <summary>HTML input type for the operand inputs.</summary>
    public string InputType => Info.Kind switch
    {
        FilterValueKind.Number => "number",
        FilterValueKind.Date when Operator != FilterOperator.InLastDays => "date",
        _ => Operator == FilterOperator.InLastDays ? "number" : "text",
    };

    /// <summary>A new empty AND group.</summary>
    public static FilterNodeModel NewGroup() => new() { Kind = FilterNodeKind.Group };

    /// <summary>A new condition with sensible defaults (Serie enthält …).</summary>
    public static FilterNodeModel NewCondition() => new();

    /// <summary>Changes the field and keeps the operator when it still applies.</summary>
    public void SetField(FilterField field)
    {
        Field = field;
        if (!Info.Operators.Contains(Operator))
        {
            Operator = Info.Kind switch
            {
                FilterValueKind.Bool or FilterValueKind.Date => FilterOperator.Is,
                FilterValueKind.Number => FilterOperator.Is,
                FilterValueKind.Credits => FilterOperator.Contains,
                _ => FilterOperator.Contains,
            };
        }

        Value = Info.Kind == FilterValueKind.Bool ? "true" : "";
        Value2 = "";
        ValuesText = "";
    }

    /// <summary>Changes the operator and clears operands that no longer apply.</summary>
    public void SetOperator(FilterOperator op)
    {
        Operator = op;
        if (Shape == OperandShape.None)
        {
            Value = "";
            Value2 = "";
            ValuesText = "";
        }
    }

    /// <summary>Builds the editor model of an expression.</summary>
    public static FilterNodeModel FromExpression(FilterExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var model = new FilterNodeModel { Kind = expression.Kind, Negate = expression.Negate, Mode = expression.Mode };
        if (expression.Kind == FilterNodeKind.Group)
        {
            model.Children.AddRange((expression.Children ?? []).Select(FromExpression));
            return model;
        }

        model.Field = expression.Field ?? FilterField.Series;
        model.Operator = expression.Operator ?? FilterOperator.Contains;
        var scale = model.Field == FilterField.FileSize ? MegaByte : 1d;
        model.Value = FromStored(expression.Value, scale);
        model.Value2 = model.Field == FilterField.Contributor ? expression.Value2 ?? "" : FromStored(expression.Value2, scale);
        model.ValuesText = string.Join("; ", (expression.Values ?? []).Select(v => FromStored(v, scale)));
        return model;
    }

    /// <summary>Builds the expression (not validated; see <see cref="FilterExpression.Validate"/>).</summary>
    public FilterExpression ToExpression()
    {
        if (Kind == FilterNodeKind.Group)
        {
            return new FilterExpression { Kind = FilterNodeKind.Group, Negate = Negate, Mode = Mode, Children = [.. Children.Select(c => c.ToExpression())] };
        }

        var scale = Field == FilterField.FileSize ? MegaByte : 1d;
        var shape = Shape;
        var values = shape == OperandShape.List
            ? ValuesText.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(v => ToStored(v, scale)).ToList()
            : null;
        return new FilterExpression
        {
            Kind = FilterNodeKind.Condition,
            Negate = Negate,
            Field = Field,
            Operator = Operator,
            Value = shape is OperandShape.None or OperandShape.List ? null : EmptyToNull(ToStored(Value, scale)),
            Value2 = shape == OperandShape.Credit ? EmptyToNull(Value2.Trim())
                : shape == OperandShape.Two ? EmptyToNull(ToStored(Value2, scale)) : null,
            Values = values,
        };
    }

    private static string? EmptyToNull(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string FromStored(string? text, double scale)
    {
        if (text is null)
        {
            return "";
        }

        if (scale != 1d && FilterValues.TryParseNumber(text, out var bytes))
        {
            return Math.Round(bytes / scale, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }

        return text;
    }

    private static string ToStored(string text, double scale)
    {
        var trimmed = text.Trim();
        if (scale != 1d && FilterValues.TryParseNumber(trimmed, out var value))
        {
            return Math.Round(value * scale).ToString("0", CultureInfo.InvariantCulture);
        }

        return trimmed;
    }
}

/// <summary>One scope row of the editor.</summary>
public sealed class ScopeRowModel
{
    /// <summary>Root (share) name.</summary>
    public string RootName { get; set; } = "";

    /// <summary>Folder below the root ("" = the whole root).</summary>
    public string FolderPath { get; set; } = "";

    /// <summary>Include sub folders.</summary>
    public bool Recursive { get; set; } = true;
}

/// <summary>One sort row of the editor.</summary>
public sealed class SortRowModel
{
    /// <summary>Sort field.</summary>
    public FilterField Field { get; set; } = FilterField.Series;

    /// <summary>Descending order.</summary>
    public bool Descending { get; set; }
}

/// <summary>Editor model of a whole smart project definition (name, filter tree, scope, sort, grouping).</summary>
public sealed class SmartProjectEditModel
{
    /// <summary>Project name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Description.</summary>
    public string Description { get; set; } = "";

    /// <summary>Root group of the filter.</summary>
    public FilterNodeModel Root { get; set; } = FilterNodeModel.NewGroup();

    /// <summary>Scope rows; none = all shares.</summary>
    public List<ScopeRowModel> Scope { get; } = [];

    /// <summary>Sort rows; none = Serie, Nummer, Jahr.</summary>
    public List<SortRowModel> Sort { get; } = [];

    /// <summary>Grouping field.</summary>
    public FilterField? GroupBy { get; set; }

    /// <summary>Creates the model of an existing definition.</summary>
    public static SmartProjectEditModel From(string name, string? description, SmartProjectDefinition definition)
    {
        var model = new SmartProjectEditModel { Name = name, Description = description ?? "", GroupBy = definition.GroupBy };
        model.Root = RootOf(definition.Filter);
        model.Scope.AddRange(definition.Scope.Select(s => new ScopeRowModel { RootName = s.RootName, FolderPath = s.FolderPath, Recursive = s.Recursive }));
        model.Sort.AddRange(definition.Sort.Select(s => new SortRowModel { Field = s.Field, Descending = s.Descending }));
        return model;
    }

    /// <summary>Replaces the filter by a preset (the quality checks of section 7.4).</summary>
    public void ApplyPreset(FilterPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Root = RootOf(preset.Filter);
    }

    /// <summary>The definition the editor currently describes (unvalidated).</summary>
    public SmartProjectDefinition ToDefinition() => new()
    {
        Filter = Root.ToExpression(),
        Scope = [.. Scope.Where(s => !string.IsNullOrWhiteSpace(s.RootName)).Select(s => new SmartScopeEntry(s.RootName.Trim(), s.FolderPath.Trim().Replace('\\', '/').Trim('/'), s.Recursive))],
        Sort = [.. Sort.Select(s => new SmartSortKey(s.Field, s.Descending))],
        GroupBy = GroupBy,
    };

    private static FilterNodeModel RootOf(FilterExpression filter)
    {
        var model = FilterNodeModel.FromExpression(filter);
        if (model.Kind == FilterNodeKind.Group)
        {
            return model;
        }

        var root = FilterNodeModel.NewGroup();
        root.Children.Add(model);
        return root;
    }
}
