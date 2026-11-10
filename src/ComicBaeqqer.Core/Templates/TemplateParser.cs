using System.Globalization;
using System.Text;

namespace ComicBaeqqer.Core.Templates;

/// <summary>
/// Hand-written scanner with the semantics of Python <c>string.Formatter.parse</c> (spec 07 §1.5) plus the renamer's
/// <c>split_replacement</c> (§1.7.1). Pure.
/// </summary>
internal static class TemplateParser
{
    /// <summary>Parses to tokens (literal tokens and field tokens, in order).</summary>
    /// <exception cref="TemplateException">Syntax error.</exception>
    public static List<TemplateToken> ParseTokens(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var tokens = new List<TemplateToken>();
        var literal = new StringBuilder();
        var literalStart = 0;
        var n = template.Length;
        var i = 0;

        void Flush()
        {
            if (literal.Length > 0)
            {
                tokens.Add(new TemplateToken(literal.ToString(), null, null, null, null, null, literalStart));
                literal.Clear();
            }
        }

        while (i < n)
        {
            var c = template[i];
            if (c == '{')
            {
                if (i + 1 < n && template[i + 1] == '{')
                {
                    literal.Append('{');
                    Flush();
                    i += 2;
                    literalStart = i;
                    continue;
                }

                if (i + 1 >= n)
                {
                    throw new TemplateException(TemplateErrorCode.SingleOpenBrace, "Single '{' encountered in format string", i);
                }

                Flush();
                var depth = 1;
                var j = i + 1;
                while (j < n)
                {
                    if (template[j] == '{')
                    {
                        depth++;
                    }
                    else if (template[j] == '}' && --depth == 0)
                    {
                        break;
                    }

                    j++;
                }

                if (depth != 0)
                {
                    throw new TemplateException(TemplateErrorCode.MissingCloseBrace, "expected '}' before end of string", i);
                }

                tokens.Add(ParseField(template[(i + 1)..j], i));
                i = j + 1;
                literalStart = i;
            }
            else if (c == '}')
            {
                if (i + 1 < n && template[i + 1] == '}')
                {
                    literal.Append('}');
                    Flush();
                    i += 2;
                    literalStart = i;
                    continue;
                }

                throw new TemplateException(TemplateErrorCode.SingleCloseBrace, "Single '}' encountered in format string", i);
            }
            else
            {
                if (literal.Length == 0)
                {
                    literalStart = i;
                }

                literal.Append(c);
                i++;
            }
        }

        Flush();
        return tokens;
    }

    /// <summary><c>split_replacement</c>: partitions at whichever of '+' / '-' comes first.</summary>
    public static (string Name, string Op, string Replacement) SplitReplacement(string fieldName)
    {
        var plus = fieldName.IndexOf('+', StringComparison.Ordinal);
        var minus = fieldName.IndexOf('-', StringComparison.Ordinal);
        if (plus < 0 && minus < 0)
        {
            return (fieldName, "", "");
        }

        var idx = plus < 0 ? minus : (minus < 0 ? plus : Math.Min(plus, minus));
        return (fieldName[..idx], fieldName[idx].ToString(), fieldName[(idx + 1)..]);
    }

    private static TemplateToken ParseField(string inner, int position)
    {
        var m = inner.Length;
        var k = 0;
        while (k < m)
        {
            var ch = inner[k];
            if (ch == '{')
            {
                throw new TemplateException(TemplateErrorCode.UnexpectedOpenBrace, "unexpected '{' in field name", position);
            }

            if (ch == '[')
            {
                var close = inner.IndexOf(']', k + 1);
                k = close < 0 ? m : close;
                if (close < 0)
                {
                    break;
                }
            }
            else if (ch is ':' or '!')
            {
                break;
            }

            k++;
        }

        var rawName = inner[..k];
        string? conversion = null;
        string? spec = null;
        if (k < m)
        {
            if (inner[k] == '!')
            {
                if (k + 1 >= m)
                {
                    throw new TemplateException(TemplateErrorCode.MissingConversion, "end of string while looking for conversion specifier", position);
                }

                var convLen = char.IsHighSurrogate(inner[k + 1]) && k + 2 < m ? 2 : 1;
                conversion = inner.Substring(k + 1, convLen);
                k += 1 + convLen;
                if (k < m)
                {
                    if (inner[k] != ':')
                    {
                        throw new TemplateException(TemplateErrorCode.MissingColonAfterConversion, "expected ':' after conversion specifier", position);
                    }

                    spec = inner[(k + 1)..];
                }
            }
            else
            {
                spec = inner[(k + 1)..];
            }
        }

        if (spec is { Length: 0 })
        {
            spec = null;
        }

        if (rawName.Length == 0)
        {
            // "{}", "{!u}", "{:>5}": silently dropped at render time.
            return new TemplateToken(null, "", conversion, spec, null, null, position);
        }

        var (name, op, replacement) = SplitReplacement(rawName);
        name = PyText.Fold(name);
        if (name.Length > 0 && name.All(ch => CharUnicodeInfo.GetDecimalDigitValue(ch) >= 0 || CharUnicodeInfo.GetDigitValue(ch) >= 0))
        {
            throw new TemplateException(TemplateErrorCode.NumericFieldName, "cannot use a number as a field name", position);
        }

        return new TemplateToken(null, name, conversion, spec, op.Length == 0 ? null : op[0], op.Length == 0 ? null : replacement, position);
    }
}
