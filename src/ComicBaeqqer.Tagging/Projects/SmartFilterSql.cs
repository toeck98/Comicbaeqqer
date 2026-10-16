using System.Globalization;
using System.Text;
using ComicBaeqqer.Core.Filtering;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Tagging.Projects;

/// <summary>Result of the SQL translation of a smart project (WHERE clause on <c>metadata_index</c> plus parameters).</summary>
/// <param name="Where">SQL boolean expression (never empty).</param>
/// <param name="Parameters">Named parameters.</param>
/// <param name="Exact">True when the SQL selects exactly the matching rows; false when it is only a superset and the in-memory evaluator must filter further.</param>
internal sealed record SqlFilter(string Where, IReadOnlyList<KeyValuePair<string, object>> Parameters, bool Exact);

/// <summary>
/// Translates a <see cref="FilterExpression"/> plus scope into SQL for the metadata index (docs/plans/07 section 7.5: "Übersetzung
/// nach SQL für große Bestände"). The SQL is always a SUPERSET of the matching rows (conditions that SQLite cannot evaluate
/// identically, such as regular expressions or non-ASCII case folding, widen to "all rows"); the result is then verified with
/// <see cref="FilterEvaluator"/>. When every condition translated exactly, <see cref="SqlFilter.Exact"/> allows skipping that step.
/// </summary>
internal sealed class SmartFilterSql
{
    private readonly List<KeyValuePair<string, object>> _parameters = [];
    private readonly DateTimeOffset _now;
    private int _counter;

    private SmartFilterSql(DateTimeOffset now) => _now = now;

    /// <summary>Translates filter and scope.</summary>
    public static SqlFilter Translate(FilterExpression filter, IReadOnlyList<SmartScopeEntry> scope, DateTimeOffset now)
    {
        var translator = new SmartFilterSql(now);
        var (sql, exact) = translator.Node(filter, true);
        var scopeSql = translator.Scope(scope);
        var where = scopeSql is null ? sql : $"({scopeSql}) AND ({sql})";
        return new SqlFilter(where, translator._parameters, exact);
    }

    /// <summary>Path comparison key (same rule as the index: case folded on Windows).</summary>
    internal static string PathKey(string relativePath) => OperatingSystem.IsWindows() ? UnicodeText.CaseFold(relativePath) : relativePath;

    // ---- scope ----

    private string? Scope(IReadOnlyList<SmartScopeEntry> scope)
    {
        if (scope.Count == 0)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var entry in scope)
        {
            var root = Param(entry.RootName);
            var folder = entry.FolderPath.Replace('\\', '/').Trim('/');
            if (folder.Length == 0)
            {
                parts.Add(entry.Recursive ? $"root_name = {root}" : $"(root_name = {root} AND instr(path_key, '/') = 0)");
                continue;
            }

            var prefix = PathKey(folder) + "/";
            var len = Param(prefix.Length);
            var pre = Param(prefix);
            var inFolder = $"(root_name = {root} AND substr(path_key, 1, {len}) = {pre}";
            parts.Add(entry.Recursive ? inFolder + ")" : inFolder + $" AND instr(substr(path_key, {len} + 1), '/') = 0)");
        }

