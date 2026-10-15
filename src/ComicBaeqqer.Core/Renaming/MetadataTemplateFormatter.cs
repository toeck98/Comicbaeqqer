using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Templates;

namespace ComicBaeqqer.Core.Renaming;

/// <summary>Default <see cref="IMetadataTemplateFormatter"/> (module core-templates-renamer).</summary>
public sealed class MetadataTemplateFormatter : IMetadataTemplateFormatter
{
    private static readonly HashSet<string> ValidConversions = new(StringComparer.Ordinal)
    {
        "u", "l", "c", "S", "t", "j", "R", "C", "s", "r", "a", "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
    };

    /// <summary>
    /// Renders the template per path component. The template is parsed as a whole first and path separators ('/' and '\') only
    /// split LITERAL text (R-10); every component is rendered (smart cleanup per component), sanitised and trimmed. The result
    /// text joins the sanitised components with '/' (empty components are kept, the renamer decides what to do with them).
    /// </summary>
    /// <inheritdoc />
    public TemplateRenderResult Render(string template, GenericMetadata metadata, FileRenamerOptions options)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);
        var parsed = TemplateEngine.Parse(template);
        var values = new TemplateValues().SetAll(TemplateEngine.BuildMetadataFields(metadata, options.IssueZeroPadding, options.Culture));
        var renderOptions = new TemplateRenderOptions
        {
            Mode = TemplateMode.FileName,
            SmartCleanup = options.SmartCleanup,
            Platform = options.Platform,
            Replacements = options.Replacements,
            Culture = options.Culture,
        };

        var warnings = new List<string>();
        var parts = new List<string>();
        foreach (var component in SplitComponents(parsed.Tokens))
        {
            var rendered = TemplateEngine.Render(new ParsedTemplate(template, component), values, renderOptions);
            foreach (var warning in rendered.Warnings)
            {
                if (!warnings.Contains(warning))
                {
                    warnings.Add(warning); // R-9: distinct, collected per call
                }
            }

            parts.Add(PyText.Strip(FileNameSanitizer.Sanitize(rendered.Text, options.Platform)));
        }

        return new TemplateRenderResult(string.Join('/', parts), warnings);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Validate(string template)
    {
        var errors = new List<string>();
        if (template is null)
        {
            return ["Template is missing."];
        }

        ParsedTemplate parsed;
        try
        {
            parsed = TemplateEngine.Parse(template);
        }
        catch (TemplateException ex)
        {
            return [Describe(ex)];
        }

        CheckTokens(parsed.Tokens, errors, 2);
        if (errors.Count > 0)
        {
            return errors;
        }

        try
        {
            Render(template, Sample(), new FileRenamerOptions { Template = template, Platform = RenamePlatform.Universal });
        }
        catch (TemplateException ex)
        {
            errors.Add(Describe(ex));
        }

        return errors;
    }

    private static string Describe(TemplateException ex) =>
        ex.Position is { } p ? $"{ex.Message} (at position {p + 1})" : ex.Message;

    private static void CheckTokens(IReadOnlyList<TemplateToken> tokens, List<string> errors, int depth)
    {
        foreach (var token in tokens)
        {
            if (token.FieldName is null)
            {
                continue;
            }

            if (token.FieldName.Length > 0 || token.ReplacementOperator is not null)
            {
                var end = token.FieldName.IndexOfAny(['.', '[']);
                var first = end < 0 ? token.FieldName : token.FieldName[..end];
                if (!MetadataFieldValues.IsKnown(first))
                {
                    errors.Add($"Unknown field '{{{first}}}' (at position {token.Position + 1})");
                }
                else if (token.Conversion is not null && !ValidConversions.Contains(token.Conversion))
                {
                    errors.Add($"Unknown conversion specifier {token.Conversion} (at position {token.Position + 1})");
                }
            }

            if (token.FormatSpec is { Length: > 0 } spec && depth > 0)
            {
                try
                {
                    CheckTokens(TemplateParser.ParseTokens(spec), errors, depth - 1);
                }
                catch (TemplateException ex)
                {
                    errors.Add(Describe(new TemplateException(ex.Message, token.Position)));
                }
            }
        }
    }

    /// <summary>Splits the parsed tokens into path components; separators inside field specs are untouched (R-10).</summary>
    private static List<List<TemplateToken>> SplitComponents(IReadOnlyList<TemplateToken> tokens)
    {
        var components = new List<List<TemplateToken>>();
        var current = new List<TemplateToken>();
        foreach (var token in tokens)
        {
            if (token.Literal is null)
            {
                current.Add(token);
                continue;
            }

            var text = token.Literal;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] is not ('/' or '\\'))
                {
                    continue;
                }

                if (i > start)
                {
                    current.Add(token with { Literal = text[start..i], Position = token.Position + start });
                }

                if (current.Count > 0)
                {
                    components.Add(current);
                }

                current = [];
                start = i + 1;
            }

            if (start < text.Length)
            {
                current.Add(start == 0 ? token : token with { Literal = text[start..], Position = token.Position + start });
            }
        }

        if (current.Count > 0)
        {
            components.Add(current);
        }

        // PureWindowsPath drops "." components.
        components.RemoveAll(c => c.Count == 1 && c[0].Literal == ".");
        return components;
    }

    private static GenericMetadata Sample()
    {
        var md = new GenericMetadata
        {
            Series = "Sample Series",
            Issue = "1",
            Title = "Sample Title",
            Volume = 1,
            IssueCount = 12,
            Year = 2020,
            Month = 5,
            Day = 17,
            Publisher = "Publisher",
            Price = 3.99m,
            CriticalRating = 4.5m,
            BlackAndWhite = false,
        };
        md.Genres.Add("Action");
        md.StoryArcs.Add("Arc");
        md.AddCredit("Writer Name", "Writer", true);
        md.WebLinks.Add(new WebLink("https://example.com/a", new Uri("https://example.com/a")));
        md.DataOrigin = new MetadataOrigin("comicvine", "Comic Vine");
        return md;
    }
}
