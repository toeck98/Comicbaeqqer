using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Results;

namespace ComicBaeqqer.Core.Templates;

/// <summary>Evaluation mode of a template (docs/plans/04-massenbearbeitung.md "Auswertung").</summary>
public enum TemplateMode
{
    /// <summary>File name (renamer): unknown fields stay literal text ("{test}"), smart cleanup, replacement tables, sanitising.</summary>
    FileName,

    /// <summary>Field value (bulk edit): unknown fields are an ERROR (fixes SRC-06), no cleanup, no sanitising.</summary>
    Value,
}

/// <summary>Kind of a template error: the stable code the UI translates (the exception message stays English for logs and tests).</summary>
public enum TemplateErrorCode
{
    /// <summary>Anything without a dedicated code (the English message is the only detail).</summary>
    Other,

    /// <summary>A single '{' (write '{{' for the character).</summary>
    SingleOpenBrace,

    /// <summary>A field is not closed before the end of the template.</summary>
    MissingCloseBrace,

    /// <summary>A single '}' (write '}}' for the character).</summary>
    SingleCloseBrace,

    /// <summary>A '{' inside a field name.</summary>
    UnexpectedOpenBrace,

    /// <summary>'!' at the end of a field: the conversion is missing.</summary>
    MissingConversion,

    /// <summary>After the conversion neither ':' nor the end of the field follows.</summary>
    MissingColonAfterConversion,

    /// <summary>A number is used as a field name (positional fields are not supported).</summary>
    NumericFieldName,

    /// <summary>Nested fields in format specs are nested too deeply.</summary>
    RecursionTooDeep,

    /// <summary>Unknown field (<see cref="TemplateException.Argument"/> = field name).</summary>
    UnknownField,

    /// <summary>Known field but the attribute/index access cannot be resolved (<see cref="TemplateException.Argument"/> = field name).</summary>
    CannotResolveField,

    /// <summary>Unknown conversion letter (<see cref="TemplateException.Argument"/> = the letter).</summary>
    UnknownConversion,

    /// <summary>Invalid format spec after ':' (<see cref="TemplateException.Argument"/> = technical English detail).</summary>
    InvalidFormat,
}

/// <summary>Invalid template or formatting failure (message incl. position; shown in previews, never aborts a batch).</summary>
public sealed class TemplateException : ComicBaeqqerException
{
    /// <summary>Creates the exception (code <see cref="TemplateErrorCode.Other"/>).</summary>
    public TemplateException(string message, int? position = null, Exception? inner = null)
        : base(message, null, OperationStatus.Skipped, inner)
    {
        Position = position;
    }

    /// <summary>Creates the exception with an error code the UI translates.</summary>
    public TemplateException(TemplateErrorCode code, string message, int? position = null, string? argument = null, Exception? inner = null)
        : this(message, position, inner)
    {
        Code = code;
        Argument = argument;
    }

    /// <summary>Character position in the template, if known.</summary>
    public int? Position { get; }

    /// <summary>Error kind (<see cref="TemplateErrorCode.Other"/> when none applies).</summary>
    public TemplateErrorCode Code { get; }

    /// <summary>Detail of the code (field name, conversion letter, technical detail), null if none.</summary>
    public string? Argument { get; }
}

/// <summary>
/// A template error in a form that survives the service layer: code, English message and position. The UI translates it
/// (<c>TemplateErrorText</c>), the message is for logs and tests.
/// </summary>
/// <param name="Code">Error kind.</param>
/// <param name="Message">English message without position.</param>
/// <param name="Position">0-based character position in the template, if known.</param>
/// <param name="Argument">Detail of the code (field name, conversion letter, ...).</param>
public sealed record TemplateErrorInfo(TemplateErrorCode Code, string Message, int? Position = null, string? Argument = null)
{
    /// <summary>Takes over the code of an exception.</summary>
    public static TemplateErrorInfo From(TemplateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return new TemplateErrorInfo(exception.Code, exception.Message, exception.Position, exception.Argument);
    }

    /// <inheritdoc />
    public override string ToString() => Message;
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
    public static ParsedTemplate Parse(string template) => new(template, TemplateParser.ParseTokens(template));

    /// <summary>Renders a parsed template against <paramref name="values"/>.</summary>
    /// <exception cref="TemplateException">Value mode: unknown field; any mode: bad format spec / conversion for the value type.</exception>
    public static TemplateRenderResult Render(ParsedTemplate template, ITemplateValueProvider values, TemplateRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(options);
        var renderer = new TemplateRenderer(values, options);
        var text = renderer.Render(template.Tokens);
        return new TemplateRenderResult(text, renderer.Warnings);
    }

    /// <summary>
    /// Builds the field dictionary of a metadata object from a COPY (never mutates it, R-1/SRC-05): all GenericMetadata fields
    /// (case-insensitive names), zero-padded {issue}, month_name/month_abbr, date (only valid dates, R-2), genre/story_arc/...
    /// singulars, credit_&lt;role&gt;/credit_item_&lt;role&gt; and the deprecated role aliases (spec 07 §1.9/§1.10).
    /// </summary>
    public static IReadOnlyDictionary<string, object?> BuildMetadataFields(GenericMetadata metadata, int issueZeroPadding, string culture) =>
        MetadataFieldValues.Build(metadata, issueZeroPadding, culture);

    /// <summary>Names of all fields available for templates (template help, {x} menu of the bulk editor).</summary>
    public static IReadOnlyList<string> KnownFieldNames => MetadataFieldValues.KnownFieldNames;
}