        return string.Join(" OR ", parts);
    }

    // ---- tree ----

    // Returns SQL r with { rows where (node truth == want) } ⊆ { rows where r }, exact when flagged.
    private (string Sql, bool Exact) Node(FilterExpression node, bool want)
    {
        var effective = want != node.Negate;
        if (node.Kind == FilterNodeKind.Condition)
        {
            var (sql, exact) = Condition(node);
            if (sql is null)
            {
                return ("1", false);
            }

            if (effective)
            {
                return ($"({sql})", exact);
            }

            return exact ? ($"(NOT ({sql}))", true) : ("1", false);
        }

        var children = node.Children ?? [];
        if (children.Count == 0)
        {
            return (effective ? "1" : "0", true);
        }

        var all = true;
        var parts = new List<string>(children.Count);
        var and = node.Mode == FilterGroupMode.And == effective; // AND of children(true) or AND of children(false)
        foreach (var child in children)
        {
            var (sql, exact) = Node(child, effective);
            all &= exact;
            parts.Add(sql);
        }

        return ("(" + string.Join(and ? " AND " : " OR ", parts) + ")", all);
    }

    private (string? Sql, bool Exact) Condition(FilterExpression c)
    {
        var field = c.Field!.Value;
        var op = c.Operator!.Value;
        var kind = FilterFieldInfo.Of(field).Kind;
        var (sql, exact) = kind switch
        {
            FilterValueKind.Text => TextCondition(field, op, c),
            FilterValueKind.TextList => ListCondition(field, op, c),
            FilterValueKind.Number => NumberCondition(field, op, c),
            FilterValueKind.Date => DateCondition(field, op, c),
            FilterValueKind.Bool => BoolCondition(field, op, c),
            _ => CreditCondition(op, c),
        };
        return (sql is null ? null : $"COALESCE(({sql}), 0)", exact);
    }

    // ---- text ----

    private static string? TextColumn(FilterField field) => field switch
    {
        FilterField.Series => "series",
        FilterField.Title => "title",
        FilterField.Publisher => "publisher",
        FilterField.Imprint => "imprint",
        FilterField.Language => "language",
        FilterField.AgeRating => "age_rating",
        FilterField.Format => "comic_format",
        FilterField.ArchiveFormat => "format",
        FilterField.Root => "root_name",
        FilterField.Path => "relative_path",
        FilterField.ReadErrorText => "read_error",
        _ => null,
    };

    private static bool Ascii(string text) => text.All(ch => ch < 128);

    private static string EscapeLike(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private (string? Sql, bool Exact) TextCondition(FilterField field, FilterOperator op, FilterExpression c)
    {
        var positive = op switch
        {
            FilterOperator.IsNot => FilterOperator.Is,
            FilterOperator.DoesNotContain => FilterOperator.Contains,
            FilterOperator.NotInList => FilterOperator.InList,
            _ => op,
        };
        var negated = positive != op;
        string? sql = null;

        if (field is FilterField.Extension or FilterField.FileName)
        {
            sql = FileNameCondition(field, positive, c);
        }
        else if (TextColumn(field) is { } col)
        {
            sql = positive switch
            {
                FilterOperator.IsEmpty => $"{col} IS NULL OR trim({col}) = ''",
                FilterOperator.IsNotEmpty => $"{col} IS NOT NULL AND trim({col}) <> ''",
                FilterOperator.Is when AsciiValue(c) => $"lower(trim({col})) = lower({Param(c.Value!.Trim())})",
                FilterOperator.Contains when AsciiValue(c) => $"{col} LIKE {Param("%" + EscapeLike(c.Value!.Trim()) + "%")} ESCAPE '\\'",
                FilterOperator.StartsWith when AsciiValue(c) => $"ltrim({col}) LIKE {Param(EscapeLike(c.Value!.Trim()) + "%")} ESCAPE '\\'",
                FilterOperator.EndsWith when AsciiValue(c) => $"rtrim({col}) LIKE {Param("%" + EscapeLike(c.Value!.Trim()))} ESCAPE '\\'",
                FilterOperator.InList when (c.Values ?? []).All(v => Ascii(v)) && (c.Values?.Count ?? 0) > 0 =>
                    $"lower(trim({col})) IN ({string.Join(", ", c.Values!.Select(v => "lower(" + Param(v.Trim()) + ")"))})",
                _ => null,
            };
        }

        if (sql is null)
        {
            return (null, false);
        }

        // Value-less operators on NULL columns are decided above; a negated positive operator is the plain negation.
        return negated ? ($"NOT COALESCE(({sql}), 0)", true) : (sql, true);
    }

    private static bool AsciiValue(FilterExpression c) => !string.IsNullOrWhiteSpace(c.Value) && Ascii(c.Value);

    private string? FileNameCondition(FilterField field, FilterOperator positive, FilterExpression c)
    {
        if (field == FilterField.Extension)
        {
            var values = positive switch
            {
                FilterOperator.Is when AsciiValue(c) => [c.Value!],
                FilterOperator.InList when (c.Values ?? []).Count > 0 && c.Values!.All(Ascii) => c.Values!,
                _ => null,
            };
            return values is null
                ? null
                : "(" + string.Join(" OR ", values.Select(v => $"relative_path LIKE {Param("%." + EscapeLike(v.Trim().TrimStart('.')))} ESCAPE '\\'")) + ")";
        }

        // FileName: only suffix/equality forms are cheap; everything else is verified in memory.
        return positive == FilterOperator.EndsWith && AsciiValue(c)
            ? $"relative_path LIKE {Param("%" + EscapeLike(c.Value!.Trim()))} ESCAPE '\\'"
            : null;
    }

    // ---- lists ----

    private static string? ListColumn(FilterField field) => field switch
    {
        FilterField.Genre => "genres",
        FilterField.Tags => "tags",
        FilterField.Characters => "characters",
        FilterField.Teams => "teams",
        FilterField.Locations => "locations",
        FilterField.StoryArc => "story_arcs",
        _ => null,
    };

    private (string? Sql, bool Exact) ListCondition(FilterField field, FilterOperator op, FilterExpression c)
    {
        var col = ListColumn(field)!;
        var positive = op switch
        {
            FilterOperator.IsNot => FilterOperator.Is,
            FilterOperator.DoesNotContain => FilterOperator.Contains,
            FilterOperator.NotInList => FilterOperator.InList,
            _ => op,
        };
        var negated = positive != op;
        const string Sep = "char(31)";

        string? Is(string value) => Ascii(value) ? $"instr({Sep} || lower({col}) || {Sep}, {Sep} || lower({Param(value.Trim())}) || {Sep}) > 0" : null;

        var sql = positive switch
        {
            FilterOperator.IsEmpty => $"{col} IS NULL OR {col} = ''",
            FilterOperator.IsNotEmpty => $"{col} IS NOT NULL AND {col} <> ''",
            FilterOperator.Is when AsciiValue(c) => Is(c.Value!),
            FilterOperator.Contains when AsciiValue(c) => $"{col} LIKE {Param("%" + EscapeLike(c.Value!.Trim()) + "%")} ESCAPE '\\'",
            FilterOperator.StartsWith when AsciiValue(c) =>
                $"({col} LIKE {Param(EscapeLike(c.Value!.Trim()) + "%")} ESCAPE '\\' OR {col} LIKE {Param("%\u001f" + EscapeLike(c.Value!.Trim()) + "%")} ESCAPE '\\')",
            FilterOperator.EndsWith when AsciiValue(c) =>
                $"({col} LIKE {Param("%" + EscapeLike(c.Value!.Trim()))} ESCAPE '\\' OR {col} LIKE {Param("%" + EscapeLike(c.Value!.Trim()) + "\u001f%")} ESCAPE '\\')",
            FilterOperator.InList when (c.Values?.Count ?? 0) > 0 && c.Values!.All(Ascii) => "(" + string.Join(" OR ", c.Values!.Select(v => Is(v))) + ")",
            _ => null,
        };
        if (sql is null)
        {
            return (null, false);
        }

        // Contains on a joined list is exact: the needle never contains the separator.
        return negated ? ($"NOT COALESCE(({sql}), 0)", true) : (sql, true);
    }

    // ---- credits ----

    private (string? Sql, bool Exact) CreditCondition(FilterOperator op, FilterExpression c)
    {
        const string Col = "credits";
        switch (op)
        {
            case FilterOperator.IsEmpty:
                return ($"{Col} IS NULL OR {Col} = ''", true);
            case FilterOperator.IsNotEmpty:
                return ($"{Col} IS NOT NULL AND {Col} <> ''", true);
            case FilterOperator.Regex:
                return (null, false);
        }

        var person = c.Value?.Trim() ?? "";
        var role = c.Value2?.Trim() ?? "";
        if (!Ascii(person) || !Ascii(role))
        {
            return (null, false);
        }

        if (op == FilterOperator.Is)
        {
            // Element = person + U+001E + role between U+001F separators.
            var left = person.Length > 0 ? $"char(31) || lower({Param(person)}) || char(30)" : "char(31)";
            var wrapped = $"char(31) || lower({Col}) || char(31)";
            if (person.Length > 0 && role.Length > 0)
            {
                return ($"instr({wrapped}, {left} || lower({Param(role)}) || char(31)) > 0", true);
            }

            if (person.Length > 0)
            {
                return ($"instr({wrapped}, {left}) > 0", true);
            }

            return ($"{wrapped} LIKE {Param("%\u001e" + EscapeLike(role.ToLowerInvariant()) + "\u001f%")} ESCAPE '\\'", true);
        }

        // Contains: a superset (the needle may also match inside the role text of another credit).
        var needle = person.Length > 0 ? person : role;
        return ($"{Col} LIKE {Param("%" + EscapeLike(needle) + "%")} ESCAPE '\\'", false);
    }

    // ---- numbers ----

    private static string? NumberColumn(FilterField field) => field switch
    {
        FilterField.Number => "issue_num",
        FilterField.Year => "year",
        FilterField.Month => "month",
        FilterField.PageCount => "page_count",
        FilterField.FileSize => "file_size",
        _ => null,
    };

    private (string? Sql, bool Exact) NumberCondition(FilterField field, FilterOperator op, FilterExpression c)
    {
        var col = NumberColumn(field)!;
        double Num(string? text) => FilterValues.TryParseNumber(text, out var v) ? v : double.NaN;
        switch (op)
        {
            case FilterOperator.IsEmpty:
                return ($"{col} IS NULL", true);
            case FilterOperator.IsNotEmpty:
                return ($"{col} IS NOT NULL", true);
            case FilterOperator.Is:
                return ($"abs({col} - {Param(Num(c.Value))}) < 1e-9", true);
            case FilterOperator.IsNot:
                return ($"{col} IS NULL OR abs({col} - {Param(Num(c.Value))}) >= 1e-9", true);
            case FilterOperator.GreaterThan:
                return ($"{col} > {Param(Num(c.Value))}", true);
            case FilterOperator.GreaterOrEqual:
                return ($"{col} >= {Param(Num(c.Value))}", true);
            case FilterOperator.LessThan:
                return ($"{col} < {Param(Num(c.Value))}", true);
            case FilterOperator.LessOrEqual:
                return ($"{col} <= {Param(Num(c.Value))}", true);
            case FilterOperator.Between:
                var a = Num(c.Value);
                var b = Num(c.Value2);
                return ($"{col} BETWEEN {Param(Math.Min(a, b))} AND {Param(Math.Max(a, b))}", true);
            case FilterOperator.InList:
                return ("(" + string.Join(" OR ", (c.Values ?? []).Select(v => $"abs({col} - {Param(Num(v))}) < 1e-9")) + ")", true);
            default:
                return (null, false);
        }
    }

    // ---- dates ----

    private (string? Sql, bool Exact) DateCondition(FilterField field, FilterOperator op, FilterExpression c)
    {
        var col = field == FilterField.Modified ? "mtime_utc" : "created_utc";
        string Day(string? text) => FilterValues.TryParseDate(text, out var d) ? d.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        switch (op)
        {
            case FilterOperator.IsEmpty:
                return ($"{col} IS NULL", true);
            case FilterOperator.IsNotEmpty:
                return ($"{col} IS NOT NULL", true);
            case FilterOperator.Is:
                return ($"substr({col}, 1, 10) = {Param(Day(c.Value))}", true);
            case FilterOperator.Before:
                return ($"substr({col}, 1, 10) < {Param(Day(c.Value))}", true);
            case FilterOperator.After:
                return ($"substr({col}, 1, 10) > {Param(Day(c.Value))}", true);
            case FilterOperator.Between:
                var a = Day(c.Value);
                var b = Day(c.Value2);
                var (lo, hi) = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
                return ($"substr({col}, 1, 10) BETWEEN {Param(lo)} AND {Param(hi)}", true);
            case FilterOperator.InLastDays:
                FilterValues.TryParseNumber(c.Value, out var days);
                var until = _now.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
                var from = _now.AddDays(-days).UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
                return ($"{col} >= {Param(from)} AND {col} <= {Param(until)}", true);
            default:
                return (null, false);
        }
    }

    // ---- bool ----

    private (string? Sql, bool Exact) BoolCondition(FilterField field, FilterOperator op, FilterExpression c)
    {
        var column = field switch
        {
            FilterField.HasComicInfo => "has_tags <> 0",
            FilterField.HasSourceId => "(source_issue_id IS NOT NULL AND source_issue_id <> '')",
            FilterField.ReadError => "(read_error IS NOT NULL AND read_error <> '')",
            FilterField.ReadOnly => "read_only <> 0",
            FilterField.ExtensionMismatch => "extension_mismatch <> 0",
            FilterField.HasFrontCover => "has_front_cover <> 0",
            _ => null,
        };
        if (column is null)
        {
            return (null, false);
        }

        FilterValues.TryParseBool(c.Value, out var expected);
        var wantTrue = expected != (op == FilterOperator.IsNot);
        return (wantTrue ? column : $"NOT {column}", true);
    }

    // ---- parameters ----

    private string Param(object value)
    {
        var name = "$f" + (_counter++).ToString(CultureInfo.InvariantCulture);
        _parameters.Add(new KeyValuePair<string, object>(name, value));
        return name;
    }

    /// <summary>Builds a debugging description of a SQL filter (tests).</summary>
    internal static string Describe(SqlFilter filter)
    {
        var sb = new StringBuilder(filter.Where);
        foreach (var (key, value) in filter.Parameters)
        {
            sb.Append(' ').Append(key).Append('=').Append(value);
        }

        return sb.ToString();
    }
}
