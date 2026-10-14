using Comicbaecker.Core.Metadata;
using Comicbaecker.Core.Renaming;
using Comicbaecker.Core.Results;

namespace Comicbaecker.Core.Templates;

/// <summary>Evaluation mode of a template (docs/plans/04-massenbearbeitung.md "Auswertung").</summary>
public enum TemplateMode
{
    /// <summary>File name (renamer): unknown fields stay literal text ("{test}"), smart cleanup, replacement tables, sanitising.</summary>
    FileName,

    /// <summary>Field value (bulk edit): unknown fields are an ERROR (fixes SRC-06), no cleanup, no sanitising.</summary>
    Value,
}

/// <summary>Invalid template or formatting failure (message incl. position; shown in previews, never aborts a batch).</summary>
public sealed class TemplateException : ComicbaeckerException
{
    /// <summary>Creates the exception.</summary>
    public TemplateException(string message, int? position = null, Exception? inner = null)
        : base(message, null, OperationStatus.Skipped, inner)
    {
        Position = position;
    }

    /// <summary>Character position in the template, if known.</summary>
    public int? Position { get; }
}

/// <summary>One parsed template token (literal text or a replacement field).</summary>
/// <param name="Literal">Literal text (with "{{"/"}}" already unescaped), or null for a field.</param>
/// <param name="FieldName">Field name incl. attribute/index access ("credit_item_writer.language", "fn.issue"), case-folded; null for literals.</param>
/// <param name="Conversion">Conversion letter(s) after '!' (u l c S t j R C 0..9) or null.</param>
/// <param name="FormatSpec">Python format spec after ':' (may itself contain nested fields) or null.</param>
/// <param name="ReplacementOperator">'-' (if null/empty) or '+' (if not empty) for "{title-Untitled}" / "{title+ - }", else null.</param>
/// <param name="Replacement">Replacement text for <paramref name="ReplacementOperator"/>.</param>
/// <param name="Position">Start position in the source.</param>
public sealed record TemplateToken(string? Literal, string? FieldName, string? Conversion, string? FormatSpec, char? ReplacementOperator, string? Replacement, int Position);

/// <summary>A parsed template (immutable, reusable across files).</summary>
/// <param name="Source">Template text.</param>
/// <param name="Tokens">Tokens in order.</param>
public sealed record ParsedTemplate(string Source, IReadOnlyList<TemplateToken> Tokens)
{
    /// <summary>All distinct field names used.</summary>
    public IReadOnlyList<string> FieldNames => [.. Tokens.Where(t => t.FieldName is not null).Select(t => t.FieldName!).Distinct(StringComparer.Ordinal)];
}

/// <summary>Supplies field values by (case-folded) name.</summary>
public interface ITemplateValueProvider
{
    /// <summary>True if the field exists (the value may still be null = empty).</summary>
    bool TryGetValue(string fieldName, out object? value);
}

/// <summary>Dictionary based <see cref="ITemplateValueProvider"/> (complete). Keys are matched case-insensitively.</summary>
public sealed class TemplateValues : ITemplateValueProvider
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sets a value.</summary>
    public TemplateValues Set(string name, object? value)
    {
        _values[name] = value;
        return this;
    }

    /// <summary>Copies all values of another provider dictionary.</summary>
    public TemplateValues SetAll(IEnumerable<KeyValuePair<string, object?>> values)
    {
        foreach (var (key, value) in values)
        {
            _values[key] = value;
        }

        return this;
    }

    /// <inheritdoc />
    public bool TryGetValue(string fieldName, out object? value) => _values.TryGetValue(fieldName, out value);
}

/// <summary>Options of <see cref="TemplateEngine.Render"/>.</summary>
public sealed record TemplateRenderOptions
{
    /// <summary>Mode.</summary>
    public TemplateMode Mode { get; init; } = TemplateMode.FileName;

    /// <summary>Smart cleanup (FileName mode only, spec 07 §1.7).</summary>
    public bool SmartCleanup { get; init; } = true;

    /// <summary>Platform for strictness of replacements (FileName mode).</summary>
    public RenamePlatform Platform { get; init; } = RenamePlatform.Auto;

    /// <summary>Replacement tables (FileName mode).</summary>
    public Replacements Replacements { get; init; } = Replacements.Default;

    /// <summary>Culture for month names etc. ("" = invariant/English).</summary>
    public string Culture { get; init; } = "";
}

/// <summary>Rendered template.</summary>
/// <param name="Text">Rendered text.</param>
/// <param name="Warnings">Distinct warnings (e.g. "Please use {credit_writer} instead of {writer}", R-9).</param>
public sealed record TemplateRenderResult(string Text, IReadOnlyList<string> Warnings);

/// <summary>
/// The template language of the renamer as a standalone, reusable component (docs/plans/04-massenbearbeitung.md "Der
/// Renamer-Template-Parser wird als eigenständige, wiederverwendbare Komponente (TemplateEngine) angelegt"; semantics
/// docs/spec/07-renamer-cbl-cli-settings.md §1.5–§1.7, §1.10): Python str.format parsing ("{{"/"}}" escapes, nested format
/// specs, positional fields rejected), case-insensitive field names, conversions !u !l !c !S !t !j !R !C !0..!9, if-null /
/// if-not-null replacements, Python format-spec subset for str/int/float/DateTime, smart cleanup + replacement tables in
/// FileName mode. PURE and thread-safe. Vectors: cli-rename-templates.json, cli-rename-extra.json, cli-formatter-helpers.json.
/// Module core-templates-renamer.
/// </summary>
public static class TemplateEngine
{
    /// <summary>Parses a template.</summary>
    /// <exception cref="TemplateException">Syntax error (unbalanced braces, positional field "{1}", bad conversion).</exception>
    public static ParsedTemplate Parse(string template) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.5");

    /// <summary>Renders a parsed template against <paramref name="values"/>.</summary>
    /// <exception cref="TemplateException">Value mode: unknown field; any mode: bad format spec / conversion for the value type.</exception>
    public static TemplateRenderResult Render(ParsedTemplate template, ITemplateValueProvider values, TemplateRenderOptions options) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.7, docs/plans/04-massenbearbeitung.md (Auswertung)");

    /// <summary>
    /// Builds the field dictionary of a metadata object from a COPY (never mutates it, R-1/SRC-05): all GenericMetadata fields
    /// (case-insensitive names), zero-padded {issue}, month_name/month_abbr, date (only valid dates, R-2), genre/story_arc/...
    /// singulars, credit_&lt;role&gt;/credit_item_&lt;role&gt; and the deprecated role aliases (spec 07 §1.9/§1.10).
    /// </summary>
    public static IReadOnlyDictionary<string, object?> BuildMetadataFields(GenericMetadata metadata, int issueZeroPadding, string culture) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.9, §1.10, R-1, R-2");

    /// <summary>Names of all fields available for templates (template help, {x} menu of the bulk editor).</summary>
    public static IReadOnlyList<string> KnownFieldNames =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.10, docs/spec/09-gui-dialogs.md §11.9");
}
