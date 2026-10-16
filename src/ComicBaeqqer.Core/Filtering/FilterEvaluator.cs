using System.Globalization;
using System.Text.RegularExpressions;

namespace ComicBaeqqer.Core.Filtering;

/// <summary>
/// Pure evaluator of <see cref="FilterExpression"/> over <see cref="FilterItem"/> values (no I/O). Text comparisons are
/// ordinal and case-insensitive, regular expressions run with <see cref="FilterExpression.RegexTimeout"/> (a timeout counts as
/// "no match"). Compile once with <see cref="Compile"/>, evaluate many items.
/// </summary>
public static class FilterEvaluator
{
    /// <summary>Compiles a filter; throws <see cref="ArgumentException"/> when <see cref="FilterExpression.Validate"/> reports problems.</summary>
    public static CompiledFilter Compile(FilterExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var errors = expression.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException("Invalid filter: " + string.Join("; ", errors), nameof(expression));
        }

        return new CompiledFilter(Build(expression));
    }

    /// <summary>One-shot evaluation (compiles every call; use <see cref="Compile"/> for many items).</summary>
    public static bool Matches(FilterExpression expression, FilterItem item, DateTimeOffset now) => Compile(expression).Matches(item, now);

    private static Func<FilterItem, DateTimeOffset, bool> Build(FilterExpression node)
    {
        Func<FilterItem, DateTimeOffset, bool> core;
        if (node.Kind == FilterNodeKind.Group)
        {
            var children = (node.Children ?? []).Select(Build).ToArray();
            if (children.Length == 0)
            {
                core = static (_, _) => true;
            }
            else if (node.Mode == FilterGroupMode.And)
            {
                core = (item, now) =>
                {
                    foreach (var child in children)
                    {
                        if (!child(item, now))
                        {
                            return false;
                        }
                    }

                    return true;
                };
            }
            else
            {
                core = (item, now) =>
                {
                    foreach (var child in children)
                    {
                        if (child(item, now))
                        {
                            return true;
                        }
                    }

                    return false;
                };
            }
        }
        else
        {
            core = BuildCondition(node);
        }

        if (!node.Negate)
        {
            return core;
        }

        return (item, now) => !core(item, now);
    }

    private static Func<FilterItem, DateTimeOffset, bool> BuildCondition(FilterExpression c)
    {
        var field = c.Field!.Value;
        var op = c.Operator!.Value;
        var kind = FilterFieldInfo.Of(field).Kind;
        return kind switch
        {
            FilterValueKind.Text or FilterValueKind.TextList => BuildText(field, op, c),
            FilterValueKind.Number => BuildNumber(field, op, c),
            FilterValueKind.Date => BuildDate(field, op, c),
            FilterValueKind.Bool => BuildBool(field, op, c),
            _ => BuildCredits(op, c),
        };
    }

    // ---- text ----

    private static Func<FilterItem, DateTimeOffset, bool> BuildText(FilterField field, FilterOperator op, FilterExpression c)
    {
        var positive = Positive(op);
        var test = TextTest(positive, c);
        var negated = op is FilterOperator.IsNot or FilterOperator.DoesNotContain or FilterOperator.NotInList;
        if (positive == FilterOperator.IsEmpty)
        {
            return (item, _) => !HasText(item, field);
        }

        if (positive == FilterOperator.IsNotEmpty)
        {
            return (item, _) => HasText(item, field);
        }

        return (item, _) =>
        {
            var any = false;
            foreach (var text in TextsOf(item, field))
            {
                if (test(text))
                {
                    any = true;
                    break;
                }
            }

            return any != negated;
        };
    }

    private static FilterOperator Positive(FilterOperator op) => op switch
    {
        FilterOperator.IsNot => FilterOperator.Is,
        FilterOperator.DoesNotContain => FilterOperator.Contains,
        FilterOperator.NotInList => FilterOperator.InList,
        _ => op,
    };

    private static Func<string, bool> TextTest(FilterOperator positive, FilterExpression c)
    {
        var value = c.Value?.Trim() ?? "";
        switch (positive)
        {
            case FilterOperator.Is:
                return t => string.Equals(t.Trim(), value, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.Contains:
                return t => t.Contains(value, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.StartsWith:
                return t => t.TrimStart().StartsWith(value, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.EndsWith:
                return t => t.TrimEnd().EndsWith(value, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.Regex:
                return RegexTest(c.Value!);
            case FilterOperator.InList:
                var set = new HashSet<string>((c.Values ?? []).Select(v => v.Trim()), StringComparer.OrdinalIgnoreCase);
                return t => set.Contains(t.Trim());
            default:
                return static _ => false;
        }
    }

    private static Func<string, bool> RegexTest(string pattern)
    {
        var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, FilterExpression.RegexTimeout);
        return text =>
        {
            try
            {
                return regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        };
    }

    private static bool HasText(FilterItem item, FilterField field)
    {
        foreach (var _ in TextsOf(item, field))
        {
            return true;
        }

        return false;
    }

    private static IEnumerable<string> TextsOf(FilterItem i, FilterField field)
    {
        switch (field)
        {
            case FilterField.Genre:
                return NonBlank(i.Genres);
            case FilterField.Tags:
                return NonBlank(i.Tags);
            case FilterField.Characters:
                return NonBlank(i.Characters);
            case FilterField.Teams:
                return NonBlank(i.Teams);
            case FilterField.Locations:
                return NonBlank(i.Locations);
            case FilterField.StoryArc:
                return NonBlank(i.StoryArcs);
        }

        var single = field switch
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
            _ => null,
        };
        return string.IsNullOrWhiteSpace(single) ? [] : [single];
    }

    private static IEnumerable<string> NonBlank(IReadOnlyList<string> list)
    {
        if (list.Count == 0)
        {
            return [];
        }

        return list.Where(s => !string.IsNullOrWhiteSpace(s));
    }

    // ---- numbers ----

    private static Func<FilterItem, DateTimeOffset, bool> BuildNumber(FilterField field, FilterOperator op, FilterExpression c)
    {
        double Parse(string? text) => FilterValues.TryParseNumber(text, out var v) ? v : double.NaN;
        var a = Parse(c.Value);
        var b = Parse(c.Value2);
        var list = (c.Values ?? []).Select(Parse).ToArray();
        const double Eps = 1e-9;

        return (item, _) =>
        {
            var v = NumberOf(item, field);
            switch (op)
            {
                case FilterOperator.IsEmpty:
                    return v is null;
                case FilterOperator.IsNotEmpty:
                    return v is not null;
                case FilterOperator.IsNot:
                    return v is null || Math.Abs(v.Value - a) >= Eps;
            }

            if (v is not { } x)
            {
                return false;
            }

            return op switch
            {
                FilterOperator.Is => Math.Abs(x - a) < Eps,
                FilterOperator.GreaterThan => x > a,
                FilterOperator.GreaterOrEqual => x >= a,
                FilterOperator.LessThan => x < a,
                FilterOperator.LessOrEqual => x <= a,
                FilterOperator.Between => x >= Math.Min(a, b) && x <= Math.Max(a, b),
                FilterOperator.InList => list.Any(l => Math.Abs(x - l) < Eps),
                _ => false,
            };
        };
    }

    private static double? NumberOf(FilterItem i, FilterField field) => field switch
    {
        FilterField.Number => i.Number,
        FilterField.Year => i.Year,
        FilterField.Month => i.Month,
        FilterField.PageCount => i.PageCount,
        FilterField.FileSize => i.FileSize,
        _ => null,
    };

    // ---- dates (day granularity, UTC) ----

    private static Func<FilterItem, DateTimeOffset, bool> BuildDate(FilterField field, FilterOperator op, FilterExpression c)
    {
        DateOnly? Day(string? text) => FilterValues.TryParseDate(text, out var d) ? DateOnly.FromDateTime(d.UtcDateTime) : null;
        var a = Day(c.Value);
        var b = Day(c.Value2);
        FilterValues.TryParseNumber(c.Value, out var days);

        return (item, now) =>
        {
            var raw = field == FilterField.Modified ? item.Modified : item.Added;
            switch (op)
            {
                case FilterOperator.IsEmpty:
                    return raw is null;
                case FilterOperator.IsNotEmpty:
                    return raw is not null;
            }

            if (raw is not { } value)
            {
                return false;
            }

            var day = DateOnly.FromDateTime(value.UtcDateTime);
            return op switch
            {
                FilterOperator.Is => a is { } x && day == x,
                FilterOperator.Before => a is { } x && day < x,
                FilterOperator.After => a is { } x && day > x,
                FilterOperator.Between => a is { } x && b is { } y && day >= (x < y ? x : y) && day <= (x < y ? y : x),
                FilterOperator.InLastDays => value <= now && value >= now.AddDays(-days),
                _ => false,
            };
        };
    }

    // ---- bool ----

    private static Func<FilterItem, DateTimeOffset, bool> BuildBool(FilterField field, FilterOperator op, FilterExpression c)
    {
        FilterValues.TryParseBool(c.Value, out var expected);
        var negate = op == FilterOperator.IsNot;
        return (item, _) => (BoolOf(item, field) == expected) != negate;
    }

    private static bool BoolOf(FilterItem i, FilterField field) => field switch
    {
        FilterField.HasComicInfo => i.HasComicInfo,
        FilterField.HasSourceId => i.HasSourceId,
        FilterField.ReadError => !string.IsNullOrEmpty(i.ReadError),
        FilterField.ReadOnly => i.ReadOnly,
        FilterField.ExtensionMismatch => i.ExtensionMismatch,
        FilterField.HasFrontCover => i.HasFrontCover,
        _ => false,
    };

    // ---- credits ----

    private static Func<FilterItem, DateTimeOffset, bool> BuildCredits(FilterOperator op, FilterExpression c)
    {
        if (op == FilterOperator.IsEmpty)
        {
            return (item, _) => item.Credits.Count == 0;
        }

        if (op == FilterOperator.IsNotEmpty)
        {
            return (item, _) => item.Credits.Count > 0;
        }

        var person = c.Value?.Trim() ?? "";
        var role = c.Value2?.Trim() ?? "";
        var personTest = person.Length == 0 ? null : TextTest(op, c);
        return (item, _) =>
        {
            foreach (var credit in item.Credits)
            {
                if (role.Length > 0 && !string.Equals(credit.Role?.Trim(), role, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (personTest is null || personTest(credit.Person ?? ""))
                {
                    return true;
                }
            }

            return false;
        };
    }

    /// <summary>Formats a number for SQL/text comparisons (invariant).</summary>
    internal static string Invariant(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>A compiled filter; thread-safe, reusable.</summary>
public sealed class CompiledFilter
{
    private readonly Func<FilterItem, DateTimeOffset, bool> _predicate;

    internal CompiledFilter(Func<FilterItem, DateTimeOffset, bool> predicate) => _predicate = predicate;

    /// <summary>Whether <paramref name="item"/> matches; <paramref name="now"/> anchors "in the last N days".</summary>
    public bool Matches(FilterItem item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _predicate(item, now);
    }
}
