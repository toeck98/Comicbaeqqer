using System.Text;
using System.Text.RegularExpressions;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Templates;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>
/// Series name template of auto-tag / apply-match (plan 09 section 9.2). A template uses the TemplateEngine value mode syntax with
/// <c>{series}</c> = the series name from the source plus the other metadata variables and <c>{volume_start_year}</c>.
/// Text without any brace is the "append text" short form (" (DE)" = <c>{series} (DE)</c>). Empty/blank = unchanged name.
/// Pure and thread-safe. Module tagging-services.
/// </summary>
public static class SeriesNameTemplate
{
    /// <summary>Extra template variable: start year of the Comic Vine volume.</summary>
    public const string StartYearField = "volume_start_year";

    /// <summary>
    /// Normalises the setting: blank -> null (no template), text without a curly brace is the short form "append text" ->
    /// <c>{series}</c> + text, else unchanged. A short form that starts with a round or square bracket ("(Digital)", "[DE]") gets the
    /// separating space ("{series} (Digital)"), so the series and the addition do not grow together (plan 15, item 22).
    /// </summary>
    public static string? Normalize(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting))
        {
            return null;
        }

        if (setting.Contains('{', StringComparison.Ordinal))
        {
            return setting;
        }

        var text = setting.Replace("}", "}}", StringComparison.Ordinal);
        return "{series}" + (text[0] is '(' or '[' ? " " : "") + text;
    }

    /// <summary>True when the setting is the short form "append text" (no curly brace): an addition, not a template.</summary>
    public static bool IsShortForm(string? setting) => !string.IsNullOrWhiteSpace(setting) && !setting.Contains('{', StringComparison.Ordinal);

    /// <summary>Returns an error text when the setting is not a usable template (syntax error, no {series}, unknown field), else null.</summary>
    public static string? Validate(string? setting)
    {
        var normalized = Normalize(setting);
        if (normalized is null)
        {
            return null;
        }

        try
        {
            var parsed = TemplateEngine.Parse(normalized);
            if (!parsed.Tokens.Any(t => string.Equals(t.FieldName, "series", StringComparison.OrdinalIgnoreCase)))
            {
                return "The series name template must contain {series}";
            }

            TemplateEngine.Render(parsed, FieldValues(new GenericMetadata { Series = "x" }, null), new TemplateRenderOptions { Mode = TemplateMode.Value });
            return null;
        }
        catch (TemplateException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>True if the template needs the volume start year (an extra source request).</summary>
    public static bool UsesStartYear(string? setting)
    {
        var normalized = Normalize(setting);
        if (normalized is null)
        {
            return false;
        }

        try
        {
            return TemplateEngine.Parse(normalized).Tokens.Any(t => string.Equals(t.FieldName, StartYearField, StringComparison.OrdinalIgnoreCase));
        }
        catch (TemplateException)
        {
            return false;
        }
    }

    /// <summary>
    /// Final series name: the template rendered with <paramref name="metadata"/> where {series} is <paramref name="sourceSeries"/>.
    /// A name that already has the shape of the template is returned unchanged (no double appending). Invalid templates and blank
    /// names return <paramref name="sourceSeries"/> unchanged.
    /// </summary>
    public static string? Apply(string? setting, string? sourceSeries, GenericMetadata metadata, int? startYear)
    {
        var normalized = Normalize(setting);
        if (normalized is null || string.IsNullOrWhiteSpace(sourceSeries) || IsPlainSeries(normalized))
        {
            return sourceSeries;
        }

        if (Validate(setting) is not null)
        {
            return sourceSeries;
        }

        try
        {
            if (Strip(setting, sourceSeries) is not null)
            {
                return sourceSeries; // already carries the addition
            }

            var copy = metadata.Clone();
            copy.Series = sourceSeries;
            var rendered = TemplateEngine.Render(TemplateEngine.Parse(normalized), FieldValues(copy, startYear), new TemplateRenderOptions { Mode = TemplateMode.Value }).Text;
            return string.IsNullOrWhiteSpace(rendered) ? sourceSeries : rendered;
        }
        catch (TemplateException)
        {
            return sourceSeries;
        }
    }

    /// <summary>
    /// Removes the addition of one template from a name ("Spider-Man (DE)" -> "Spider-Man"). Returns null when the name does not
    /// have the shape of the template (or the template is invalid/blank). Other variables match any text.
    /// </summary>
    public static string? Strip(string? setting, string? name)
    {
        var normalized = Normalize(setting);
        if (normalized is null || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        ParsedTemplate parsed;
        try
        {
            parsed = TemplateEngine.Parse(normalized);
        }
        catch (TemplateException)
        {
            return null;
        }

        var pattern = new StringBuilder("^");
        var seriesSeen = false;
        foreach (var token in parsed.Tokens)
        {
            if (token.Literal is not null)
            {
                pattern.Append(Regex.Escape(token.Literal));
            }
            else if (!seriesSeen && string.Equals(token.FieldName, "series", StringComparison.OrdinalIgnoreCase))
            {
                pattern.Append("(?<s>.+?)");
                seriesSeen = true;
            }
            else
            {
                pattern.Append(".*?");
            }
        }

        if (!seriesSeen)
        {
            return null;
        }

        pattern.Append('$');
        var match = Regex.Match(name, pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        return match.Success ? match.Groups["s"].Value : null;
    }

    /// <summary>Strips the first matching template of <paramref name="settings"/> (in order) from the name; unchanged when none matches.</summary>
    public static string StripAny(IEnumerable<string?> settings, string name)
    {
        foreach (var setting in settings)
        {
            if (Normalize(setting) is { } n && !IsPlainSeries(n) && Strip(setting, name) is { Length: > 0 } stripped)
            {
                return stripped;
            }
        }

        return name;
    }

    private static bool IsPlainSeries(string normalized) =>
        string.Equals(normalized.Trim(), "{series}", StringComparison.OrdinalIgnoreCase);

    private static TemplateValues FieldValues(GenericMetadata metadata, int? startYear) =>
        new TemplateValues().SetAll(TemplateEngine.BuildMetadataFields(metadata, 0, "")).Set(StartYearField, startYear);
}
