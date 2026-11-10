using System.Globalization;
using System.Numerics;
using System.Text;

namespace ComicBaeqqer.Core.Templates;

/// <summary>
/// Subset of the Python format-spec mini-language (<c>format(value, spec)</c>) for str, int, float, bool and datetime values
/// (spec 07 §1.7.4) plus <c>str()</c> of all template value types.
/// </summary>
internal static class PyFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Spec(char? Fill, char? Align, char? Sign, bool Alt, bool Zero, int? Width, char? Grouping, int? Precision, string Type);

    /// <summary>Python <c>str(value)</c> for every value type of the template fields.</summary>
    public static string Str(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "True" : "False",
        int i => i.ToString(Inv),
        long l => l.ToString(Inv),
        short sh => sh.ToString(Inv),
        double d => Repr(d),
        float f => Repr(f),
        decimal m => Repr((double)m),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", Inv),
        Metadata.MetadataOrigin o => o.Name,
        Metadata.WebLink w => w.Raw,
        Metadata.PageInfo => "",
        _ => value.ToString() ?? "",
    };

    /// <summary>Python <c>repr(float)</c> (shortest round-trip, "3.0", "1e-05", "1e+16").</summary>
    public static string Repr(double v)
    {
        if (double.IsNaN(v))
        {
            return "nan";
        }

        if (double.IsInfinity(v))
        {
            return v > 0 ? "inf" : "-inf";
        }

        var neg = v < 0 || (v == 0 && double.IsNegative(v));
        return (neg ? "-" : "") + ReprBody(Math.Abs(v));
    }

    /// <summary>Python <c>format(value, spec)</c>.</summary>
    /// <exception cref="TemplateException">Spec not valid for the value type.</exception>
    public static string Format(object value, string spec, CultureInfo culture)
    {
        switch (value)
        {
            case string s:
                return FormatStr(s, spec);
            case bool b:
                return spec.Length == 0 ? Str(b) : FormatInt(b ? 1 : 0, spec);
            case int i:
                return FormatInt(i, spec);
            case long l:
                return FormatInt(l, spec);
            case short sh:
                return FormatInt(sh, spec);
            case double d:
                return spec.Length == 0 ? Repr(d) : FormatFloat(d, spec);
            case float f:
                return spec.Length == 0 ? Repr(f) : FormatFloat(f, spec);
            case decimal m:
                return spec.Length == 0 ? Repr((double)m) : FormatFloat((double)m, spec);
            case DateTime dt:
                return spec.Length == 0 ? Str(dt) : Strftime(dt, spec, culture);
            default:
                if (spec.Length == 0)
                {
                    return Str(value);
                }

                throw FormatError($"unsupported format string passed to {TypeName(value)}.__format__");
        }
    }

    /// <summary>
    /// Issue numbers are pre-padded strings; a numeric style spec ("04") on a numeric looking issue pads with zeros on the LEFT
    /// (fix R-7: Python would left-align the string, "001" with "04" -> "0010").
    /// </summary>
    public static string FormatIssue(string text, string spec, CultureInfo culture)
    {
        if (spec.Length > 0 && LooksNumeric(text))
        {
            var parsed = ParseSpec(spec, "str", out var error);
            if (parsed is not null && error is null && parsed.Zero && parsed.Align is null && parsed.Fill is null && parsed.Precision is null
                && parsed.Sign is null && parsed.Grouping is null && parsed.Type is "" or "s")
            {
                var neg = text.StartsWith('-');
                var body = neg ? text[1..] : text;
                var width = parsed.Width ?? 0;
                var pad = Math.Max(0, width - text.Length);
                return (neg ? "-" : "") + new string('0', pad) + body;
            }
        }

        return Format(text, spec, culture);
    }

    private static bool LooksNumeric(string s)
    {
        var i = s.StartsWith('-') ? 1 : 0;
        var digits = 0;
        while (i < s.Length && s[i] is >= '0' and <= '9')
        {
            i++;
            digits++;
        }

        if (digits == 0)
        {
            return false;
        }

        if (i < s.Length && s[i] == '.')
        {
            i++;
            var frac = 0;
            while (i < s.Length && s[i] is >= '0' and <= '9')
            {
                i++;
                frac++;
            }

            if (frac == 0)
            {
                return false;
            }
        }

        return i == s.Length;
    }

    private static string TypeName(object value) => value switch
    {
        Metadata.Credit => "Credit",
        Metadata.MetadataOrigin => "MetadataOrigin",
        Metadata.FileHash => "FileHash",
        Metadata.WebLink => "Url",
        _ => value.GetType().Name,
    };

    private static bool IsAlign(char c) => c is '<' or '>' or '^' or '=';

    private static Spec? ParseSpec(string spec, string typeName, out string? error)
    {
        error = null;
        var i = 0;
        var n = spec.Length;
        char? fill = null;
        char? align = null;
        if (n - i >= 2 && IsAlign(spec[i + 1]))
        {
            fill = spec[i];
            align = spec[i + 1];
            i += 2;
        }
        else if (n - i >= 1 && IsAlign(spec[i]))
        {
            align = spec[i];
            i++;
        }

        char? sign = null;
        if (i < n && spec[i] is '+' or '-' or ' ')
        {
            sign = spec[i];
            i++;
        }

        if (i < n && spec[i] == 'z')
        {
            i++;
        }

        var alt = false;
        if (i < n && spec[i] == '#')
        {
            alt = true;
            i++;
        }

        var zero = false;
        if (i < n && spec[i] == '0')
        {
            zero = true;
            i++;
        }

        int? width = null;
        var start = i;
        while (i < n && spec[i] is >= '0' and <= '9')
        {
            i++;
        }

        if (i > start)
        {
            if (!int.TryParse(spec.AsSpan(start, i - start), NumberStyles.None, Inv, out var w) || w > 100_000)
            {
                error = "Too many decimal digits in format string";
                return null;
            }

            width = w;
        }

        char? grouping = null;
        if (i < n && spec[i] is ',' or '_')
        {
            grouping = spec[i];
            i++;
        }

        int? precision = null;
        if (i < n && spec[i] == '.')
        {
            i++;
            start = i;
            while (i < n && spec[i] is >= '0' and <= '9')
            {
                i++;
            }

            if (i == start)
            {
                error = "Format specifier missing precision";
                return null;
            }

            if (!int.TryParse(spec.AsSpan(start, i - start), NumberStyles.None, Inv, out var p) || p > 100_000)
            {
                error = "Too many decimal digits in format string";
                return null;
            }

            precision = p;
        }

        var rest = spec[i..];
        if (rest.Length > 1)
        {
            error = $"Invalid format specifier '{spec}' for object of type '{typeName}'";
            return null;
        }

        return new Spec(fill, align, sign, alt, zero, width, grouping, precision, rest);
    }

    /// <summary>An invalid format spec: the code is translated by the UI, the technical English detail travels as argument.</summary>
    private static TemplateException FormatError(string message) => new(TemplateErrorCode.InvalidFormat, message, null, message);

    private static Spec Parse(string spec, string typeName)
    {
        var parsed = ParseSpec(spec, typeName, out var error);
        return parsed ?? throw FormatError(error ?? "Invalid format specifier");
    }

    private static string PadText(string text, Spec spec, char defaultAlign)
    {
        var width = spec.Width ?? 0;
        var len = PyText.CodePointCount(text);
        if (width <= len)
        {
            return text;
        }

        var fill = spec.Fill ?? (spec.Zero ? '0' : ' ');
        var align = spec.Align ?? defaultAlign;
        var pad = width - len;
        return align switch
        {
            '>' => new string(fill, pad) + text,
            '^' => new string(fill, pad / 2) + text + new string(fill, pad - (pad / 2)),
            _ => text + new string(fill, pad),
        };
    }

    private static string FormatStr(string value, string specText)
    {
        if (specText.Length == 0)
        {
            return value;
        }

        var spec = Parse(specText, "str");
        if (spec.Sign is not null)
        {
            throw FormatError("Sign not allowed in string format specifier");
        }

        if (spec.Alt)
        {
            throw FormatError("Alternate form (#) not allowed in string format specifier");
        }

        if (spec.Align == '=')
        {
            throw FormatError("'=' alignment not allowed in string format specifier");
        }

        if (spec.Grouping is not null)
        {
            throw FormatError($"Cannot specify '{spec.Grouping}' with 's'.");
        }

        if (spec.Type is not ("" or "s"))
        {
            throw FormatError($"Unknown format code '{spec.Type}' for object of type 'str'");
        }

        if (spec.Precision is { } p && PyText.CodePointCount(value) > p)
        {
            var sb = new StringBuilder();
            var count = 0;
            foreach (var r in value.EnumerateRunes())
            {
                if (count++ >= p)
                {
                    break;
                }

                sb.Append(r.ToString());
            }

            value = sb.ToString();
        }

        return PadText(value, spec, '<');
    }

    private static string Assemble(string sign, string prefix, string body, Spec spec)
    {
        var width = spec.Width ?? 0;
        var total = sign.Length + prefix.Length + body.Length;
        if (width <= total)
        {
            return sign + prefix + body;
        }

        var fill = spec.Fill ?? (spec.Zero ? '0' : ' ');
        var align = spec.Align ?? (spec.Zero && spec.Fill is null ? '=' : '>');
        var pad = width - total;
        return align switch
        {
            '<' => sign + prefix + body + new string(fill, pad),
            '^' => new string(fill, pad / 2) + sign + prefix + body + new string(fill, pad - (pad / 2)),
            '=' => sign + prefix + new string(fill, pad) + body,
            _ => new string(fill, pad) + sign + prefix + body,
        };
    }

    private static string SignOf(bool negative, Spec spec) => negative ? "-" : spec.Sign switch
    {
        '+' => "+",
        ' ' => " ",
        _ => "",
    };

    private static string Group(string digits, char sep, int size)
    {
        if (digits.Length <= size)
        {
            return digits;
        }

        var sb = new StringBuilder();
        var first = digits.Length % size;
        if (first > 0)
        {
            sb.Append(digits, 0, first);
        }

        for (var i = first; i < digits.Length; i += size)
        {
            if (sb.Length > 0)
            {
                sb.Append(sep);
            }

            sb.Append(digits, i, size);
        }

        return sb.ToString();
    }

    private static string FormatInt(long value, string specText)
    {
        if (specText.Length == 0)
        {
            return value.ToString(Inv);
        }

        var spec = Parse(specText, "int");
        var type = spec.Type.Length == 0 ? "d" : spec.Type;
        if (type is "e" or "E" or "f" or "F" or "g" or "G" or "%")
        {
            return FormatFloat(value, specText);
        }

        if (type is not ("d" or "n" or "b" or "o" or "x" or "X" or "c"))
        {
            throw FormatError($"Unknown format code '{type}' for object of type 'int'");
        }

        if (spec.Precision is not null)
        {
            throw FormatError("Precision not allowed in integer format specifier");
        }

        var negative = value < 0;
        var abs = negative ? (BigInteger)(-(BigInteger)value) : value;
        if (type == "c")
        {
            if (spec.Sign is not null || spec.Alt)
            {
                throw FormatError("Sign not allowed with integer format specifier 'c'");
            }

            if (value is < 0 or > 0x10FFFF || (value is >= 0xD800 and <= 0xDFFF))
            {
                throw FormatError("%c arg not in range(0x110000)");
            }

            return PadText(char.ConvertFromUtf32((int)value), spec, '>');
        }

        string digits;
        var prefix = "";
        var groupSize = 3;
        switch (type)
        {
            case "b":
                digits = ToBase(abs, 2);
                prefix = spec.Alt ? "0b" : "";
                groupSize = 4;
                break;
            case "o":
                digits = ToBase(abs, 8);
                prefix = spec.Alt ? "0o" : "";
                groupSize = 4;
                break;
            case "x":
                digits = ToBase(abs, 16);
                prefix = spec.Alt ? "0x" : "";
                groupSize = 4;
                break;
            case "X":
                digits = ToBase(abs, 16).ToUpperInvariant();
                prefix = spec.Alt ? "0X" : "";
                groupSize = 4;
                break;
            default:
                digits = abs.ToString(Inv);
                break;
        }

        if (spec.Grouping is { } g)
        {
            if (g == ',' && type is not ("d" or "n"))
            {
                throw FormatError($"Cannot specify ',' with '{type}'.");
            }

            digits = Group(digits, g, groupSize);
        }

        return Assemble(SignOf(negative, spec), prefix, digits, spec);
    }

    private static string ToBase(BigInteger value, int radix)
    {
        if (value.IsZero)
        {
            return "0";
        }

        var sb = new StringBuilder();
        while (value > 0)
        {
            sb.Insert(0, "0123456789abcdef"[(int)(value % radix)]);
            value /= radix;
        }

        return sb.ToString();
    }

    private static string FormatFloat(double value, string specText)
    {
        var spec = Parse(specText, "float");
        var type = spec.Type;
        if (type is not ("" or "e" or "E" or "f" or "F" or "g" or "G" or "%" or "n"))
        {
            throw FormatError($"Unknown format code '{type}' for object of type 'float'");
        }

        var negative = value < 0 || (value == 0 && double.IsNegative(value));
        var abs = Math.Abs(value);
        string body;
        if (double.IsNaN(value))
        {
            body = type is "E" or "F" or "G" ? "NAN" : "nan";
            negative = false;
        }
        else if (double.IsInfinity(value))
        {
            body = type is "E" or "F" or "G" ? "INF" : "inf";
        }
        else
        {
            body = type switch
            {
                "f" or "F" => Fixed(abs, spec.Precision ?? 6),
                "e" => Exponent(abs, spec.Precision ?? 6, false),
                "E" => Exponent(abs, spec.Precision ?? 6, true),
                "g" or "n" => General(abs, spec.Precision ?? 6, spec.Alt, false),
                "G" => General(abs, spec.Precision ?? 6, spec.Alt, true),
                "%" => Fixed(abs * 100, spec.Precision ?? 6) + "%",
                _ => spec.Precision is null ? ReprBody(abs) : NoneTypeWithPrecision(abs, spec.Precision.Value),
            };
        }

        if (spec.Grouping is { } g && !double.IsNaN(value) && !double.IsInfinity(value))
        {
            var end = body.IndexOfAny(['.', 'e', 'E', '%']);
            var intPart = end < 0 ? body : body[..end];
            body = Group(intPart, g, 3) + (end < 0 ? "" : body[end..]);
        }

        return Assemble(SignOf(negative, spec), "", body, spec);
    }

    private static string Fixed(double abs, int precision) => abs.ToString("F" + precision.ToString(Inv), Inv);

    private static string Exponent(double abs, int precision, bool upper)
    {
        var s = abs.ToString("e" + precision.ToString(Inv), Inv);
        var e = s.IndexOf('e');
        var mantissa = s[..e];
        var sign = s[e + 1];
        var digits = s[(e + 2)..].TrimStart('0');
        if (digits.Length < 2)
        {
            digits = digits.PadLeft(2, '0');
        }

        var result = mantissa + "e" + sign + digits;
        return upper ? result.ToUpperInvariant() : result;
    }

    private static string General(double abs, int precision, bool alt, bool upper)
    {
        var p = precision == 0 ? 1 : precision;
        var exp = 0;
        if (abs != 0)
        {
            var s = abs.ToString("e" + (p - 1).ToString(Inv), Inv);
            exp = int.Parse(s[(s.IndexOf('e') + 1)..], NumberStyles.AllowLeadingSign, Inv);
        }

        string result;
        if (exp >= -4 && exp < p)
        {
            result = Fixed(abs, Math.Max(0, p - 1 - exp));
            if (!alt && result.Contains('.'))
            {
                result = result.TrimEnd('0').TrimEnd('.');
            }
        }
        else
        {
            var e = Exponent(abs, p - 1, false);
            if (!alt)
            {
                var idx = e.IndexOf('e');
                var mant = e[..idx];
                if (mant.Contains('.'))
                {
                    mant = mant.TrimEnd('0').TrimEnd('.');
                }

                e = mant + e[idx..];
            }

            result = e;
        }

        return upper ? result.ToUpperInvariant() : result;
    }

    private static string NoneTypeWithPrecision(double abs, int precision)
    {
        var s = General(abs, precision, false, false);
        return s.Contains('.') || s.Contains('e') ? s : s + ".0";
    }

    private static string ReprBody(double abs)
    {
        var r = abs.ToString("R", Inv);
        var exp = 0;
        var ePos = r.IndexOfAny(['E', 'e']);
        if (ePos >= 0)
        {
            exp = int.Parse(r[(ePos + 1)..], NumberStyles.AllowLeadingSign, Inv);
            r = r[..ePos];
        }

        var dot = r.IndexOf('.');
        var intPart = dot < 0 ? r : r[..dot];
        var frac = dot < 0 ? "" : r[(dot + 1)..];
        var digits = intPart + frac;
        var pointPos = intPart.Length + exp;
        var lead = 0;
        while (lead < digits.Length && digits[lead] == '0')
        {
            lead++;
        }

        digits = digits[lead..];
        pointPos -= lead;
        digits = digits.TrimEnd('0');
        if (digits.Length == 0)
        {
            return "0.0";
        }

        var e10 = pointPos - 1;
        if (e10 is >= -4 and < 16)
        {
            if (pointPos <= 0)
            {
                return "0." + new string('0', -pointPos) + digits;
            }

            if (pointPos >= digits.Length)
            {
                return digits + new string('0', pointPos - digits.Length) + ".0";
            }

            return digits[..pointPos] + "." + digits[pointPos..];
        }

        var mantissa = digits.Length == 1 ? digits : digits[..1] + "." + digits[1..];
        var absExp = Math.Abs(e10).ToString(Inv).PadLeft(2, '0');
        return mantissa + "e" + (e10 < 0 ? "-" : "+") + absExp;
    }

    /// <summary>Python <c>datetime.strftime</c> for the directives that are portable.</summary>
    private static string Strftime(DateTime dt, string format, CultureInfo culture)
    {
        var sb = new StringBuilder();
        var fi = culture.DateTimeFormat;
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c != '%' || i + 1 >= format.Length)
            {
                sb.Append(c);
                continue;
            }

            var d = format[++i];
            switch (d)
            {
                case 'Y':
                    sb.Append(dt.Year.ToString("D4", Inv));
                    break;
                case 'y':
                    sb.Append((dt.Year % 100).ToString("D2", Inv));
                    break;
                case 'm':
                    sb.Append(dt.Month.ToString("D2", Inv));
                    break;
                case 'd':
                    sb.Append(dt.Day.ToString("D2", Inv));
                    break;
                case 'H':
                    sb.Append(dt.Hour.ToString("D2", Inv));
                    break;
                case 'I':
                    sb.Append((dt.Hour % 12 == 0 ? 12 : dt.Hour % 12).ToString("D2", Inv));
                    break;
                case 'M':
                    sb.Append(dt.Minute.ToString("D2", Inv));
                    break;
                case 'S':
                    sb.Append(dt.Second.ToString("D2", Inv));
                    break;
                case 'f':
                    sb.Append((dt.Ticks % TimeSpan.TicksPerSecond / 10).ToString("D6", Inv));
                    break;
                case 'B':
                    sb.Append(fi.GetMonthName(dt.Month));
                    break;
                case 'b':
                    sb.Append(fi.GetAbbreviatedMonthName(dt.Month));
                    break;
                case 'A':
                    sb.Append(fi.GetDayName(dt.DayOfWeek));
                    break;
                case 'a':
                    sb.Append(fi.GetAbbreviatedDayName(dt.DayOfWeek));
                    break;
                case 'j':
                    sb.Append(dt.DayOfYear.ToString("D3", Inv));
                    break;
                case 'p':
                    sb.Append(dt.Hour < 12 ? (fi.AMDesignator is { Length: > 0 } am ? am : "AM") : (fi.PMDesignator is { Length: > 0 } pm ? pm : "PM"));
                    break;
                case 'w':
                    sb.Append((int)dt.DayOfWeek);
                    break;
                case 'U':
                    sb.Append(((dt.DayOfYear - 1 + 7 - (int)dt.DayOfWeek) / 7).ToString("D2", Inv));
                    break;
                case 'W':
                    sb.Append(((dt.DayOfYear - 1 + 7 - (((int)dt.DayOfWeek + 6) % 7)) / 7).ToString("D2", Inv));
                    break;
                case 'Z':
                case 'z':
                    break;
                case '%':
                    sb.Append('%');
                    break;
                default:
                    sb.Append('%').Append(d);
                    break;
            }
        }

        return sb.ToString();
    }
}
