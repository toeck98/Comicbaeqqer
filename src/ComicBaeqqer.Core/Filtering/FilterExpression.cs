using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Core.Filtering;

/// <summary>Node type of a <see cref="FilterExpression"/>.</summary>
public enum FilterNodeKind
{
    /// <summary>AND / OR group of child expressions.</summary>
    Group,

    /// <summary>One condition on a field.</summary>
    Condition,
}

/// <summary>Combination of the children of a group.</summary>
public enum FilterGroupMode
{
    /// <summary>All children must match.</summary>
    And,

    /// <summary>At least one child must match.</summary>
    Or,
}

/// <summary>
/// A smart project filter (docs/plans/07 section 7.5): a tree of AND/OR groups and conditions, each node optionally negated.
/// JSON serialisable (<see cref="ToJson"/> / <see cref="FromJson"/>); evaluated by <see cref="FilterEvaluator"/>. An empty group
/// matches everything.
/// </summary>
public sealed record FilterExpression
{
    /// <summary>Maximum nesting depth accepted by <see cref="Validate"/>.</summary>
    public const int MaxDepth = 16;

    /// <summary>Maximum number of nodes accepted by <see cref="Validate"/>.</summary>
    public const int MaxNodes = 500;

    /// <summary>Regular expression timeout (protects against catastrophic backtracking).</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 64,
    };

    /// <summary>Group or condition.</summary>
    public FilterNodeKind Kind { get; init; } = FilterNodeKind.Group;

    /// <summary>The node result is negated (NOT).</summary>
    public bool Negate { get; init; }

    /// <summary>Group combination (groups only).</summary>
    public FilterGroupMode Mode { get; init; } = FilterGroupMode.And;

    /// <summary>Children (groups only).</summary>
    public IReadOnlyList<FilterExpression> Children { get; init; } = [];

    /// <summary>Field (conditions only).</summary>
    public FilterField? Field { get; init; }

    /// <summary>Operator (conditions only).</summary>
    public FilterOperator? Operator { get; init; }

    /// <summary>First operand (text, number, date, "true"/"false", regex pattern, days).</summary>
    public string? Value { get; init; }

    /// <summary>Second operand (<see cref="FilterOperator.Between"/>; the role of <see cref="FilterField.Contributor"/>).</summary>
    public string? Value2 { get; init; }

    /// <summary>List operand (<see cref="FilterOperator.InList"/>, <see cref="FilterOperator.NotInList"/>).</summary>
    public IReadOnlyList<string>? Values { get; init; }

    /// <summary>The always-true expression (empty AND group).</summary>
    public static FilterExpression Everything { get; } = new();

    /// <summary>AND group.</summary>
    public static FilterExpression And(params FilterExpression[] children) => new() { Mode = FilterGroupMode.And, Children = children };

    /// <summary>OR group.</summary>
    public static FilterExpression Or(params FilterExpression[] children) => new() { Mode = FilterGroupMode.Or, Children = children };

    /// <summary>Negation of <paramref name="inner"/>.</summary>
    public static FilterExpression Not(FilterExpression inner) => inner with { Negate = !inner.Negate };

    /// <summary>A condition.</summary>
    public static FilterExpression Condition(FilterField field, FilterOperator op, string? value = null, string? value2 = null, IReadOnlyList<string>? values = null) =>
        new() { Kind = FilterNodeKind.Condition, Field = field, Operator = op, Value = value, Value2 = value2, Values = values };

    /// <summary>Serialises to JSON (stable camelCase, enums as names).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Parses a filter; throws <see cref="FormatException"/> for malformed JSON and <see cref="ArgumentException"/> for an invalid filter.</summary>
    public static FilterExpression FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        FilterExpression? expression;
        try
        {
            expression = JsonSerializer.Deserialize<FilterExpression>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The filter JSON is malformed: " + ex.Message, ex);
        }

        if (expression is null)
        {
            throw new FormatException("The filter JSON is empty.");
        }

        var errors = expression.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException("Invalid filter: " + string.Join("; ", errors), nameof(json));
        }

        return expression;
    }

    /// <summary>Returns all problems of this filter (empty = valid): unknown field/operator combinations, missing or malformed operands, invalid regular expressions, too deep or too large trees.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        var nodes = 0;
        Walk(this, 1, errors, ref nodes);
        return errors;
    }

    /// <summary>Whether any condition of the tree tests <paramref name="field"/>.</summary>
    public bool UsesField(FilterField field) =>
        Kind == FilterNodeKind.Condition ? Field == field : (Children ?? []).Any(c => c is not null && c.UsesField(field));

    /// <summary>Whether <see cref="Validate"/> reports no problem.</summary>
    public bool IsValid => Validate().Count == 0;

    private static void Walk(FilterExpression node, int depth, List<string> errors, ref int nodes)
    {
        nodes++;
        if (depth > MaxDepth)
        {
            errors.Add($"The filter is nested deeper than {MaxDepth} levels.");
            return;
        }

        if (nodes > MaxNodes)
        {
            if (nodes == MaxNodes + 1)
            {
                errors.Add($"The filter has more than {MaxNodes} nodes.");
            }

            return;
        }

        if (node.Kind == FilterNodeKind.Group)
        {
            foreach (var child in node.Children ?? [])
            {
                if (child is null)
                {
                    errors.Add("A group contains an empty child.");
                    continue;
                }

                Walk(child, depth + 1, errors, ref nodes);
            }

            return;
        }

        CheckCondition(node, errors);
    }

    private static void CheckCondition(FilterExpression c, List<string> errors)
    {
        if (c.Field is not { } field || !Enum.IsDefined(field))
        {
            errors.Add("A condition has no valid field.");
            return;
        }

        if (c.Operator is not { } op || !Enum.IsDefined(op))
        {
            errors.Add($"The condition on {field} has no valid operator.");
            return;
        }

        var info = FilterFieldInfo.Of(field);
        if (!info.Operators.Contains(op))
        {
            errors.Add($"Operator {op} is not applicable to {field}.");
            return;
        }

        var prefix = $"{field} {op}: ";
        switch (op)
        {
            case FilterOperator.IsEmpty or FilterOperator.IsNotEmpty:
                return;
            case FilterOperator.InList or FilterOperator.NotInList:
                if (c.Values is not { Count: > 0 } || c.Values.Any(string.IsNullOrWhiteSpace))
                {
                    errors.Add(prefix + "a list of non-empty values is required.");
                    return;
                }

                foreach (var v in c.Values)
                {
                    CheckOperand(info.Kind, v, prefix, errors);
                }

                return;
            case FilterOperator.Between:
                if (string.IsNullOrWhiteSpace(c.Value) || string.IsNullOrWhiteSpace(c.Value2))
                {
                    errors.Add(prefix + "two values are required.");
                    return;
                }

                CheckOperand(info.Kind, c.Value, prefix, errors);
                CheckOperand(info.Kind, c.Value2, prefix, errors);
                return;
            case FilterOperator.InLastDays:
                if (!FilterValues.TryParseNumber(c.Value, out var days) || days < 0)
                {
                    errors.Add(prefix + "a non-negative number of days is required.");
                }

                return;
        }

        if (info.Kind == FilterValueKind.Credits)
        {
            if (string.IsNullOrWhiteSpace(c.Value) && string.IsNullOrWhiteSpace(c.Value2))
            {
                errors.Add(prefix + "a person or a role is required.");
            }
            else if (op == FilterOperator.Regex && !string.IsNullOrWhiteSpace(c.Value))
            {
                CheckRegex(c.Value, prefix, errors);
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(c.Value))
        {
            errors.Add(prefix + "a value is required.");
            return;
        }

        if (op == FilterOperator.Regex)
        {
            CheckRegex(c.Value!, prefix, errors);
            return;
        }

        CheckOperand(info.Kind, c.Value, prefix, errors);
    }

    private static void CheckOperand(FilterValueKind kind, string? value, string prefix, List<string> errors)
    {
        switch (kind)
        {
            case FilterValueKind.Number when !FilterValues.TryParseNumber(value, out _):
                errors.Add(prefix + $"'{value}' is not a number.");
                break;
            case FilterValueKind.Date when !FilterValues.TryParseDate(value, out _):
                errors.Add(prefix + $"'{value}' is not a date (yyyy-MM-dd).");
                break;
            case FilterValueKind.Bool when !FilterValues.TryParseBool(value, out _):
                errors.Add(prefix + $"'{value}' is not true or false.");
                break;
        }
    }

    private static void CheckRegex(string pattern, string prefix, List<string> errors)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            errors.Add(prefix + "invalid regular expression: " + ex.Message);
        }
    }
}

/// <summary>Operand parsing shared by the evaluator and the SQL translation (always culture-invariant).</summary>
public static class FilterValues
{
    /// <summary>Parses a number (invariant, '.' or ',' decimal separator).</summary>
    public static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = text.Trim().Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    /// <summary>Parses a UTC date (yyyy-MM-dd or full ISO-8601; a date without time means 00:00 UTC).</summary>
    public static bool TryParseDate(string? text, out DateTimeOffset value)
    {
        value = default;
        return !string.IsNullOrWhiteSpace(text) &&
            DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
    }

    /// <summary>Parses "true"/"false" (also 1/0, yes/no).</summary>
    public static bool TryParseBool(string? text, out bool value)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "true" or "1" or "yes" or "ja":
                value = true;
                return true;
            case "false" or "0" or "no" or "nein":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }
}
