using System.Collections;
using System.Globalization;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;

namespace ComicBaeqqer.Core.Templates;

/// <summary>One evaluation of a template (spec 07 §1.7 <c>_vformat</c>, plan 04 "Auswertung" for Value mode). Not thread-safe, one instance per render.</summary>
internal sealed class TemplateRenderer
{
    private readonly ITemplateValueProvider _values;
    private readonly TemplateRenderOptions _options;
    private readonly bool _value;
    private readonly bool _cleanup;
    private readonly bool _strict;
    private readonly CultureInfo _culture;

    public TemplateRenderer(ITemplateValueProvider values, TemplateRenderOptions options)
    {
        _values = values;
        _options = options;
        _value = options.Mode == TemplateMode.Value;
        _cleanup = !_value && options.SmartCleanup;
        _strict = FileNameSanitizer.IsStrict(options.Platform);
        _culture = ResolveCulture(options.Culture);
    }

    public List<string> Warnings { get; } = [];

    public static CultureInfo ResolveCulture(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return CultureInfo.InvariantCulture;
        }

        try
        {
            return CultureInfo.GetCultureInfo(name.Trim());
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    public string Render(IReadOnlyList<TemplateToken> tokens, int depth = 2)
    {
        if (depth < 0)
        {
            throw new TemplateException(TemplateErrorCode.RecursionTooDeep, "Max string recursion exceeded");
        }

        var texts = new List<string>();
        var isLiteral = new List<bool>();
        var lstrip = false;
        foreach (var token in tokens)
        {
            if (token.Literal is not null)
            {
                var text = token.Literal;
                if (text.Length > 0)
                {
                    if (lstrip)
                    {
                        text = text.TrimStart(PyText.LeadingCleanupChars.ToCharArray());
                    }

                    if (_cleanup)
                    {
                        text = HandleReplacements(text, _options.Replacements.LiteralText);
                        var lspace = text.Length > 0 && PyText.IsSpace(text[0]);
                        var rspace = text.Length > 0 && PyText.IsSpace(text[^1]);
                        text = PyText.CollapseWhitespace(text);
                        if (text.Length == 0)
                        {
                            text = " ";
                        }
                        else
                        {
                            if (lspace)
                            {
                                text = " " + text;
                            }

                            if (rspace)
                            {
                                text += " ";
                            }
                        }
                    }

                    texts.Add(text);
                    isLiteral.Add(true);
                }

                lstrip = false;
                continue;
            }

            lstrip = false;
            if (token.FieldName is null || (token.FieldName.Length == 0 && token.ReplacementOperator is null))
            {
                continue; // "{}", "{!u}", "{:>5}"
            }

            var name = token.FieldName;
            var op = token.ReplacementOperator;
            var replacement = token.Replacement ?? "";
            if (name.EndsWith(']'))
            {
                AddWarning("You appear to be trying to get an item from a list instead of {story_arc[2]} use {story_arc!2}");
            }

            if (!TryResolve(name, out var obj, out var argUsed))
            {
                if (_value)
                {
                    var known = _values.TryGetValue(argUsed, out _) || argUsed.StartsWith("credit_", StringComparison.Ordinal);
                    throw new TemplateException(
                        known ? TemplateErrorCode.CannotResolveField : TemplateErrorCode.UnknownField,
                        known ? $"Cannot resolve field '{name}'" : $"Unknown field '{{{name}}}'",
                        token.Position,
                        name);
                }

                texts.Add(ReFormat(token));
                isLiteral.Add(false);
                continue;
            }

            if (Array.IndexOf(MetadataFieldValues.StandardCreditRoles, argUsed) >= 0)
            {
                AddWarning($"Please use {{credit_{argUsed}}} instead of {{{argUsed}}}");
            }

            obj = NoneReplacement(obj, name, replacement, op);
            obj = TemplateConversions.Convert(obj, token.Conversion);
            if (op == '-')
            {
                obj = NoneReplacement(obj, name, replacement, op);
            }

            var spec = token.FormatSpec is { Length: > 0 } rawSpec
                ? Render(TemplateParser.ParseTokens(rawSpec), depth - 1)
                : "";
            var formatted = FormatField(obj, spec, name == "issue");

            if (_cleanup)
            {
                // R-6: only literal pieces are cleaned, never a previous field value.
                if (formatted.Length == 0 && texts.Count > 0 && isLiteral[^1])
                {
                    var prev = texts[^1];
                    if (prev.IndexOfAny(['(', '{', '[']) >= 0)
                    {
                        lstrip = true;
                    }

                    if (prev.StartsWith(' '))
                    {
                        prev = "";
                    }

                    texts[^1] = PyText.RStripPunctuation(prev);
                }

                formatted = HandleReplacements(formatted, _options.Replacements.FormatValue);
                formatted = PyText.StripInternal(formatted);
            }

            texts.Add(formatted);
            isLiteral.Add(false);
        }

        return string.Concat(texts);
    }

    private static string ReFormat(TemplateToken t)
    {
        var s = "{" + t.FieldName + t.ReplacementOperator + (t.ReplacementOperator is null ? "" : t.Replacement);
        if (t.Conversion is not null)
        {
            s += "!" + t.Conversion;
        }

        if (t.FormatSpec is { Length: > 0 })
        {
            s += ":" + t.FormatSpec;
        }

        return s + "}";
    }

    private void AddWarning(string warning)
    {
        if (!Warnings.Contains(warning))
        {
            Warnings.Add(warning);
        }
    }

    private string HandleReplacements(string text, IReadOnlyList<Replacement> table) => ApplyReplacements(text, table, _strict);

    /// <summary><c>handle_replacements</c> (spec 07 §1.7.7): plain ordered replace-all; empty find is a no-op; strict-only entries need a strict platform.</summary>
    internal static string ApplyReplacements(string text, IReadOnlyList<Replacement> table, bool strict)
    {
        foreach (var r in table)
        {
            if (r.Find.Length > 0 && (strict || !r.StrictOnly))
            {
                text = text.Replace(r.Find, r.Replace, StringComparison.Ordinal);
            }
        }

        return text;
    }

    private string FormatField(object? value, string spec, bool isIssueField)
    {
        if (value is null or "")
        {
            return "";
        }

        if (isIssueField && value is string issue)
        {
            return PyFormat.FormatIssue(issue, spec, _culture);
        }

        return PyFormat.Format(value, spec, _culture);
    }

    /// <summary>Spec 07 §1.7.2 including the operator precedence quirk (R-5, kept for template compatibility).</summary>
    private object? NoneReplacement(object? value, string fieldName, string replacement, char? op)
    {
        var emptyString = value is string { Length: 0 };
        if ((op == '-' && value is null) || emptyString)
        {
            return GetObject(fieldName, replacement);
        }

        if (op == '+' && value is not null)
        {
            return GetObject(fieldName, replacement);
        }

        return value;
    }

    private object? GetObject(string original, string name)
    {
        if (name.StartsWith('_'))
        {
            return name[1..];
        }

        // Field names are case-folded keys: a replacement is only a field reference if it is spelled exactly like the key.
        if (name == original || PyText.Fold(name) != name || !_values.TryGetValue(name, out var value))
        {
            return name;
        }

        return value;
    }

    /// <summary>Python <c>get_field</c>: first part from the provider, then ".attr" / "[key]" accessors. False = unresolved (literal / error).</summary>
    private bool TryResolve(string name, out object? obj, out string first)
    {
        var firstEnd = name.IndexOfAny(['.', '[']);
        first = firstEnd < 0 ? name : name[..firstEnd];
        if (!_values.TryGetValue(first, out obj))
        {
            if (first.StartsWith("credit_", StringComparison.Ordinal))
            {
                obj = null; // Default.__missing__: unknown credit roles are empty
            }
            else
            {
                obj = null;
                return false;
            }
        }

        var rest = firstEnd < 0 ? "" : name[firstEnd..];
        var i = 0;
        while (i < rest.Length)
        {
            if (rest[i] == '.')
            {
                var next = rest.IndexOfAny(['.', '['], i + 1);
                var attr = next < 0 ? rest[(i + 1)..] : rest[(i + 1)..next];
                if (attr.Length == 0 || !TryGetAttribute(obj, attr, out obj))
                {
                    return false;
                }

                i = next < 0 ? rest.Length : next;
            }
            else if (rest[i] == '[')
            {
                var close = rest.IndexOf(']', i + 1);
                if (close < 0)
                {
                    return false;
                }

                var key = rest[(i + 1)..close];
                if (key.Length == 0 || !TryGetItem(obj, key, out obj))
                {
                    return false;
                }

                i = close + 1;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetAttribute(object? target, string attr, out object? result)
    {
        result = null;
        switch (target)
        {
            case DateTime dt:
                result = attr switch
                {
                    "year" => dt.Year,
                    "month" => dt.Month,
                    "day" => dt.Day,
                    "hour" => dt.Hour,
                    "minute" => dt.Minute,
                    "second" => dt.Second,
                    _ => null,
                };
                return result is not null;
            case Credit c:
                switch (attr)
                {
                    case "person":
                        result = c.Person;
                        return true;
                    case "role":
                        result = c.Role;
                        return true;
                    case "primary":
                        result = c.Primary;
                        return true;
                    case "language":
                        result = c.Language;
                        return true;
                    default:
                        return false;
                }

            case MetadataOrigin o:
                switch (attr)
                {
                    case "id":
                        result = o.Id;
                        return true;
                    case "name":
                        result = o.Name;
                        return true;
                    default:
                        return false;
                }

            case FileHash h:
                switch (attr)
                {
                    case "name":
                        result = h.Name;
                        return true;
                    case "hash":
                        result = h.Hash;
                        return true;
                    default:
                        return false;
                }

            case WebLink w:
                switch (attr)
                {
                    case "url":
                        result = w.Raw;
                        return true;
                    case "scheme" when w.Uri is not null:
                        result = w.Uri.Scheme;
                        return true;
                    case "host" when w.Uri is not null:
                        result = w.Uri.Host;
                        return true;
                    case "path" when w.Uri is not null:
                        result = w.Uri.AbsolutePath;
                        return true;
                    case "query" when w.Uri is not null:
                        result = w.Uri.Query;
                        return true;
                    case "fragment" when w.Uri is not null:
                        result = w.Uri.Fragment;
                        return true;
                    default:
                        return false;
                }

            default:
                return false;
        }
    }

    private static bool TryGetItem(object? target, string key, out object? result)
    {
        result = null;
        if (!key.All(ch => ch is >= '0' and <= '9') || !int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return false; // string keys: no dict-like values
        }

        switch (target)
        {
            case string s:
                {
                    var runes = s.EnumerateRunes().ToList();
                    if (index >= runes.Count)
                    {
                        return false;
                    }

                    result = runes[index].ToString();
                    return true;
                }

            case OrderedStringSet:
                return false; // Python sets are not subscriptable
            case IList list:
                if (index >= list.Count)
                {
                    return false;
                }

                result = list[index];
                return true;
            default:
                return false;
        }
    }
}
